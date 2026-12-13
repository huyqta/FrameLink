using FrameLink.App.Infrastructure;
using FrameLink.Core.Models;
using FrameLink.Core.Protocol;
using FrameLink.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FrameLink.App.Infrastructure.Ui;

namespace FrameLink.App.Pages;

/// <summary>Tổng quan (mục 9.4): trạng thái TV, điểm sức khoẻ, thao tác nhanh, app yêu thích, thiết bị xung quanh.</summary>
public sealed class DashboardPage : PageBase
{
    private readonly TextBlock _tvName = Subtitle("–");
    private readonly TextBlock _tvMode = Body("–");
    private readonly ProgressRing _scoreRing = new() { IsIndeterminate = false, Width = 96, Height = 96, Maximum = 100, Value = 0 };
    private readonly TextBlock _score = Title("–");
    private readonly TextBlock _bgApps = Caption("");
    private readonly StackPanel _favPanel = new() { Orientation = Orientation.Horizontal, Spacing = S8 };
    private readonly StackPanel _devPanel = new() { Spacing = S8 };
    private readonly TextBlock _devHeader = Strong("Thiết bị xung quanh");

    public DashboardPage()
    {
        // Thẻ trạng thái TV + thao tác nhanh "một cú bấm"
        var quick = HStack(S8,
            Btn("Tắt / Bật", Glyph.Power, () => Key(SamsungKeys.Power), tooltip: "Nhấn ngắn: chuyển Art Mode ⇄ TV (The Frame)"),
            Btn("Art Mode", Glyph.Art, ToggleArtAsync),
            Btn("Home", Glyph.Home, () => Key(SamsungKeys.Home)),
            Btn("Bật TV (WoL)", Glyph.Link, async () => { await RequireSession().WakeAsync(); AppServices.Toast("Đã gửi Wake-on-LAN", "TV sẽ bật sau vài giây nếu tuỳ chọn được bật trên TV."); }));
        var tvCard = Section("Trạng thái TV", VStack(S12, _tvName, _tvMode, quick));

        // Thẻ sức khoẻ
        var scoreBox = new Grid { Width = 96, Height = 96 };
        scoreBox.Children.Add(_scoreRing);
        _score.HorizontalAlignment = HorizontalAlignment.Center;
        _score.VerticalAlignment = VerticalAlignment.Center;
        scoreBox.Children.Add(_score);
        var info = Icon(Glyph.Info, 14);
        ToolTipService.SetToolTip(info, HealthScore.Disclaimer);
        var health = Section("Sức khoẻ TV", HStack(S16, scoreBox, VStack(S8, HStack(S8, Strong("Điểm ước lượng"), info), _bgApps,
            Btn("TV Boost", Glyph.Boost, () => { AppServices.Main.Navigate("boost"); }, accent: true))));

        var top = Ui.Grid("2*,*", colSpacing: S16);
        top.Add(tvCard.At(0, 0), health.At(0, 1));

        var favs = Section("Ứng dụng yêu thích", new ScrollViewer
        {
            Content = _favPanel, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        }, Btn("Quản lý", Glyph.Apps, () => AppServices.Main.Navigate("apps")));

        var devices = Card(VStack(S12, HStack(S8, _devHeader), _devPanel));

        Content = PageScroll("Tổng quan", VStack(S16, top, favs, devices),
            Btn("Làm mới", Glyph.Refresh, RefreshAsync));
    }

    public override void OnShown() => Ui.Run(RefreshAsync);
    public override void OnTvStateChanged() => Ui.Run(RefreshAsync);

    private Task Key(string key) => RequireSession().RunAsync((c, t) => c.SendKeyAsync(key, t));

