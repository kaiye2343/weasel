using System.IO;
using System.Windows;
using System.Windows.Controls;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;
public sealed class DiagnosticsPage : UserControl
{
    public DiagnosticsPage(ManagerContext context)
    {
        var body = new StackPanel();
        body.Children.Add(Elements.Text("问题1与运行健康：先保存现场，再恢复", 22));
        body.Children.Add(Elements.Text("采集实际方案、部署编译状态、进程提权/完整性级别、句柄物理路径、活动运行日志尾部与配置哈希。此操作不会重启服务，也不记录任何按键码或候选正文。", 14, true));

        var redactBox = new CheckBox { Content = "导出时脱敏个人用户名与目录路径", IsChecked = true, Margin = new(0, 4, 0, 12) };
        body.Children.Add(redactBox);

        var actions = new WrapPanel { Margin = new(0, 0, 0, 12) };
        var saveBtn = Elements.Button("保存诊断资料", async () => await context.Run(this, async () =>
        {
            bool runtime = false;
            string? runtimeNote = null;
            if (!context.PreviewMode)
            {
                try { await context.InstalledRunner().RunAsync("diagnostics"); runtime = true; }
                catch (Exception ex) when (ex is IOException) { runtimeNote = ex.Message; }
            }
            bool redact = redactBox.IsChecked == true;
            string directory = await Task.Run(() => RimeSnapshots.CollectDiagnostics(context.Root, context.Skins.Root, runtime, redact));
            context.Report(runtimeNote == null
                ? "现场已保存；未重启服务：" + directory
                : $"现场已保存（实时服务快照未连通：{runtimeNote}）：{directory}");
        }), true);
        saveBtn.Margin = new(0, 0, 10, 8);
        actions.Children.Add(saveBtn);

        var sampleBtn = Elements.Button("开启 30 秒无正文性能采样", async () => await context.Run(this, async () =>
        {
            await context.InstalledRunner().RunAsync("performance-start");
            context.Report("已开启 30 秒有界性能采样（仅统计阶段耗时与重绘计数，零输入正文）；复现卡顿后点击“完成性能采样”或直接保存诊断资料。");
            _ = AutoFinishSampleAsync(context);
        }));
        sampleBtn.Margin = new(0, 0, 10, 8);
        actions.Children.Add(sampleBtn);

        var finishBtn = Elements.Button("完成性能采样", async () => await context.Run(this, async () =>
        {
            await context.InstalledRunner().RunAsync("performance-finish");
            context.Report("性能采样已归档至诊断缓存目录，点击“保存诊断资料”即可一并导出。");
        }));
        finishBtn.Margin = new(0, 0, 10, 8);
        actions.Children.Add(finishBtn);

        body.Children.Add(actions);

        var health = RimeSnapshots.InspectBuildHealth(context.Root);
        string healthSummary = health.InspectionError != null
            ? "配置审阅提示：" + health.InspectionError
            : $"编译健康检查：build/default.yaml={(health.DefaultBuildExists ? "已生成" : "缺失")} · build/weasel.yaml={(health.WeaselBuildExists ? "已生成" : "缺失")} · 待重新部署={(health.StaleDeployDetected ? "是" : "否")} · 缺失方案产物={health.MissingSchemas.Count}";
        body.Children.Add(Elements.Text(healthSummary, 13, true));
        body.Children.Add(Elements.Text("尚未确认“问题1”的根因；不把安装方式或可视化面板当成已证实的原因。", 13, true));
        Content = Elements.Card(body);
    }

    static async Task AutoFinishSampleAsync(ManagerContext context)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30.5));
            await context.InstalledRunner().RunAsync("performance-finish");
        }
        catch { }
    }
}
