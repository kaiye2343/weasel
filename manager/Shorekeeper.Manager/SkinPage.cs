using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public sealed class SkinPage : UserControl
{
    readonly ManagerContext context;
    readonly ListBox library = new() { MinHeight = 300, MaxHeight = 460, DisplayMemberPath = "Label" };
    readonly ComboBox variants = new() { DisplayMemberPath = "Name", MinWidth = 200 };
    readonly Image cover = new() { Height = 210, Stretch = System.Windows.Media.Stretch.Uniform };
    readonly TextBlock title = Elements.Text("选择或导入皮肤", 20, muted: false, semiBold: true);
    readonly TextBlock info = Elements.Text("", 12.5, muted: true);
    readonly ContentControl activeBadgeHost = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
    List<Entry> entries = [];

    sealed record Entry(InstalledSkin Skin, bool IsActive)
    {
        public string Label => IsActive
            ? $"{Skin.Manifest.Name} · {Skin.Manifest.Version}  [当前启用]"
            : $"{Skin.Manifest.Name} · {Skin.Manifest.Version}";
    }

    Entry? Current => library.SelectedItem as Entry;
    SkinVariant? Variant => variants.SelectedItem as SkinVariant;

    public SkinPage(ManagerContext context)
    {
        this.context = context;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(272) });
        grid.ColumnDefinitions.Add(new() { Width = new(16) });
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });

        // Left: Installed Skin Library Card
        var left = new StackPanel();
        var leftHeading = Elements.Text("已安装皮肤包", 15, muted: false, semiBold: true);
        leftHeading.Margin = new(0, 0, 0, 8);
        left.Children.Add(leftHeading);

        var search = Elements.Editor();
        search.Margin = new(0, 0, 0, 8);
        search.ToolTip = "按名称、作者、标识或版本搜索（支持拖拽 .rimeskin 导入）";
        search.TextChanged += (_, _) => Filter(search.Text);
        left.Children.Add(search);
        left.Children.Add(library);

        var leftActions = new WrapPanel { Margin = new(0, 10, 0, 0) };
        leftActions.Children.Add(Elements.Button("导入皮肤包", Import, accent: true, icon: "\uE896"));
        leftActions.Children.Add(Elements.Button("恢复原生默认", async () => await context.Run(this, async () =>
        {
            var previous = context.Skins.Selection();
            context.Skins.Reset();
            bool applied;
            try { applied = await context.RefreshSkin(); }
            catch { SkinJson.WriteAtomic(context.Skins.StatePath, previous); throw; }
            context.MarkDisplaySaved(applied);
            Refresh();
        }), icon: "\uE777"));
        left.Children.Add(leftActions);
        grid.Children.Add(Elements.Card(left));

        // Right: Selected Skin Preview & Variant Settings
        var right = new StackPanel();

        var headerCardBody = new StackPanel();
        var titleRow = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Margin = new(0);
        titleRow.Children.Add(title);
        titleRow.Children.Add(activeBadgeHost);
        headerCardBody.Children.Add(titleRow);

        info.Margin = new(0, 6, 0, 12);
        headerCardBody.Children.Add(info);

        var coverSurface = new Border
        {
            CornerRadius = new(8),
            Padding = new(12),
            Margin = new(0, 0, 0, 12),
            BorderThickness = new(1),
            Child = cover
        };
        coverSurface.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorSecondaryBrush");
        coverSurface.SetResourceReference(Border.BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        headerCardBody.Children.Add(coverSurface);

        var actions = new WrapPanel();
        actions.Children.Add(Elements.Button("启用此版本与变体", Apply, accent: true, icon: "\uE73E"));
        actions.Children.Add(Elements.Button("原生预览", Preview, icon: "\uE7F4"));
        actions.Children.Add(Elements.Button("导出皮肤包", Export, icon: "\uE896"));
        actions.Children.Add(Elements.Button("移除此版本", Remove, icon: "\uE74D"));
        headerCardBody.Children.Add(actions);

        right.Children.Add(Elements.Card(headerCardBody));

        right.Children.Add(new SettingRow(
            title: "选择皮肤变体",
            subtitle: "同一皮肤包可提供多个配色或装饰变体；选择其他已安装版本再启用即可无损回退。",
            control: variants,
            icon: "\uE771"));

        var exportPrefBtn = Elements.Button("导出预览偏好", ExportDisplay, icon: "\uE8A5");
        exportPrefBtn.Margin = new(0);
        right.Children.Add(new SettingRow(
            title: "导出当前候选显示偏好 (JSON)",
            subtitle: "在离线网页设计器中载入后，可按实际字号、密度和注音开关校对画布。候选窗偏移与避让请在“候选窗与显示”页调整。",
            control: exportPrefBtn,
            icon: "\uE7F4"));

        var openDesignerBtn = Elements.Button("打开皮肤设计器", () =>
        {
            string page = Path.Combine(context.Tools, "Designer", "index.html");
            if (!File.Exists(page))
            {
                context.Report("未找到网页设计器；请使用完整构建包中的 rime-skin-studio.zip。");
                return;
            }
            try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); }
            catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { context.Report("无法打开设计器：" + e.Message); }
        }, icon: "\uE70F");
        openDesignerBtn.Margin = new(0);
        right.Children.Add(new SettingRow(
            title: "独立离线网页皮肤设计器",
            subtitle: "在浏览器离线编辑图层锚点、九宫格与配色，导出 .rimeskin 后拖入本页即可导入。皮肤绝不改动输入方案或学习数据库。",
            control: openDesignerBtn,
            icon: "\uE70F"));

        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        Content = Elements.Scroll(grid);

        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            e.Effects = DroppedPackage(e.Data) == null ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        };
        PreviewDrop += async (_, e) =>
        {
            e.Handled = true;
            if (DroppedPackage(e.Data) is string file) await ImportFile(file);
        };
        library.SelectionChanged += (_, _) => SelectEntry();
        Loaded += (_, _) => Refresh();
    }

    void Refresh()
    {
        var state = context.Skins.Selection();
        entries = context.Skins.List()
            .OrderBy(s => s.Manifest.Name)
            .ThenByDescending(s => Version.TryParse(s.Manifest.Version, out var v) ? v : new Version())
            .Select(s => new Entry(s, s.Manifest.Id == state.SkinId && s.Manifest.Version == state.SkinVersion))
            .ToList();
        Filter("");

        library.SelectedItem = entries.FirstOrDefault(e => e.IsActive) ?? entries.FirstOrDefault();
        if (state.VariantId != null && variants.Items.Count > 0)
            variants.SelectedItem = variants.Items.Cast<SkinVariant>().FirstOrDefault(v => v.Id == state.VariantId) ?? variants.SelectedItem;

        if (entries.Count == 0)
        {
            title.Text = "正在使用小狼毫原生默认外观";
            info.Text = "尚未导入扩展皮肤包。输入法无需皮肤包即可正常运行；可将 .rimeskin 文件拖入本窗口导入。";
            activeBadgeHost.Content = Elements.Badge("原生默认", BadgeTone.Neutral);
        }
    }

    void Filter(string value)
    {
        var selected = Current;
        library.ItemsSource = entries
            .Where(e => (e.Skin.Manifest.Name + " " + e.Skin.Manifest.Version + " " + e.Skin.Manifest.Id + " " + e.Skin.Manifest.Author)
                .Contains(value, StringComparison.OrdinalIgnoreCase))
            .ToList();
        library.SelectedItem = selected != null && library.Items.Contains(selected)
            ? selected
            : library.Items.Cast<Entry>().FirstOrDefault();
    }

    void SelectEntry()
    {
        if (Current == null)
        {
            variants.ItemsSource = null;
            cover.Source = null;
            return;
        }
        var m = Current.Skin.Manifest;
        title.Text = $"{m.Name} · {m.Version}";
        string cap = m.AnnotationSupport switch
        {
            "none" => "仅无注音单行",
            "both" => "支持注音与无注音",
            _ => "标准兼容"
        };
        info.Text = $"作者：{m.Author}  ·  标识：{m.Id}  ·  变体：{m.Variants.Count} 个  ·  注音能力：{cap}";
        activeBadgeHost.Content = Current.IsActive
            ? Elements.Badge("当前启用", BadgeTone.Success)
            : Elements.Badge("已安装未启用", BadgeTone.Neutral);

        variants.ItemsSource = m.Variants;
        variants.SelectedIndex = 0;

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new(SkinStore.ResolveAsset(Current.Skin.Directory, m.Preview));
            bitmap.EndInit();
            bitmap.Freeze();
            cover.Source = bitmap;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or ArgumentException)
        {
            cover.Source = null;
            context.Report("封面读取失败：" + e.Message);
        }
    }

    async void Import()
    {
        var dialog = new OpenFileDialog { Filter = "皮肤包|*.rimeskin;*.zip" };
        if (dialog.ShowDialog() != true) return;
        await ImportFile(dialog.FileName);
    }

    static string? DroppedPackage(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop) || data.GetData(DataFormats.FileDrop) is not string[] files || files.Length != 1)
            return null;
        return Path.GetExtension(files[0]).ToLowerInvariant() is ".rimeskin" or ".zip" ? files[0] : null;
    }

    Task ImportFile(string file) => context.Run(this, async () =>
    {
        using var prepared = await Task.Run(() => context.Skins.PrepareImport(file));
        bool sameVersion = prepared.SameVersionExists, replaceConfirmed = false;
        if (prepared.ExistingVersions.Count > 0 || sameVersion)
        {
            string text = sameVersion
                ? $"已安装 {prepared.Manifest.Name}（{prepared.Manifest.Id}）的 {prepared.Manifest.Version} 版本。\n\n是否用导入包覆盖此版本？旧包和选择状态将保留可恢复副本；正在使用时保留仍存在的变体，并清除该版本的旧样式覆盖。"
                : $"已安装标识为 {prepared.Manifest.Id} 的皮肤。\n\n是否将 {prepared.Manifest.Version} 作为新版本导入？已有版本继续保留，当前启用版本不会自动改变。";
            if (MessageBox.Show(Window.GetWindow(this), text, sameVersion ? "确认覆盖皮肤版本" : "导入同标识新版本", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            replaceConfirmed = sameVersion;
        }
        var state = context.Skins.Selection();
        bool active = state.SkinId == prepared.Manifest.Id && state.SkinVersion == prepared.Manifest.Version;
        bool applied = false;
        var skin = await context.Skins.CommitImportAsync(prepared, replaceConfirmed, async () => { applied = await context.RefreshSkin(); });
        if (active) context.MarkDisplaySaved(applied);
        Refresh();
        library.SelectedItem = entries.First(e => e.Skin.Directory == skin.Directory);
        context.Report(active
            ? (applied ? "皮肤版本已更新并刷新；原包备份：" : "皮肤版本已保存，待服务启动时加载；原包备份：") + prepared.BackupDirectory
            : "皮肤已导入，尚未启用；可先打开原生预览。");
    });

    async void Remove() => await context.Run(this, async () =>
    {
        if (Current == null) throw new InvalidOperationException("请选择要移除的版本。");
        var skin = Current.Skin;
        var state = context.Skins.Selection();
        bool active = state.SkinId == skin.Manifest.Id && state.SkinVersion == skin.Manifest.Version;
        string text = $"移除 {skin.Manifest.Name} · {skin.Manifest.Version}？\n\n只移除此版本，其他版本保留。" +
                      (active ? "当前正在使用，移除后恢复原生默认外观。" : "当前外观不会改变。") +
                      "\n旧包及选择状态保存在皮肤目录的 history 中，可重新打包导入恢复。";
        if (MessageBox.Show(Window.GetWindow(this), text, "确认移除皮肤版本", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        bool applied = false;
        string backup = await context.Skins.RemoveAsync(skin, async () => { applied = await context.RefreshSkin(); });
        if (active) context.MarkDisplaySaved(applied);
        Refresh();
        context.Report("已移除此版本；可恢复副本：" + backup);
    });

    async void ExportDisplay() => await context.Run(this, () =>
    {
        var dialog = new SaveFileDialog { Filter = "显示偏好|*.json", FileName = "rime-display-preview.json" };
        if (dialog.ShowDialog() != true) return Task.CompletedTask;
        SkinJson.WriteAtomic(dialog.FileName, new DisplayPreferencesStore(context.Skins.Root).Read());
        context.Report("已导出显示偏好；在网页设计器中导入后，可按实际字号、密度和注音设置预览。不会改变皮肤包。");
        return Task.CompletedTask;
    });

    async void Apply() => await context.Run(this, async () =>
    {
        if (Current == null || Variant == null) throw new InvalidOperationException("请选择皮肤及变体。");
        var previous = context.Skins.Selection();
        var legacy = previous.SkinId == Current.Skin.Manifest.Id && previous.SkinVersion == Current.Skin.Manifest.Version && previous.VariantId == Variant.Id
            ? previous.StyleOverride
            : null;
        context.Skins.Select(Current.Skin, Variant.Id, legacy);
        bool applied;
        try { applied = await context.RefreshSkin(); }
        catch { SkinJson.WriteAtomic(context.Skins.StatePath, previous); throw; }
        context.MarkDisplaySaved(applied);
        Refresh();
    });

    async void Preview() => await context.Run(this, () => NativePreviewLauncher.OpenAsync(context, Current?.Skin, Variant));

    async void Export()
    {
        if (Current == null) return;
        var skin = Current.Skin;
        var dialog = new SaveFileDialog { Filter = "皮肤包|*.rimeskin", FileName = skin.Manifest.Id + "-" + skin.Manifest.Version + ".rimeskin" };
        if (dialog.ShowDialog() != true) return;
        await context.Run(this, () =>
        {
            context.Skins.Export(skin, dialog.FileName);
            context.Report("已导出干净皮肤包（仅含清单引用资源）；全局显示偏好不写入皮肤包。");
            return Task.CompletedTask;
        });
    }
}
