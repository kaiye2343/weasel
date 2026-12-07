using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public static class ChangeReview
{
    public static bool Confirm(ConfigurationPlan plan, string action = "确认并备份保存", int? maxContentLength = null)
    {
        if (plan.Changes.Count == 0) throw new InvalidOperationException("没有需要保存的修改。");
        return ShowDialogInternal(
            title: "审阅配置修改",
            subtitle: $"共 {plan.Changes.Count} 个文件即将变更。确认后将先创建原文件完整备份，再原子写入。",
            changes: plan.Changes,
            confirmActionLabel: action,
            maxContentLength: maxContentLength);
    }

    public static void ShowReadOnly(string title, string subtitle, IReadOnlyList<ConfigChange> changes, int? maxContentLength = 6000)
    {
        _ = ShowDialogInternal(title, subtitle, changes, confirmActionLabel: null, maxContentLength: maxContentLength);
    }

    static bool ShowDialogInternal(
        string title,
        string subtitle,
        IReadOnlyList<ConfigChange> changes,
        string? confirmActionLabel,
        int? maxContentLength)
    {
        var window = new Window
        {
            Title = title,
            Width = 960,
            Height = 700,
            MinWidth = 720,
            MinHeight = 480,
            Owner = Application.Current?.MainWindow,
            WindowStartupLocation = Application.Current?.MainWindow != null
                ? WindowStartupLocation.CenterOwner
                : WindowStartupLocation.CenterScreen
        };
        FluentBackdrop.Attach(window);

        var root = new Grid { Margin = new(22, 18, 22, 18) };
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });

        var header = new StackPanel { Margin = new(0, 0, 0, 14) };
        var heading = Elements.Text(title, 20, muted: false, semiBold: true);
        heading.Margin = new(0);
        header.Children.Add(heading);
        var sub = Elements.Text(subtitle, 12.5, muted: true);
        sub.Margin = new(0, 4, 0, 0);
        header.Children.Add(sub);
        root.Children.Add(header);

        var filesPanel = new StackPanel();
        foreach (var change in changes)
        {
            var diff = UnifiedDiff.Build(change, contextLines: 3, maxContentLength: maxContentLength);
            filesPanel.Children.Add(BuildFileDiffCard(diff));
        }

        var scroll = new ScrollViewer
        {
            Content = filesPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new(0, 0, 6, 4)
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        var footer = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new(0, 14, 0, 0)
        };
        if (confirmActionLabel == null)
        {
            var closeBtn = Elements.Button("关闭", () => window.Close(), accent: true);
            closeBtn.Margin = new(0);
            footer.Children.Add(closeBtn);
        }
        else
        {
            var cancelBtn = Elements.Button("取消", () => window.DialogResult = false);
            cancelBtn.Margin = new(0, 0, 10, 0);
            var confirmBtn = Elements.Button(confirmActionLabel, () => window.DialogResult = true, accent: true, icon: "\uE73E");
            confirmBtn.Margin = new(0);
            footer.Children.Add(cancelBtn);
            footer.Children.Add(confirmBtn);
        }
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        window.Content = root;
        return window.ShowDialog() == true;
    }

    static Border BuildFileDiffCard(FileDiff diff)
    {
        var card = new Border
        {
            CornerRadius = new(8),
            Margin = new(0, 0, 0, 14),
            BorderThickness = new(1)
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");

        var stack = new StackPanel();

        // File header bar
        var headerBorder = new Border
        {
            Padding = new(14, 10, 14, 10),
            CornerRadius = new(8, 8, 0, 0),
            BorderThickness = new(0, 0, 0, 1)
        };
        headerBorder.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorSecondaryBrush");
        headerBorder.SetResourceReference(Border.BorderBrushProperty, "DividerStrokeColorDefaultBrush");

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var (statusText, tone) = diff.IsDeletedFile
            ? ("移除文件", BadgeTone.Critical)
            : diff.IsNewFile
                ? ("新增文件", BadgeTone.Success)
                : ("修改文件", BadgeTone.Accent);
        var badge = Elements.Badge(statusText, tone);
        badge.Margin = new(0, 0, 10, 0);
        headerGrid.Children.Add(badge);

        var monoFont = Application.Current?.TryFindResource("MonoFontFamily") as FontFamily ?? new FontFamily("Consolas");
        var fileText = new TextBlock
        {
            Text = $"{Path.GetFileName(diff.Path)}  ({diff.Path})",
            FontFamily = monoFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = diff.Path
        };
        fileText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(fileText, 1);
        headerGrid.Children.Add(fileText);

        var statsRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
        var plusStat = new TextBlock
        {
            Text = $"+{diff.AddedCount}",
            FontFamily = monoFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new(0, 0, 8, 0)
        };
        plusStat.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorSuccessBrush");
        var minusStat = new TextBlock
        {
            Text = $"-{diff.RemovedCount}",
            FontFamily = monoFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        };
        minusStat.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        statsRow.Children.Add(plusStat);
        statsRow.Children.Add(minusStat);
        Grid.SetColumn(statsRow, 2);
        headerGrid.Children.Add(statsRow);

        headerBorder.Child = headerGrid;
        stack.Children.Add(headerBorder);

        // Unified diff lines
        var linesStack = new StackPanel { Margin = new(0, 4, 0, 6) };
        foreach (var line in diff.Lines)
        {
            linesStack.Children.Add(BuildDiffRow(line, monoFont));
        }
        stack.Children.Add(linesStack);
        card.Child = stack;
        return card;
    }

    static Border BuildDiffRow(DiffLine line, FontFamily monoFont)
    {
        var rowBorder = new Border
        {
            Padding = new(10, 2, 12, 2),
            BorderThickness = line.Kind is DiffLineKind.Added or DiffLineKind.Removed ? new Thickness(3, 0, 0, 0) : new Thickness(3, 0, 0, 0)
        };

        string prefix = " ";
        string prefixBrushKey = "TextFillColorTertiaryBrush";
        string textBrushKey = "TextFillColorSecondaryBrush";

        switch (line.Kind)
        {
            case DiffLineKind.Added:
                rowBorder.SetResourceReference(Border.BackgroundProperty, "SystemFillColorSuccessBackgroundBrush");
                rowBorder.SetResourceReference(Border.BorderBrushProperty, "SystemFillColorSuccessBrush");
                prefix = "+";
                prefixBrushKey = "SystemFillColorSuccessBrush";
                textBrushKey = "TextFillColorPrimaryBrush";
                break;
            case DiffLineKind.Removed:
                rowBorder.SetResourceReference(Border.BackgroundProperty, "SystemFillColorCriticalBackgroundBrush");
                rowBorder.SetResourceReference(Border.BorderBrushProperty, "SystemFillColorCriticalBrush");
                prefix = "-";
                prefixBrushKey = "SystemFillColorCriticalBrush";
                textBrushKey = "TextFillColorPrimaryBrush";
                break;
            case DiffLineKind.HunkHeader:
                rowBorder.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorSecondaryBrush");
                rowBorder.BorderBrush = Brushes.Transparent;
                prefix = "@";
                prefixBrushKey = "AccentTextFillColorPrimaryBrush";
                textBrushKey = "TextFillColorSecondaryBrush";
                break;
            case DiffLineKind.Notice:
                rowBorder.SetResourceReference(Border.BackgroundProperty, "SystemFillColorAttentionBackgroundBrush");
                rowBorder.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
                prefix = "i";
                prefixBrushKey = "AccentTextFillColorPrimaryBrush";
                textBrushKey = "TextFillColorPrimaryBrush";
                break;
            default:
                rowBorder.Background = Brushes.Transparent;
                rowBorder.BorderBrush = Brushes.Transparent;
                break;
        }

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(42) });
        grid.ColumnDefinitions.Add(new() { Width = new(42) });
        grid.ColumnDefinitions.Add(new() { Width = new(18) });
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });

        var oldNum = new TextBlock
        {
            Text = line.OldLine?.ToString() ?? "",
            FontFamily = monoFont,
            FontSize = 11.5,
            TextAlignment = TextAlignment.Right,
            Margin = new(0, 0, 6, 0)
        };
        oldNum.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        grid.Children.Add(oldNum);

        var newNum = new TextBlock
        {
            Text = line.NewLine?.ToString() ?? "",
            FontFamily = monoFont,
            FontSize = 11.5,
            TextAlignment = TextAlignment.Right,
            Margin = new(0, 0, 8, 0)
        };
        newNum.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        Grid.SetColumn(newNum, 1);
        grid.Children.Add(newNum);

        var prefixBlock = new TextBlock
        {
            Text = prefix,
            FontFamily = monoFont,
            FontSize = 12.5,
            FontWeight = FontWeights.Bold
        };
        prefixBlock.SetResourceReference(TextBlock.ForegroundProperty, prefixBrushKey);
        Grid.SetColumn(prefixBlock, 2);
        grid.Children.Add(prefixBlock);

        var codeBlock = new TextBlock
        {
            Text = line.Text.Replace("\t", "    "),
            FontFamily = monoFont,
            FontSize = 12.5,
            TextWrapping = TextWrapping.NoWrap
        };
        codeBlock.SetResourceReference(TextBlock.ForegroundProperty, textBrushKey);
        Grid.SetColumn(codeBlock, 3);
        grid.Children.Add(codeBlock);

        rowBorder.Child = grid;
        return rowBorder;
    }
}
