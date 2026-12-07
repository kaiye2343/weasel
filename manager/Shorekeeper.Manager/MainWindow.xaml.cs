using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public partial class MainWindow : Window
{
    readonly ManagerContext context;
    readonly SettingsPageRegistry pages = new();
    readonly Dictionary<string, Border> navItems = new(StringComparer.Ordinal);
    bool loading;
    string activeModuleId = "general";
    bool lastLoadFailed;
    UserControl? activePage;

    sealed record Scope(string? Id, string Name);

    public int VisibleModuleCount { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        FluentBackdrop.Attach(this);
        context = new();

        var factories = new Dictionary<string, Func<UserControl>>
        {
            ["general"] = () => new SettingsPage(context, "general"),
            ["schemas"] = () => new SchemaPage(context),
            ["wanxiang"] = () => new WanxiangPage(context),
            ["keys"] = () => new SettingsPage(context, "keys"),
            ["display"] = () => new SettingsPage(context, "display"),
            ["skins"] = () => new SkinPage(context),
            ["dictionary"] = () => new SettingsPage(context, "dictionary"),
            ["subscriptions"] = () => new DictionarySubscriptionPage(context),
            ["scenes"] = () => new ScenePage(context),
            ["sync"] = () => new SyncPage(context),
            ["backup"] = () => new BackupPage(context),
            ["diagnostics"] = () => new DiagnosticsPage(context)
        };
        foreach (var module in SettingsModules.All) pages.Register(module, factories[module.Id]);

        context.Status += text => StatusText.Text = text;
        context.StateChanged += RefreshSaveState;
        context.BusyChanged += SetBusyState;
        context.SchemasChanged += RefreshScopesOnly;

        RimeDirectory.Text = context.Root;
        if (context.PreviewMode)
        {
            SidebarSubtitle.Text = "独立预览模式";
            FooterModeText.Text = "隔离目录预览 · 不连接日常输入法服务";
        }
        RebuildNavigationList();

        Loaded += async (_, _) =>
        {
            var args = Environment.GetCommandLineArgs();
            string? requestedPage = GetArg(args, "--page");
            string? requestedScope = GetArg(args, "--scope");
            if (requestedPage != null && pages.Modules.Any(m => m.Id == requestedPage))
                activeModuleId = requestedPage;
            if (requestedScope != null)
                context.Schema = requestedScope;

            Reload();

            if (args.Contains("--ui-smoke"))
            {
                try
                {
                    RunUiSmokeChecks(requestedPage, requestedScope);
                }
                catch (Exception e)
                {
                    Directory.CreateDirectory(context.Skins.Root);
                    File.WriteAllText(Path.Combine(context.Skins.Root, "ui-smoke-error.txt"), e.ToString());
                    Application.Current.Shutdown(1);
                    return;
                }
            }

            int capture = Array.IndexOf(args, "--capture-image");
            if (capture >= 0 && capture + 1 < args.Length)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    CaptureWindowBitmap(Path.GetFullPath(args[capture + 1]));
                }, DispatcherPriority.ApplicationIdle);
            }

            if (args.Contains("--ui-smoke"))
                Application.Current.Shutdown();
        };

        Closing += (_, e) =>
        {
            if (context.IsBusy)
            {
                context.CancelCurrentOperation();
            }
            if (!CanDiscard()) e.Cancel = true;
        };
    }

    static string? GetArg(string[] args, string flag)
    {
        int index = Array.IndexOf(args, flag);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    void RunUiSmokeChecks(string? requestedPage, string? requestedScope)
    {
        if (lastLoadFailed || ScopeSelector.Items.Count == 0)
            throw new IOException("初始工作区载入失败：" + StatusText.Text);

        ThemeMode initialAppTheme = Application.Current.ThemeMode;
        ThemeMode initialWinTheme = ThemeMode;

        foreach (ThemeMode mode in new[] { ThemeMode.Light, ThemeMode.Dark })
        {
            Application.Current.ThemeMode = mode;
            ThemeMode = mode;
            FluentBackdrop.Refresh(this);
            UpdateLayout();
            VerifyThemeContrast(mode);

            foreach (var scope in ScopeSelector.Items.Cast<Scope>().ToList())
            {
                ScopeSelector.SelectedItem = scope;
                foreach (var module in pages.Modules)
                {
                    SelectModule(module.Id, checkDiscard: false);
                    UpdateLayout();
                    if (activePage == null || lastLoadFailed)
                        throw new IOException($"{mode} / {module.Name}：{StatusText.Text}");
                }
            }
        }

        // Verify search filter & clear round-trip
        SearchBox.Text = "候选";
        UpdateLayout();
        if (VisibleModuleCount <= 0 || VisibleModuleCount >= pages.Modules.Count)
            throw new IOException($"搜索过滤计数异常：{VisibleModuleCount}");
        SearchBox.Text = "";
        UpdateLayout();
        if (VisibleModuleCount != pages.Modules.Count)
            throw new IOException($"清空搜索后导航未完整恢复：{VisibleModuleCount}/{pages.Modules.Count}");

        Application.Current.ThemeMode = initialAppTheme;
        ThemeMode = initialWinTheme;
        FluentBackdrop.Refresh(this);

        var targetScope = requestedScope != null
            ? ScopeSelector.Items.Cast<Scope>().FirstOrDefault(s => s.Id == requestedScope)
            : null;
        if (targetScope != null) ScopeSelector.SelectedItem = targetScope;
        else ScopeSelector.SelectedIndex = 0;

        string targetModule = requestedPage != null && pages.Modules.Any(m => m.Id == requestedPage)
            ? requestedPage
            : pages.Modules[0].Id;
        SelectModule(targetModule, checkDiscard: false);
        UpdateLayout();
    }

    void VerifyThemeContrast(ThemeMode mode)
    {
        var textBrush = TryFindResource("TextFillColorPrimaryBrush") as SolidColorBrush;
        var cardBrush = TryFindResource("CardBackgroundFillColorDefaultBrush") as SolidColorBrush;
        var baseBrush = FluentBackdrop.GetOpaqueBaseBackground(this);
        if (textBrush == null || cardBrush == null)
            throw new IOException($"{mode} 主题未解析到 Fluent 核心动态画刷。");

        static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
        double textLum = Luminance(textBrush.Color);
        double baseLum = Luminance(baseBrush.Color);
        if (mode == ThemeMode.Dark && (baseLum > 0.35 || textLum < 0.65))
            throw new IOException($"深色模式对比度异常：底色亮度={baseLum:F2}，正文亮度={textLum:F2}");
        if (mode == ThemeMode.Light && (baseLum < 0.65 || textLum > 0.35))
            throw new IOException($"浅色模式对比度异常：底色亮度={baseLum:F2}，正文亮度={textLum:F2}");
    }

    void CaptureWindowBitmap(string outputPath)
    {
        FluentBackdrop.Refresh(this);
        UpdateLayout();
        RootSurface.UpdateLayout();

        int width = Math.Max(1, (int)Math.Ceiling(RootSurface.ActualWidth));
        int height = Math.Max(1, (int)Math.Ceiling(RootSurface.ActualHeight));

        var drawingVisual = new DrawingVisual();
        using (var dc = drawingVisual.RenderOpen())
        {
            dc.DrawRectangle(FluentBackdrop.GetOpaqueBaseBackground(this), null, new Rect(0, 0, width, height));
            var surfaceBrush = new VisualBrush(RootSurface)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top
            };
            dc.DrawRectangle(surfaceBrush, null, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawingVisual);

        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        using var stream = File.Create(outputPath);
        png.Save(stream);
    }

    void SetBusyState(bool busy)
    {
        NavigationPanel.IsEnabled = !busy;
        SearchBox.IsEnabled = !busy;
        SearchActionBtn.IsEnabled = !busy;
        RimeDirectory.IsEnabled = !busy;
        ScopeSelector.IsEnabled = !busy;
        LoadButton.IsEnabled = !busy;
        PreviewButton.IsEnabled = !busy && activePage is ISettingsPage;
        SaveButton.IsEnabled = !busy && activePage is ISettingsPage;
        DeployButton.IsEnabled = !busy;
        BusyHintText.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    void RebuildNavigationList()
    {
        string query = SearchBox.Text.Trim();
        SearchWatermark.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchActionGlyph.Text = query.Length == 0 ? "\uE721" : "\uE711";

        NavigationPanel.Children.Clear();
        navItems.Clear();

        var filtered = pages.Modules.Where(m =>
            query.Length == 0 ||
            m.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            m.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            m.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            m.Keywords.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        VisibleModuleCount = filtered.Count;
        if (filtered.Count == 0)
        {
            var empty = Elements.Text("未找到匹配的设置项", 12.5, muted: true);
            empty.Margin = new(10, 14, 10, 8);
            NavigationPanel.Children.Add(empty);
            return;
        }

        bool firstGroup = true;
        foreach (string group in SettingsModules.Groups)
        {
            var groupModules = filtered.Where(m => m.Group == group).ToList();
            if (groupModules.Count == 0) continue;

            var groupHeader = new TextBlock
            {
                Text = group,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new(10, firstGroup ? 4 : 12, 8, 4)
            };
            groupHeader.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            NavigationPanel.Children.Add(groupHeader);
            firstGroup = false;

            foreach (var module in groupModules)
            {
                var itemBorder = CreateNavItem(module);
                navItems[module.Id] = itemBorder;
                NavigationPanel.Children.Add(itemBorder);
            }
        }

        UpdateNavigationSelectionVisuals();
    }

    Border CreateNavItem(SettingsModule module)
    {
        var pill = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new(1.5),
            Margin = new(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        pill.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");

        var icon = Elements.Icon(module.Icon, 15);
        icon.Margin = new(0, 0, 10, 0);

        var title = new TextBlock
        {
            Text = module.Name,
            FontSize = 13.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

        var row = new Grid();
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.Children.Add(pill);
        Grid.SetColumn(icon, 1);
        row.Children.Add(icon);
        Grid.SetColumn(title, 2);
        row.Children.Add(title);

        var container = new Border
        {
            CornerRadius = new(6),
            Padding = new(8, 8, 10, 8),
            Margin = new(0, 1, 0, 1),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Child = row,
            Tag = (pill, icon, title)
        };

        container.MouseEnter += (_, _) =>
        {
            if (activeModuleId != module.Id)
                container.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorTertiaryBrush");
        };
        container.MouseLeave += (_, _) =>
        {
            if (activeModuleId != module.Id)
                container.Background = Brushes.Transparent;
        };
        container.MouseLeftButtonUp += (_, _) => SelectModule(module.Id, checkDiscard: true);
        return container;
    }

    void UpdateNavigationSelectionVisuals()
    {
        foreach (var (id, container) in navItems)
        {
            bool selected = id == activeModuleId;
            if (selected)
                container.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            else
                container.Background = Brushes.Transparent;

            if (container.Tag is (Border pill, TextBlock icon, TextBlock title))
            {
                pill.Visibility = selected ? Visibility.Visible : Visibility.Hidden;
                icon.SetResourceReference(TextBlock.ForegroundProperty, selected ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
                title.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
    }

    void SelectModule(string moduleId, bool checkDiscard)
    {
        if (loading) return;
        if (moduleId == activeModuleId && activePage != null) return;
        if (checkDiscard && !CanDiscard()) return;

        activeModuleId = moduleId;
        UpdateNavigationSelectionVisuals();
        BuildPage();
    }

    void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (context == null) return;
        RebuildNavigationList();
    }

    void OnSearchActionClick(object sender, RoutedEventArgs e)
    {
        if (SearchBox.Text.Length > 0)
        {
            SearchBox.Text = "";
            SearchBox.Focus();
        }
        else
        {
            SearchBox.Focus();
        }
    }

    bool CanDiscard()
        => activePage is not ISettingsPage page ||
           !page.IsDirty ||
           MessageBox.Show("有尚未保存的修改。放弃修改并继续？", "尚未保存", MessageBoxButton.OKCancel) == MessageBoxResult.OK;

    void RefreshSaveState()
    {
        if (string.IsNullOrWhiteSpace(context.Root)) return;
        bool inputDirty = activePage is ISettingsPage inputPage && inputPage.HasUnsavedInputEdits;
        bool displayDirty = activePage is ISettingsPage displayPage && displayPage.HasUnsavedDisplayEdits;
        string stateText = context.StatusTracker.FormatSaveState(context.Root, inputDirty, displayDirty);
        SaveState.Text = stateText;

        bool pendingOrDirty = inputDirty || displayDirty || context.StatusTracker.GetInputState(context.Root) == InputDeployState.PendingDeploy;
        SaveStateBadge.SetResourceReference(
            Border.BackgroundProperty,
            pendingOrDirty ? "SystemFillColorCautionBackgroundBrush" : "SystemFillColorSuccessBackgroundBrush");
        SaveState.SetResourceReference(
            TextBlock.ForegroundProperty,
            pendingOrDirty ? "SystemFillColorCautionBrush" : "SystemFillColorSuccessBrush");

        UpdateContextualChrome();
    }

    void UpdateContextualChrome()
    {
        var module = pages.Modules.FirstOrDefault(m => m.Id == activeModuleId);
        if (module != null)
        {
            ScopePanel.Visibility = module.UsesSchemaScope ? Visibility.Visible : Visibility.Collapsed;
        }

        bool editablePage = activePage is ISettingsPage;
        PreviewButton.Visibility = editablePage ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.Visibility = editablePage ? Visibility.Visible : Visibility.Collapsed;
        PreviewButton.IsEnabled = editablePage && !context.IsBusy;
        SaveButton.IsEnabled = editablePage && !context.IsBusy;

        bool pendingDeploy = !string.IsNullOrWhiteSpace(context.Root) &&
                             context.StatusTracker.GetInputState(context.Root) == InputDeployState.PendingDeploy;
        bool hideDeploy = module?.Id is "skins" or "diagnostics" && !pendingDeploy;
        DeployButton.Visibility = hideDeploy ? Visibility.Collapsed : Visibility.Visible;
    }

    void RefreshScopesOnly()
    {
        if (loading) return;
        loading = true;
        try
        {
            var schemas = new RimeSettings(context.Root).Schemas();
            var scopes = schemas.Select(s => new Scope(s.Id, s.Name + " · " + s.Id))
                .Prepend(new Scope(null, "全局默认"))
                .ToList();
            var selected = scopes.FirstOrDefault(s => s.Id == context.Schema) ?? scopes[0];
            ScopeSelector.ItemsSource = scopes;
            ScopeSelector.SelectedItem = selected;
            context.Schema = selected.Id;
        }
        catch { }
        finally { loading = false; }
    }

    void Reload()
    {
        loading = true;
        try
        {
            string rawPath = RimeDirectory.Text.Trim();
            if (string.IsNullOrWhiteSpace(rawPath))
                throw new InvalidDataException("请输入有效的 Rime 用户配置目录。");

            string candidateRoot = RimeProfiles.NormalizeRoot(rawPath);
            if (!Directory.Exists(candidateRoot))
                throw new DirectoryNotFoundException("配置目录不存在：" + candidateRoot);

            var schemas = new RimeSettings(candidateRoot).Schemas();
            var scopes = schemas.Select(s => new Scope(s.Id, s.Name + " · " + s.Id))
                .Prepend(new Scope(null, "全局默认"))
                .ToList();
            var nextScope = scopes.FirstOrDefault(s => s.Id == context.Schema) ?? scopes[0];

            // Atomic commit only after directory and schema parsing succeeded
            context.Root = candidateRoot;
            context.Schema = nextScope.Id;
            RimeDirectory.Text = candidateRoot;
            ScopeSelector.ItemsSource = scopes;
            ScopeSelector.SelectedItem = nextScope;

            if (!pages.Modules.Any(m => m.Id == activeModuleId))
                activeModuleId = pages.Modules[0].Id;

            UpdateNavigationSelectionVisuals();
            BuildPage();
            StatusText.Text = context.PreviewMode ? "独立预览模式 · 不连接日常输入法" : "已载入设置，尚未修改文件。";
        }
        catch (Exception e)
        {
            lastLoadFailed = true;
            StatusText.Text = "载入失败（已保留原工作区状态）：" + e.Message;
        }
        finally
        {
            loading = false;
        }
    }

    void LoadSettings(object sender, RoutedEventArgs e)
    {
        if (CanDiscard()) Reload();
    }

    void ChangeScope(object sender, SelectionChangedEventArgs e)
    {
        if (loading || context == null || ScopeSelector.SelectedItem is not Scope scope) return;
        if (!CanDiscard())
        {
            loading = true;
            ScopeSelector.SelectedItem = ScopeSelector.Items.Cast<Scope>().FirstOrDefault(s => s.Id == context.Schema);
            loading = false;
            return;
        }
        context.Schema = scope.Id;
        BuildPage();
    }

    void BuildPage()
    {
        var module = pages.Modules.FirstOrDefault(m => m.Id == activeModuleId);
        if (module == null) return;

        TitleText.Text = module.Name;
        DescriptionText.Text = module.Description;
        lastLoadFailed = false;
        activePage = null;
        PageHost.Content = null;

        try
        {
            activePage = pages.Create(module.Id);
            PageHost.Content = activePage;
        }
        catch (Exception e)
        {
            lastLoadFailed = true;
            StatusText.Text = "页面未载入：" + e.Message;
            PageHost.Content = Elements.Card(Elements.Text("无法读取设置，请检查配置目录及 YAML 格式。\n" + e.Message, 15));
        }

        UpdateContextualChrome();
        RefreshSaveState();
    }

    async void PreviewChanges(object sender, RoutedEventArgs e) => await context.Run(this, () =>
    {
        if (activePage is ISettingsPage page && page.Preview() is { } plan)
            ChangeReview.Confirm(plan);
        return Task.CompletedTask;
    });

    async void SaveSettings(object sender, RoutedEventArgs e) => await context.Run(this, async () =>
    {
        if (activePage is not ISettingsPage page || page.Preview() is not { } plan || !ChangeReview.Confirm(plan))
            return;
        string backup = await Task.Run(() => plan.Save(context.Root));
        page.Saved();
        context.MarkSaved();
        if (activeModuleId == "schemas") context.NotifySchemasChanged();
        BuildPage();
        StatusText.Text = "配置已保存待部署。备份：" + backup;
    });

    async void Deploy(object sender, RoutedEventArgs e) => await context.Run(this, async () =>
    {
        if (activePage is ISettingsPage page && page.HasUnsavedInputEdits)
            throw new InvalidOperationException("请先保存当前输入设置修改，再部署应用。");
        if (activePage is ISettingsPage displayPage && displayPage.HasUnsavedDisplayEdits)
            throw new InvalidOperationException("当前页面有未保存的候选显示修改；请先保存或还原后再部署。");
        await context.InstalledRunner().RunAsync("deploy", context.OperationToken);
        context.MarkDeployed();
        StatusText.Text = "输入配置已由官方部署器应用。";
    });
}
