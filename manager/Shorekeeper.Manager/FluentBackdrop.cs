using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Shorekeeper.Manager;

public static class FluentBackdrop
{
    const int DwmwaUseImmersiveDarkMode = 20;
    const int DwmwaSystemBackdropType = 38;
    const int DwmsbtMainWindowMica = 2;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static bool IsDarkEffective(Window? window = null)
    {
        ThemeMode mode = window != null && window.ThemeMode != ThemeMode.None
            ? window.ThemeMode
            : Application.Current?.ThemeMode ?? ThemeMode.System;

        if (mode == ThemeMode.Dark) return true;
        if (mode == ThemeMode.Light) return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int useLight)
                return useLight == 0;
        }
        catch { }
        return false;
    }

    public static void Attach(Window window)
    {
        if (Application.Current?.TryFindResource("AppFontFamily") is FontFamily font)
            window.FontFamily = font;
        window.FontSize = 14;
        window.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");

        void SyncHandler(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                window.Dispatcher.InvokeAsync(() => Refresh(window));
        }

        window.SourceInitialized += (_, _) => Refresh(window);
        SystemEvents.UserPreferenceChanged += SyncHandler;
        window.Closed += (_, _) => SystemEvents.UserPreferenceChanged -= SyncHandler;
        Refresh(window);
    }

    public static void Refresh(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        bool isDark = IsDarkEffective(window);

        if (hwnd == IntPtr.Zero)
        {
            window.SetResourceReference(Control.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
            return;
        }

        int darkFlag = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkFlag, sizeof(int));

        bool micaApplied = false;
        if (Environment.OSVersion.Version.Build >= 22621 && !SystemParameters.HighContrast)
        {
            int backdrop = DwmsbtMainWindowMica;
            if (DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int)) == 0)
            {
                if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                    target.BackgroundColor = Colors.Transparent;
                window.Background = Brushes.Transparent;
                micaApplied = true;
            }
        }

        if (!micaApplied)
        {
            window.SetResourceReference(Control.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        }
    }

    public static SolidColorBrush GetOpaqueBaseBackground(Window window)
    {
        if ((window.TryFindResource("SolidBackgroundFillColorBaseBrush") ??
             Application.Current?.TryFindResource("SolidBackgroundFillColorBaseBrush")) is SolidColorBrush resourceBrush &&
            resourceBrush.Color.A == 255)
        {
            var copy = new SolidColorBrush(resourceBrush.Color);
            copy.Freeze();
            return copy;
        }

        bool isDark = IsDarkEffective(window);
        var fallback = new SolidColorBrush(isDark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF3, 0xF3, 0xF3));
        fallback.Freeze();
        return fallback;
    }
}
