using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public sealed class DisplaySettingsPanel : StackPanel
{
    readonly ManagerContext context;
    readonly DisplayPreferencesStore store;
    readonly CheckBox enabled;
    readonly ComboBox position = new() { ItemsSource = new[] { "上方", "候选后侧", "跟随原配置／皮肤" }, MinWidth = 200 };
    readonly ComboBox empty = new() { ItemsSource = new[] { "整页无注音时自动收起", "始终保持高度" }, MinWidth = 200 };
    readonly CheckBox followFont;
    readonly NumberStepper font = new(8, 72, 16);
    readonly NumberStepper comment = new(8, 72, 12);
    readonly ComboBox density = new() { ItemsSource = new[] { "紧凑", "标准", "跟随原配置／皮肤" }, MinWidth = 200 };
    readonly ComboBox placement = new() { ItemsSource = new[] { "跟随外观（图片装饰自动避让）", "小狼毫原有定位", "自动避让（优先下方）", "优先下方", "优先上方" }, MinWidth = 230 };
    readonly NumberStepper offsetX = new(-256, 256, 0, step: 4);
    readonly NumberStepper gap = new(0, 128, 8, step: 2);
    readonly CheckBox avoid;
    string initial = "";
    byte[]? original;

    public DisplaySettingsPanel(ManagerContext context)
    {
        this.context = context;
        store = new(context.Skins.Root);
        enabled = Elements.Toggle(true);
        followFont = Elements.Toggle(true);
        avoid = Elements.Toggle(true);

        Children.Add(Elements.SectionHeader(
            "注音、字号与显示密度（外观偏好 · display.json）",
            "全局作用于原生横排候选窗；保存只刷新外观，不修改或重新部署 Rime 输入方案。"));

        Children.Add(new SettingRow(
            title: "显示候选注释／注音",
            subtitle: "默认沿用方案提供的注释或注音；万象长词注音上限可在“万象输入”页解除。",
            control: enabled,
            icon: "\uE8C8"));
        Children.Add(new SettingRow(
            title: "注音显示位置",
            subtitle: "原有方式显示在候选后侧；上方注音适合紧凑双行候选框。",
            control: position,
            icon: "\uE7F4"));
        Children.Add(new SettingRow(
            title: "整页无注音时",
            subtitle: "选择自动收起上方留白或始终保持固定双行高度。",
            control: empty,
            icon: "\uE740"));
        Children.Add(new SettingRow(
            title: "跟随原配置／皮肤字号",
            subtitle: "开启时使用皮肤或 weasel.yaml 字号；关闭后启用下方自定义字号覆盖。",
            control: followFont,
            icon: "\uE8D2"));
        Children.Add(new SettingRow(
            title: "候选字及序号字号（pt）",
            subtitle: "自定义字号模式下的主候选字号（整数 pt）。",
            control: font,
            icon: "\uE8D2"));
        Children.Add(new SettingRow(
            title: "拼音／注音字号（pt）",
            subtitle: "自定义字号模式下的注音或注释字号（整数 pt）。",
            control: comment,
            icon: "\uE8D2"));
        Children.Add(new SettingRow(
            title: "文字区显示密度",
            subtitle: "紧凑密度仅收窄文字间距和内部留白，图片装饰尺寸仍由皮肤控制。",
            control: density,
            icon: "\uE8A9"));

        Children.Add(Elements.SectionHeader(
            "候选窗位置与遮挡避让",
            "单位为 96 DPI 逻辑像素。明确选择“小狼毫原有定位”时，偏移、间距与图片避让不参与计算。"));

        Children.Add(new SettingRow(
            title: "候选窗出现位置",
            subtitle: "屏幕边缘空间不足时自动换边；默认仅在启用带装饰皮肤时自动避让输入行。",
            control: placement,
            icon: "\uE740"));
        Children.Add(new SettingRow(
            title: "水平偏移（-256 ～ 256 DIP）",
            subtitle: "正数向右偏移，负数向左偏移。",
            control: offsetX,
            icon: "\uE72A"));
        Children.Add(new SettingRow(
            title: "与输入行的最小间距（0 ～ 128 DIP）",
            subtitle: "控制候选窗外缘与光标输入行的垂直留白。",
            control: gap,
            icon: "\uE74A"));
        Children.Add(new SettingRow(
            title: "图片装饰避让输入位置",
            subtitle: "防止探出候选框的角色立绘或挂件遮挡正在输入的文字行。",
            control: avoid,
            icon: "\uE771"));

        var actionBar = new WrapPanel { Margin = new(0, 6, 0, 8) };
        actionBar.Children.Add(Elements.Button("保存并刷新候选显示", async () => await context.Run(this, async () =>
        {
            byte[]? current = File.Exists(store.PathName) ? File.ReadAllBytes(store.PathName) : null;
            if ((current == null) != (original == null) || (current != null && !current.SequenceEqual(original!)))
                throw new IOException("显示偏好已被其他程序修改，请重新载入。");
            bool applied = false;
            await store.SaveAndApplyAsync(Edited(), async () => { applied = await context.RefreshSkin(); });
            Remember();
            context.MarkChanged();
            context.MarkDisplaySaved(applied);
        }), accent: true, icon: "\uE73E"));

        actionBar.Children.Add(Elements.Button("原生预览位置（未保存参数）", async () => await context.Run(this, async () =>
        {
            var selected = context.Skins.Selection();
            var skin = context.Skins.List().FirstOrDefault(s => s.Manifest.Id == selected.SkinId && s.Manifest.Version == selected.SkinVersion);
            var variant = skin?.Manifest.Variants.FirstOrDefault(v => v.Id == selected.VariantId);
            await NativePreviewLauncher.OpenAsync(context, skin, variant, Edited());
        }), icon: "\uE7F4"));

        actionBar.Children.Add(Elements.Button("恢复默认显示参数", () =>
        {
            Set(new());
            Changed();
        }, icon: "\uE777"));

        Children.Add(Elements.Card(actionBar, new Thickness(16, 10, 16, 10)));

        Set(store.Read());
        Remember();

        foreach (var check in new[] { enabled, followFont, avoid })
        {
            check.Checked += (_, _) => Changed();
            check.Unchecked += (_, _) => Changed();
        }
        foreach (var combo in new[] { position, empty, density, placement })
            combo.SelectionChanged += (_, _) => Changed();

        font.ValueChanged += Changed;
        comment.ValueChanged += Changed;
        offsetX.ValueChanged += Changed;
        gap.ValueChanged += Changed;
    }

    void Changed()
    {
        UpdateControls();
        context.MarkChanged();
    }

    void UpdateControls()
    {
        position.IsEnabled = empty.IsEnabled = enabled.IsChecked == true;
        font.IsEnabled = comment.IsEnabled = followFont.IsChecked != true;
        offsetX.IsEnabled = gap.IsEnabled = avoid.IsEnabled = placement.SelectedIndex >= 0 && placement.SelectedIndex != 1;
    }

    void Set(DisplayPreferences value)
    {
        enabled.IsChecked = value.AnnotationEnabled;
        position.SelectedIndex = Array.IndexOf(new[] { "above", "beside", "skin" }, value.AnnotationPosition);
        empty.SelectedIndex = value.EmptyAnnotationMode == "collapse" ? 0 : 1;
        followFont.IsChecked = value.FontMode == "skin";
        font.Text = value.FontPoint.ToString();
        comment.Text = value.CommentFontPoint.ToString();
        density.SelectedIndex = Array.IndexOf(new[] { "compact", "standard", "skin" }, value.Density);
        placement.SelectedIndex = Array.IndexOf(new[] { "default", "native", "auto", "below", "above" }, value.CandidatePlacement);
        offsetX.Text = value.CandidateOffsetX.ToString();
        gap.Text = value.CandidateGap.ToString();
        avoid.IsChecked = value.AvoidDecorations;
        UpdateControls();
    }

    DisplayPreferences Edited()
    {
        if (!int.TryParse(font.Text, out int points) || !int.TryParse(comment.Text, out int comments))
            throw new InvalidDataException("字号必须是整数。");
        if (!int.TryParse(offsetX.Text, out int horizontal) || !int.TryParse(gap.Text, out int distance))
            throw new InvalidDataException("位置偏移及间距必须是整数。");
        return new()
        {
            AnnotationEnabled = enabled.IsChecked == true,
            AnnotationPosition = new[] { "above", "beside", "skin" }[position.SelectedIndex],
            EmptyAnnotationMode = empty.SelectedIndex == 0 ? "collapse" : "reserve",
            FontMode = followFont.IsChecked == true ? "skin" : "user",
            FontPoint = points,
            CommentFontPoint = comments,
            Density = new[] { "compact", "standard", "skin" }[density.SelectedIndex],
            CandidatePlacement = new[] { "default", "native", "auto", "below", "above" }[placement.SelectedIndex],
            CandidateOffsetX = horizontal,
            CandidateGap = distance,
            AvoidDecorations = avoid.IsChecked == true
        };
    }

    void Remember()
    {
        initial = JsonSerializer.Serialize(Edited());
        original = File.Exists(store.PathName) ? File.ReadAllBytes(store.PathName) : null;
    }

    public bool IsDirty
    {
        get
        {
            try { return initial != JsonSerializer.Serialize(Edited()); }
            catch { return true; }
        }
    }
}
