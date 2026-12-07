using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public sealed class WanxiangPage : UserControl, ISettingsPage
{
    sealed class ShortcutRowData
    {
        public string Code { get; set; } = "";
        public string Phrase { get; set; } = "";
        public string WeightText { get; set; } = "100";
    }

    readonly ManagerContext context;
    readonly string? schema;
    readonly ComboBox mode = new() { MinWidth = 200 };
    readonly CheckBox simplified;
    readonly CheckBox correction;
    readonly CheckBox reorder;
    readonly List<CheckBox> fuzzy = [];
    readonly CheckBox longAnnotations;
    readonly List<ShortcutRowData> shortcutRows = [];
    readonly StackPanel shortcutRowsHost = new();
    readonly TextBox batchShortcutsBox = Elements.Editor("", multiline: true);
    bool batchMode;
    bool syncingShortcuts;

    InputSettings? original;
    string originalCustom = "";
    string customPath = "";
    string shortcutsPath = "", originalShortcuts = "";

    public WanxiangPage(ManagerContext context)
    {
        this.context = context;
        schema = context.Schema;
        simplified = Elements.Toggle(true, _ => context.MarkChanged());
        correction = Elements.Toggle(true, _ => context.MarkChanged());
        reorder = Elements.Toggle(true, _ => context.MarkChanged());
        longAnnotations = Elements.Toggle(false, _ => context.MarkChanged());

        var panel = new StackPanel();
        if (schema == null || (schema != "wanxiang" && !schema.StartsWith("wanxiang_", StringComparison.Ordinal)))
        {
            panel.Children.Add(new SettingRow(
                title: "请在顶部“当前作用范围”选择万象输入方案",
                subtitle: "万象专属补丁仅对 wanxiang 或 wanxiang_场景 生效；普通 Rime 方案请使用“通用输入”与“候选窗与显示”，不会写入万象专属节点。",
                control: Elements.Badge("需选择万象方案", BadgeTone.Accent),
                icon: "\uE87A"));
            Content = Elements.Scroll(panel);
            return;
        }

        try
        {
            original = new RimeProfiles(context.Root).LoadScheme(schema);
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            panel.Children.Add(new SettingRow(
                title: "当前万象版本结构暂不兼容",
                subtitle: e.Message,
                control: Elements.Badge("只读保护", BadgeTone.Caution),
                icon: "\uE7BA"));
            Content = Elements.Scroll(panel);
            return;
        }

        customPath = Path.Combine(context.Root, schema + ".custom.yaml");
        originalCustom = File.Exists(customPath) ? File.ReadAllText(customPath) : "";
        if (schema.StartsWith("wanxiang_", StringComparison.Ordinal))
        {
            shortcutsPath = Path.Combine(context.Root, "shortcuts_" + schema[9..] + ".dict.yaml");
            originalShortcuts = File.Exists(shortcutsPath) ? File.ReadAllText(shortcutsPath) : "";
        }

        string sourceMeta = $"作用范围：{schema}  ·  来源：{schema}.schema.yaml / {schema}.custom.yaml";
        panel.Children.Add(Elements.SectionHeader("拼音方案与学习开关", sourceMeta));

        mode.ItemsSource = new[] { "全拼", "自然码", "小鹤双拼", "微软双拼", "搜狗双拼", "智能ABC", "紫光双拼", "拼音加加" };
        mode.SelectedItem = original.PinyinMode;
        mode.SelectionChanged += (_, _) => context.MarkChanged();
        panel.Children.Add(new SettingRow(
            title: "全拼／双拼方案",
            subtitle: "更新 speller/algebra/__patch 的基础拼写方案，自动保留其他自定义引用。",
            control: mode,
            icon: "\uE87A"));

        simplified.IsChecked = original.Simplified;
        panel.Children.Add(new SettingRow(
            title: "默认简体输出",
            subtitle: "控制简繁开关初始 reset 状态，不影响运行期快捷键临时切换简繁。",
            control: simplified,
            icon: "\uE8D2"));

        correction.IsChecked = original.EnableCorrection;
        panel.Children.Add(new SettingRow(
            title: "拼写纠错",
            subtitle: "启用 translator/enable_correction 容错纠偏。",
            control: correction,
            icon: "\uE73E"));

        reorder.IsChecked = original.ContextReorder;
        panel.Children.Add(new SettingRow(
            title: "上下文智能排序",
            subtitle: "按输入上下文动态优化同音候选排序。",
            control: reorder,
            icon: "\uE8CB"));

        longAnnotations.IsEnabled = original.AnnotationLength != null;
        longAnnotations.IsChecked = original.AnnotationLength >= 64;
        string annotationSubtitle = original.AnnotationLength == null
            ? "当前方案未声明 super_comment/candidate_length，为避免写入无效补丁已禁用。"
            : $"来源：super_comment/candidate_length（当前上限 {original.AnnotationLength} 字）。解除二字限制后仅展示已有读音；注音显示位置在“候选窗与显示”调整。";
        panel.Children.Add(new SettingRow(
            title: "万象长词注音（上限扩展至 64 字）",
            subtitle: annotationSubtitle,
            control: longAnnotations,
            icon: "\uE8C8"));

        // Fuzzy Pinyin Expander
        var fuzzyExpander = new SettingExpander(
            title: "模糊音规则",
            subtitle: "按需开启常见声母／韵母模糊音；自动保留不属于本模块的自定义拼写代数规则。",
            icon: "\uE8C8",
            initiallyExpanded: original.FuzzyGroups.Count > 0);
        var fuzzyWrap = new WrapPanel();
        foreach (string name in RimeProfiles.FuzzyNames)
        {
            var check = new CheckBox
            {
                Content = name.Replace('_', '↔'),
                Tag = name,
                IsChecked = original.FuzzyGroups.Contains(name),
                MinWidth = 128,
                Margin = new(0, 6, 18, 6)
            };
            check.Checked += (_, _) => context.MarkChanged();
            check.Unchecked += (_, _) => context.MarkChanged();
            fuzzy.Add(check);
            fuzzyWrap.Children.Add(check);
        }
        fuzzyExpander.BodyPanel.Children.Add(fuzzyWrap);
        panel.Children.Add(fuzzyExpander);

        // Tabular Shortcuts Editor + Batch Mode Toggle
        panel.Children.Add(Elements.SectionHeader("场景快捷短语", "独立场景可维护专属自定义短语表，支持同码多词与自定义排序权重。"));
        if (schema.StartsWith("wanxiang_", StringComparison.Ordinal))
        {
            panel.Children.Add(BuildShortcutsEditorCard(original.ShortcutEntries));
        }
        else
        {
            panel.Children.Add(new SettingRow(
                title: "基础方案保持原有短语不变",
                subtitle: "可在“独立场景”页创建工作或日常场景（如 wanxiang_work），再在对应场景下管理独立快捷短语。",
                control: Elements.Badge("场景专属", BadgeTone.Neutral),
                icon: "\uE8F4"));
        }

        // Collapsible Engine Capabilities
        var capExpander = new SettingExpander(
            title: "复用万象 Lua 与引擎组件",
            subtitle: "日期、时间、金额与计算器能力直接沿用已安装方案的 Lua 组件，设置中心不重复拦截或猜测触发前缀。",
            icon: "\uE946",
            initiallyExpanded: false);
        var doc = new RimeSettings(context.Root).EffectiveSchema(schema);
        if (doc.Children.TryGetValue("engine", out var engine))
        {
            var engineBox = Elements.Editor(engine.ToString(), multiline: true);
            engineBox.IsReadOnly = true;
            if (Application.Current?.TryFindResource("MonoFontFamily") is FontFamily mono)
                engineBox.FontFamily = mono;
            capExpander.BodyPanel.Children.Add(engineBox);
        }
        else
        {
            capExpander.BodyPanel.Children.Add(Elements.Text("当前方案未内联 engine 节点。", 12.5, muted: true));
        }
        panel.Children.Add(capExpander);

        Content = Elements.Scroll(panel);
    }

    UIElement BuildShortcutsEditorCard(IReadOnlyList<ShortcutEntry> initialEntries)
    {
        foreach (var entry in initialEntries)
        {
            shortcutRows.Add(new ShortcutRowData
            {
                Code = entry.Code,
                Phrase = entry.Phrase,
                WeightText = entry.Weight.ToString(CultureInfo.InvariantCulture)
            });
        }

        if (Application.Current?.TryFindResource("MonoFontFamily") is FontFamily mono)
            batchShortcutsBox.FontFamily = mono;
        batchShortcutsBox.MinHeight = 160;
        batchShortcutsBox.Text = FormatBatchShortcuts(initialEntries);
        batchShortcutsBox.TextChanged += (_, _) =>
        {
            if (!syncingShortcuts && batchMode) context.MarkChanged();
        };

        var tableContainer = new StackPanel();

        // Table Header
        var headerGrid = new Grid { Margin = new(4, 0, 4, 6) };
        headerGrid.ColumnDefinitions.Add(new() { Width = new(160) });
        headerGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new() { Width = new(100) });
        headerGrid.ColumnDefinitions.Add(new() { Width = new(44) });

        headerGrid.Children.Add(Elements.Text("缩写编码 (a-z0-9)", 12, muted: true, semiBold: true));
        var phraseHdr = Elements.Text("候选短语内容", 12, muted: true, semiBold: true);
        phraseHdr.Margin = new(8, 0, 8, 0);
        Grid.SetColumn(phraseHdr, 1);
        headerGrid.Children.Add(phraseHdr);

        var weightHdr = Elements.Text("权重", 12, muted: true, semiBold: true);
        Grid.SetColumn(weightHdr, 2);
        headerGrid.Children.Add(weightHdr);

        tableContainer.Children.Add(headerGrid);

        var rowsScroll = new ScrollViewer
        {
            Content = shortcutRowsHost,
            MaxHeight = 280,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        tableContainer.Children.Add(rowsScroll);

        var addBtn = Elements.Button("添加短语行", () =>
        {
            shortcutRows.Add(new ShortcutRowData { Code = "", Phrase = "", WeightText = "100" });
            RebuildShortcutTableRows();
            context.MarkChanged();
        }, icon: "\uE710");
        addBtn.Margin = new(0, 8, 0, 0);
        tableContainer.Children.Add(addBtn);

        var batchContainer = new StackPanel { Visibility = Visibility.Collapsed };
        batchContainer.Children.Add(Elements.Text("每行格式：缩写编码<Tab>短语内容（可选<Tab>非负整数权重），支持同码多词与 # 注释行。", 12, muted: true));
        batchContainer.Children.Add(batchShortcutsBox);

        Button? modeToggleBtn = null;
        modeToggleBtn = Elements.Button("批量文本编辑", () =>
        {
            if (!batchMode)
            {
                syncingShortcuts = true;
                batchShortcutsBox.Text = FormatRowsForBatch(shortcutRows);
                syncingShortcuts = false;
                batchMode = true;
                tableContainer.Visibility = Visibility.Collapsed;
                batchContainer.Visibility = Visibility.Visible;
                modeToggleBtn!.Content = Elements.ButtonContent("返回表格编辑", "\uE8FD");
            }
            else
            {
                try
                {
                    var parsed = ParseBatchText(batchShortcutsBox.Text);
                    shortcutRows.Clear();
                    foreach (var item in parsed)
                    {
                        shortcutRows.Add(new ShortcutRowData
                        {
                            Code = item.Code,
                            Phrase = item.Phrase,
                            WeightText = item.Weight.ToString(CultureInfo.InvariantCulture)
                        });
                    }
                    RebuildShortcutTableRows();
                    batchMode = false;
                    batchContainer.Visibility = Visibility.Collapsed;
                    tableContainer.Visibility = Visibility.Visible;
                    modeToggleBtn!.Content = Elements.ButtonContent("批量文本编辑", "\uE70F");
                }
                catch (Exception ex)
                {
                    context.Report("无法切回表格：" + ex.Message);
                }
            }
        }, icon: "\uE70F");
        modeToggleBtn.Margin = new(0);

        RebuildShortcutTableRows();

        var wrapper = new StackPanel();
        var topRow = new Grid { Margin = new(0, 0, 0, 12) };
        topRow.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        topRow.Children.Add(Elements.Text($"存储文件：{Path.GetFileName(shortcutsPath)}（空行自动忽略）", 12, muted: true));
        Grid.SetColumn(modeToggleBtn, 1);
        topRow.Children.Add(modeToggleBtn);

        wrapper.Children.Add(topRow);
        wrapper.Children.Add(tableContainer);
        wrapper.Children.Add(batchContainer);
        return Elements.Card(wrapper);
    }

    void RebuildShortcutTableRows()
    {
        shortcutRowsHost.Children.Clear();
        if (shortcutRows.Count == 0)
        {
            var emptyHint = Elements.Text("暂无自定义短语。点击下方“添加短语行”新增，或切换到“批量文本编辑”粘贴多行。", 12.5, muted: true);
            emptyHint.Margin = new(4, 8, 4, 8);
            shortcutRowsHost.Children.Add(emptyHint);
            return;
        }

        foreach (var row in shortcutRows)
        {
            var captured = row;
            var grid = new Grid { Margin = new(0, 0, 0, 6) };
            grid.ColumnDefinitions.Add(new() { Width = new(160) });
            grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new() { Width = new(100) });
            grid.ColumnDefinitions.Add(new() { Width = new(44) });

            var codeBox = Elements.Editor(captured.Code);
            codeBox.TextChanged += (_, _) => { captured.Code = codeBox.Text; context.MarkChanged(); };
            grid.Children.Add(codeBox);

            var phraseBox = Elements.Editor(captured.Phrase);
            phraseBox.Margin = new(8, 0, 8, 0);
            phraseBox.TextChanged += (_, _) => { captured.Phrase = phraseBox.Text; context.MarkChanged(); };
            Grid.SetColumn(phraseBox, 1);
            grid.Children.Add(phraseBox);

            var weightBox = Elements.Editor(captured.WeightText);
            weightBox.HorizontalContentAlignment = HorizontalAlignment.Center;
            weightBox.TextChanged += (_, _) => { captured.WeightText = weightBox.Text; context.MarkChanged(); };
            Grid.SetColumn(weightBox, 2);
            grid.Children.Add(weightBox);

            var delBtn = new Button
            {
                Content = Elements.Icon("\uE74D", 13),
                Width = 34,
                Height = 34,
                Padding = new(0),
                Margin = new(8, 0, 0, 0),
                ToolTip = "删除此行"
            };
            delBtn.Click += (_, _) =>
            {
                shortcutRows.Remove(captured);
                RebuildShortcutTableRows();
                context.MarkChanged();
            };
            Grid.SetColumn(delBtn, 3);
            grid.Children.Add(delBtn);

            shortcutRowsHost.Children.Add(grid);
        }
    }

    static string FormatBatchShortcuts(IEnumerable<ShortcutEntry> entries)
        => string.Join('\n', entries.Select(e => e.Weight == 100 ? $"{e.Code}\t{e.Phrase}" : $"{e.Code}\t{e.Phrase}\t{e.Weight}"));

    static string FormatRowsForBatch(IEnumerable<ShortcutRowData> rows)
        => string.Join('\n', rows
            .Where(r => !string.IsNullOrWhiteSpace(r.Code) || !string.IsNullOrWhiteSpace(r.Phrase))
            .Select(r => string.IsNullOrWhiteSpace(r.WeightText) || r.WeightText.Trim() == "100"
                ? $"{r.Code.Trim()}\t{r.Phrase}"
                : $"{r.Code.Trim()}\t{r.Phrase}\t{r.WeightText.Trim()}"));

    static List<ShortcutEntry> ParseBatchText(string text)
    {
        var list = new List<ShortcutEntry>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
            var parts = line.Split('\t');
            if (parts.Length is < 2 or > 3)
                throw new InvalidDataException("快捷短语须用 Tab 分隔：缩写<Tab>短语（可选<Tab>权重）。");
            int weight = 100;
            if (parts.Length == 3 && (!int.TryParse(parts[2].Trim(), out weight) || weight < 0))
                throw new InvalidDataException("快捷短语权重须为非负整数。");
            list.Add(new(parts[0].Trim(), parts[1], weight));
        }
        return list;
    }

    List<ShortcutEntry> CollectEditedShortcuts()
    {
        if (batchMode) return ParseBatchText(batchShortcutsBox.Text);
        var list = new List<ShortcutEntry>();
        foreach (var row in shortcutRows)
        {
            if (string.IsNullOrWhiteSpace(row.Code) && string.IsNullOrWhiteSpace(row.Phrase))
                continue;
            string code = row.Code.Trim();
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(row.Phrase))
                throw new InvalidDataException("快捷短语行的缩写编码与候选短语均不能为空。");
            string wt = string.IsNullOrWhiteSpace(row.WeightText) ? "100" : row.WeightText.Trim();
            if (!int.TryParse(wt, out int weight) || weight < 0)
                throw new InvalidDataException("快捷短语权重须为非负整数。");
            list.Add(new(code, row.Phrase, weight));
        }
        return list;
    }

    InputSettings Edited()
    {
        if (original == null) throw new InvalidOperationException("当前方案不支持万象设置。");
        var value = new InputSettings
        {
            PinyinMode = mode.SelectedItem as string ?? original.PinyinMode,
            Simplified = simplified.IsChecked == true,
            EnableCorrection = correction.IsChecked == true,
            ContextReorder = reorder.IsChecked == true,
            FuzzyGroups = fuzzy.Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList(),
            Shortcuts = new(original.Shortcuts),
            ShortcutEntries = [.. original.ShortcutEntries]
        };
        value.AnnotationLength = original.AnnotationLength == null
            ? null
            : longAnnotations.IsChecked == true
                ? (original.AnnotationLength >= 64 ? original.AnnotationLength : 64)
                : (original.AnnotationLength < 64 ? original.AnnotationLength : 2);

        if (schema!.StartsWith("wanxiang_", StringComparison.Ordinal))
        {
            value.Shortcuts.Clear();
            value.ShortcutEntries.Clear();
            foreach (var entry in CollectEditedShortcuts())
            {
                value.ShortcutEntries.Add(entry);
                value.Shortcuts[entry.Code] = entry.Phrase;
            }
        }
        return value;
    }

    public bool IsDirty
    {
        get
        {
            if (original == null) return false;
            try { return JsonSerializer.Serialize(original) != JsonSerializer.Serialize(Edited()); }
            catch { return true; }
        }
    }

    public ConfigurationPlan Preview()
    {
        if (original == null) return new([]);
        if ((File.Exists(customPath) ? File.ReadAllText(customPath) : "") != originalCustom)
            throw new IOException("配置已被其他程序修改，请重新载入。");
        if (shortcutsPath.Length > 0 && (File.Exists(shortcutsPath) ? File.ReadAllText(shortcutsPath) : "") != originalShortcuts)
            throw new IOException("快捷短语已被其他程序修改，请重新载入。");
        return new(new RimeProfiles(context.Root).PreviewScheme(schema!, Edited()));
    }

    public void Saved() { }
}
