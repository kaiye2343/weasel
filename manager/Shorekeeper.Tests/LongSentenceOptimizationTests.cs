using Shorekeeper.Core;

static class LongSentenceOptimizationTests
{
    const string SampleAlgebra = """
        base:
          全拼:
            __append:
              - xform/^([a-z]+)$/$1④/
              - xlit/①②③④/7890
              - abbrev/^([zcs]h).+$/$1/
              - abbrev/^([qwrtypsdfghjklzxcbnm]).+$/$1/
              - derive/(.+)(\d)/$1/
              - derive/ong$/on/
          自然码:
            __append:
              - xform/^zh/v/
        """;

    const string WanxiangSchema = """
        schema:
          schema_id: wanxiang_daily
          name: 万象拼音·日常
          dependencies:
            - wanxiang_english
        switches:
          - name: ascii_mode
          - options: [s2s, s2t, s2hk, s2tw]
          - name: context_reorder
        engine:
          translators:
            - punct_translator
            - script_translator
            - script_translator@user_dict_set
        translator:
          dictionary: wanxiang
        speller:
          alphabet: "zyxwvutsrqponmlkjihgfedcba"
          initials: "zyxwvutsrqponmlkjihgfedcba"
          delimiter: " '"
          algebra:
            __patch:
              - wanxiang_algebra:/base/全拼
        """;

