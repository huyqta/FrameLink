using FrameLink.App.Infrastructure;
using FrameLink.App.Services;
using FrameLink.Core.Discovery;
using FrameLink.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FrameLink.App.Infrastructure.Ui;

namespace FrameLink.App.Pages;

/// <summary>
/// Onboarding lần đầu (mục 9.3): Chào mừng → Tìm TV → Ghép đôi (đếm ngược 30s) → Dò khả năng → Tuỳ chọn.
/// </summary>
public sealed class OnboardingPage : PageBase
{
    private readonly Action _done;
    private readonly ContentControl _step = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _stepLabel = Caption("");
    private string? _ip;
    private CapabilityReport? _report;

    public OnboardingPage(Action done)
    {
        _done = done;
        var box = Card(VStack(S24, _stepLabel, _step), S32);
        box.MaxWidth = 640;
        box.HorizontalAlignment = HorizontalAlignment.Center;
        box.VerticalAlignment = VerticalAlignment.Center;
        Content = new ScrollViewer { Content = box, Padding = new Thickness(S32) };
        ShowWelcome();
    }

    private void SetStep(int n, UIElement content)
    {
        _stepLabel.Text = $"Bước {n}/5";
        _step.Content = content;
    }

    private void ShowWelcome() => SetStep(1, VStack(S16,
        Icon(Glyph.Art, 48, Solid(FrameGold)),
        Display("Chào mừng tới FrameLink"),
        Body("Điều khiển và chăm sóc Samsung The Frame ngay trên máy tính: remote, ứng dụng, TV Boost, Art Studio và quản lý thiết bị trong nhà."),
        Banner("Trước khi bắt đầu", "Hãy bật TV và đảm bảo TV cùng mạng Wi-Fi/LAN với máy tính này.", InfoBarSeverity.Informational),
        Btn("Tìm TV", Glyph.Search, ShowFindAsync, accent: true)));

