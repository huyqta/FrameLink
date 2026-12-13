using System.Runtime.InteropServices;
using FrameLink.App.Infrastructure;
using FrameLink.Core.Models;
using FrameLink.Core.Protocol;
using FrameLink.Core.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static FrameLink.App.Infrastructure.Ui;

namespace FrameLink.App.Pages;

/// <summary>
/// Điều khiển (mục 5.1 + 9.5): cột trái remote ảo (D-pad lớn, nhấn giữ = lặp phím),
/// cột phải touchpad + gõ văn bản + mở URL + macro. Bàn phím PC hoạt động như remote.
/// </summary>
public sealed class RemotePage : PageBase
{
    private readonly MacroRecorder _recorder = new();
    private readonly StackPanel _macroList = new() { Spacing = S8 };
    private readonly Button _recordBtn;
    private readonly Border _touchpad;
    private Windows.Foundation.Point? _lastPoint;
    private DateTime _lastMove = DateTime.MinValue;
    private double _accX, _accY;

    public RemotePage()
    {
        IsTabStop = true;
        KeyDown += OnKeyDown;

        // ── Cột trái: remote ──
        var dpad = Ui.Grid("72,72,72", "72,72,72", S4, S4);
        dpad.HorizontalAlignment = HorizontalAlignment.Center;
        dpad.Add(
            Repeat(Glyph.Up, "Lên (↑)", SamsungKeys.Up).At(0, 1),
            Repeat(Glyph.Left, "Trái (←)", SamsungKeys.Left).At(1, 0),
            Key(Glyph.Ok, "OK (Enter)", SamsungKeys.Enter, 72).At(1, 1),
            Repeat(Glyph.Right, "Phải (→)", SamsungKeys.Right).At(1, 2),
            Repeat(Glyph.Down, "Xuống (↓)", SamsungKeys.Down).At(2, 1));

        var top = HStack(S12,
            Key(Glyph.Power, "Nguồn: nhấn = Art Mode/TV", SamsungKeys.Power),
            IconBtn(Glyph.Close, "Giữ nguồn 4 giây = tắt hẳn", async () =>
            {
                await RequireSession().RunAsync((c, t) => c.HoldKeyAsync(SamsungKeys.Power, TimeSpan.FromSeconds(4), t));
                AppServices.Toast("Đã tắt hẳn TV", "Bấm \"Bật TV\" để bật lại bằng Wake-on-LAN.");
            }),
            Key(Glyph.Source, "Nguồn vào", SamsungKeys.Source),
            Key(Glyph.Mute, "Tắt tiếng", SamsungKeys.Mute));
        var nav = HStack(S12, Key(Glyph.Back, "Quay lại (Esc)", SamsungKeys.Back), Key(Glyph.Home, "Home", SamsungKeys.Home), Key(Glyph.Menu, "Menu", SamsungKeys.Menu));
        var volch = HStack(S24,
            VStack(S8, Repeat(Glyph.VolUp, "Âm lượng + (Ctrl+Alt+↑)", SamsungKeys.VolumeUp), Caption("VOL"), Repeat(Glyph.VolDown, "Âm lượng − (Ctrl+Alt+↓)", SamsungKeys.VolumeDown)),
            VStack(S8, Repeat(Glyph.ChannelUp, "Kênh + (PgUp)", SamsungKeys.ChannelUp), Caption("CH"), Repeat(Glyph.ChannelDown, "Kênh − (PgDn)", SamsungKeys.ChannelDown)));
        var media = HStack(S12, Key(Glyph.Rewind, "Tua lại", SamsungKeys.Rewind), Key(Glyph.PlayPause, "Phát/Tạm dừng (Space)", SamsungKeys.PlayPause),
            Key(Glyph.Stop, "Dừng", SamsungKeys.Stop), Key(Glyph.Forward, "Tua tới", SamsungKeys.FastForward));
        var digits = Ui.Grid("48,48,48", "48,48,48,48", S8, S8);
        for (var i = 1; i <= 9; i++) digits.Add(DigitBtn(i).At((i - 1) / 3, (i - 1) % 3));
        digits.Add(DigitBtn(0).At(3, 1));
        var digitsExp = new Expander { Header = "Bàn phím số", Content = digits, HorizontalAlignment = HorizontalAlignment.Stretch };

        foreach (var p in new[] { top, nav, volch, media }) p.HorizontalAlignment = HorizontalAlignment.Center;
        var remote = Card(VStack(S24, top, dpad, nav, volch, media, digitsExp), S24);

        // ── Cột phải ──
        _touchpad = new Border
        {
            Height = 220, CornerRadius = new CornerRadius(8),
            Background = Res("ControlFillColorSecondaryBrush"),
            BorderBrush = Res("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1),
            Child = VStack(S8, Icon(Glyph.Touch, 24), Caption("Kéo để di chuyển con trỏ · chạm = OK")),
        };
        ((StackPanel)_touchpad.Child).VerticalAlignment = VerticalAlignment.Center;
        ((StackPanel)_touchpad.Child).HorizontalAlignment = HorizontalAlignment.Center;
        _touchpad.PointerPressed += (_, e) => { _lastPoint = e.GetCurrentPoint(_touchpad).Position; _accX = _accY = 0; _touchpad.CapturePointer(e.Pointer); };
        _touchpad.PointerMoved += OnTouchMove;
        _touchpad.PointerReleased += (_, e) =>
        {
            var moved = Math.Abs(_accX) + Math.Abs(_accY);
            _lastPoint = null;
            _touchpad.ReleasePointerCapture(e.Pointer);
            if (moved < 4) Send(SamsungKeys.Enter);
        };

        var text = new TextBox { PlaceholderText = "Gõ ở đây rồi gửi vào ô tìm kiếm đang mở trên TV", AcceptsReturn = false };
        text.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; SendText(text); } };
        var sendText = Btn("Gửi", Glyph.Text, () => SendText(text), accent: true);

