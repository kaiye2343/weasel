using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using YamlDotNet.RepresentationModel;

namespace Shorekeeper.Manager;

public enum BadgeTone
{
    Neutral,
    Accent,
    Success,
    Caution,
    Critical
}

public sealed class SettingRow : Border
{
    public SettingRow(
        string title,
        string? subtitle = null,
        UIElement? control = null,
        string? icon = null,
        string? metadata = null)
    {
        CornerRadius = new(8);
        Padding = new(18, 14, 18, 14);
        Margin = new(0, 0, 0, 6);
        BorderThickness = new(1);
        SetResourceReference(BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        SetResourceReference(BorderBrushProperty, "CardStrokeColorDefaultBrush");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        if (!string.IsNullOrEmpty(icon))
        {
            var glyph = Elements.Icon(icon, 18);
            glyph.Margin = new(0, 0, 16, 0);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(glyph);
        }

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, control != null ? 18 : 0, 0) };
        var titleBlock = Elements.Text(title, 14, muted: false, semiBold: true);
        titleBlock.Margin = new(0);
        textStack.Children.Add(titleBlock);

        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var subBlock = Elements.Text(subtitle, 12, muted: true);
            subBlock.Margin = new(0, 3, 0, 0);
            textStack.Children.Add(subBlock);
        }

        if (!string.IsNullOrWhiteSpace(metadata))
        {
            var metaBlock = new TextBlock
            {
                Text = metadata,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new(0, 3, 0, 0)
            };
            metaBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            textStack.Children.Add(metaBlock);
        }

        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        if (control != null)
        {
            if (control is FrameworkElement fe)
            {
                fe.VerticalAlignment = VerticalAlignment.Center;
                fe.HorizontalAlignment = HorizontalAlignment.Right;
                if (fe is ComboBox combo && double.IsNaN(combo.MinWidth) || fe is ComboBox cb && cb.MinWidth < 160)
                    ((ComboBox)fe).MinWidth = 180;
            }
            Grid.SetColumn(control, 2);
            grid.Children.Add(control);
        }

        Child = grid;
    }
}

public sealed class SettingExpander : Border
{
    readonly Border bodyBorder;
    readonly TextBlock chevron;
    bool expanded;

    public StackPanel BodyPanel { get; } = new();

    public bool IsExpanded
    {
        get => expanded;
        set
        {
            expanded = value;
            bodyBorder.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = expanded ? "\uE70E" : "\uE70D";
        }
    }

    public SettingExpander(
        string title,
        string? subtitle = null,
        string? icon = null,
        UIElement? headerAccessory = null,
        bool initiallyExpanded = false)
    {
        CornerRadius = new(8);
        Margin = new(0, 0, 0, 8);
        BorderThickness = new(1);
        SetResourceReference(BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        SetResourceReference(BorderBrushProperty, "CardStrokeColorDefaultBrush");

        var root = new StackPanel();

        var headerBorder = new Border
        {
            Padding = new(18, 14, 18, 14),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand
        };

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        if (!string.IsNullOrEmpty(icon))
        {
            var glyph = Elements.Icon(icon, 18);
            glyph.Margin = new(0, 0, 16, 0);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            headerGrid.Children.Add(glyph);
        }

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 16, 0) };
        var titleBlock = Elements.Text(title, 14, muted: false, semiBold: true);
        titleBlock.Margin = new(0);
        textStack.Children.Add(titleBlock);
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var subBlock = Elements.Text(subtitle, 12, muted: true);
            subBlock.Margin = new(0, 3, 0, 0);
            textStack.Children.Add(subBlock);
        }
        Grid.SetColumn(textStack, 1);
        headerGrid.Children.Add(textStack);

        if (headerAccessory != null)
        {
            if (headerAccessory is FrameworkElement fe)
            {
                fe.VerticalAlignment = VerticalAlignment.Center;
                fe.Margin = new(0, 0, 12, 0);
            }
            Grid.SetColumn(headerAccessory, 2);
            headerGrid.Children.Add(headerAccessory);
        }

        chevron = Elements.Icon("\uE70D", 12);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(chevron, 3);
        headerGrid.Children.Add(chevron);

        headerBorder.Child = headerGrid;
        headerBorder.MouseLeftButtonUp += (_, e) =>
        {
            if (headerAccessory != null && e.OriginalSource is DependencyObject source && IsDescendantOf(source, headerAccessory))
                return;
            IsExpanded = !IsExpanded;
        };

        bodyBorder = new Border
        {
            Padding = new(18, 14, 18, 16),
            BorderThickness = new(0, 1, 0, 0),
            CornerRadius = new(0, 0, 8, 8),
            Child = BodyPanel
        };
        bodyBorder.SetResourceReference(BackgroundProperty, "CardBackgroundFillColorSecondaryBrush");
        bodyBorder.SetResourceReference(BorderBrushProperty, "DividerStrokeColorDefaultBrush");

        root.Children.Add(headerBorder);
        root.Children.Add(bodyBorder);
        Child = root;
        IsExpanded = initiallyExpanded;
    }

    static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
    {
        DependencyObject? current = node;
        while (current != null)
        {
            if (ReferenceEquals(current, ancestor)) return true;
            current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }
}

