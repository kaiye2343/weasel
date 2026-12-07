using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public sealed class BackupPage : UserControl
{
    sealed record BackupEntry(string DirectoryPath, string Title, string Subtitle);

    sealed class RecordedChangeDto
    {
        public string File { get; set; } = "";
        public string Before { get; set; } = "";
        public string? After { get; set; }
    }

    public BackupPage(ManagerContext context)
    {
        string backupRoot = Path.Combine(context.Root, "backups", "shorekeeper");
        var panel = new StackPanel();
        panel.Children.Add(Elements.SectionHeader(
            "配置保存历史与回退",
            "每次保存配置前均先完整备份原文件并记录变更前后快照。恢复历史快照同样会先备份当前文件，恢复后点击“部署应用”生效。"));

        var entries = LoadEntries(backupRoot);
        var list = new ListBox
        {
            ItemsSource = entries,
            MinHeight = 240,
            MaxHeight = 400,
            Margin = new(0, 4, 0, 12)
        };
        if (entries.Count > 0) list.SelectedIndex = 0;

        var itemFactory = new FrameworkElementFactory(typeof(StackPanel));
        itemFactory.SetValue(StackPanel.MarginProperty, new Thickness(6, 4, 6, 4));

        var titleFactory = new FrameworkElementFactory(typeof(TextBlock));
        titleFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(BackupEntry.Title)));
        titleFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        titleFactory.SetValue(TextBlock.FontSizeProperty, 13.5);
        itemFactory.AppendChild(titleFactory);

        var subFactory = new FrameworkElementFactory(typeof(TextBlock));
        subFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(BackupEntry.Subtitle)));
        subFactory.SetValue(TextBlock.FontSizeProperty, 12.0);
        subFactory.SetValue(TextBlock.MarginProperty, new Thickness(0, 2, 0, 0));
        subFactory.SetValue(TextBlock.OpacityProperty, 0.75);
        itemFactory.AppendChild(subFactory);

        list.ItemTemplate = new DataTemplate { VisualTree = itemFactory };

        var cardBody = new StackPanel();
        if (entries.Count == 0)
        {
            cardBody.Children.Add(Elements.Text("当前配置目录尚无由设置中心生成的历史备份记录。", 13, muted: true));
        }
        else
        {
            cardBody.Children.Add(list);
        }

        var actions = new WrapPanel();
        actions.Children.Add(Elements.Button("审阅此次修改 Diff", () =>
        {
            if (list.SelectedItem is not BackupEntry entry)
            {
                context.Report("请先选择一条备份记录。");
                return;
            }
            ShowRecordedChanges(entry);
        }, icon: "\uE8A5"));

        actions.Children.Add(Elements.Button("恢复选中的配置", async () => await context.Run(this, () =>
        {
            if (list.SelectedItem is not BackupEntry entry)
                throw new InvalidOperationException("请选择要恢复的备份记录。");
            var plan = RimeSettings.PreviewRestore(context.Root, entry.DirectoryPath);
            if (!ChangeReview.Confirm(plan, "确认差异并备份恢复", 5000))
                return Task.CompletedTask;
            plan.Save(context.Root);
            context.MarkSaved();
            context.NotifySchemasChanged();
            context.Report("配置已恢复待部署；恢复前的当前文件也已自动备份。");
            return Task.CompletedTask;
        }), accent: true, icon: "\uE777"));

        actions.Children.Add(Elements.Button("打开备份目录", () =>
        {
            try
            {
                string target = (list.SelectedItem as BackupEntry)?.DirectoryPath ?? backupRoot;
                if (!Directory.Exists(target)) Directory.CreateDirectory(backupRoot);
                ManagerContext.OpenDirectory(Directory.Exists(target) ? target : backupRoot);
            }
            catch (Exception e)
            {
                context.Report(e.Message);
            }
        }, icon: "\uE8B7"));

        cardBody.Children.Add(actions);
        panel.Children.Add(Elements.Card(cardBody));
        Content = Elements.Scroll(panel);
    }

    static List<BackupEntry> LoadEntries(string backupRoot)
    {
        if (!Directory.Exists(backupRoot)) return [];
        var result = new List<BackupEntry>();
        foreach (string dir in Directory.GetDirectories(backupRoot).OrderDescending())
        {
            string folderName = Path.GetFileName(dir);
            string timeText = FormatTimestamp(folderName, dir);
            string filesSummary = SummarizeFiles(dir);
            result.Add(new BackupEntry(dir, $"{timeText}  ·  {filesSummary}", folderName));
        }
        return result;
    }

    static string FormatTimestamp(string folderName, string dir)
    {
        if (folderName.Length >= 15 &&
            DateTime.TryParseExact(folderName[..15], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        }
        return Directory.GetCreationTime(dir).ToString("yyyy-MM-dd HH:mm:ss");
    }

    static string SummarizeFiles(string dir)
    {
        try
        {
            string indexFile = Path.Combine(dir, "restore-index.json");
            if (File.Exists(indexFile))
            {
                var items = SkinJson.Read<List<RimeSettings.RestoreFile>>(indexFile);
                if (items.Count > 0)
                    return $"涉及 {items.Count} 个文件（{string.Join("、", items.Take(3).Select(i => i.RelativePath))}{(items.Count > 3 ? "…" : "")}）";
            }
        }
        catch { }
        return "历史配置快照";
    }

    static void ShowRecordedChanges(BackupEntry entry)
    {
        string file = Path.Combine(entry.DirectoryPath, "changes.json");
        if (File.Exists(file))
        {
            try
            {
                var dtos = JsonSerializer.Deserialize<List<RecordedChangeDto>>(
                    File.ReadAllText(file),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (dtos is { Count: > 0 })
                {
                    var changes = dtos.Select(d => new ConfigChange(d.File, d.Before, d.After)).ToList();
                    ChangeReview.ShowReadOnly("历史配置修改记录", entry.Title, changes);
                    return;
                }
            }
            catch { }
        }
        ChangeReview.ShowReadOnly(
            "历史配置修改记录",
            entry.Title,
            [new ConfigChange(entry.DirectoryPath, "", File.Exists(file) ? File.ReadAllText(file) : "此旧版备份未包含结构化变更清单；可点击“打开备份目录”查看原文件。")]);
    }
}
