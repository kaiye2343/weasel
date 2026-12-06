using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Shorekeeper.Core;

static class CoreContractsTests
{
    public static async Task Run(string temp, string project, Action<bool, string> check, Action<Action, string> reject)
    {
        string root = Path.Combine(temp, "pr15-contracts");
        Directory.CreateDirectory(root);

        // 1. 0-byte and comment-only YAML documents
        check(RimeSettings.Parse("").Children.Count == 0, "empty YAML parses as empty mapping");
        check(RimeSettings.Parse("# comment only\n   # second comment\n").Children.Count == 0, "comment-only YAML parses as empty mapping");
        check(RimeSettings.Parse("---\n# header comment\n...\n").Children.Count == 0, "document-marker-only YAML parses as empty mapping");

        // 2. Trailing-slash root normalization & staging cleanup
        string trailingRoot = root + Path.DirectorySeparatorChar;
        var profilesWithSlash = new RimeProfiles(trailingRoot);
        check(!profilesWithSlash.Root.EndsWith(Path.DirectorySeparatorChar), "RimeProfiles trims trailing directory separator");
        File.WriteAllText(Path.Combine(root, "wanxiang.schema.yaml"),
            "schema:\n  schema_id: wanxiang\n  name: 万象\n  dependencies: [chars]\nswitches:\n  - name: s2s\n    reset: 0\n  - name: context_reorder\n    reset: 1\n");
        File.WriteAllText(Path.Combine(root, "default.yaml"), "schema_list:\n  - schema: wanxiang\n");
        File.WriteAllText(Path.Combine(root, "wanxiang.custom.yaml"), "# comment-only custom file\n");
        check(profilesWithSlash.LoadScheme("wanxiang").Simplified, "LoadScheme handles comment-only custom.yaml and trailing-slash root");
        profilesWithSlash.Create("dev");

        // 3. Nested speller: { 'algebra/+': [...] } custom rule preservation without dual-write
        string devCustom = Path.Combine(root, "wanxiang_dev.custom.yaml");
        File.WriteAllText(devCustom,
            "patch:\n  translator/user_dict: wanxiang_dev\n  speller:\n    'algebra/+':\n      - derive/^foo/bar/\n");
        var devSettings = profilesWithSlash.Load("dev");
        devSettings.FuzzyGroups.Add("n_l");
        profilesWithSlash.Apply("dev", devSettings);
        string savedDevCustom = File.ReadAllText(devCustom);
        check(savedDevCustom.Contains("derive/^foo/bar/") && savedDevCustom.Contains("derive/^n/l/") && !savedDevCustom.Contains("\n  speller:\n"),
            "nested speller algebra/+ preserves custom rules and removes duplicate nested subtree");

        // 4. Multi-entry + weighted shortcuts & blank/comment lines
        string devShortcuts = Path.Combine(root, "shortcuts_dev.dict.yaml");
        File.WriteAllText(devShortcuts,
            "---\nname: shortcuts_dev\nversion: '1.0'\n...\n\n# user comment\n守岸人\tsk\t200\n黑海岸\tsk\t150\n\n");
        var loadedShortcuts = profilesWithSlash.Load("dev");
        check(loadedShortcuts.ShortcutEntries.Count == 2 &&
              loadedShortcuts.ShortcutEntries[0] == new ShortcutEntry("sk", "守岸人", 200) &&
              loadedShortcuts.ShortcutEntries[1] == new ShortcutEntry("sk", "黑海岸", 150),
            "ShortcutEntries preserves blank/comment-free multi-entry codes and weights");
        loadedShortcuts.ShortcutEntries.Add(new ShortcutEntry("wx", "万象", 80));
        profilesWithSlash.Apply("dev", loadedShortcuts);
        var reloadedShortcuts = profilesWithSlash.Load("dev");
        check(reloadedShortcuts.ShortcutEntries.Count == 3 &&
              reloadedShortcuts.ShortcutEntries.Count(e => e.Code == "sk") == 2 &&
              reloadedShortcuts.ShortcutEntries.Any(e => e == new ShortcutEntry("wx", "万象", 80)),
            "ShortcutEntries round-trips multi-entry phrases and custom weights");

        // 5. DictionarySubscriptions: ignore *.bak.custom.yaml, per-schema SkippedSchemas, sharedRoot, script_translator@custom_trans
        string subRoot = Path.Combine(temp, "pr15-subs");
        string sharedData = Path.Combine(temp, "pr15-shared-data");
        Directory.CreateDirectory(subRoot);
        Directory.CreateDirectory(sharedData);
        File.WriteAllText(Path.Combine(subRoot, "wanxiang.bak.custom.yaml"), "patch:\n  menu/page_size: 9\n");
        File.WriteAllText(Path.Combine(subRoot, "scheme_a.schema.yaml"),
            "schema:\n  schema_id: scheme_a\nengine:\n  translators:\n    - script_translator@custom_trans\ncustom_trans:\n  dictionary: shared_main\n");
        File.WriteAllText(Path.Combine(subRoot, "scheme_b.schema.yaml"),
            "schema:\n  schema_id: scheme_b\nengine:\n  translators:\n    - script_translator\ntranslator:\n  dictionary: shared_main\n");
        File.WriteAllText(Path.Combine(sharedData, "shared_main.dict.yaml"),
            "---\nname: shared_main\nversion: '1.0'\n...\n守\tshou\t10\n岸\tan\t10\n");

        var dictBuilder = new StringBuilder("---\nname: sub_demo\nversion: '1.0'\n...\n");
        for (int i = 0; i < 19; i++) dictBuilder.Append($"守岸{i}\tshou an\t100\n");
        dictBuilder.Append("生僻\trare\t50\n");
        byte[] dictBytes = Encoding.UTF8.GetBytes(dictBuilder.ToString());

        var subs = new DictionarySubscriptions(subRoot + Path.DirectorySeparatorChar, sharedData + Path.DirectorySeparatorChar);
        subs.PreviewImport("demo", "测试词库", "https://example.invalid/demo.dict.yaml", dictBytes).Save(subRoot);
        check(subs.EnabledSchemas("demo").Count == 0, "EnabledSchemas ignores *.bak.custom.yaml without throwing");
        subs.PreviewEnable("demo", "scheme_a", true, allowSkipIncompatible: true).Save(subRoot);
        check(subs.IsEnabled("demo", "scheme_a"), "script_translator@custom_trans resolves custom_trans/dictionary from sharedRoot");
        reject(() => subs.PreviewEnable("demo", "scheme_b", true, allowSkipIncompatible: false),
            "per-schema SkippedSchemas requires explicit review before skipping on a second schema");
        subs.PreviewEnable("demo", "scheme_b", true, allowSkipIncompatible: true).Save(subRoot);
        check(subs.IsEnabled("demo", "scheme_b"), "second schema enables cleanly once skip is explicitly approved");

        // 6. SnapshotSync skips downloading own localId snapshot
        string syncRoot = Path.Combine(temp, "pr15-sync");
        Directory.CreateDirectory(Path.Combine(syncRoot, "sync", "win-self"));
        File.WriteAllText(Path.Combine(syncRoot, "installation.yaml"), "installation_id: win-self\n");
        File.WriteAllText(Path.Combine(syncRoot, "sync", "win-self", "wanxiang.userdb.txt"), "local-db");
        var selfDav = new SelfSyncDav();
        string ownHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("old-own-db")));
        var ownIndex = new SyncIndex { Generation = "gen0", Files = new() { ["wanxiang.userdb.txt"] = ownHash } };
        selfDav.Files["rime-sync/win-self/latest.json"] = new(JsonSerializer.SerializeToUtf8Bytes(ownIndex, SkinJson.Options), "\"1\"");
        selfDav.Files["rime-sync/win-self/gen0/wanxiang.userdb.txt"] = new(Encoding.UTF8.GetBytes("old-own-db"), "\"2\"");
        var syncRes = await new SnapshotSync(selfDav, new NoopRimeRunner()).Run(syncRoot);
        check(syncRes.Downloaded == 0 && !selfDav.FetchedOwnPayload && File.ReadAllText(Path.Combine(syncRoot, "sync", "win-self", "wanxiang.userdb.txt")) == "local-db",
            "SnapshotSync records own latest.json ETag without re-downloading own device payload");

        // 7. SkinStore trailing-slash staging cleanup, manifest-only Export, and APNG rejection
        string skinRootSlash = Path.Combine(temp, "pr15-skins") + Path.DirectorySeparatorChar;
        var skinStore = new SkinStore(skinRootSlash);
        string badZip = Path.Combine(temp, "bad-skin.rimeskin");
        using (var z = ZipFile.Open(badZip, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(z.CreateEntry("manifest.json").Open());
            w.Write("{}");
        }
        reject(() => skinStore.Import(badZip), "invalid manifest rejected under trailing-slash SkinStore root");
        check(!Directory.GetDirectories(skinStore.Root, ".staging-*").Any(), "trailing-slash SkinStore cleans up failed .staging-* directory");

        string studioDir = Path.Combine(project, "skins", "studio-plain");
        string tempSkinPkg = Path.Combine(temp, "studio-plain.rimeskin");
        ZipFile.CreateFromDirectory(studioDir, tempSkinPkg);
        var importedSkin = skinStore.Import(tempSkinPkg);
        File.WriteAllText(Path.Combine(importedSkin.Directory, "Thumbs.db"), "junk");
        File.WriteAllText(Path.Combine(importedSkin.Directory, "unreferenced.png"), "junk");
        string cleanExport = Path.Combine(temp, "clean-export.rimeskin");
        skinStore.Export(importedSkin, cleanExport);
        using (var z = ZipFile.OpenRead(cleanExport))
        {
            check(!z.Entries.Any(e => e.FullName.Contains("Thumbs.db", StringComparison.OrdinalIgnoreCase) || e.FullName.Contains("unreferenced", StringComparison.OrdinalIgnoreCase)),
                "SkinStore.Export packs only manifest-referenced assets and excludes Thumbs.db");
        }

        string apngFile = Path.Combine(temp, "animated.png");
        File.WriteAllBytes(apngFile, BuildMinimalApng(Path.Combine(studioDir, "preview.png")));
        reject(() => SkinStore.InspectPng(apngFile), "SkinStore.InspectPng rejects animated APNG with acTL chunk");
    }

    static byte[] BuildMinimalApng(string validPngPath)
    {
        byte[] src = File.ReadAllBytes(validPngPath);
        // Insert a valid CRC-checked acTL chunk right after 8-byte signature + 25-byte IHDR chunk (offset 33).
        byte[] actlPayload = new byte[12];
        "acTL"u8.CopyTo(actlPayload);
        BinaryPrimitives.WriteUInt32BigEndian(actlPayload.AsSpan(4, 4), 2);
        BinaryPrimitives.WriteUInt32BigEndian(actlPayload.AsSpan(8, 4), 0);
        uint crc = 0xffffffff;
        foreach (byte b in actlPayload)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
        }
        byte[] actlChunk = new byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(actlChunk.AsSpan(0, 4), 8);
        actlPayload.CopyTo(actlChunk.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(actlChunk.AsSpan(16, 4), ~crc);

        byte[] result = new byte[src.Length + actlChunk.Length];
        src.AsSpan(0, 33).CopyTo(result);
        actlChunk.CopyTo(result.AsSpan(33));
        src.AsSpan(33).CopyTo(result.AsSpan(33 + actlChunk.Length));
        return result;
    }

    sealed class NoopRimeRunner : IRimeRunner
    {
        public Task RunAsync(string action, CancellationToken ct = default) => Task.CompletedTask;
    }

    sealed class SelfSyncDav : IWebDav
    {
        public Dictionary<string, DavFile> Files { get; } = [];
        public bool FetchedOwnPayload;
        int etagSeq = 10;
        public Task<IReadOnlyList<string>> Directories(string path, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<string>>(["win-self"]);
        public Task<DavFile?> Get(string path, CancellationToken ct)
        {
            if (path.StartsWith("rime-sync/win-self/") && !path.EndsWith("/latest.json"))
                FetchedOwnPayload = true;
            return Task.FromResult(Files.GetValueOrDefault(path));
        }
        public Task MakeDirectory(string path, CancellationToken ct) => Task.CompletedTask;
        public Task Put(string path, byte[] content, string? expectedETag, bool createOnly, CancellationToken ct)
        {
            Files[path] = new(content, $"\"{++etagSeq}\"");
            return Task.CompletedTask;
        }
    }
}