    private async Task ToggleArtAsync()
    {
        var s = RequireSession();
        if (!s.Profile.Capabilities.Art)
        {
            await Key(SamsungKeys.Power); // The Frame: nhấn ngắn nút nguồn = Art Mode
            return;
        }
        await using var ch = Host.Art.OpenChannel(s);
        var on = await ch.GetArtModeAsync();
        await ch.SetArtModeAsync(!on);
        AppServices.Toast(on ? "Đã tắt Art Mode" : "Đã bật Art Mode", "");
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var s = Session;
        RefreshDevices();
        if (s is null)
        {
            _tvName.Text = "Chưa có TV";
            _tvMode.Text = "Vào Cài đặt → Thêm TV để ghép đôi.";
            return;
        }
        _tvName.Text = $"{s.Profile.DisplayName} · {s.Profile.ModelName}";
        RefreshFavorites(s);

        if (s.State != TvConnectionState.Connected)
        {
            _tvMode.Text = s.State == TvConnectionState.Offline ? "TV đang tắt hoặc ngoại tuyến" : "Đang kết nối…";
            _score.Text = "–";
            _scoreRing.Value = 0;
            return;
        }

        var running = await Host.Catalog.RunningAppsAsync(s);
        var mode = running.FirstOrDefault(r => r.Visible) is { } v ? $"Đang xem: {v.Name ?? v.AppId}" : "Màn hình chính / TV";
        if (s.Profile.Capabilities.Art)
        {
            try
            {
                await using var ch = Host.Art.OpenChannel(s);
                if (await ch.GetArtModeAsync()) mode = $"Art Mode · độ sáng {await ch.GetBrightnessAsync()}";
            }
            catch (Exception) { /* Art API có thể treo theo firmware; không chặn Dashboard */ }
        }
        _tvMode.Text = mode;

        var score = HealthScore.Compute(s.LatencyMs, running.Count(r => !r.Visible), s.Profile.LastColdReboot);
        _score.Text = score.ToString();
        _scoreRing.Value = score;
        _bgApps.Text = $"{running.Count(r => !r.Visible)} app chạy nền · độ trễ {s.LatencyMs} ms";
    }

    private void RefreshFavorites(TvSession s)
    {
        _favPanel.Children.Clear();
        var favs = Host.Apps.List(s.Profile.DeviceId).Where(a => a.IsFavorite).ToList();
        if (favs.Count == 0) _favPanel.Children.Add(Caption("Chưa có app yêu thích. Vào Ứng dụng, chuột phải một app → Yêu thích."));
        foreach (var a in favs)
        {
            var app = a;
            _favPanel.Children.Add(Btn(app.DisplayName, null, async () =>
            {
                var via = await Host.Catalog.LaunchAsync(s, app.AppId);
                AppServices.Toast($"Đã mở {app.DisplayName}", via == "rest" ? "Mở qua REST (TV chặn lệnh WebSocket)." : "");
            }));
        }
    }

    private void RefreshDevices()
    {
        _devPanel.Children.Clear();
        var all = Host.Devices.List(online: true).Where(d => d.Kind != DeviceKind.SamsungTv).ToList();
        _devHeader.Text = $"Thiết bị xung quanh ({all.Count} online)";
        var strangers = all.Where(d => d.Trust == TrustLevel.Unknown && d.FirstSeen.CompareTo(DateTime.UtcNow.AddDays(-1).ToString("o")) > 0).ToList();
        if (strangers.Count > 0)
        {
            var bar = Banner($"{strangers.Count} thiết bị lạ vừa vào mạng", string.Join(", ", strangers.Take(3).Select(d => d.DisplayName)), InfoBarSeverity.Warning);
            bar.ActionButton = Btn("Xem", null, () => AppServices.Main.Navigate("devices"));
            _devPanel.Children.Add(bar);
        }
        if (all.Count == 0)
        {
            _devPanel.Children.Add(Caption(Host.Settings.GetBool("lan_scan_enabled")
                ? "Chưa có dữ liệu. Vào Thiết bị → Quét."
                : "Quét thiết bị đang tắt (opt-in). Bật trong Cài đặt → Quyền riêng tư."));
            return;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = S24 };
        foreach (var d in all.OrderByDescending(d => d.BatteryPct.HasValue).Take(8))
        {
            var low = d.BatteryPct is < 20;
            row.Children.Add(HStack(S8, Icon(DevicesPage.GlyphFor(d), 16),
                Ui.Text(d.DisplayName + (d.BatteryPct is int p ? $" {p}%" : "") + (low ? " ⚠" : ""), wrap: false,
                    fg: low ? Solid(Caution) : null)));
        }
        _devPanel.Children.Add(new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
    }
}
