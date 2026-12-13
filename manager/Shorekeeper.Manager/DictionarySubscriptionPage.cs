using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public sealed class DictionarySubscriptionPage : UserControl
{
    readonly ManagerContext context;
    readonly DictionarySubscriptions library;
    readonly string? schema;
    readonly StackPanel installed = new();
    readonly TextBox id = Elements.Editor(), name = Elements.Editor(), url = Elements.Editor();

    sealed record RevisionChoice(string Hash, string Label);

    public DictionarySubscriptionPage(ManagerContext context)
    {
        this.context = context;
        library = new(context.Root);
        schema = context.Schema;

        var panel = new StackPanel();
        panel.Children.Add(Elements.SectionHeader(
            "扩展词库按需下载与方案挂载",
            "三步生效：① 下方下载词库（仅保存到本地缓存） → ② 在词库卡片上点“启用到具体方案” → ③ 点底部“部署应用”。仅下载时发起 HTTPS 请求，不上传任何输入内容。"));

        var guideExpander = new SettingExpander(
            title: "词库使用说明（如何开启萌娘百科 / 与“词库与模型”的区别）",
            subtitle: "展开查看：带声调与无声调如何选、扩展词包挂载到哪儿、以及与静态词库的区别。",
            icon: "\uE946",
            initiallyExpanded: false);
        guideExpander.BodyPanel.Children.Add(Elements.Text(
            "1. 本页 vs“词库与模型”：本页管理萌娘百科、游戏与动漫等在线扩展词包（通过 translator/packs 挂载到各方案，支持一键启用/停用与版本回退）；“词库与模型”管理 .gram 语法模型及把本地 TSV 词条合并进静态词库。\n" +
            "2. 万象方案请选“萌娘百科 · 带声调”（moe），普通无声调拼音方案请选“萌娘百科 · 无声调”（moe_plain）；如有极少数生僻音节不兼容，点击启用时会弹窗询问是否跳过这些词条。\n" +
            "3. 挂载生效步骤：直接在下方已下载词库卡片上点“启用到 wanxiang_daily / wanxiang_work”（也可先在顶部切换方案），预览确认保存后，点击窗口底部“部署应用”即可在打字时生效。",
            12.5,
            muted: true));
        panel.Children.Add(guideExpander);

        bool hasExisting = library.List().Count > 0;
        var addExpander = new SettingExpander(
            title: "添加或导入扩展词库",
            subtitle: "可选择预设游戏／动漫词库目录，或填写自定义 HTTPS .dict.yaml 直链／导入本地静态词库。",
            icon: "\uE896",
            headerAccessory: Elements.Badge("HTTPS / 本地 .dict.yaml", BadgeTone.Accent),
            initiallyExpanded: !hasExisting);

        var sources = new ComboBox
        {
            ItemsSource = DictionarySubscriptions.Catalog.Append(new("", "自定义来源／本地词库", "", "填写名称、标识和 HTTPS 直链；本地词库可留空更新地址。")),
            DisplayMemberPath = "Name",
            Margin = new(0, 0, 0, 8)
        };
        var help = Elements.Text("只接受纯文本静态 .dict.yaml 词库，不执行任何脚本或可执行程序。", 12, muted: true);
        sources.SelectionChanged += (_, _) =>
        {
            if (sources.SelectedItem is not DictionarySource source) return;
            id.Text = source.Id;
            name.Text = source.Id.Length == 0 ? "" : source.Name;
            url.Text = source.Url;
            help.Text = source.Description;
        };

        addExpander.BodyPanel.Children.Add(Elements.Text("预设或自定义来源", 12, muted: true, semiBold: true));
        addExpander.BodyPanel.Children.Add(sources);
        addExpander.BodyPanel.Children.Add(help);

        var fieldsGrid = new Grid { Margin = new(0, 4, 0, 8) };
        fieldsGrid.ColumnDefinitions.Add(new() { Width = new(200) });
        fieldsGrid.ColumnDefinitions.Add(new() { Width = new(12) });
        fieldsGrid.ColumnDefinitions.Add(new() { Width = new(240) });
        fieldsGrid.ColumnDefinitions.Add(new() { Width = new(12) });
        fieldsGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });

        var idCol = new StackPanel();
        idCol.Children.Add(Elements.Text("词库标识（首次确定后固定）", 12, muted: true));
        idCol.Children.Add(id);
        fieldsGrid.Children.Add(idCol);

        var nameCol = new StackPanel();
        nameCol.Children.Add(Elements.Text("显示名称", 12, muted: true));
        nameCol.Children.Add(name);
        Grid.SetColumn(nameCol, 2);
        fieldsGrid.Children.Add(nameCol);

        var urlCol = new StackPanel();
        urlCol.Children.Add(Elements.Text("HTTPS 更新地址（本地可留空）", 12, muted: true));
        urlCol.Children.Add(url);
        Grid.SetColumn(urlCol, 4);
        fieldsGrid.Children.Add(urlCol);

        addExpander.BodyPanel.Children.Add(fieldsGrid);

        var addButtons = new WrapPanel { Margin = new(0, 4, 0, 4) };
        addButtons.Children.Add(Elements.Button("下载并添加订阅", async () => await context.Run(this, async () =>
        {
            await Download(id.Text.Trim(), name.Text.Trim(), url.Text.Trim());
        }), accent: true, icon: "\uE896"));

        addButtons.Children.Add(Elements.Button("导入本地 .dict.yaml", async () =>
        {
            var dialog = new OpenFileDialog { Filter = "Rime 静态词库|*.dict.yaml" };
            if (dialog.ShowDialog() != true) return;
            string key = id.Text.Trim(), title = name.Text.Trim(), address = url.Text.Trim();
            await context.Run(this, async () =>
            {
                if (new FileInfo(dialog.FileName).Length > DictionarySubscriptions.MaxBytes)
                    throw new InvalidDataException("词库超过 16 MiB。");
                var plan = await Task.Run(() => library.PreviewImport(key, title, address, File.ReadAllBytes(dialog.FileName)));
                await Save(plan, "确认来源、版本和文件后，备份并导入");
            });
        }, icon: "\uE8F1"));
        addExpander.BodyPanel.Children.Add(addButtons);
        addExpander.BodyPanel.Children.Add(Elements.Text("预设目录参考：github.com/suiginko/moetype。不同词条音节兼容度会在挂载前自动按方案字表核验，绝不瞎猜读音。", 11.5, muted: true));
        panel.Children.Add(addExpander);

        string scopeDesc = schema == null
            ? "当前作用范围：全局默认（可直接在下方词库卡片上按方案一键启用或停用，无需切换顶部范围）"
            : $"当前挂载目标方案：{schema}（工作／日常场景独立挂载，通过 translator/packs 注入，不污染基础词库）";
        panel.Children.Add(Elements.SectionHeader("已下载的扩展词库", scopeDesc));
        panel.Children.Add(installed);

        Content = Elements.Scroll(panel);
        sources.SelectedIndex = 0;
        Reload();
    }

    async Task Download(string key, string title, string address)
    {
        DictionarySubscriptions.ValidateUrl(address);
        context.Report("正在下载并校验词库，尚未修改方案…");
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(90) };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, context.OperationToken);
        byte[] bytes = await DictionarySubscriptions.Download(client, address, linked.Token);
        var plan = await Task.Run(() => library.PreviewImport(key, title, address, bytes));
        await Save(plan, "确认来源、版本和文件后，备份并保存更新");
    }

    async Task Save(ConfigurationPlan plan, string action)
    {
        if (plan.Changes.Count == 0)
        {
            context.Report("内容没有变化，无需保存或部署。");
            return;
        }
        if (!ChangeReview.Confirm(plan, action, 3000))
        {
            context.Report("已取消，原词库和配置保持不变。");
            return;
        }
        string backup = await Task.Run(() => plan.Save(library.Root));
        if (plan.Changes.Any(c => !RimeProfiles.IsSubPathOf(library.Library, c.Path)))
            context.MarkSaved();
        Reload();
        context.Report("词库操作已保存；如更改了已启用词库或挂载状态，请点击底部“部署应用”。备份：" + backup);
    }

    async Task ToggleOnSchema(DictionarySubscription subscription, string targetSchema, bool currentlyEnabled)
    {
        context.Report($"正在检查词库与 {targetSchema} 的编码兼容性与方案补丁…");
        if (!currentlyEnabled)
        {
            var report = await Task.Run(() => library.AnalyzeCompatibility(subscription.Id, targetSchema));
            if (!report.IsFullyCompatible && report.CanSkipIncompatible)
            {
                string samples = string.Join("\n", report.Samples.Take(5).Select(s => $"· {s.Word}（{s.Code}；缺失：{string.Join("、", s.MissingSyllables)}）"));
                var choice = MessageBox.Show(
                    $"检测到 {report.IncompatibleEntries:N0} / {report.TotalEntries:N0} 条词条包含方案 {targetSchema} 字表未收录的 {report.MissingSyllables.Count} 种音节（兼容词条 {report.CompatibleEntries:N0} 条）。\n\n示例：\n{samples}\n\n是否跳过这 {report.IncompatibleEntries:N0} 条不兼容词条并进入 Diff 预览？（原始下载缓存保持不变，不会自动猜测读音。）",
                    "词库编码兼容性审阅",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (choice != MessageBoxResult.Yes)
                {
                    context.Report("已取消启用，原词库与方案配置保持不变。");
                    return;
                }
                var filteredPlan = await Task.Run(() => library.PreviewEnable(subscription.Id, targetSchema, true, allowSkipIncompatible: true));
                await Save(filteredPlan, $"备份并保存挂载到 {targetSchema}（已跳过 {report.IncompatibleEntries:N0} 条不兼容词条，稍后部署）");
                return;
            }
        }
        var plan = await Task.Run(() => library.PreviewEnable(subscription.Id, targetSchema, !currentlyEnabled));
        await Save(plan, currentlyEnabled ? $"备份并保存从 {targetSchema} 停用（稍后部署）" : $"备份并保存挂载到 {targetSchema}（稍后部署）");
    }

    void Reload()
    {
        installed.Children.Clear();
        var subscriptions = library.List();
        if (subscriptions.Count == 0)
        {
            installed.Children.Add(new SettingRow(
                title: "尚未下载或导入扩展词库",
                subtitle: "在上方展开“添加或导入扩展词库”，下载后将自动对目标方案做音节兼容性审阅。",
                control: Elements.Badge("空列表", BadgeTone.Neutral),
                icon: "\uE896"));
            return;
        }

        IReadOnlyList<SchemaInfo> enabledTargetSchemas = [];
        if (schema == null)
        {
            try
            {
                enabledTargetSchemas = new RimeSettings(context.Root)
                    .Schemas()
                    .Where(s => s.Enabled && !LongSentenceOptimization.IsHelperSchema(s.Id))
                    .ToList();
            }
            catch { }
        }

        foreach (var subscription in subscriptions)
        {
            var revision = subscription.Revisions.First(r => r.Hash == subscription.CurrentHash);
            var scopes = library.EnabledSchemas(subscription.Id);
            bool enabledOnCurrent = library.IsEnabled(subscription.Id, schema);

            var cardStack = new StackPanel();
            var topGrid = new Grid { Margin = new(0, 0, 0, 8) };
            topGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

            var titleWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            var subTitle = Elements.Text(subscription.Name, 16, muted: false, semiBold: true);
            subTitle.Margin = new(0, 0, 10, 0);
            titleWrap.Children.Add(subTitle);
            titleWrap.Children.Add(Elements.Badge(
                enabledOnCurrent ? $"已挂载至 {schema}" : (scopes.Count == 0 ? "未启用" : $"已挂载 {scopes.Count} 个方案"),
                enabledOnCurrent ? BadgeTone.Success : (scopes.Count > 0 ? BadgeTone.Accent : BadgeTone.Neutral)));
            topGrid.Children.Add(titleWrap);

            var entryBadge = Elements.Badge($"{revision.Entries:N0} 词条 · v{revision.Version}", BadgeTone.Neutral);
            Grid.SetColumn(entryBadge, 1);
            topGrid.Children.Add(entryBadge);
            cardStack.Children.Add(topGrid);

            cardStack.Children.Add(Elements.Text(
                $"更新时间：{revision.DownloadedAt.ToLocalTime():yyyy-MM-dd HH:mm}  ·  已挂载方案：{(scopes.Count == 0 ? "无" : string.Join("、", scopes))}\n" +
                $"来源：{(subscription.Url.Length == 0 ? "本地导入" : subscription.Url)}  ·  SHA256：{revision.Hash[..16]}…",
                12,
                muted: true));

            var actions = new WrapPanel { Margin = new(0, 2, 0, 8) };
            if (schema != null)
            {
                string target = schema;
                var toggle = Elements.Button(
                    enabledOnCurrent ? $"从 {target} 停用" : $"启用到 {target}",
                    async () => await context.Run(this, () => ToggleOnSchema(subscription, target, enabledOnCurrent)),
                    accent: !enabledOnCurrent,
                    icon: enabledOnCurrent ? "\uE711" : "\uE73E");
                actions.Children.Add(toggle);
            }
            else if (enabledTargetSchemas.Count > 0)
            {
                foreach (var targetInfo in enabledTargetSchemas)
                {
                    string target = targetInfo.Id;
                    bool isMounted = library.IsEnabled(subscription.Id, target);
                    string label = string.IsNullOrWhiteSpace(targetInfo.Name) ? target : targetInfo.Name;
                    var btn = Elements.Button(
                        isMounted ? $"停用 · {label}" : $"启用到 · {label}",
                        async () => await context.Run(this, () => ToggleOnSchema(subscription, target, isMounted)),
                        accent: !isMounted,
                        icon: isMounted ? "\uE711" : "\uE73E");
                    actions.Children.Add(btn);
                }
            }
            else
            {
                var disabledToggle = Elements.Button("请先在“输入方案”启用目标方案", () => { }, icon: "\uE73E");
                disabledToggle.IsEnabled = false;
                actions.Children.Add(disabledToggle);
            }

            var update = Elements.Button("检查更新", async () => await context.Run(this, () => Download(subscription.Id, subscription.Name, subscription.Url)), icon: "\uE72C");
            update.IsEnabled = subscription.Url.Length != 0;
            actions.Children.Add(update);

            actions.Children.Add(Elements.Button("导出词库", async () => await context.Run(this, () =>
            {
                var dialog = new SaveFileDialog { Filter = "Rime 静态词库|*.dict.yaml", FileName = subscription.DictionaryName + ".dict.yaml" };
                if (dialog.ShowDialog() == true)
                {
                    library.Export(subscription.Id, dialog.FileName);
                    context.Report("词库已导出：" + dialog.FileName);
                }
                return Task.CompletedTask;
            }), icon: "\uE896"));

            actions.Children.Add(Elements.Button("移除订阅", async () => await context.Run(this, async () =>
            {
                var plan = await Task.Run(() => library.PreviewRemove(subscription.Id));
                await Save(plan, "备份并移除订阅（历史缓存与个人词库保留）");
            }), icon: "\uE74D"));
            cardStack.Children.Add(actions);

            // Version history rollback row
            var rollbackRow = new Grid { Margin = new(0, 4, 0, 0) };
            rollbackRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            rollbackRow.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            rollbackRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

            var historyLabel = Elements.Text("历史版本：", 12, muted: true);
            historyLabel.Margin = new(0, 0, 10, 0);
            historyLabel.VerticalAlignment = VerticalAlignment.Center;
            rollbackRow.Children.Add(historyLabel);

            var history = new ComboBox
            {
                ItemsSource = subscription.Revisions
                    .Select(r => new RevisionChoice(r.Hash, $"v{r.Version} · {r.DownloadedAt.ToLocalTime():yyyy-MM-dd HH:mm} · {r.Hash[..10]}"))
                    .ToList(),
                DisplayMemberPath = "Label",
                SelectedValuePath = "Hash",
                SelectedValue = revision.Hash,
                Margin = new(0, 0, 10, 0)
            };
            Grid.SetColumn(history, 1);
            rollbackRow.Children.Add(history);

            var switchVerBtn = Elements.Button("切换版本", async () => await context.Run(this, async () =>
            {
                if (history.SelectedValue is not string hash) throw new InvalidOperationException("请选择目标版本。");
                var plan = await Task.Run(() => library.PreviewRollback(subscription.Id, hash));
                await Save(plan, "备份并切换到所选词库版本（稍后部署）");
            }), icon: "\uE777");
            switchVerBtn.Margin = new(0);
            Grid.SetColumn(switchVerBtn, 2);
            rollbackRow.Children.Add(switchVerBtn);

            cardStack.Children.Add(rollbackRow);
            installed.Children.Add(Elements.Card(cardStack));
        }
    }
}
