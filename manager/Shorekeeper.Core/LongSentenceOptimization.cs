using System.Text;
using YamlDotNet.RepresentationModel;

namespace Shorekeeper.Core;

public sealed record LongSentenceSchemaStatus(
    string SchemaId,
    string DisplayName,
    bool Eligible,
    bool Optimized,
    int? MaxLen,
    string Reason);

public sealed record LongSentenceStatus(
    bool Enabled,
    int MaxLen,
    bool AlgebraAvailable,
    IReadOnlyList<LongSentenceSchemaStatus> Schemas);

/// <summary>
/// Manages global long-sentence anti-lag optimization (short-code abbrev routing +
/// user_dict_set scoping) across enabled Wanxiang full-pinyin schemas.
/// All writes go through ConfigurationPlan preview and atomic backup.
/// </summary>
public sealed class LongSentenceOptimization
{
    public const int DefaultMaxLen = 10;
    public const int MinMaxLen = 6;
    public const int MaxMaxLen = 16;

    public const string ShortAbbrevLuaRelativePath = "lua/wanxiang/short_abbrev.lua";
    public const string FastAlgebraRelativePath = "shorekeeper_fast_algebra.yaml";
    public const string FastAlgebraReference = "shorekeeper_fast_algebra:/base/全拼";
    public const string OriginalAlgebraReference = "wanxiang_algebra:/base/全拼";
    public const string ShortAbbrevTranslatorEntry = "lua_translator@*wanxiang.short_abbrev";
    public const string CompanionPrefix = "shorekeeper_short_";
    public const string FastPrismPrefix = "shorekeeper_fast_";

    public string Root { get; }
    public string? SharedRoot { get; }

    public LongSentenceOptimization(string root, string? sharedRoot = null)
    {
        Root = RimeProfiles.NormalizeRoot(root);
        string? resolvedShared = sharedRoot ?? ResolveDefaultSharedRoot();
        SharedRoot = !string.IsNullOrWhiteSpace(resolvedShared) && Directory.Exists(resolvedShared)
            ? RimeProfiles.NormalizeRoot(resolvedShared)
            : null;
    }

    public static string FastPrismName(string schemaId) => FastPrismPrefix + schemaId;
    public static string CompanionSchemaId(string schemaId) => CompanionPrefix + schemaId;
    public static string CompanionSchemaRelativePath(string schemaId) => CompanionSchemaId(schemaId) + ".schema.yaml";

    public static bool IsHelperSchema(string schemaId)
        => schemaId.StartsWith(CompanionPrefix, StringComparison.Ordinal)
        || schemaId.StartsWith("shortcuts_", StringComparison.Ordinal);

    public static bool IsWanxiangSchema(string schemaId)
        => schemaId == "wanxiang" || schemaId.StartsWith("wanxiang_", StringComparison.Ordinal);

    public static bool IsSchemaOptimized(YamlMappingNode? patch)
    {
        if (patch == null) return false;
        if (!patch.Children.TryGetValue(new YamlScalarNode("short_abbrev"), out var shortNode) ||
            shortNode is not YamlMappingNode)
            return false;
        return ReadAlgebraPatchRefs(patch).Any(v => v == FastAlgebraReference);
    }

    public static int? ReadSchemaMaxLen(YamlMappingNode? patch)
    {
        if (patch == null) return null;
        if (RimeSettings.ReadNode(patch, "short_abbrev/max_len") is YamlScalarNode scalar &&
            int.TryParse(scalar.Value, out int parsed))
            return parsed;
        return null;
    }