    private async Task ShowFindAsync()
    {
        var list = new StackPanel { Spacing = S8 };
        var ring = new ProgressRing { IsActive = true, Width = 24, Height = 24 };
        var ipBox = new TextBox { PlaceholderText = "Ví dụ 192.168.1.20", Width = 220 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ipBox, "Địa chỉ IP của TV");
        var manual = HStack(S8, ipBox, Btn("Kết nối IP này", Glyph.Link, async () =>
        {
            var ip = ipBox.Text.Trim();
            var info = await Host.Pairing.ProbeAsync(ip) ?? throw new FrameLink.Core.Protocol.TvException(
                $"Không thấy Samsung TV ở {ip}. Kiểm tra IP trong TV: Cài đặt → Chung → Mạng → Trạng thái mạng → Cài đặt IP.");
            _ip = ip;
            await ShowPairAsync(info.Name ?? info.ModelName ?? ip);
        }));
        SetStep(2, VStack(S16, Title("Tìm TV"), HStack(S8, ring, Body("Đang tìm Samsung TV trong mạng (SSDP)…")), list,
            Strong("Không thấy TV? Nhập IP thủ công"), manual));

        IReadOnlyList<DiscoveredTv> tvs;
        try { tvs = await Host.Pairing.DiscoverAsync(); }
        finally { ring.IsActive = false; ring.Visibility = Visibility.Collapsed; }

        if (tvs.Count == 0)
            list.Children.Add(Banner("Không tìm thấy TV", "Có thể router chặn multicast. Hãy nhập IP của TV bên dưới.", InfoBarSeverity.Warning));
        foreach (var tv in tvs)
        {
            var name = FrameLink.Core.Storage.TvRepository.CleanName(tv.Info.Name) ?? "Samsung TV";
            var b = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(S16, S12, S16, S12),
                Content = HStack(S16, Icon(Glyph.Tv, 28), VStack(S4, Strong(name),
                    Caption($"{tv.Info.ModelName} · {tv.Ip} · {(tv.Info.FrameTvSupport ? "The Frame" : "Samsung TV")} · {(tv.Info.IsOn ? "đang bật" : "chờ")}"))),
            };
            var ip = tv.Ip;
            b.Click += (_, _) => Ui.Run(async () => { _ip = ip; await ShowPairAsync(name); }, b);
            list.Children.Add(b);
        }
    }

    private async Task ShowPairAsync(string name)
    {
        var bar = new ProgressBar { Maximum = 30, Value = 30, Height = 4 };
        var countdown = Caption("Còn 30 giây");
        var tvMock = Card(VStack(S8,
            Strong("Hộp thoại trên TV"),
            Body("\"FrameLink\" muốn kết nối với TV này."),
            HStack(S8, new Button { Content = "Cho phép", IsEnabled = false }, new Button { Content = "Từ chối", IsEnabled = false })));
        tvMock.Background = Res("LayerFillColorAltBrush");
        SetStep(3, VStack(S16, Title($"Ghép đôi với {name}"),
            Body("Cầm remote của TV và bấm \"Cho phép\" khi hộp thoại sau hiện trên màn hình TV:"), tvMock, bar, countdown));

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            bar.Value = Math.Max(0, bar.Value - 1);
            countdown.Text = $"Còn {(int)bar.Value} giây";
        };
        timer.Start();
        try
        {
            var (id, report) = await Host.Pairing.PairAsync(_ip!);
            Host.SelectTv(id);
            await Host.ResetSessionAsync(id);
            _report = report;
            ShowCapabilities();
        }
        catch (Exception ex)
        {
            AppServices.ShowError(ex);
            SetStep(3, VStack(S16, Title("Ghép đôi chưa thành công"),
                Banner("Không ghép đôi được", ex.Message, InfoBarSeverity.Error),
                Body("Cách khắc phục: bấm \"Cho phép\" trên TV trong 30 giây. Nếu trước đó đã bấm Từ chối, vào TV: Cài đặt → Chung → Trình quản lý thiết bị ngoài → Quản lý kết nối thiết bị, xoá FrameLink khỏi danh sách chặn."),
                HStack(S8, Btn("Thử lại", Glyph.Refresh, () => ShowPairAsync(name), accent: true), Btn("Chọn TV khác", Glyph.Back, ShowFindAsync))));
        }
        finally { timer.Stop(); }
    }

    private void ShowCapabilities()
    {
        var r = _report!;
        UIElement Row(string label, bool ok, string? note = null) => HStack(S12,
            Icon(ok ? Glyph.Ok : Glyph.Close, 16, Solid(ok ? Success : Critical)),
            Ui.Text(label, wrap: false),
            note is null ? null : Caption(note));

        var checks = VStack(S8,
            Row("Remote", r.Capabilities.Remote),
            Row("Danh sách ứng dụng", r.Capabilities.AppList, $"{r.AppCount} app"),
            Row("Art Mode", r.Capabilities.Art, r.Capabilities.ArtApiVersion is null ? "firmware chưa mở API" : $"API {r.Capabilities.ArtApiVersion}"),
            Row("Touchpad", r.Capabilities.TouchPad),
            Row("Wake-on-LAN", r.Capabilities.WakeOnLan, "cần bật \"Bật bằng thiết bị di động\" trên TV"));
        var hints = VStack(S8, r.Hints.Select(h => (UIElement)Banner("Gợi ý", h, InfoBarSeverity.Informational)).ToArray());

        SetStep(4, VStack(S16, Title("TV này làm được gì"),
            Caption($"{r.Info.ModelName} · firmware {r.Info.FirmwareVersion} · năm model {r.Info.ModelYear?.ToString() ?? "?"}"),
            checks, hints, Btn("Tiếp tục", Glyph.Right, ShowOptions, accent: true)));
    }

    private void ShowOptions()
    {
        var lan = new ToggleSwitch { Header = "Quét thiết bị trong mạng LAN và Bluetooth", OnContent = "Bật", OffContent = "Tắt", IsOn = Host.Settings.GetBool("lan_scan_enabled") };
        var startup = new ToggleSwitch { Header = "Khởi động cùng Windows (thu nhỏ xuống khay)", OnContent = "Bật", OffContent = "Tắt", IsOn = StartupService.IsEnabled };
        SetStep(5, VStack(S16, Title("Tuỳ chọn"),
            lan, Caption("Chỉ quét subnet hiện tại, không quét cổng. Có thể đổi trong Cài đặt."),
            startup,
            Btn("Vào FrameLink", Glyph.Home, () =>
            {
                Host.Settings.Set("lan_scan_enabled", lan.IsOn.ToString().ToLowerInvariant());
                StartupService.Set(startup.IsOn);
                Host.Settings.Set("onboarded", "true");
                _done();
            }, accent: true)));
    }
}
