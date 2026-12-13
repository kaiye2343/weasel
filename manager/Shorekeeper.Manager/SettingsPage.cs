using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public sealed class SettingsPage : UserControl, ISettingsPage
{
    sealed record Choice(string Value, string Label);

    static string ChoiceLabel(string value) => value switch
    {
        "noop" => "不操作",
        "inline_ascii" => "内嵌英文",
        "commit_text" => "上屏文字并切换",
        "commit_code" => "上屏编码并切换",
        "clear" => "清空并切换",
        "" => "继承方案默认（不覆盖）",
        _ => value
    };

    static string IconForKey(string key) => key switch
    {
        "ascii_composer/switch_key/Shift_L" or "ascii_composer/switch_key/Shift_R" => "\uE765",
        "ascii_composer/good_old_caps_lock" => "\uE8D2",
        "switcher/hotkeys" => "\uE92E",
        "menu/page_size" => "\uE8FD",
        "style/horizontal" => "\uE7F4",
        "key_binder/bindings" => "\uE92E",
        "punctuator/half_shape" or "punctuator/full_shape" => "\uE8C8",
        "grammar/language" => "\uE8F1",
        _ => "\uE713"
    };

    readonly ManagerContext context;
    readonly RimeSettings settings;
    readonly string? scope;
    readonly List<(SettingValue Value, Func<string> Get)> editors = [];
    DisplaySettingsPanel? displayPanel;
    LongSentenceOptimization? longSentenceOpt;
    LongSentenceStatus? longSentenceInitial;
    CheckBox? longSentenceToggle;
    NumberStepper? longSentenceMaxLen;

    public SettingsPage(ManagerContext context, string module)
    {
        this.context = context;
        settings = new(context.Root);
        scope = context.Schema;
        var panel = new StackPanel();

        if (module == "display")
        {
            panel.Children.Add(Elements.SectionHeader(
                "候选列表（Rime 配置）",
                "以下选项写入 default.custom.yaml / weasel.custom.yaml，点击底部“保存设置”后再“部署应用”生效。"));
        }

        foreach (var definition in RimeSettings.Definitions.Where(d => d.Module == module))
        {
            var value = settings.Read(definition, scope);
            string scopeText = definition.WeaselOnly
                ? "全局 · 小狼毫"
                : definition.GlobalOnly
                    ? "全局默认"
                    : scope ?? "全局默认";
            string meta = $"作用范围：{scopeText}  ·  当前来源：{value.Source}";

            if (!value.Supported)
            {
                var unsupportedBadge = Elements.Badge("当前范围不可编辑", BadgeTone.Neutral);
                panel.Children.Add(new SettingRow(
                    title: definition.Label,
                    subtitle: value.Source,
                    control: unsupportedBadge,
                    icon: IconForKey(definition.Key),
                    metadata: definition.Help));
                continue;
            }

            if (definition.Key == "switcher/hotkeys")
            {
                var hotkeyEditor = new HotkeyEditor(value.Value);
                hotkeyEditor.ValueChanged += context.MarkChanged;
                editors.Add((value, () => hotkeyEditor.Value));

                var expander = new SettingExpander(
                    title: definition.Label,
                    subtitle: definition.Help + "  (" + meta + ")",
                    icon: IconForKey(definition.Key),
                    headerAccessory: Elements.Badge("组合键与预设", BadgeTone.Accent),
                    initiallyExpanded: true);
                expander.BodyPanel.Children.Add(hotkeyEditor);
                panel.Children.Add(expander);
                continue;
            }

            if (definition.Kind.StartsWith("yaml-", StringComparison.Ordinal))
            {
                var yamlEditor = Elements.Editor(value.Value, multiline: true);
                if (Application.Current?.TryFindResource("MonoFontFamily") is FontFamily mono)
                    yamlEditor.FontFamily = mono;
                yamlEditor.TextChanged += (_, _) => context.MarkChanged();
                editors.Add((value, () => yamlEditor.Text));

                var expander = new SettingExpander(
                    title: definition.Label,
                    subtitle: definition.Help + "  (" + meta + ")",
                    icon: IconForKey(definition.Key),
                    headerAccessory: Elements.Badge("YAML", BadgeTone.Neutral),
                    initiallyExpanded: true);
                expander.BodyPanel.Children.Add(yamlEditor);
                panel.Children.Add(expander);
                continue;
            }

            UIElement rightControl;
            Func<string> getter;

            if (definition.Kind == "bool")
            {
                var toggle = Elements.Toggle(value.Value == "true", _ => context.MarkChanged());
                rightControl = toggle;
                getter = () => toggle.IsChecked == true ? "true" : "false";
            }
            else if (definition.Kind == "number")
            {
                int initialNum = int.TryParse(value.Value, out int parsed) ? parsed : 5;
                var stepper = new NumberStepper(1, 10, initialNum);
                stepper.ValueChanged += context.MarkChanged;
                rightControl = stepper;
                getter = () => stepper.Text;
            }
            else if (definition.Kind is "choice" or "model")
            {
                var options = (definition.Choices ?? settings.Models().Prepend("").ToArray())
                    .Append(value.Value)
                    .Distinct()
                    .Select(s => new Choice(s, ChoiceLabel(s)))
                    .ToList();
                var combo = new ComboBox
                {
                    ItemsSource = options,
                    DisplayMemberPath = "Label",
                    SelectedValuePath = "Value",
                    SelectedValue = value.Value,
                    MinWidth = 200
                };
                combo.SelectionChanged += (_, _) => context.MarkChanged();
                rightControl = combo;
                getter = () => combo.SelectedValue as string ?? value.Value;
            }
            else
            {
                var textBox = Elements.Editor(value.Value, multiline: false);
                textBox.MinWidth = 200;
                textBox.TextChanged += (_, _) => context.MarkChanged();
                rightControl = textBox;
                getter = () => textBox.Text;
            }

            editors.Add((value, getter));
            panel.Children.Add(new SettingRow(
                title: definition.Label,
                subtitle: definition.Help,
                control: rightControl,
                icon: IconForKey(definition.Key),
                metadata: meta));
        }

        if (module == "general")
        {
            BuildLongSentenceSection(panel);
        }

        if (module == "display")
        {
            displayPanel = new DisplaySettingsPanel(context);
            panel.Children.Add(displayPanel);
        }

        if (module == "dictionary")
        {
            panel.Children.Add(Elements.SectionHeader(
                "模型与静态词库维护",
                "管理 .gram 语法模型、官方学习快照及合并本地 TSV 到静态词库；萌娘百科、游戏／动漫等在线扩展词包请前往左侧“扩展词库与订阅”下载并挂载到方案。"));

            string modelsSummary = string.Join("、", settings.Models().DefaultIfEmpty("尚未导入 .gram 模型"));
            var importModelBtn = Elements.Button("导入 .gram 模型", async () =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "语法模型|*.gram" };
                if (dialog.ShowDialog() != true) return;
                await context.Run(this, async () =>
                {
                    var file = await Task.Run(() => settings.ImportModel(dialog.FileName));
                    context.Report("模型已导入，未改变当前方案：" + file + "；点击“重新载入”后可在上方选择。");
                });
            }, icon: "\uE896");
            importModelBtn.Margin = new(0);
            panel.Children.Add(new SettingRow(
                title: "已安装语法模型文件",
                subtitle: "已检测模型：" + modelsSummary,
                control: importModelBtn,
                icon: "\uE8F1"));

            var snapshotBtn = Elements.Button("生成官方快照", async () => await context.Run(this, async () =>
            {
                var runner = context.InstalledRunner();
                RimeSnapshots.RequireDefaultSyncDirectory(context.Root);
                RimeSnapshots.BackupAll(context.Root);
                await runner.RunAsync("sync", context.OperationToken);
                context.Report("Rime 官方同步已执行，快照目录：" + Path.Combine(context.Root, "sync"));
            }), icon: "\uE895");
            snapshotBtn.Margin = new(0);
            panel.Children.Add(new SettingRow(
                title: "官方用户词典快照",
                subtitle: "先备份现有 sync 快照，再调用官方同步导出 .userdb.txt，不直接覆写活动数据库。",
                control: snapshotBtn,
                icon: "\uE895"));

            var importTsvBtn = Elements.Button("合并 TSV 到词库", async () =>
            {
                var source = new Microsoft.Win32.OpenFileDialog { Filter = "词库 TSV / 文本|*.tsv;*.txt" };
                if (source.ShowDialog() != true) return;
                var target = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = "已有静态词库|*.dict.yaml",
                    InitialDirectory = context.Root,
                    Title = "选择要合并的静态词库（修改共享词库会影响引用它的方案）"
                };
                if (target.ShowDialog() != true) return;
                await context.Run(this, () =>
                {
                    var change = new RimeProfiles(context.Root).PreviewDictionary(target.FileName, source.FileName);
                    if (!ChangeReview.Confirm(new([change]), "确认差异并备份合并词库", 4000)) return Task.CompletedTask;
                    string backup = new ConfigurationPlan([change]).Save(context.Root);
                    context.MarkSaved();
                    context.Report("词库已合并，待部署。原文件备份：" + backup);
                    return Task.CompletedTask;
                });
            }, icon: "\uE710");
            importTsvBtn.Margin = new(0);
            panel.Children.Add(new SettingRow(
                title: "导入 TSV 到静态词库",
                subtitle: "自动去重并通过行级 Diff 预览审阅。独立场景专属词库可在“独立场景”页管理。",
                control: importTsvBtn,
                icon: "\uE8F1"));
        }

        Content = Elements.Scroll(panel);
    }

    void BuildLongSentenceSection(StackPanel panel)
    {
        longSentenceOpt = new LongSentenceOptimization(context.Root);
        longSentenceInitial = longSentenceOpt.Inspect();

        panel.Children.Add(Elements.SectionHeader(
            "长句输入流畅度优化（全局）",
            "把短词简拼与长句全拼分流：短码保留单字母简拼（如 zg、nh、srf），长句避开单字母组合爆炸并消除 user_dict_set 重复查库。完整保留模糊音、容错与语法模型。"));

        var eligible = longSentenceInitial.Schemas.Where(s => s.Eligible).ToList();
        var optimized = longSentenceInitial.Schemas.Where(s => s.Optimized).ToList();
        var skipped = longSentenceInitial.Schemas.Where(s => !s.Eligible && !s.Optimized).ToList();

        string coverageMeta;
        if (optimized.Count > 0)
            coverageMeta = "已生效方案：" + string.Join("、", optimized.Select(s => s.SchemaId))
                + (skipped.Count > 0 ? "  ·  已跳过：" + string.Join("、", skipped.Select(s => s.SchemaId)) : "");
        else if (eligible.Count > 0)
            coverageMeta = "可优化全拼方案：" + string.Join("、", eligible.Select(s => s.SchemaId))
                + (skipped.Count > 0 ? "  ·  自动跳过：" + string.Join("、", skipped.Select(s => s.SchemaId)) : "");
        else
            coverageMeta = "当前未检测到可优化的已启用万象全拼方案（双拼与非万象方案会自动跳过）。";

        longSentenceToggle = Elements.Toggle(longSentenceInitial.Enabled, _ =>
        {
            if (longSentenceMaxLen != null)
                longSentenceMaxLen.IsEnabled = longSentenceToggle?.IsChecked == true;
            context.MarkChanged();
        });
        longSentenceToggle.IsEnabled = longSentenceInitial.Enabled || eligible.Count > 0;

        panel.Children.Add(new SettingRow(
            title: "长句输入防卡顿（短码简拼分流）",
            subtitle: "全局作用于所有已启用的万象全拼方案；修改后请点击底部“保存设置”再“部署应用”，关闭即可一键还原。",
            control: longSentenceToggle,
            icon: "\uE945",
            metadata: coverageMeta));

        longSentenceMaxLen = new NumberStepper(
            LongSentenceOptimization.MinMaxLen,
            LongSentenceOptimization.MaxMaxLen,
            longSentenceInitial.MaxLen);
        longSentenceMaxLen.IsEnabled = longSentenceToggle.IsChecked == true;
        longSentenceMaxLen.ValueChanged += context.MarkChanged;

        panel.Children.Add(new SettingRow(
            title: "短码简拼长度上限（字母数）",
            subtitle: $"编码长度 ≤ 该值时走简拼车道（覆盖常见 2—5 字简拼与简全混拼），超过后走长句高速车道。范围 {LongSentenceOptimization.MinMaxLen}—{LongSentenceOptimization.MaxMaxLen}，默认 {LongSentenceOptimization.DefaultMaxLen}。",
            control: longSentenceMaxLen,
            icon: "\uE8FD"));

        var detailExpander = new SettingExpander(
            title: "各方案覆盖范围明细",
            subtitle: $"共检测到 {longSentenceInitial.Schemas.Count} 个已启用方案，其中 {eligible.Count} 个支持全拼长句分流。",
            icon: "\uE946",
            headerAccessory: Elements.Badge(
                longSentenceInitial.Enabled ? $"已启用 · ≤{longSentenceInitial.MaxLen} 字母" : (eligible.Count > 0 ? $"{eligible.Count} 个可优化" : "暂无可优化方案"),
                longSentenceInitial.Enabled ? BadgeTone.Success : (eligible.Count > 0 ? BadgeTone.Accent : BadgeTone.Neutral)),
            initiallyExpanded: false);

        if (longSentenceInitial.Schemas.Count == 0)
        {
            detailExpander.BodyPanel.Children.Add(Elements.Text("尚未启用任何输入方案。", 12, muted: true));
        }
        else
        {
            foreach (var item in longSentenceInitial.Schemas)
            {
                BadgeTone tone = item.Optimized
                    ? BadgeTone.Success
                    : (item.Eligible ? BadgeTone.Accent : BadgeTone.Neutral);
                string badgeText = item.Optimized ? "已优化" : (item.Eligible ? "可优化" : "自动跳过");
                detailExpander.BodyPanel.Children.Add(new SettingRow(
                    title: item.DisplayName,
                    subtitle: item.Reason,
                    control: Elements.Badge(badgeText, tone),
                    icon: item.Optimized ? "\uE73E" : "\uE8FD"));
            }
        }
        panel.Children.Add(detailExpander);
    }

    bool HasUnsavedLongSentenceEdits
    {
        get
        {
            if (longSentenceInitial == null || longSentenceToggle == null || longSentenceMaxLen == null) return false;
            bool wantEnabled = longSentenceToggle.IsChecked == true;
            if (wantEnabled != longSentenceInitial.Enabled) return true;
            if (!wantEnabled) return false;
            return !int.TryParse(longSentenceMaxLen.Text.Trim(), out int parsed) || parsed != longSentenceInitial.MaxLen;
        }
    }

    public bool HasUnsavedInputEdits => editors.Any(e => e.Get() != e.Value.Value) || HasUnsavedLongSentenceEdits;
    public bool HasUnsavedDisplayEdits => displayPanel?.IsDirty == true;
    public bool IsDirty => HasUnsavedInputEdits || HasUnsavedDisplayEdits;

    public ConfigurationPlan? Preview()
    {
        if (HasUnsavedDisplayEdits)
            throw new InvalidOperationException("请先使用下方“保存并刷新候选显示”按钮保存外观显示偏好；显示偏好不参与 Rime 部署。");
        var changes = new List<ConfigChange>();
        var standardEdits = editors.Where(e => e.Get() != e.Value.Value).Select(e => (e.Value.Definition, e.Get())).ToList();
        if (standardEdits.Count > 0)
            changes.AddRange(settings.Preview(scope, standardEdits).Changes);

        if (HasUnsavedLongSentenceEdits && longSentenceOpt != null && longSentenceToggle != null && longSentenceMaxLen != null)
        {
            bool wantEnabled = longSentenceToggle.IsChecked == true;
            int wantMaxLen = LongSentenceOptimization.DefaultMaxLen;
            if (wantEnabled)
            {
                if (!int.TryParse(longSentenceMaxLen.Text.Trim(), out wantMaxLen) ||
                    wantMaxLen is < LongSentenceOptimization.MinMaxLen or > LongSentenceOptimization.MaxMaxLen)
                    throw new InvalidDataException($"短码简拼长度上限须为 {LongSentenceOptimization.MinMaxLen}—{LongSentenceOptimization.MaxMaxLen} 之间的整数。");
            }
            var optPlan = longSentenceOpt.Preview(wantEnabled, wantMaxLen);
            foreach (var change in optPlan.Changes)
            {
                if (changes.Any(c => string.Equals(c.Path, change.Path, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("长句优化与当前常规设置修改了同一文件，请分开保存：" + Path.GetFileName(change.Path));
                changes.Add(change);
            }
        }
        return new ConfigurationPlan(changes);
    }

    public void Saved() { }
}
