using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Shorekeeper.Core;

namespace Shorekeeper.Manager;

public sealed class ManagerContext
{
    int busyFlag;
    CancellationTokenSource? activeCts;

    public SkinStore Skins { get; }
    public WorkspaceStatusTracker StatusTracker { get; } = new();
    public string Root { get; set; }
    public string? Schema { get; set; }
    public bool PreviewMode { get; }
    public bool IsBusy => Volatile.Read(ref busyFlag) != 0;
    public CancellationToken OperationToken => activeCts?.Token ?? CancellationToken.None;
    public string Tools => AppContext.BaseDirectory;

    public event Action<string>? Status;
    public event Action? Changed;
    public event Action? ConfigurationSaved;
    public event Action<bool>? DisplaySaved;
    public event Action? StateChanged;
    public event Action<bool>? BusyChanged;
    public event Action? SchemasChanged;

    public ManagerContext()
    {
        var args = Environment.GetCommandLineArgs();
        string? Arg(string key) { int n = Array.IndexOf(args, key); return n >= 0 && n + 1 < args.Length ? args[n + 1] : null; }
        Skins = new(Arg("--data-root"));
        Root = RimeProfiles.NormalizeRoot(Arg("--rime-root") ?? InstalledUserDirectory());
        PreviewMode = args.Contains("--preview-mode");
    }

    public void Report(string text) => Status?.Invoke(text);
    public void MarkChanged() { Changed?.Invoke(); StateChanged?.Invoke(); }
    public void MarkSaved() { StatusTracker.MarkInputSaved(Root); ConfigurationSaved?.Invoke(); StateChanged?.Invoke(); }
    public void MarkDeployed() { StatusTracker.MarkInputDeployed(Root); StateChanged?.Invoke(); }
    public void MarkDisplaySaved(bool applied) { StatusTracker.MarkDisplaySaved(applied); DisplaySaved?.Invoke(applied); StateChanged?.Invoke(); }
    public void NotifySchemasChanged() => SchemasChanged?.Invoke();
    public void CancelCurrentOperation() { try { activeCts?.Cancel(); } catch (ObjectDisposedException) { } }

    public static string InstalledUserDirectory()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Rime\Weasel");
        return RimeProfiles.NormalizeRoot(key?.GetValue("RimeUserDir") as string ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime"));
    }

    public RimeProcess InstalledRunner()
    {
        if (PreviewMode) throw new IOException("独立预览模式不会连接日常输入法。");
        if (!RimeProfiles.NormalizeRoot(Root).Equals(InstalledUserDirectory(), StringComparison.OrdinalIgnoreCase))
            throw new IOException("官方部署与同步只允许当前安装的用户目录；隔离目录仅保存和预览。");
        foreach (var location in new[] { @"SOFTWARE\WOW6432Node\Rime\Weasel", @"SOFTWARE\Rime\Weasel" })
        {
            using var key = Registry.LocalMachine.OpenSubKey(location);
            if (key?.GetValue("WeaselRoot") is string directory) return new(directory);
        }
        throw new IOException("未找到已安装的小狼毫。");
    }

    public async Task<bool> RefreshSkin()
    {
        if (PreviewMode) { Report("外观选择已保存到隔离目录；独立预览不连接日常输入法。"); return false; }
        try { await InstalledRunner().RunAsync("skin-reload", OperationToken); Report("外观已应用；未部署或重启 Rime。"); return true; }
        catch (RimeOperationException e) when (e.ExitCode == 2) { Report("外观已保存；服务未运行，将在下次启动时加载。"); return false; }
    }

    public async Task Run(FrameworkElement owner, Func<Task> action)
    {
        if (!owner.IsEnabled || Interlocked.CompareExchange(ref busyFlag, 1, 0) != 0) return;
        using var cts = new CancellationTokenSource();
        activeCts = cts;
        owner.IsEnabled = false;
        BusyChanged?.Invoke(true);
        try
        {
            await action();
        }
        catch (Exception e)
        {
            Report("未完成：" + e.Message);
        }
        finally
        {
            activeCts = null;
            owner.IsEnabled = true;
            Interlocked.Exchange(ref busyFlag, 0);
            BusyChanged?.Invoke(false);
        }
    }

    public static void OpenDirectory(string path)
    {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("目录不存在。");
        Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true, ArgumentList = { Path.GetFullPath(path) } });
    }
}