    static string? ResolveDefaultSharedRoot()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
            {
                using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, view);
                using var subKey = baseKey.OpenSubKey(@"Software\Rime\Weasel");
                if (subKey?.GetValue("WeaselRoot") is string weaselRoot && !string.IsNullOrWhiteSpace(weaselRoot))
                {
                    string dataDir = Path.Combine(weaselRoot, "data");
                    if (Directory.Exists(dataDir)) return dataDir;
                }
            }
        }
        catch { }
        return null;
    }

    string Safe(string relative)
    {
        string path = SkinStore.ResolveAsset(Root, relative.Replace('\\', '/'));
        for (string? p = path; p != null && p.Length > Root.Length; p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("配置路径不能经过链接：" + Path.GetFileName(p));
        return path;
    }

    string? ResolveAlgebraSourcePath()
    {
        string userPath = Safe("wanxiang_algebra.yaml");
        if (File.Exists(userPath)) return userPath;
        if (SharedRoot != null)
        {
            string sharedPath = SkinStore.ResolveAsset(SharedRoot, "wanxiang_algebra.yaml");
            for (string? p = sharedPath; p != null && p.Length > SharedRoot.Length; p = Path.GetDirectoryName(p))
                if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("共享代数表路径不能经过链接：" + Path.GetFileName(p));
            if (File.Exists(sharedPath)) return sharedPath;
        }
        return null;
    }

    static List<string> ReadAlgebraPatchRefs(YamlMappingNode? patch)
    {
        if (patch == null) return [];
        if (RimeSettings.ReadNode(patch, "speller/algebra/__patch") is YamlSequenceNode seq)
            return seq.Children.OfType<YamlScalarNode>().Select(n => n.Value ?? "").Where(v => v.Length > 0).ToList();
        return [];
    }

    static string DetectPinyinMode(YamlMappingNode? patch, YamlMappingNode effective)
    {
        var refs = ReadAlgebraPatchRefs(patch);
        if (refs.Count == 0 && RimeSettings.ReadNode(effective, "speller/algebra/__patch") is YamlSequenceNode effSeq)
            refs = effSeq.Children.OfType<YamlScalarNode>().Select(n => n.Value ?? "").Where(v => v.Length > 0).ToList();
        foreach (string r in refs)
        {
            if (r.StartsWith("shorekeeper_fast_algebra:/base/", StringComparison.Ordinal))
                return r.Split('/').Last();
            if (r.StartsWith("wanxiang_algebra:/base/", StringComparison.Ordinal))
                return r.Split('/').Last();
        }
        return "全拼";
    }

    static bool HasScriptTranslator(YamlMappingNode effective, out int scriptIndex, out bool hasUserDictSet)
    {
        scriptIndex = -1;
        hasUserDictSet = false;
        if (RimeSettings.ReadNode(effective, "engine/translators") is not YamlSequenceNode translators)
            return false;
        for (int i = 0; i < translators.Children.Count; i++)
        {
            if (translators.Children[i] is not YamlScalarNode scalar) continue;
            if (scalar.Value == "script_translator" && scriptIndex < 0)
                scriptIndex = i;
            if (scalar.Value == "script_translator@user_dict_set")
                hasUserDictSet = true;
        }
        return scriptIndex >= 0;
    }

    static string? PrimaryDictionary(YamlMappingNode? patch, YamlMappingNode effective)
    {
        return ((RimeSettings.ReadNode(patch!, "translator/dictionary")
              ?? RimeSettings.ReadNode(effective, "translator/dictionary")) as YamlScalarNode)?.Value;
    }

    static YamlMappingNode ReadPatch(string customPath)
    {
        if (!File.Exists(customPath)) return new();
        var doc = RimeSettings.Parse(File.ReadAllText(customPath));
        return doc.Children.TryGetValue(new YamlScalarNode("patch"), out var node) && node is YamlMappingNode map
            ? map
            : new();
    }

    static string Serialize(YamlNode node)
    {
        var writer = new StringWriter();
        new YamlStream(new YamlDocument(node)).Save(writer, false);
        return writer.ToString();
    }

    static ConfigChange Change(string path, string? after)
        => new(path, File.Exists(path) ? File.ReadAllText(path) : "", after);

    public LongSentenceStatus Inspect()
    {
        bool algebraAvailable = ResolveAlgebraSourcePath() != null;
        var reader = new RimeSettings(Root);
        var enabledSchemas = reader.Schemas().Where(s => s.Enabled && !IsHelperSchema(s.Id)).ToList();
        var statuses = new List<LongSentenceSchemaStatus>();

        foreach (var info in enabledSchemas)
        {
            string customPath = Safe(info.Id + ".custom.yaml");
            YamlMappingNode patch;
            try { patch = ReadPatch(customPath); }
            catch { patch = new(); }

            bool optimized = IsSchemaOptimized(patch);
            int? maxLen = ReadSchemaMaxLen(patch);
            string displayName = string.IsNullOrWhiteSpace(info.Name) ? info.Id : $"{info.Name} ({info.Id})";

            if (!IsWanxiangSchema(info.Id))
            {
                statuses.Add(new(info.Id, displayName, false, optimized, maxLen, "非万象方案，自动跳过"));
                continue;
            }

            string schemaFile = Safe(info.Id + ".schema.yaml");
            string compiledFile = Safe("build/" + info.Id + ".schema.yaml");
            if (!File.Exists(schemaFile) && !File.Exists(compiledFile))
            {
                statuses.Add(new(info.Id, displayName, false, optimized, maxLen, "缺少方案文件"));
                continue;
            }

            YamlMappingNode effective;
            try { effective = reader.EffectiveSchema(info.Id); }
            catch
            {
                statuses.Add(new(info.Id, displayName, false, optimized, maxLen, "方案配置解析失败"));
                continue;
            }

            string mode = DetectPinyinMode(patch, effective);
            if (mode != "全拼")
            {
                statuses.Add(new(info.Id, displayName, false, optimized, maxLen, $"双拼模式无需分流（当前：{mode}）"));
                continue;
            }

            if (!HasScriptTranslator(effective, out _, out _) || string.IsNullOrWhiteSpace(PrimaryDictionary(patch, effective)))
            {
                statuses.Add(new(info.Id, displayName, false, optimized, maxLen, "未检测到标准全拼 script_translator"));
                continue;
            }

            if (!algebraAvailable)
            {
                statuses.Add(new(info.Id, displayName, false, optimized, maxLen, "缺少 wanxiang_algebra.yaml"));
                continue;
            }

            string reason = optimized
                ? $"已启用分流（短码 ≤ {Math.Clamp(maxLen ?? DefaultMaxLen, MinMaxLen, MaxMaxLen)} 字母）"
                : "万象全拼，支持长句防卡顿分流";
            statuses.Add(new(info.Id, displayName, true, optimized, maxLen, reason));
        }

        bool anyOptimized = statuses.Any(s => s.Optimized);
        int effectiveMaxLen = statuses
            .Where(s => s.Optimized && s.MaxLen is >= MinMaxLen and <= MaxMaxLen)
            .Select(s => s.MaxLen!.Value)
            .DefaultIfEmpty(DefaultMaxLen)
            .First();

        return new(anyOptimized, effectiveMaxLen, algebraAvailable, statuses);
    }

    public static string BuildFastAlgebraYaml(string wanxiangAlgebraContent)
    {
        var doc = RimeSettings.Parse(wanxiangAlgebraContent);
        if (RimeSettings.ReadNode(doc, "base/全拼/__append") is not YamlSequenceNode appendSeq)
            throw new InvalidDataException("wanxiang_algebra.yaml 缺少 base/全拼/__append 节点，无法生成快速代数表。");

        var kept = new YamlSequenceNode();
        int removedAbbrev = 0;
        foreach (var child in appendSeq.Children)
        {
            if (child is YamlScalarNode scalar && scalar.Value != null)
            {
                if (scalar.Value.StartsWith("abbrev/", StringComparison.Ordinal))
                {
                    removedAbbrev++;
                    continue;
                }
                kept.Add(new YamlScalarNode(scalar.Value));
            }
        }
        if (kept.Children.Count == 0 || removedAbbrev == 0)
            throw new InvalidDataException("wanxiang_algebra.yaml 的全拼规则中未找到可分流的 abbrev/ 规则。");

        var root = new YamlMappingNode
        {
            {
                "base",
                new YamlMappingNode
                {
                    {
                        "全拼",
                        new YamlMappingNode
                        {
                            { "__append", kept }
                        }
                    }
                }
            }
        };
        return "# Managed by Rime Settings Center (long-sentence optimization)\n" + Serialize(root);
    }

    public static string BuildShortAbbrevLua() =>
        """
        -- Managed by Rime Settings Center: short-code abbrev router.
        -- Enables single-letter abbrev only for short inputs (<= max_len),
        -- avoiding SyllableGraph explosion during long full-pinyin sentences.
        local T = {}

        function T.init(env)
            local cfg = env.engine and env.engine.schema and env.engine.schema.config
            env.max_len = (cfg and cfg:get_int("short_abbrev/max_len")) or 10
            if Component and type(Component.ScriptTranslator) == "function" then
                env.abbrev_trans = Component.ScriptTranslator(env.engine, "short_abbrev", "script_translator")
            end
        end

        function T.fini(env)
            if env.abbrev_trans then
                env.abbrev_trans:disconnect()
                env.abbrev_trans = nil
            end
        end

        function T.func(input, seg, env)
            if not env.abbrev_trans or not input or #input == 0 or #input > env.max_len then
                return
            end
            local ctx = env.engine and env.engine.context
            if ctx and ctx:get_option("ascii_mode") then
                return
            end
            if not seg:has_tag("abc") then
                return
            end
            local trans = env.abbrev_trans:query(input, seg)
            if not trans then return end
            local count = 0
            for cand in trans:iter() do
                yield(cand)
                count = count + 1
                if count >= 12 then break end
            end
        end

        return T
        """.Replace("\r\n", "\n") + "\n";

    public static string BuildCompanionSchemaYaml(
        string schemaId,
        string dictionary,
        string alphabet,
        string initials,
        string delimiter,
        IReadOnlyList<string> extraRules)
    {
        string companionId = CompanionSchemaId(schemaId);
        var patchSeq = new YamlSequenceNode { new YamlScalarNode(OriginalAlgebraReference) };
        if (extraRules.Count > 0)
        {
            var appendRules = new YamlSequenceNode();
            foreach (string rule in extraRules)
                appendRules.Add(new YamlScalarNode(rule));
            patchSeq.Add(new YamlMappingNode { { "__append", appendRules } });
        }

        var doc = new YamlMappingNode
        {
            {
                "schema",
                new YamlMappingNode
                {
                    { "schema_id", companionId },
                    { "name", "万象短码索引·" + schemaId },
                    { "version", "1.0" }
                }
            },
            {
                "translator",
                new YamlMappingNode
                {
                    { "dictionary", dictionary },
                    { "prism", companionId }
                }
            },
            {
                "speller",
                new YamlMappingNode
                {
                    { "alphabet", alphabet },
                    { "initials", initials },
                    { "delimiter", delimiter },
                    { "algebra", new YamlMappingNode { { "__patch", patchSeq } } }
                }
            }
        };
        return "# Managed by Rime Settings Center (companion short-code abbrev prism)\n" + Serialize(doc);
    }

    public static bool StripOptimizationFromPatch(YamlMappingNode patch, string schemaId)
    {
        bool changed = false;

        // 1. Restore speller/algebra __patch back to original (or remove if only default remains).
        var existingRefs = ReadAlgebraPatchRefs(patch);
        if (existingRefs.Contains(FastAlgebraReference))
        {
            var restored = existingRefs
                .Select(r => r == FastAlgebraReference ? OriginalAlgebraReference : r)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            RimeSettings.RemoveNested(patch, "speller/algebra/__patch");
            if (restored.Count > 1 || (restored.Count == 1 && restored[0] != OriginalAlgebraReference))
            {
                var seq = new YamlSequenceNode();
                foreach (string r in restored) seq.Add(new YamlScalarNode(r));
                patch.Children[new YamlScalarNode("speller/algebra")] = new YamlMappingNode { { "__patch", seq } };
            }
            changed = true;
        }

        // 2. Remove companion schema from schema/dependencies/+.
        string companionId = CompanionSchemaId(schemaId);
        var depsKey = new YamlScalarNode("schema/dependencies/+");
        if (patch.Children.TryGetValue(depsKey, out var depsNode) && depsNode is YamlSequenceNode depsSeq)
        {
            int beforeCount = depsSeq.Children.Count;
            foreach (var item in depsSeq.Children.OfType<YamlScalarNode>().Where(n => n.Value == companionId).ToList())
                depsSeq.Children.Remove(item);
            if (depsSeq.Children.Count != beforeCount)
            {
                if (depsSeq.Children.Count == 0) patch.Children.Remove(depsKey);
                changed = true;
            }
        }

        // 3. Remove managed fast prism ONLY if it matches our prefix for this schema.
        var prismKey = new YamlScalarNode("translator/prism");
        if (patch.Children.TryGetValue(prismKey, out var prismNode) &&
            prismNode is YamlScalarNode prismScalar &&
            prismScalar.Value == FastPrismName(schemaId))
        {
            patch.Children.Remove(prismKey);
            changed = true;
        }

        // 4. Remove injected short_abbrev lua translator.
        foreach (var entry in patch.Children.ToList())
        {
            if (entry.Key is YamlScalarNode k &&
                k.Value != null &&
                k.Value.StartsWith("engine/translators/@", StringComparison.Ordinal) &&
                entry.Value is YamlScalarNode v &&
                v.Value == ShortAbbrevTranslatorEntry)
            {
                patch.Children.Remove(entry.Key);
                changed = true;
            }
        }

        // 5. Remove managed user_dict_set/tag ONLY if set to our managed value.
        var udsKey = new YamlScalarNode("user_dict_set/tag");
        if (patch.Children.TryGetValue(udsKey, out var udsNode) &&
            udsNode is YamlScalarNode udsScalar &&
            udsScalar.Value == "add_user_dict")
        {
            patch.Children.Remove(udsKey);
            changed = true;
        }

        // 6. Remove short_abbrev section.
        if (patch.Children.Remove(new YamlScalarNode("short_abbrev")))
            changed = true;

        return changed;
    }

    static List<string> CollectEffectivePacks(YamlMappingNode patch, YamlMappingNode effective)
    {
        var packs = new List<string>();
        void AddFrom(YamlNode? node)
        {
            if (node is not YamlSequenceNode seq) return;
            foreach (var item in seq.Children.OfType<YamlScalarNode>())
                if (!string.IsNullOrWhiteSpace(item.Value) && !packs.Contains(item.Value, StringComparer.Ordinal))
                    packs.Add(item.Value);
        }

        var flatPatchPacks = RimeSettings.ReadNode(patch, "translator/packs");
        if (flatPatchPacks is YamlSequenceNode)
        {
            AddFrom(flatPatchPacks);
        }
        else
        {
            AddFrom(RimeSettings.ReadNode(effective, "translator/packs"));
            AddFrom(RimeSettings.ReadNode(patch, "translator/packs/+"));
        }
        return packs;
    }

    static List<string> ReadExtraAlgebraRules(YamlMappingNode patch)
    {
        if (RimeSettings.ReadNode(patch, "speller/algebra/+") is not YamlSequenceNode seq)
            return [];
        return seq.Children.OfType<YamlScalarNode>()
            .Select(n => n.Value ?? "")
            .Where(v => v.Length > 0)
            .ToList();
    }

    public static ConfigChange BuildCompanionChangeForSchema(string root, string schemaId, YamlMappingNode patch, YamlMappingNode effective)
    {
        string dictionary = PrimaryDictionary(patch, effective) ?? "wanxiang";
        string alphabet = (RimeSettings.ReadNode(effective, "speller/alphabet") as YamlScalarNode)?.Value
            ?? "zyxwvutsrqponmlkjihgfedcbaZYXWVUTSRQPONMLKJIHGFEDCBA1234567890`;/\\";
        string initials = (RimeSettings.ReadNode(effective, "speller/initials") as YamlScalarNode)?.Value
            ?? "zyxwvutsrqponmlkjihgfedcbaZYXWVUTSRQPONMLKJIHGFEDCBA/";
        string delimiter = (RimeSettings.ReadNode(effective, "speller/delimiter") as YamlScalarNode)?.Value
            ?? " '";
        var extraRules = ReadExtraAlgebraRules(patch);
        string path = SkinStore.ResolveAsset(RimeProfiles.NormalizeRoot(root), CompanionSchemaRelativePath(schemaId));
        string yaml = BuildCompanionSchemaYaml(schemaId, dictionary, alphabet, initials, delimiter, extraRules);
        return Change(path, yaml);
    }

    public ConfigurationPlan Preview(bool enabled, int maxLen = DefaultMaxLen)
    {
        if (maxLen is < MinMaxLen or > MaxMaxLen)
            throw new InvalidDataException($"短码简拼长度上限须在 {MinMaxLen}—{MaxMaxLen} 个字母之间。");

        var changes = new List<ConfigChange>();
        if (enabled)
        {
            string? algebraSource = ResolveAlgebraSourcePath();
            if (algebraSource == null)
                throw new InvalidDataException("未找到 wanxiang_algebra.yaml，无法启用万象全拼长句防卡顿优化。");

            var status = Inspect();
            var eligible = status.Schemas.Where(s => s.Eligible).ToList();
            if (eligible.Count == 0)
                throw new InvalidDataException("当前没有可优化的已启用万象全拼方案（双拼与非万象方案会自动跳过）。");

            string fastAlgebraYaml = BuildFastAlgebraYaml(File.ReadAllText(algebraSource));
            changes.Add(Change(Safe(FastAlgebraRelativePath), fastAlgebraYaml));
            changes.Add(Change(Safe(ShortAbbrevLuaRelativePath), BuildShortAbbrevLua()));

            var reader = new RimeSettings(Root);
            foreach (var item in eligible)
            {
                string schemaId = item.SchemaId;
                string customPath = Safe(schemaId + ".custom.yaml");
                string before = File.Exists(customPath) ? File.ReadAllText(customPath) : "";
                var doc = RimeSettings.Parse(before);
                if (!doc.Children.TryGetValue(new YamlScalarNode("patch"), out var patchNode))
                    doc.Add("patch", patchNode = new YamlMappingNode());
                var patch = patchNode as YamlMappingNode ?? throw new InvalidDataException($"方案 {schemaId} 的 patch 节点不是映射。");
                var effective = reader.EffectiveSchema(schemaId);
                HasScriptTranslator(effective, out int scriptIndex, out bool hasUserDictSet);
                if (scriptIndex < 0) scriptIndex = 1;
                string dictionary = PrimaryDictionary(patch, effective) ?? "wanxiang";

                // 1. Update speller/algebra -> __patch using verified Rime 1.13.1 map syntax.
                var existingRefs = ReadAlgebraPatchRefs(patch);
                var updatedRefs = new List<string>();
                bool replaced = false;
                foreach (string r in existingRefs)
                {
                    if (r == OriginalAlgebraReference || r == FastAlgebraReference)
                    {
                        if (!replaced) { updatedRefs.Add(FastAlgebraReference); replaced = true; }
                    }
                    else
                    {
                        updatedRefs.Add(r);
                    }
                }
                if (!replaced) updatedRefs.Insert(0, FastAlgebraReference);
                RimeSettings.RemoveNested(patch, "speller/algebra/__patch");
                var patchRefSeq = new YamlSequenceNode();
                foreach (string r in updatedRefs) patchRefSeq.Add(new YamlScalarNode(r));
                patch.Children[new YamlScalarNode("speller/algebra")] = new YamlMappingNode { { "__patch", patchRefSeq } };

                // 2. Add companion schema to schema/dependencies/+.
                string companionId = CompanionSchemaId(schemaId);
                var depsKey = new YamlScalarNode("schema/dependencies/+");
                YamlSequenceNode depsSeq;
                if (patch.Children.TryGetValue(depsKey, out var existingDeps))
                {
                    depsSeq = existingDeps as YamlSequenceNode
                        ?? throw new InvalidDataException($"方案 {schemaId} 的 schema/dependencies/+ 格式不受支持。");
                }
                else
                {
                    depsSeq = new YamlSequenceNode();
                    patch.Children[depsKey] = depsSeq;
                }
                if (!depsSeq.Children.OfType<YamlScalarNode>().Any(n => n.Value == companionId))
                    depsSeq.Add(new YamlScalarNode(companionId));

                // 3. Dedicated fast prism name so it never collides with wanxiang.prism.bin.
                RimeSettings.SetPatchValue(patch, "translator/prism", new YamlScalarNode(FastPrismName(schemaId)));

                // 4. Inject short_abbrev lua translator right after script_translator.
                foreach (var entry in patch.Children.ToList())
                {
                    if (entry.Key is YamlScalarNode k &&
                        k.Value != null &&
                        k.Value.StartsWith("engine/translators/@", StringComparison.Ordinal) &&
                        entry.Value is YamlScalarNode v &&
                        v.Value == ShortAbbrevTranslatorEntry)
                    {
                        patch.Children.Remove(entry.Key);
                    }
                }
                RimeSettings.SetPatchValue(
                    patch,
                    $"engine/translators/@after {scriptIndex}",
                    new YamlScalarNode(ShortAbbrevTranslatorEntry));

                // 5. Scope user_dict_set to add_user_dict if present and not custom-tagged.
                if (hasUserDictSet && RimeSettings.ReadNode(patch, "user_dict_set/tag") == null)
                    RimeSettings.SetPatchValue(patch, "user_dict_set/tag", new YamlScalarNode("add_user_dict"));

                // 6. Configure short_abbrev translator block (mirroring effective packs).
                var shortMap = new YamlMappingNode
                {
                    { "dictionary", dictionary },
                    { "prism", companionId },
                    { "enable_completion", "false" },
                    { "enable_sentence", "true" },
                    { "enable_user_dict", "false" },
                    { "initial_quality", "2.5" },
                    { "max_homophones", "6" },
                    { "max_len", maxLen.ToString() },
                    { "spelling_hints", "30" },
                    { "always_show_comments", "true" }
                };
                var packs = CollectEffectivePacks(patch, effective);
                if (packs.Count > 0)
                {
                    var packsSeq = new YamlSequenceNode();
                    foreach (string p in packs) packsSeq.Add(new YamlScalarNode(p));
                    shortMap.Add("packs", packsSeq);
                }
                RimeSettings.SetPatchValue(patch, "short_abbrev", shortMap);

                changes.Add(new ConfigChange(customPath, before, Serialize(doc)));
                changes.Add(BuildCompanionChangeForSchema(Root, schemaId, patch, effective));
            }
        }
        else
        {
            if (Directory.Exists(Root))
            {
                foreach (string file in Directory.GetFiles(Root, "*.custom.yaml").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string schemaId = Path.GetFileName(file)[..^12];
                    if (schemaId is "default" or "weasel" || !RimeSettings.IsValidSchemaId(schemaId)) continue;
                    string safeCustom = Safe(schemaId + ".custom.yaml");
                    string before = File.ReadAllText(safeCustom);
                    YamlMappingNode doc;
                    try { doc = RimeSettings.Parse(before); }
                    catch { continue; }
                    if (!doc.Children.TryGetValue(new YamlScalarNode("patch"), out var patchNode) ||
                        patchNode is not YamlMappingNode patch)
                        continue;
                    if (StripOptimizationFromPatch(patch, schemaId))
                        changes.Add(new ConfigChange(safeCustom, before, Serialize(doc)));
                }

                foreach (string helper in Directory.GetFiles(Root, CompanionPrefix + "*.schema.yaml").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string safeHelper = Safe(Path.GetFileName(helper));
                    changes.Add(Change(safeHelper, null));
                }
            }

            string luaPath = Safe(ShortAbbrevLuaRelativePath);
            if (File.Exists(luaPath)) changes.Add(Change(luaPath, null));

            string algPath = Safe(FastAlgebraRelativePath);
            if (File.Exists(algPath)) changes.Add(Change(algPath, null));
        }

        return new(changes.Where(c => c.Before != c.After).ToList());
    }
}
