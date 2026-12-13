using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;

namespace FrameLink.App.Infrastructure;

/// <summary>
/// Helper dựng giao diện WinUI 3 bằng C# (thay cho XAML) theo design token mục 9.7:
/// Segoe UI Variable, cỡ chữ Fluent 2 (12/14/20/28/40), lưới 4 px, bo góc 4/8 px.
/// </summary>
public static class Ui
{
    // Khoảng cách theo lưới 4 px
    public const double S4 = 4, S8 = 8, S12 = 12, S16 = 16, S24 = 24, S32 = 32, S48 = 48;

    public static readonly Windows.UI.Color FrameGold = Windows.UI.Color.FromArgb(255, 0xB8, 0x92, 0x5A);
    public static readonly Windows.UI.Color Success = Windows.UI.Color.FromArgb(255, 0x0F, 0x7B, 0x0F);
    public static readonly Windows.UI.Color Caution = Windows.UI.Color.FromArgb(255, 0x9D, 0x5D, 0x00);
    public static readonly Windows.UI.Color Critical = Windows.UI.Color.FromArgb(255, 0xC4, 0x2B, 0x1C);
    public static readonly Windows.UI.Color Neutral = Windows.UI.Color.FromArgb(255, 0x8A, 0x8A, 0x8A);

    public static Brush Res(string key) =>
        Application.Current.Resources.TryGetValue(key, out var v) && v is Brush b ? b : new SolidColorBrush(Colors.Gray);

    public static SolidColorBrush Solid(Windows.UI.Color c) => new(c);