public sealed class NumberStepper : StackPanel
{
    readonly TextBox box;
    readonly int min;
    readonly int max;
    readonly int step;
    bool updating;

    public event Action? ValueChanged;

    public string Text
    {
        get => box.Text;
        set
        {
            updating = true;
            box.Text = value;
            updating = false;
        }
    }

    public NumberStepper(int min, int max, int initialValue, int step = 1)
    {
        this.min = min;
        this.max = max;
        this.step = Math.Max(1, step);
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;

        var minus = new Button
        {
            Content = "−",
            Width = 32,
            Height = 32,
            Padding = new(0),
            Margin = new(0, 0, 4, 0),
            ToolTip = $"减小（范围 {min}～{max}）"
        };
        box = new TextBox
        {
            Text = initialValue.ToString(CultureInfo.InvariantCulture),
            Width = 64,
            Height = 32,
            Padding = new(6, 4, 6, 4),
            Margin = new(0, 0, 4, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        var plus = new Button
        {
            Content = "+",
            Width = 32,
            Height = 32,
            Padding = new(0),
            Margin = new(0),
            ToolTip = $"增大（范围 {min}～{max}）"
        };

        minus.Click += (_, _) => Step(-this.step);
        plus.Click += (_, _) => Step(this.step);
        box.TextChanged += (_, _) =>
        {
            if (!updating) ValueChanged?.Invoke();
        };

        Children.Add(minus);
        Children.Add(box);
        Children.Add(plus);
    }

    void Step(int delta)
    {
        int current = int.TryParse(box.Text.Trim(), out int parsed) ? parsed : min;
        int next = Math.Clamp(current + delta, min, max);
        box.Text = next.ToString(CultureInfo.InvariantCulture);
    }
}

public sealed class HotkeyEditor : StackPanel
{
    static readonly (string Keysym, string Label)[] Presets =
    [
        ("Control+grave", "Ctrl + `"),
        ("F4", "F4"),
        ("Control+Shift+F4", "Ctrl + Shift + F4"),
        ("Alt+grave", "Alt + `"),
        ("Control+Shift+space", "Ctrl + Shift + Space")
    ];

    readonly WrapPanel activeChips = new() { Margin = new(0, 0, 0, 10) };
    readonly TextBox rawBox;
    readonly Button recordButton;
    bool recording;
    bool syncing;

    public event Action? ValueChanged;
    public string Value => rawBox.Text;

    public HotkeyEditor(string initialYaml)
    {
        rawBox = Elements.Editor(initialYaml, multiline: true);
        rawBox.MinHeight = 56;
        rawBox.FontFamily = (FontFamily)Application.Current.FindResource("MonoFontFamily");
        rawBox.Margin = new(0, 6, 0, 0);

        Children.Add(Elements.Text("当前已启用快捷键（点击 × 移除）", 12, muted: true));
        Children.Add(activeChips);

        var toolbar = new WrapPanel { Margin = new(0, 0, 0, 8) };
        recordButton = Elements.Button("录制组合键", ToggleRecord, icon: "\uE765");
        recordButton.Margin = new(0, 0, 8, 6);
        toolbar.Children.Add(recordButton);

        foreach (var (keysym, label) in Presets)
        {
            var presetBtn = Elements.Button("+ " + label, () => AddKeysym(keysym));
            presetBtn.Margin = new(0, 0, 6, 6);
            presetBtn.ToolTip = "添加 Rime 键名：" + keysym;
            toolbar.Children.Add(presetBtn);
        }
        Children.Add(toolbar);

        recordButton.PreviewKeyDown += OnRecordPreviewKeyDown;
        recordButton.LostKeyboardFocus += (_, _) => StopRecording();

        var rawLabel = Elements.Text("Rime YAML 列表（支持手动编辑高级键名）", 12, muted: true);
        rawLabel.Margin = new(0, 4, 0, 0);
        Children.Add(rawLabel);
        Children.Add(rawBox);

        rawBox.TextChanged += (_, _) =>
        {
            if (syncing) return;
            RefreshChipsFromYaml();
            ValueChanged?.Invoke();
        };

        RefreshChipsFromYaml();
    }

    void ToggleRecord()
    {
        if (recording) { StopRecording(); return; }
        recording = true;
        recordButton.Content = "请按下快捷键… (Esc 取消)";
        recordButton.Focus();
    }

    void StopRecording()
    {
        if (!recording) return;
        recording = false;
        recordButton.Content = Elements.ButtonContent("录制组合键", "\uE765");
    }

    void OnRecordPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!recording) return;
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { StopRecording(); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            return;

        string? sym = MapWpfKeyToRime(key);
        if (sym == null) return;

        var parts = new List<string>();
        ModifierKeys mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Control");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        parts.Add(sym);

        StopRecording();
        AddKeysym(string.Join('+', parts));
    }

    static string? MapWpfKeyToRime(Key key)
    {
        if (key is >= Key.F1 and <= Key.F12) return "F" + (key - Key.F1 + 1);
        if (key is >= Key.A and <= Key.Z) return ((char)('a' + (key - Key.A))).ToString();
        if (key is >= Key.D0 and <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        return key switch
        {
            Key.OemTilde => "grave",
            Key.Space => "space",
            Key.Return => "Return",
            Key.Tab => "Tab",
            Key.Back => "BackSpace",
            Key.OemMinus => "minus",
            Key.OemPlus => "equal",
            Key.OemOpenBrackets => "bracketleft",
            Key.OemCloseBrackets => "bracketright",
            Key.OemPipe => "backslash",
            Key.OemSemicolon => "semicolon",
            Key.OemQuotes => "apostrophe",
            Key.OemComma => "comma",
            Key.OemPeriod => "period",
            Key.OemQuestion => "slash",
            Key.PageUp => "Page_Up",
            Key.PageDown => "Page_Down",
            Key.Home => "Home",
            Key.End => "End",
            Key.Insert => "Insert",
            Key.Delete => "Delete",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            _ => null
        };
    }

    List<string>? TryParseList()
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new System.IO.StringReader(rawBox.Text));
            if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlSequenceNode seq) return null;
            var items = new List<string>();
            foreach (var node in seq.Children)
            {
                if (node is not YamlScalarNode scalar || string.IsNullOrWhiteSpace(scalar.Value)) return null;
                items.Add(scalar.Value.Trim());
            }
            return items;
        }
        catch
        {
            return null;
        }
    }

    void SetList(List<string> items)
    {
        syncing = true;
        rawBox.Text = "[" + string.Join(", ", items) + "]";
        syncing = false;
        RefreshChipsFromYaml();
        ValueChanged?.Invoke();
    }

    void AddKeysym(string keysym)
    {
        var list = TryParseList() ?? [];
        if (!list.Contains(keysym, StringComparer.Ordinal))
        {
            list.Add(keysym);
            SetList(list);
        }
    }

    void RemoveKeysym(string keysym)
    {
        var list = TryParseList();
        if (list == null) return;
        if (list.Remove(keysym)) SetList(list);
    }

    void RefreshChipsFromYaml()
    {
        activeChips.Children.Clear();
        var list = TryParseList();
        if (list == null)
        {
            activeChips.Children.Add(Elements.Badge("YAML 列表待修正", BadgeTone.Caution));
            return;
        }
        if (list.Count == 0)
        {
            activeChips.Children.Add(Elements.Badge("未设置快捷键", BadgeTone.Neutral));
            return;
        }
        foreach (string item in list)
        {
            string captured = item;
            var chip = new Border
            {
                CornerRadius = new(14),
                Padding = new(12, 4, 8, 4),
                Margin = new(0, 0, 8, 6),
                BorderThickness = new(1)
            };
            chip.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            chip.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock
            {
                Text = captured,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = (FontFamily)Application.Current.FindResource("MonoFontFamily")
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            row.Children.Add(label);

            var removeBtn = new Button
            {
                Content = "×",
                Padding = new(6, 0, 6, 1),
                Margin = new(6, 0, 0, 0),
                MinHeight = 20,
                MinWidth = 20,
                Background = Brushes.Transparent,
                BorderThickness = new(0),
                ToolTip = "移除 " + captured
            };
            removeBtn.Click += (_, _) => RemoveKeysym(captured);
            row.Children.Add(removeBtn);

            chip.Child = row;
            activeChips.Children.Add(chip);
        }
    }
}