        var url = new TextBox { PlaceholderText = "https://…" };
        var openUrl = Btn("Mở trên TV", Glyph.Globe, () => RequireSession().RunAsync((c, t) => c.OpenBrowserAsync(url.Text.Trim(), t)));
        var cast = Btn("Chiếu màn hình (Win+K)", Glyph.Cast, () => { SendWinK(); return Task.CompletedTask; });

        _recordBtn = Btn("Ghi macro", Glyph.Record, ToggleRecordAsync);

        var right = VStack(S16,
            Section("Touchpad", _touchpad),
            Section("Gõ văn bản", Ui.Grid("*,Auto", colSpacing: S8).Add(text.At(0, 0), sendText.At(0, 1))),
            Section("Gửi nội dung từ PC", VStack(S8, Ui.Grid("*,Auto", colSpacing: S8).Add(url.At(0, 0), openUrl.At(0, 1)), cast)),
            Section("Macro", _macroList, _recordBtn));

        var layout = Ui.Grid("Auto,*", colSpacing: S24);
        layout.Add(remote.At(0, 0), right.At(0, 1));
        Content = PageScroll("Điều khiển", VStack(S12,
            Caption("Bàn phím = remote: mũi tên → D-pad · Enter → OK · Esc → Back · Space → Play/Pause · PgUp/PgDn → kênh · Backspace → Back"),
            layout));
    }

    public override void OnShown()
    {
        var s = Session;
        var touch = s?.Profile.Capabilities.TouchPad == true;
        _touchpad.Opacity = touch ? 1 : 0.4;
        ToolTipService.SetToolTip(_touchpad, touch ? "Touchpad" : "TV không báo hỗ trợ touchpad (remote_touchPad=false); có thể không hoạt động.");
        RefreshMacros();
        Focus(FocusState.Programmatic);
    }

    // ── Gửi phím ──

    private void Send(string key)
    {
        _recorder.Record(key);
        Ui.Run(() => RequireSession().RunAsync((c, t) => c.SendKeyAsync(key, t)));
    }

    private Button Key(string glyph, string name, string key, double size = 48) =>
        IconBtn(glyph, name, () => { Send(key); return Task.CompletedTask; }, size);

    /// <summary>Nút lặp khi nhấn giữ (D-pad, âm lượng, kênh).</summary>
    private RepeatButton Repeat(string glyph, string name, string key)
    {
        var b = new RepeatButton
        {
            Content = Icon(glyph, 22), Width = 72, Height = 72, Delay = 400, Interval = 150,
            CornerRadius = new CornerRadius(36), Padding = new Thickness(0),
        };
        b.Click += (_, _) => Send(key);
        SetTip(b, name);
        return b;
    }

    private Button DigitBtn(int d)
    {
        var b = new Button { Content = d.ToString(), Width = 48, Height = 48 };
        b.Click += (_, _) => Send($"KEY_{d}");
        return b;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        string? key = e.Key switch
        {
            VirtualKey.Up => SamsungKeys.Up,
            VirtualKey.Down => SamsungKeys.Down,
            VirtualKey.Left => SamsungKeys.Left,
            VirtualKey.Right => SamsungKeys.Right,
            VirtualKey.Enter => SamsungKeys.Enter,
            VirtualKey.Escape or VirtualKey.Back => SamsungKeys.Back,
            VirtualKey.Space => SamsungKeys.PlayPause,
            VirtualKey.PageUp => SamsungKeys.ChannelUp,
            VirtualKey.PageDown => SamsungKeys.ChannelDown,
            VirtualKey.Home => SamsungKeys.Home,
            >= VirtualKey.Number0 and <= VirtualKey.Number9 => $"KEY_{(int)e.Key - (int)VirtualKey.Number0}",
            _ => null,
        };
        if (key is null) return;
        e.Handled = true;
        Send(key);
    }

    private void OnTouchMove(object sender, PointerRoutedEventArgs e)
    {
        if (_lastPoint is not { } last) return;
        var p = e.GetCurrentPoint(_touchpad).Position;
        _accX += p.X - last.X;
        _accY += p.Y - last.Y;
        _lastPoint = p;
        if (DateTime.UtcNow - _lastMove < TimeSpan.FromMilliseconds(40)) return; // gộp sự kiện, ~25 lệnh/giây
        _lastMove = DateTime.UtcNow;
        var dx = (int)(_accX * 2); var dy = (int)(_accY * 2);
        if (dx == 0 && dy == 0) return;
        var s = Session;
        if (s?.Connector.IsConnected == true) _ = s.Connector.MoveCursorAsync(dx, dy);
    }

    private void SendText(TextBox box)
    {
        var t = box.Text;
        if (string.IsNullOrEmpty(t)) return;
        Ui.Run(async () =>
        {
            await RequireSession().RunAsync((c, ct) => c.SendTextAsync(t, ct));
            box.Text = "";
            AppServices.Toast("Đã gửi văn bản", "Nếu TV không nhận, hãy mở ô tìm kiếm trên TV trước.", InfoBarSeverity.Informational);
        });
    }

    // ── Macro ──

    private async Task ToggleRecordAsync()
    {
        if (!_recorder.IsRecording)
        {
            _recorder.Start();
            _recordBtn.Content = HStack(S8, Icon(Glyph.Stop, 16, Solid(Critical)), Ui.Text("Dừng ghi", wrap: false));
            AppServices.Toast("Đang ghi macro", "Bấm các phím trên remote; FrameLink ghi lại cả độ trễ.", InfoBarSeverity.Informational);
            return;
        }
        var steps = _recorder.Stop();
        _recordBtn.Content = HStack(S8, Icon(Glyph.Record), Ui.Text("Ghi macro", wrap: false));
        if (MacroPlayer.Parse(steps).Count == 0) return;

        var name = new TextBox { PlaceholderText = "Tên macro, ví dụ Mở Device Care" };
        var hotkey = new TextBox { PlaceholderText = "Hotkey (tuỳ chọn), ví dụ Ctrl+Alt+1" };
        var dlg = new ContentDialog
        {
            Title = "Lưu macro", Content = VStack(S8, name, hotkey),
            PrimaryButtonText = "Lưu", CloseButtonText = "Huỷ", DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        Host.Macros.Save(new Macro { Name = string.IsNullOrWhiteSpace(name.Text) ? $"Macro {DateTime.Now:HHmm}" : name.Text.Trim(), Steps = steps, Hotkey = string.IsNullOrWhiteSpace(hotkey.Text) ? null : hotkey.Text.Trim() });
        RefreshMacros();
        App.Current.RegisterMacroHotkeys();
    }

    private void RefreshMacros()
    {
        _macroList.Children.Clear();
        var macros = Host.Macros.List();
        if (macros.Count == 0) _macroList.Children.Add(Caption("Chưa có macro. Bấm \"Ghi macro\", bấm các phím, rồi \"Dừng ghi\"."));
        foreach (var m in macros)
        {
            var macro = m;
            var row = Ui.Grid("*,Auto,Auto", colSpacing: S8);
            row.Add(VStack(0, Strong(macro.Name), Caption($"{MacroPlayer.Parse(macro.Steps).Count} bước{(macro.Hotkey is null ? "" : $" · {macro.Hotkey}")}")).At(0, 0),
                IconBtn(Glyph.Play, "Chạy", () => MacroPlayer.PlayAsync(RequireSession(), macro), 36).At(0, 1),
                IconBtn(Glyph.Delete, "Xoá", () => { Host.Macros.Delete(macro.Id); RefreshMacros(); return Task.CompletedTask; }, 36).At(0, 2));
            _macroList.Children.Add(row);
        }
    }

    // ── Win+K: bảng Kết nối màn hình không dây (Miracast) ──
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    private static void SendWinK()
    {
        const byte VK_LWIN = 0x5B, VK_K = 0x4B; const uint KEYUP = 0x2;
        keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
        keybd_event(VK_K, 0, 0, UIntPtr.Zero);
        keybd_event(VK_K, 0, KEYUP, UIntPtr.Zero);
        keybd_event(VK_LWIN, 0, KEYUP, UIntPtr.Zero);
    }
}
