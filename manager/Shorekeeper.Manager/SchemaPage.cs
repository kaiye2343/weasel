using System.Windows;
using System.Windows.Controls;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public sealed class SchemaRow(SchemaInfo info)
{
    public SchemaInfo Info { get; } = info;
    public bool Enabled { get; set; } = info.Enabled;
    public string Name => Info.Name;
    public string Id => Info.Id;
    public string Details
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Info.Version)) parts.Add("版本 " + Info.Version);
            if (!string.IsNullOrWhiteSpace(Info.Author)) parts.Add("作者 " + Info.Author);
            parts.Add("来源 " + Info.Source);
            string line1 = string.Join("  ·  ", parts);
            return string.IsNullOrWhiteSpace(Info.Dependencies) || Info.Dependencies == "[]"
                ? line1
                : $"{line1}\n依赖：{Info.Dependencies}";
        }
    }
}

public sealed class SchemaPage : UserControl, ISettingsPage
{
    readonly ManagerContext context;
    readonly RimeSettings settings;
    readonly List<SchemaRow> rows;
    readonly string[] initial;
    readonly StackPanel listHost = new();

    public SchemaPage(ManagerContext context)
    {
        this.context = context;
        settings = new(context.Root);
        rows = settings.Schemas().Select(s => new SchemaRow(s)).ToList();
        initial = rows.Where(r => r.Enabled).Select(r => r.Id).ToArray();

        var panel = new StackPanel();
        panel.Children.Add(Elements.SectionHeader(
            "启用的输入方案与切换顺序",
            "开启右侧开关以启用方案；使用上下箭头调整 Ctrl+` / F4 方案菜单顺序。缺失文件的已启用方案会保留可见，避免误删。"));
        panel.Children.Add(listHost);
        RebuildRows();

        Content = Elements.Scroll(panel);
    }

    void RebuildRows()
    {
        listHost.Children.Clear();
        for (int i = 0; i < rows.Count; i++)
        {
            int index = i;
            var row = rows[i];

            var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            if (row.Info.Source == "缺少文件")
            {
                var warn = Elements.Badge("缺少方案文件", BadgeTone.Caution);
                warn.Margin = new(0, 0, 10, 0);
                controls.Children.Add(warn);
            }

            var upBtn = new Button
            {
                Content = Elements.Icon("\uE74A", 12),
                Width = 32,
                Height = 32,
                Padding = new(0),
                Margin = new(0, 0, 4, 0),
                IsEnabled = index > 0,
                ToolTip = "上移顺序"
            };
            upBtn.Click += (_, _) => Move(index, -1);

            var downBtn = new Button
            {
                Content = Elements.Icon("\uE74B", 12),
                Width = 32,
                Height = 32,
                Padding = new(0),
                Margin = new(0, 0, 14, 0),
                IsEnabled = index < rows.Count - 1,
                ToolTip = "下移顺序"
            };
            downBtn.Click += (_, _) => Move(index, 1);

            var toggle = Elements.Toggle(row.Enabled, isOn =>
            {
                row.Enabled = isOn;
                context.MarkChanged();
            });

            controls.Children.Add(upBtn);
            controls.Children.Add(downBtn);
            controls.Children.Add(toggle);

            listHost.Children.Add(new SettingRow(
                title: $"{row.Name}  ({row.Id})",
                subtitle: row.Details,
                control: controls,
                icon: "\uE8FD"));
        }
    }

    void Move(int index, int delta)
    {
        int next = index + delta;
        if (index < 0 || next < 0 || next >= rows.Count) return;
        (rows[index], rows[next]) = (rows[next], rows[index]);
        RebuildRows();
        context.MarkChanged();
    }

    public bool IsDirty => !initial.SequenceEqual(rows.Where(r => r.Enabled).Select(r => r.Id));
    public ConfigurationPlan Preview() => IsDirty ? settings.PreviewSchemas(rows.Where(r => r.Enabled).Select(r => r.Id)) : new([]);
    public void Saved() { }
}
