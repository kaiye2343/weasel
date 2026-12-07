using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public sealed class DiagnosticsPage : UserControl
{
    readonly ManagerContext context;
    readonly Border serverCardHost = new() { Margin = new(0, 0, 8, 0) };
    readonly Border buildCardHost = new() { Margin = new(4, 0, 4, 0) };
    readonly Border sampleCardHost = new() { Margin = new(8, 0, 0, 0) };
    readonly StackPanel healthDetailsHost = new();
    readonly TextBlock sampleCountdownText;
    readonly DispatcherTimer countdownTimer;
    DateTime? samplingDeadlineUtc;

    public DiagnosticsPage(ManagerContext context)
    {
        this.context = context;
        sampleCountdownText = Elements.Text("未开启采样（日常零额外开销）", 12, muted: true);
        sampleCountdownText.Margin = new(0);

        countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        countdownTimer.Tick += async (_, _) => await OnSamplingTickAsync();
        Unloaded += (_, _) => countdownTimer.Stop();

        var panel = new StackPanel();

        // Top 3 Status Indicator Cards
        var headerRow = new Grid { Margin = new(2, 4, 0, 10) };
        headerRow.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var sectionTitle = Elements.Text("运行健康总览", 15, muted: false, semiBold: true);
        sectionTitle.Margin = new(0);
        sectionTitle.VerticalAlignment = VerticalAlignment.Center;
        headerRow.Children.Add(sectionTitle);

        var refreshBtn = Elements.Button("刷新状态", RefreshStatusCards, icon: "\uE72C");
        refreshBtn.Margin = new(0);
        Grid.SetColumn(refreshBtn, 1);
        headerRow.Children.Add(refreshBtn);
        panel.Children.Add(headerRow);

        var topGrid = new UniformGrid { Columns = 3, Margin = new(0, 0, 0, 12) };
        topGrid.Children.Add(serverCardHost);
        topGrid.Children.Add(buildCardHost);
        topGrid.Children.Add(sampleCardHost);
        panel.Children.Add(topGrid);

        // Primary Diagnostics Actions
        panel.Children.Add(Elements.SectionHeader(
            "问题1与现场采集：先保存现场，再恢复",
            "采集编译状态、进程提权/完整性、物理路径、活动运行日志尾部（上限 2 MiB）与配置哈希。不重启服务，不记录任何按键码或候选正文。"));

        var redactToggle = Elements.Toggle(true);
        panel.Children.Add(new SettingRow(
            title: "导出时脱敏个人用户名与目录路径",
            subtitle: "将 JSON 与日志中的用户配置目录、皮肤缓存目录与系统用户名替换为标准占位符，便于安全提交问题单。",
            control: redactToggle,
            icon: "\uE72E"));

        var exportActions = new WrapPanel();
        var exportBtn = Elements.Button("一键导出诊断包", async () => await context.Run(this, async () =>
        {
            bool runtime = false;
            string? runtimeNote = null;
            if (!context.PreviewMode)
            {
                try
                {
                    await context.InstalledRunner().RunAsync("diagnostics", context.OperationToken);
                    runtime = true;
                }
                catch (IOException ex)
                {
                    runtimeNote = ex.Message;
                }
            }
            bool redact = redactToggle.IsChecked == true;
            string directory = await Task.Run(() => RimeSnapshots.CollectDiagnostics(context.Root, context.Skins.Root, runtime, redact));
            RefreshStatusCards();
            context.Report(runtimeNote == null
                ? "诊断现场已保存（未重启服务）：" + directory
                : $"诊断现场已保存（实时服务快照未连通：{runtimeNote}）：{directory}");
        }), accent: true, icon: "\uE9D9");
        exportBtn.Margin = new(0, 0, 8, 0);
        exportActions.Children.Add(exportBtn);

        var openDiagDirBtn = Elements.Button("打开诊断目录", () =>
        {
            string diagDir = Path.Combine(context.Skins.Root, "diagnostics");
            Directory.CreateDirectory(diagDir);
            try { ManagerContext.OpenDirectory(diagDir); }
            catch (Exception ex) { context.Report(ex.Message); }
        }, icon: "\uE8B7");
        openDiagDirBtn.Margin = new(0);
        exportActions.Children.Add(openDiagDirBtn);

        panel.Children.Add(new SettingRow(
            title: "保存完整诊断资料包",
            subtitle: "遇到方案退回全拼、繁体竖排或无法选词（“问题1”）时，请先执行此项保存现场，再执行部署或恢复。",
            control: exportActions,
            icon: "\uE9D9"));

        // C1c Bounded 30s Performance Sampling
        var sampleActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var startSampleBtn = Elements.Button("开启 30 秒采样", async () => await context.Run(this, async () =>
        {
            await context.InstalledRunner().RunAsync("performance-start", context.OperationToken);
            samplingDeadlineUtc = DateTime.UtcNow.AddSeconds(30);
            countdownTimer.Start();
            UpdateCountdownLabel();
            context.Report("已开启 30 秒有界性能采样（仅统计阶段耗时与重绘计数，零输入正文）；复现卡顿后点击“完成采样”或等待自动归档。");
        }), icon: "\uE9D9");
        startSampleBtn.Margin = new(0, 0, 8, 0);

        var finishSampleBtn = Elements.Button("完成采样并归档", async () => await context.Run(this, async () =>
        {
            countdownTimer.Stop();
            samplingDeadlineUtc = null;
            await context.InstalledRunner().RunAsync("performance-finish", context.OperationToken);
            UpdateCountdownLabel();
            RefreshStatusCards();
            context.Report("性能采样已归档至缓存目录，点击“一键导出诊断包”即可一并打包。");
        }), icon: "\uE73E");
        finishSampleBtn.Margin = new(0);

        sampleActions.Children.Add(startSampleBtn);
        sampleActions.Children.Add(finishSampleBtn);

        var sampleStatusRow = new StackPanel();
        sampleStatusRow.Children.Add(sampleActions);
        sampleCountdownText.Margin = new(2, 6, 0, 0);
        sampleCountdownText.HorizontalAlignment = HorizontalAlignment.Right;
        sampleStatusRow.Children.Add(sampleCountdownText);

        panel.Children.Add(new SettingRow(
            title: "30 秒无正文性能采样 (C1c)",
            subtitle: "采集切入输入法与长句增宽阶段耗时分位数及图层提交计数，不含任何输入字符或词条，到期自动停止。",
            control: sampleStatusRow,
            icon: "\uE945"));

        // Collapsible Details Expanders
        var buildExpander = new SettingExpander(
            title: "编译产物与物理路径核查明细",
            subtitle: "展开查看 build/default.yaml、build/weasel.yaml、方案棱镜产物及符号链接解析路径。",
            icon: "\uE8FD",
            initiallyExpanded: false);
        buildExpander.BodyPanel.Children.Add(healthDetailsHost);
        panel.Children.Add(buildExpander);

        var guideExpander = new SettingExpander(
            title: "“问题1”排查规范与隐私边界说明",
            subtitle: "了解诊断包采集清单及只读保护约定。",
            icon: "\uE946",
            initiallyExpanded: false);
        guideExpander.BodyPanel.Children.Add(Elements.Text(
            "1. 诊断包仅包含：processes.json（服务 PID、提权与完整性）、paths.json（逻辑与物理路径）、build-health.json（编译健康报告）、config-hashes.json（关键 YAML 哈希与副本）、active Rime 日志尾部及渲染状态计数。\n" +
            "2. 严格不采集：任何按键扫描码、拼音编码串、候选词正文或 .userdb 用户动态词频库。\n" +
            "3. 尚未确认“问题1”的单一根因前，不把安装方式或设置面板假定为已证实原因；请结合导出的诊断包交由维护者核对。",
            12.5,
            muted: true));
        panel.Children.Add(guideExpander);

        RefreshStatusCards();
        Content = Elements.Scroll(panel);
    }

    void UpdateCountdownLabel()
    {
        if (samplingDeadlineUtc is not DateTime deadline)
        {
            sampleCountdownText.Text = "未开启采样（日常零额外开销）";
            return;
        }
        int remaining = Math.Max(0, (int)Math.Ceiling((deadline - DateTime.UtcNow).TotalSeconds));
        sampleCountdownText.Text = $"采样进行中 · 剩余 {remaining} 秒";
    }

    async Task OnSamplingTickAsync()
    {
        if (samplingDeadlineUtc is not DateTime deadline)
        {
            countdownTimer.Stop();
            return;
        }
        if (DateTime.UtcNow < deadline)
        {
            UpdateCountdownLabel();
            return;
        }

        countdownTimer.Stop();
        samplingDeadlineUtc = null;
        UpdateCountdownLabel();
        if (context.PreviewMode) return;
        try
        {
            await context.InstalledRunner().RunAsync("performance-finish");
            RefreshStatusCards();
            context.Report("30 秒性能采样已自动完成归档，点击“一键导出诊断包”即可包含该样本。");
        }
        catch { }
    }

    void RefreshStatusCards()
    {
        // Card 1: WeaselServer process & elevation/integrity
        if (context.PreviewMode)
        {
            serverCardHost.Child = BuildStatusIndicatorCard(
                "算法服务进程",
                "\uE7F4",
                "独立预览模式",
                BadgeTone.Accent,
                "隔离目录运行，不连接或干扰本机日常 WeaselServer。");
        }
        else
        {
            var servers = Process.GetProcessesByName("WeaselServer");
            try
            {
                if (servers.Length == 0)
                {
                    serverCardHost.Child = BuildStatusIndicatorCard(
                        "算法服务进程",
                        "\uE7F4",
                        "未运行",
                        BadgeTone.Caution,
                        "当前未检测到 WeaselServer.exe，切入输入法时将按需启动。");
                }
                else
                {
                    int pid = servers[0].Id;
                    var (isElevated, integrity) = SkinDiagnostics.QueryProcessSecurity(pid);
                    bool warnElevated = isElevated == true;
                    string elevLabel = isElevated switch { true => "已提权（注意权限隔离）", false => "标准未提权", _ => "未知" };
                    serverCardHost.Child = BuildStatusIndicatorCard(
                        "算法服务进程",
                        "\uE7F4",
                        $"运行中 · PID {pid}",
                        warnElevated ? BadgeTone.Caution : BadgeTone.Success,
                        $"提权：{elevLabel}\n完整性：{integrity}");
                }
            }
            finally
            {
                foreach (var proc in servers) proc.Dispose();
            }
        }

        // Card 2: Build Health
        var health = RimeSnapshots.InspectBuildHealth(context.Root);
        BadgeTone healthTone;
        string healthBadge;
        string healthDetail;
        if (health.InspectionError != null)
        {
            healthTone = BadgeTone.Critical;
            healthBadge = "配置解析异常";
            healthDetail = health.InspectionError;
        }
        else if (health.MissingSchemas.Count > 0 || health.MissingPrisms.Count > 0)
        {
            healthTone = BadgeTone.Critical;
            healthBadge = $"缺失产物 ({Math.Max(health.MissingSchemas.Count, health.MissingPrisms.Count)})";
            healthDetail = $"启用方案 {health.EnabledSchemas.Count} 个，其中 {health.MissingSchemas.Count} 个缺编译方案、{health.MissingPrisms.Count} 个缺棱镜。";
        }
        else if (!health.DefaultBuildExists || !health.WeaselBuildExists || health.StaleDeployDetected)
        {
            healthTone = BadgeTone.Caution;
            healthBadge = "待重新部署";
            healthDetail = $"build/default={(health.DefaultBuildExists ? "有" : "缺")} · build/weasel={(health.WeaselBuildExists ? "有" : "缺")} · 补丁较新={(health.StaleDeployDetected ? "是" : "否")}";
        }
        else
        {
            healthTone = BadgeTone.Success;
            healthBadge = "编译产物健康";
            healthDetail = $"已启用 {health.EnabledSchemas.Count} 个方案，build 产物与补丁时间戳一致。";
        }
        buildCardHost.Child = BuildStatusIndicatorCard("部署与编译健康", "\uE8FD", healthBadge, healthTone, healthDetail);

        // Card 3: Diagnostics & C1c cache
        string diagRoot = Path.Combine(context.Skins.Root, "diagnostics");
        int bundleCount = Directory.Exists(diagRoot) ? Directory.GetDirectories(diagRoot).Length : 0;
        string perfFile = Path.Combine(context.Skins.Root, "performance-sample.json");
        bool hasPerf = File.Exists(perfFile);
        string perfInfo = hasPerf
            ? $"最近采样：{File.GetLastWriteTime(perfFile):MM-dd HH:mm:ss}"
            : "尚无待打包的 C1c 采样文件";
        sampleCardHost.Child = BuildStatusIndicatorCard(
            "现场与性能缓存",
            "\uE9D9",
            hasPerf ? "含性能采样" : "零正文就绪",
            hasPerf ? BadgeTone.Accent : BadgeTone.Success,
            $"历史诊断包：{bundleCount} 份\n{perfInfo}");

        // Populate detailed build & path expander
        healthDetailsHost.Children.Clear();
        string? physicalRoot = SkinDiagnostics.ResolveFinalPath(context.Root);
        string? physicalSkin = SkinDiagnostics.ResolveFinalPath(context.Skins.Root);
        healthDetailsHost.Children.Add(Elements.Text(
            $"Rime 配置目录：{context.Root}" +
            (physicalRoot != null && !physicalRoot.Equals(context.Root, StringComparison.OrdinalIgnoreCase) ? $"（物理路径：{physicalRoot}）" : "") + "\n" +
            $"外观与诊断目录：{context.Skins.Root}" +
            (physicalSkin != null && !physicalSkin.Equals(context.Skins.Root, StringComparison.OrdinalIgnoreCase) ? $"（物理路径：{physicalSkin}）" : "") + "\n" +
            $"build/default.yaml：{(health.DefaultBuildExists ? "已生成" : "缺失")}  ·  build/weasel.yaml：{(health.WeaselBuildExists ? "已生成" : "缺失")}  ·  待重新部署：{(health.StaleDeployDetected ? "是" : "否")}\n" +
            $"启用方案列表：{(health.EnabledSchemas.Count == 0 ? "无" : string.Join("、", health.EnabledSchemas))}\n" +
            $"缺失编译方案：{(health.MissingSchemas.Count == 0 ? "无" : string.Join("、", health.MissingSchemas))}\n" +
            $"缺失 Prism 棱镜：{(health.MissingPrisms.Count == 0 ? "无" : string.Join("、", health.MissingPrisms))}",
            12.5,
            muted: true));
    }

    static Border BuildStatusIndicatorCard(string title, string icon, string badgeText, BadgeTone tone, string detail)
    {
        var stack = new StackPanel();
        var topRow = new Grid { Margin = new(0, 0, 0, 10) };
        topRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });

        var glyph = Elements.Icon(icon, 16, "AccentTextFillColorPrimaryBrush");
        glyph.Margin = new(0, 0, 8, 0);
        topRow.Children.Add(glyph);

        var heading = Elements.Text(title, 13.5, muted: false, semiBold: true);
        heading.Margin = new(0);
        heading.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(heading, 1);
        topRow.Children.Add(heading);
        stack.Children.Add(topRow);

        var badge = Elements.Badge(badgeText, tone);
        badge.Margin = new(0, 0, 0, 8);
        stack.Children.Add(badge);

        var desc = Elements.Text(detail, 12, muted: true);
        desc.Margin = new(0);
        stack.Children.Add(desc);

        var card = Elements.Card(stack, new Thickness(16, 14, 16, 14));
        card.Margin = new(0);
        return card;
    }
}
