using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public sealed class ScenePage : UserControl
{
    public ScenePage(ManagerContext context)
    {
        var panel = new StackPanel();
        panel.Children.Add(Elements.SectionHeader(
            "独立学习场景管理",
            "工作与日常共用万象基础词库，分别保存动态词频、自动造词和专属快捷短语。创建或修改后点击底部“部署应用”即可在方案菜单切换。"));

        List<string> LoadSceneIds()
            => new RimeSettings(context.Root).Schemas()
                .Where(s => s.Id.StartsWith("wanxiang_", StringComparison.Ordinal))
                .Select(s => s.Id[9..])
                .ToList();

        var ids = LoadSceneIds();
        var current = new ComboBox
        {
            ItemsSource = ids,
            SelectedIndex = ids.Count > 0 ? 0 : -1,
            MinWidth = 200
        };

        var newScenePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var newIdBox = Elements.Editor("work");
        newIdBox.Width = 140;
        newIdBox.Margin = new(0, 0, 8, 0);
        newIdBox.ToolTip = "仅限小写字母开头，含小写字母、数字或下划线";

        var createBtn = Elements.Button("预览并创建场景", async () => await context.Run(this, async () =>
        {
            string value = newIdBox.Text.Trim();
            var profiles = new RimeProfiles(context.Root);
            var plan = await Task.Run(() => profiles.PreviewCreate(value));
            if (!ChangeReview.Confirm(plan, $"确认备份并创建场景 wanxiang_{value}", 4000)) return;

            string backup = await Task.Run(() => plan.Save(context.Root));
            ids = LoadSceneIds();
            current.ItemsSource = ids;
            current.SelectedItem = value;
            context.MarkSaved();
            context.NotifySchemasChanged();
            context.Report($"场景 wanxiang_{value} 已创建待部署（已同步更新顶部作用范围列表）。备份：{backup}");
        }), accent: true, icon: "\uE710");
        createBtn.Margin = new(0);

        newScenePanel.Children.Add(newIdBox);
        newScenePanel.Children.Add(createBtn);

        panel.Children.Add(new SettingRow(
            title: "新建独立学习场景",
            subtitle: "输入场景标识（如 work、daily、code），通过行级 Diff 审阅将生成的独立方案、词库与短语补丁。",
            control: newScenePanel,
            icon: "\uE8F4"));

        panel.Children.Add(Elements.SectionHeader("已有场景词库与快照维护", "选择目标场景后，可导入专属 TSV 词库或导出／恢复官方学习快照压缩包。"));

        panel.Children.Add(new SettingRow(
            title: "当前操作的目标场景",
            subtitle: ids.Count == 0 ? "尚未创建独立场景，请先在上方新建。" : "下方词库导入与快照备份将作用于所选场景。",
            control: current,
            icon: "\uE8FD"));

        string Selected() => current.SelectedItem as string ?? throw new InvalidOperationException("请先创建并选择已有场景。");

        var importDictBtn = Elements.Button("导入场景词库", async () =>
        {
            string selected;
            try { selected = Selected(); }
            catch (Exception e) { context.Report(e.Message); return; }

            var dialog = new OpenFileDialog { Filter = "词库 TSV / 文本|*.tsv;*.txt" };
            if (dialog.ShowDialog() != true) return;

            await context.Run(this, () =>
            {
                var plan = new ConfigurationPlan([new RimeProfiles(context.Root).PreviewDictionary(Path.Combine(context.Root, selected + ".dict.yaml"), dialog.FileName)]);
                if (ChangeReview.Confirm(plan, $"确认合并到 {selected}.dict.yaml", 4000))
                {
                    string backup = plan.Save(context.Root);
                    context.MarkSaved();
                    context.Report("场景词库已保存待部署。备份：" + backup);
                }
                return Task.CompletedTask;
            });
        }, icon: "\uE8F1");
        importDictBtn.Margin = new(0);

        panel.Children.Add(new SettingRow(
            title: "合并 TSV 到场景静态词库",
            subtitle: "仅写入该场景专属 .dict.yaml 并自动去重，不污染基础词库与其他场景。",
            control: importDictBtn,
            icon: "\uE8F1"));

        var snapshotActions = new WrapPanel();
        var backupBtn = Elements.Button("导出场景备份", async () =>
        {
            string selected;
            try { selected = Selected(); }
            catch (Exception e) { context.Report(e.Message); return; }

            var dialog = new SaveFileDialog { Filter = "场景备份|*.zip", FileName = selected + "-backup.zip" };
            if (dialog.ShowDialog() != true) return;

            await context.Run(this, async () =>
            {
                await RimeSnapshots.BackupProfileAsync(context.Root, selected, dialog.FileName, context.InstalledRunner());
                context.Report("场景配置与官方用户快照已导出：" + dialog.FileName);
            });
        }, icon: "\uE896");
        backupBtn.Margin = new(0, 0, 8, 0);

        var restoreBtn = Elements.Button("恢复场景与合并快照", async () =>
        {
            var dialog = new OpenFileDialog { Filter = "场景备份|*.zip" };
            if (dialog.ShowDialog() != true) return;
            if (MessageBox.Show("将先备份现有文件，恢复场景配置并调用官方部署与同步合并；不会直接覆盖活动 .userdb。", "恢复场景", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                return;

            await context.Run(this, async () =>
            {
                await RimeSnapshots.RestoreProfileAsync(context.Root, dialog.FileName, context.InstalledRunner(), context.MarkSaved, context.MarkDeployed);
                ids = LoadSceneIds();
                current.ItemsSource = ids;
                if (ids.Count > 0 && current.SelectedIndex < 0) current.SelectedIndex = 0;
                context.NotifySchemasChanged();
                context.Report("已应用场景配置，并交由 Rime 合并学习快照。");
            });
        }, icon: "\uE777");
        restoreBtn.Margin = new(0);

        snapshotActions.Children.Add(backupBtn);
        snapshotActions.Children.Add(restoreBtn);

        panel.Children.Add(new SettingRow(
            title: "场景配置与学习快照备份／恢复",
            subtitle: "通过官方 .userdb.txt 快照安全迁移学习词频，绝不强行复制运行期锁定的 .userdb 目录。",
            control: snapshotActions,
            icon: "\uE81C"));

        panel.Children.Add(new SettingRow(
            title: "编辑场景全／双拼、模糊音与快捷短语",
            subtitle: "在窗口顶部切换至“万象输入”页，并在“当前作用范围”下拉框中选择 wanxiang_场景 即可编辑。",
            control: Elements.Badge("万象输入页", BadgeTone.Neutral),
            icon: "\uE87A"));

        Content = Elements.Scroll(panel);
    }
}