public interface ISettingsPage
{
    bool IsDirty { get; }
    bool HasUnsavedInputEdits => IsDirty;
    bool HasUnsavedDisplayEdits => false;
    ConfigurationPlan? Preview();
    void Saved();
}

public static class Elements
{
    public static TextBlock Icon(string glyph, double size = 16, string brushKey = "TextFillColorSecondaryBrush")
    {
        var icon = new TextBlock
        {
            Text = glyph,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (Application.Current?.TryFindResource("IconFontFamily") is FontFamily font)
            icon.FontFamily = font;
        else
            icon.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        icon.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return icon;
    }

    public static TextBlock Text(string text, double size = 14, bool muted = false, bool semiBold = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = semiBold || size >= 18 ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Margin = new(0, 0, 0, 8)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, muted ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        return block;
    }

    public static StackPanel SectionHeader(string title, string? subtitle = null)
    {
        var stack = new StackPanel { Margin = new(2, 8, 0, 10) };
        var heading = Text(title, 15, muted: false, semiBold: true);
        heading.Margin = new(0);
        stack.Children.Add(heading);
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var sub = Text(subtitle, 12, muted: true);
            sub.Margin = new(0, 3, 0, 0);
            stack.Children.Add(sub);
        }
        return stack;
    }

    public static Border Card(UIElement child, Thickness? padding = null)
    {
        var border = new Border
        {
            Child = child,
            CornerRadius = new(8),
            Padding = padding ?? new(20, 16, 20, 16),
            Margin = new(0, 0, 0, 12),
            BorderThickness = new(1)
        };
        border.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return border;
    }

    public static Border Badge(string text, BadgeTone tone = BadgeTone.Neutral)
    {
        var (bgKey, fgKey) = tone switch
        {
            BadgeTone.Accent => ("SystemFillColorAttentionBackgroundBrush", "AccentTextFillColorPrimaryBrush"),
            BadgeTone.Success => ("SystemFillColorSuccessBackgroundBrush", "SystemFillColorSuccessBrush"),
            BadgeTone.Caution => ("SystemFillColorCautionBackgroundBrush", "SystemFillColorCautionBrush"),
            BadgeTone.Critical => ("SystemFillColorCriticalBackgroundBrush", "SystemFillColorCriticalBrush"),
            _ => ("CardBackgroundFillColorSecondaryBrush", "TextFillColorSecondaryBrush")
        };

        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, fgKey);

        var badge = new Border
        {
            Child = label,
            CornerRadius = new(11),
            Padding = new(10, 3, 10, 3),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            BorderThickness = new(1)
        };
        badge.SetResourceReference(Border.BackgroundProperty, bgKey);
        badge.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return badge;
    }

    public static object ButtonContent(string label, string? icon)
    {
        if (string.IsNullOrEmpty(icon)) return label;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var glyph = Icon(icon, 14, "TextFillColorPrimaryBrush");
        glyph.ClearValue(TextBlock.ForegroundProperty);
        glyph.Margin = new(0, 0, 8, 0);
        row.Children.Add(glyph);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    public static Button Button(string label, Action action, bool accent = false, string? icon = null)
    {
        var button = new Button
        {
            Content = ButtonContent(label, icon),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new(14, 7, 14, 7),
            Margin = new(0, 4, 8, 4)
        };
        if (accent) button.SetResourceReference(FrameworkElement.StyleProperty, "AccentButtonStyle");
        button.Click += (_, _) => action();
        return button;
    }

    public static CheckBox Toggle(bool isChecked, Action<bool>? onChanged = null, string? label = null)
    {
        var check = new CheckBox
        {
            IsChecked = isChecked,
            Content = label
        };
        check.SetResourceReference(FrameworkElement.StyleProperty, "FluentToggleSwitchStyle");
        if (onChanged != null)
        {
            check.Checked += (_, _) => onChanged(true);
            check.Unchecked += (_, _) => onChanged(false);
        }
        return check;
    }

    public static ScrollViewer Scroll(UIElement child) => new()
    {
        Content = child,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Padding = new(0, 0, 6, 4)
    };

    public static TextBox Editor(string text = "", bool multiline = false) => new()
    {
        Text = text,
        AcceptsReturn = multiline,
        AcceptsTab = multiline,
        MinHeight = multiline ? 105 : 34,
        Padding = new(10, 6, 10, 6),
        VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
        VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden
    };
}