    public static TextBlock Text(string text, double size = 14, bool semibold = false, bool wrap = true, Brush? fg = null)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = size,
            TextWrapping = wrap ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        };
        if (semibold) t.FontWeight = FontWeights.SemiBold;
        if (fg is not null) t.Foreground = fg;
        return t;
    }

    public static TextBlock Display(string s) => Text(s, 40, true);
    public static TextBlock Title(string s) => Text(s, 28, true);
    public static TextBlock Subtitle(string s) => Text(s, 20, true);
    public static TextBlock Body(string s) => Text(s);
    public static TextBlock Strong(string s) => Text(s, 14, true);
    public static TextBlock Caption(string s) => Text(s, 12, fg: Res("TextFillColorSecondaryBrush"));

    public static FontIcon Icon(string glyph, double size = 16, Brush? fg = null)
    {
        var i = new FontIcon { Glyph = glyph, FontSize = size, FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets") };
        if (fg is not null) i.Foreground = fg;
        return i;
    }

    public static StackPanel VStack(double spacing, params UIElement?[] children) => Panel(Orientation.Vertical, spacing, children);
    public static StackPanel HStack(double spacing, params UIElement?[] children)
    {
        var p = Panel(Orientation.Horizontal, spacing, children);
        return p;
    }

    private static StackPanel Panel(Orientation o, double spacing, UIElement?[] children)
    {
        var p = new StackPanel { Orientation = o, Spacing = spacing };
        foreach (var c in children) if (c is not null) p.Children.Add(c);
        return p;
    }

    /// <summary>Nút có icon + chữ. Handler async được bọc lỗi → toast (lỗi luôn kèm nguyên nhân + cách sửa).</summary>
    public static Button Btn(string text, string? glyph, Func<Task> onClick, bool accent = false, string? tooltip = null)
    {
        var content = glyph is null ? (UIElement)Text(text, wrap: false) : HStack(S8, Icon(glyph), Text(text, wrap: false));
        var b = new Button { Content = content, MinHeight = 32, Padding = new Thickness(S12, 5, S12, 6) };
        if (accent) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        b.Click += (_, _) => Run(onClick, b);
        SetTip(b, tooltip ?? text);
        return b;
    }

    public static Button Btn(string text, string? glyph, Action onClick, bool accent = false, string? tooltip = null) =>
        Btn(text, glyph, () => { onClick(); return Task.CompletedTask; }, accent, tooltip);

    /// <summary>Nút vuông chỉ có icon (remote). Vùng bấm tối thiểu 40×40 cho màn hình cảm ứng.</summary>
    public static Button IconBtn(string glyph, string name, Func<Task> onClick, double size = 48)
    {
        var b = new Button
        {
            Content = Icon(glyph, size * 0.4),
            Width = size, Height = size, Padding = new Thickness(0),
            CornerRadius = new CornerRadius(size / 2),
        };
        b.Click += (_, _) => Run(onClick, b);
        SetTip(b, name);
        return b;
    }

    public static void SetTip(FrameworkElement e, string tip)
    {
        ToolTipService.SetToolTip(e, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(e, tip); // cho Narrator
    }

    /// <summary>Chạy một thao tác UI an toàn: khoá nút trong lúc chạy, lỗi → toast.</summary>
    public static async void Run(Func<Task> action, Control? disable = null)
    {
        if (disable is not null) disable.IsEnabled = false;
        try { await action(); }
        catch (Exception ex) { AppServices.ShowError(ex); }
        finally { if (disable is not null) disable.IsEnabled = true; }
    }

    public static Border Card(UIElement child, double padding = S16) => new()
    {
        Child = child,
        Padding = new Thickness(padding),
        CornerRadius = new CornerRadius(8),
        Background = Res("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = Res("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1),
    };

    public static Border Section(string title, UIElement child, UIElement? header = null)
    {
        var top = new Microsoft.UI.Xaml.Controls.Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(Strong(title));
        if (header is not null) { Microsoft.UI.Xaml.Controls.Grid.SetColumn((FrameworkElement)header, 1); top.Children.Add(header); }
        return Card(VStack(S12, top, child));
    }

    public static Grid Grid(string columns, string rows = "Auto", double colSpacing = 0, double rowSpacing = 0)
    {
        var g = new Microsoft.UI.Xaml.Controls.Grid { ColumnSpacing = colSpacing, RowSpacing = rowSpacing };
        foreach (var c in columns.Split(',')) g.ColumnDefinitions.Add(new ColumnDefinition { Width = Len(c.Trim()) });
        foreach (var r in rows.Split(',')) g.RowDefinitions.Add(new RowDefinition { Height = Len(r.Trim()) });
        return g;
    }

    public static T At<T>(this T e, int row, int col, int colSpan = 1, int rowSpan = 1) where T : FrameworkElement
    {
        Microsoft.UI.Xaml.Controls.Grid.SetRow(e, row);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(e, col);
        if (colSpan > 1) Microsoft.UI.Xaml.Controls.Grid.SetColumnSpan(e, colSpan);
        if (rowSpan > 1) Microsoft.UI.Xaml.Controls.Grid.SetRowSpan(e, rowSpan);
        return e;
    }

    public static Grid Add(this Grid g, params FrameworkElement[] children)
    {
        foreach (var c in children) g.Children.Add(c);
        return g;
    }

    private static GridLength Len(string s) => s switch
    {
        "Auto" => GridLength.Auto,
        "*" => new GridLength(1, GridUnitType.Star),
        _ when s.EndsWith('*') => new GridLength(double.Parse(s.TrimEnd('*')), GridUnitType.Star),
        _ => new GridLength(double.Parse(s)),
    };

    /// <summary>Trang có tiêu đề + nội dung cuộn được, lề 24/32 px.</summary>
    public static ScrollViewer PageScroll(string title, UIElement body, UIElement? actions = null)
    {
        var head = Grid("*,Auto");
        head.Add(Title(title).At(0, 0));
        if (actions is FrameworkElement a) head.Add(a.At(0, 1));
        return new ScrollViewer
        {
            Content = VStack(S24, head, body),
            Padding = new Thickness(S32, S24, S32, S32),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    /// <summary>Chấm trạng thái + chữ (không dùng màu làm tín hiệu duy nhất – mục 9.8).</summary>
    public static StackPanel StatusDot(Windows.UI.Color color, string label, out Microsoft.UI.Xaml.Shapes.Ellipse dot, out TextBlock text)
    {
        dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 10, Height = 10, Fill = Solid(color), VerticalAlignment = VerticalAlignment.Center };
        text = Text(label, wrap: false);
        text.VerticalAlignment = VerticalAlignment.Center;
        return HStack(S8, dot, text);
    }

    public static InfoBar Banner(string title, string message, InfoBarSeverity severity, bool closable = false) => new()
    {
        Title = title, Message = message, Severity = severity, IsOpen = true, IsClosable = closable,
    };
}

/// <summary>Mã glyph Segoe Fluent Icons dùng trong app.</summary>
public static class Glyph
{
    public const string Home = "", Remote = "", Apps = "", Boost = "", Art = "",
        Devices = "", Automation = "", Settings = "", Power = "", Tv = "",
        Up = "", Down = "", Left = "", Right = "", Back = "", Ok = "",
        VolUp = "", VolDown = "", Mute = "", PlayPause = "", Stop = "",
        Rewind = "", Forward = "", Keyboard = "", Refresh = "", Add = "",
        Delete = "", Star = "", StarFilled = "", Hide = "", Pin = "",
        Bluetooth = "", Wifi = "", Warning = "", Info = "", Clock = "",
        Search = "", Edit = "", Save = "", Globe = "", Brightness = "",
        Record = "", Play = "", Close = "", Folder = "", Upload = "",
        Cast = "", Link = "", Shield = "", Menu = "", ChannelUp = "", ChannelDown = "",
        Battery = "", Signal = "", Phone = "", Headphone = "", Mouse = "", Printer = "",
        Router = "", Pc = "", Source = "", Touch = "", Text = "";
}