    public static void Run(string temp, Action<bool, string> check, Action<Action, string> reject)
    {
        string root = Path.Combine(temp, "long-sentence-opt");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "wanxiang_algebra.yaml"), SampleAlgebra);
        File.WriteAllText(Path.Combine(root, "wanxiang_daily.schema.yaml"), WanxiangSchema);
        File.WriteAllText(Path.Combine(root, "wanxiang_work.schema.yaml"), WanxiangSchema.Replace("wanxiang_daily", "wanxiang_work").Replace("日常", "工作"));
        File.WriteAllText(Path.Combine(root, "luna_pinyin.schema.yaml"), """
            schema:
              schema_id: luna_pinyin
              name: 朙月拼音
            engine:
              translators:
                - script_translator
            translator:
              dictionary: luna_pinyin
            """);
        File.WriteAllText(Path.Combine(root, "default.custom.yaml"), """
            patch:
              schema_list:
                - schema: wanxiang_daily
                - schema: wanxiang_work
                - schema: luna_pinyin
            """);
        string dailyCustom = Path.Combine(root, "wanxiang_daily.custom.yaml");
        string workCustom = Path.Combine(root, "wanxiang_work.custom.yaml");
        File.WriteAllText(dailyCustom, """
            patch:
              "translator/packs": [daily, ms_legacy]
              "speller/algebra/+":
                - derive/^zh/z/
                - derive/^z/zh/
              unrelated_daily: keep-me
            """);
        File.WriteAllText(workCustom, """
            patch:
              "speller/algebra/__patch":
                - "wanxiang_algebra:/base/自然码"
              unrelated_work: keep-work
            """);
        string userdb = Path.Combine(root, "wanxiang_daily.userdb");
        Directory.CreateDirectory(userdb);
        File.WriteAllText(Path.Combine(userdb, "sentinel"), "keep-learning");

        var opt = new LongSentenceOptimization(root, sharedRoot: null);
        var beforeStatus = opt.Inspect();
        check(!beforeStatus.Enabled && beforeStatus.MaxLen == LongSentenceOptimization.DefaultMaxLen && beforeStatus.AlgebraAvailable,
              "long-sentence Inspect reports disabled initially and finds wanxiang_algebra.yaml");
        check(!File.Exists(Path.Combine(root, LongSentenceOptimization.FastAlgebraRelativePath)) &&
              !File.Exists(Path.Combine(root, LongSentenceOptimization.ShortAbbrevLuaRelativePath)),
              "long-sentence Inspect is strictly read-only");

        var dailyStat = beforeStatus.Schemas.Single(s => s.SchemaId == "wanxiang_daily");
        var workStat = beforeStatus.Schemas.Single(s => s.SchemaId == "wanxiang_work");
        var lunaStat = beforeStatus.Schemas.Single(s => s.SchemaId == "luna_pinyin");
        check(dailyStat.Eligible && !dailyStat.Optimized, "wanxiang_daily full-pinyin is eligible");
        check(!workStat.Eligible && workStat.Reason.Contains("双拼"), "wanxiang_work Shuangpin is automatically skipped");
        check(!lunaStat.Eligible && lunaStat.Reason.Contains("非万象"), "non-Wanxiang schema is automatically skipped");

        reject(() => opt.Preview(true, LongSentenceOptimization.MinMaxLen - 1), "reject maxLen below minimum");
        reject(() => opt.Preview(true, LongSentenceOptimization.MaxMaxLen + 1), "reject maxLen above maximum");

        string workBefore = File.ReadAllText(workCustom);
        var enablePlan = opt.Preview(true, 10);
        check(!File.Exists(Path.Combine(root, LongSentenceOptimization.FastAlgebraRelativePath)), "enable preview writes nothing before Save");
        string enableBackup = enablePlan.Save(root);
        check(File.Exists(Path.Combine(enableBackup, "restore-index.json")), "enable creates backup restore index");

        string fastAlgText = File.ReadAllText(Path.Combine(root, LongSentenceOptimization.FastAlgebraRelativePath));
        check(!fastAlgText.Contains("abbrev/") && fastAlgText.Contains("derive/(.+)(\\d)/$1/") && fastAlgText.Contains("derive/ong$/on/"),
              "generated fast algebra strips abbrev/ rules while preserving other rules");
        check(File.Exists(Path.Combine(root, LongSentenceOptimization.ShortAbbrevLuaRelativePath)),
              "short_abbrev.lua router is written");

        string companionPath = Path.Combine(root, LongSentenceOptimization.CompanionSchemaRelativePath("wanxiang_daily"));
        string companionText = File.ReadAllText(companionPath);
        check(companionText.Contains("wanxiang_algebra:/base/全拼") && companionText.Contains("derive/^zh/z/") && companionText.Contains("shorekeeper_short_wanxiang_daily"),
              "companion schema mirrors fuzzy rules and references full algebra");

        string dailyAfter = File.ReadAllText(dailyCustom);
        check(dailyAfter.Contains("shorekeeper_fast_algebra:/base/全拼") &&
              dailyAfter.Contains("derive/^zh/z/") &&
              dailyAfter.Contains("unrelated_daily: keep-me") &&
              dailyAfter.Contains("lua_translator@*wanxiang.short_abbrev") &&
              dailyAfter.Contains("user_dict_set/tag: add_user_dict") &&
              dailyAfter.Contains("shorekeeper_fast_wanxiang_daily") &&
              dailyAfter.Contains("ms_legacy"),
              "wanxiang_daily.custom.yaml receives optimization patches while preserving fuzzy rules and unrelated patches");
        check(File.ReadAllText(workCustom) == workBefore, "skipped Shuangpin schema is untouched");
        check(File.ReadAllText(Path.Combine(userdb, "sentinel")) == "keep-learning", "learning userdb is never touched");

        var afterStatus = opt.Inspect();
        check(afterStatus.Enabled && afterStatus.MaxLen == 10 && afterStatus.Schemas.Single(s => s.SchemaId == "wanxiang_daily").Optimized,
              "Inspect reflects enabled state and maxLen after Save");

        // Updating maxLen updates short_abbrev/max_len cleanly.
        opt.Preview(true, 14).Save(root);
        check(opt.Inspect().MaxLen == 14 && File.ReadAllText(dailyCustom).Contains("max_len: '14'") || File.ReadAllText(dailyCustom).Contains("max_len: 14"),
              "updating maxLen persists new threshold");

        // RimeProfiles integration: still reads 全拼 and fuzzy; editing fuzzy syncs companion schema.
        var profiles = new RimeProfiles(root);
        var loadedDaily = profiles.LoadScheme("wanxiang_daily");
        check(loadedDaily.PinyinMode == "全拼" && loadedDaily.FuzzyGroups.Contains("z_zh"),
              "RimeProfiles recognizes shorekeeper_fast_algebra as 全拼 and preserves fuzzy groups");

        loadedDaily.FuzzyGroups.Add("n_l");
        new ConfigurationPlan(profiles.PreviewScheme("wanxiang_daily", loadedDaily)).Save(root);
        check(File.ReadAllText(companionPath).Contains("derive/^n/l/") && opt.Inspect().Enabled,
              "editing fuzzy rules in RimeProfiles keeps optimization active and syncs companion schema");

        // Switching 全拼 -> 自然码 strips optimization cleanly from that schema and deletes companion schema.
        loadedDaily.PinyinMode = "自然码";
        new ConfigurationPlan(profiles.PreviewScheme("wanxiang_daily", loadedDaily)).Save(root);
        check(!File.Exists(companionPath) && !File.ReadAllText(dailyCustom).Contains("short_abbrev") &&
              profiles.LoadScheme("wanxiang_daily").PinyinMode == "自然码",
              "switching optimized schema from 全拼 to Shuangpin auto-strips optimization and deletes companion schema");

        // Re-switch back to 全拼, re-enable, then test full global disable + restore round-trip.
        loadedDaily.PinyinMode = "全拼";
        new ConfigurationPlan(profiles.PreviewScheme("wanxiang_daily", loadedDaily)).Save(root);
        opt.Preview(true, 10).Save(root);
        check(opt.Inspect().Enabled && File.Exists(companionPath), "re-enabling after switching back to 全拼 works");

        string disableBackup = opt.Preview(false).Save(root);
        var disabledStatus = opt.Inspect();
        string dailyRestored = File.ReadAllText(dailyCustom);
        check(!disabledStatus.Enabled &&
              !File.Exists(Path.Combine(root, LongSentenceOptimization.FastAlgebraRelativePath)) &&
              !File.Exists(Path.Combine(root, LongSentenceOptimization.ShortAbbrevLuaRelativePath)) &&
              !File.Exists(companionPath),
              "global disable deletes managed helper files and reports Enabled == false");
        check(!dailyRestored.Contains("short_abbrev") &&
              !dailyRestored.Contains("shorekeeper_fast_") &&
              !dailyRestored.Contains("user_dict_set/tag") &&
              dailyRestored.Contains("derive/^zh/z/") &&
              dailyRestored.Contains("unrelated_daily: keep-me"),
              "global disable removes optimization patches while preserving fuzzy rules and unrelated patches");

        RimeSettings.PreviewRestore(root, disableBackup).Save(root);
        check(opt.Inspect().Enabled && File.Exists(companionPath), "backup restore cleanly restores optimization state");
    }
}
