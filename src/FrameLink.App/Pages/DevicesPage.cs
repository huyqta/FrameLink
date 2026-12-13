using System.Net.NetworkInformation;
using FrameLink.App.Infrastructure;
using FrameLink.App.Services;
using FrameLink.Core.Models;
using FrameLink.Core.Net;
using FrameLink.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using static FrameLink.App.Infrastructure.Ui;

namespace FrameLink.App.Pages;

/// <summary>
/// Thiết bị (mục 6 + 9.5): bảng thiết bị Wi-Fi/Bluetooth với bộ lọc, panel chi tiết bên phải
/// (đổi tên, nhãn, tin cậy, ping, WoL, trang quản trị, ghép/huỷ ghép BT, lịch sử online 24h).
/// </summary>
public sealed class DevicesPage : PageBase
{
    private readonly ComboBox _filter = new() { ItemsSource = new[] { "Tất cả", "Wi-Fi / LAN", "Bluetooth", "Đang online", "Thiết bị lạ", "Tin cậy" }, SelectedIndex = 0, Width = 160 };
    private readonly AutoSuggestBox _search = new() { PlaceholderText = "Tìm tên, IP, MAC, hãng", Width = 240, QueryIcon = new SymbolIcon(Symbol.Find) };
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly ContentControl _detail = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ProgressBar _scanBar = new() { Visibility = Visibility.Collapsed, Maximum = 100 };
    private readonly TextBlock _count = Caption("");
    private readonly InfoBar _optIn = Banner("Quét thiết bị đang tắt",
        "FrameLink chỉ quét khi bạn cho phép: subnet hiện tại, không quét cổng. Bluetooth chỉ đọc thiết bị đã ghép và quảng bá BLE xung quanh.",
        InfoBarSeverity.Informational);

    public DevicesPage()
    {
        _filter.SelectionChanged += (_, _) => Render();
        _search.TextChanged += (_, _) => Render();
        _list.SelectionChanged += (_, _) => ShowDetail((_list.SelectedItem as FrameworkElement)?.Tag as Device);
        _optIn.ActionButton = Btn("Cho phép quét", Glyph.Shield, () =>
        {
            Host.Settings.Set("lan_scan_enabled", "true");
            App.Current.StartBackgroundScanning();
            OnShown();
        });

        var header = Ui.Grid("44,2*,*,140,150,1.2*,90,60,110", colSpacing: S8);
        header.Padding = new Thickness(S12, 0, S12, 0);
        string[] cols = { "", "Tên", "Loại", "IP", "MAC", "Nhà sản xuất", "Tín hiệu", "Pin", "Lần cuối thấy" };
        for (var i = 0; i < cols.Length; i++) header.Add(Caption(cols[i]).At(0, i));

        var table = Card(VStack(S8, header, _list), S8);
        var layout = Ui.Grid("*,340", colSpacing: S16);
        layout.Add(table.At(0, 0), _detail.At(0, 1));

        Content = PageScroll("Thiết bị", VStack(S12, _optIn, HStack(S12, _filter, _search, _count), _scanBar, layout,
                Caption("FrameLink không chặn được thiết bị khỏi Wi-Fi (việc đó do router quyết định). Điện thoại hiện đại dùng MAC ngẫu nhiên, nên một máy có thể hiện như thiết bị mới: dùng \"Gộp\" trong panel chi tiết.")),
            HStack(S8, Btn("Bluetooth", Glyph.Bluetooth, () => BluetoothService.OpenSettingsAsync(), tooltip: "Mở cài đặt Bluetooth của Windows"),
                Btn("Quét ngay", Glyph.Refresh, ScanAsync, accent: true)));
        ShowDetail(null);
    }

    public override void OnShown()
    {
        _optIn.IsOpen = !Host.Settings.GetBool("lan_scan_enabled");
        Render();
        if (AppServices.Bluetooth is { } bt && !_btHooked)
        {
            bt.Changed += OnBtChanged;
            _btHooked = true;
        }
    }

    private bool _btHooked;
    private bool _renderPending;

    /// <summary>BLE có thể báo rất nhiều lần/giây: gộp thành tối đa một lần vẽ lại mỗi 2 giây.</summary>
    private void OnBtChanged() => AppServices.OnUi(() =>
    {
        if (_renderPending) return;
        _renderPending = true;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (_, _) => { t.Stop(); _renderPending = false; if (IsLoaded) Render(); };
        t.Start();
    });

    private async Task ScanAsync()
    {
        if (!Host.Settings.GetBool("lan_scan_enabled"))
            throw new InvalidOperationException("Hãy bấm \"Cho phép quét\" trước (quét mạng là tuỳ chọn opt-in).");
        _scanBar.Visibility = Visibility.Visible;
        _scanBar.Value = 0;
        try
        {
            var r = await Host.Lan.ScanAsync(pingSweep: true, new Progress<int>(p => _scanBar.Value = p));
            AppServices.Toast("Quét xong", $"{r.Online.Count} thiết bị online, {r.NewDevices.Count} mới.");
        }
        finally { _scanBar.Visibility = Visibility.Collapsed; }
        Render();
    }

    private void Render()
    {
        var selectedId = ((_list.SelectedItem as FrameworkElement)?.Tag as Device)?.Id;
        IEnumerable<Device> all = Host.Devices.List(search: _search.Text);
        all = _filter.SelectedIndex switch
        {
            1 => all.Where(d => d.Kind is DeviceKind.Lan or DeviceKind.SamsungTv),
            2 => all.Where(d => d.Kind is DeviceKind.BtClassic or DeviceKind.Ble),
            3 => all.Where(d => d.IsOnline),
            4 => all.Where(d => d.Trust == TrustLevel.Unknown),
            5 => all.Where(d => d.Trust == TrustLevel.Trusted),
            _ => all,
        };
        var list = all.ToList();
        _count.Text = $"{list.Count} thiết bị · {list.Count(d => d.IsOnline)} online";
        _list.Items.Clear();
        foreach (var d in list)
        {
            var row = Ui.Grid("44,2*,*,140,150,1.2*,90,60,110", colSpacing: S8);
            row.Tag = d;
            row.Opacity = d.IsOnline ? 1 : 0.55;
            var nameCell = HStack(S8, new Ellipse { Width = 8, Height = 8, Fill = Solid(d.IsOnline ? Success : Neutral), VerticalAlignment = VerticalAlignment.Center },
                Ui.Text(d.DisplayName, wrap: false), d.Trust == TrustLevel.Unknown ? Icon(Glyph.Warning, 12, Solid(Caution)) : null);
            row.Add(Icon(GlyphFor(d), 18).At(0, 0), nameCell.At(0, 1),
                Caption(KindLabel(d.Kind)).At(0, 2), Ui.Text(d.Ip ?? "–", 12, wrap: false).At(0, 3),
                Ui.Text(d.Mac ?? "–", 12, wrap: false).At(0, 4), Ui.Text(d.Vendor ?? "?", 12, wrap: false).At(0, 5),
                Caption(d.Rssi is int r ? $"{r} dBm" : "–").At(0, 6),
                Ui.Text(d.BatteryPct is int b ? $"{b}%" : "–", 12, wrap: false, fg: d.BatteryPct is < 20 ? Solid(Caution) : null).At(0, 7),
                Caption(Ago(d.LastSeen)).At(0, 8));
            _list.Items.Add(row);
            if (d.Id == selectedId) _list.SelectedItem = row;
        }
    }

    private void ShowDetail(Device? d)
    {
        if (d is null)
        {
            _detail.Content = Card(Caption("Chọn một thiết bị để xem chi tiết."));
            return;
        }
        var name = new TextBox { Header = "Tên hiển thị", Text = d.DisplayName };
        var tags = new TextBox { Header = "Nhãn (cách nhau bởi dấu phẩy)", Text = TagsText(d.Tags), PlaceholderText = "Phòng khách, Của con" };
        var notes = new TextBox { Header = "Ghi chú", Text = d.Notes ?? "", AcceptsReturn = true, Height = 64 };
        var trust = new ComboBox { Header = "Mức tin cậy", ItemsSource = new[] { "Tin cậy", "Lạ (cảnh báo)", "Đánh dấu chặn" }, HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedIndex = d.Trust switch { TrustLevel.Trusted => 0, TrustLevel.Blocked => 2, _ => 1 } };
        var save = Btn("Lưu", Glyph.Save, () =>
        {
            var tagJson = System.Text.Json.JsonSerializer.Serialize(tags.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            Host.Devices.Update(d.Id, name.Text.Trim(), trust.SelectedIndex switch { 0 => TrustLevel.Trusted, 2 => TrustLevel.Blocked, _ => TrustLevel.Unknown }, tagJson, notes.Text);
            Render();
            AppServices.Toast("Đã lưu", d.DisplayName);
        }, accent: true);

        var actions = new StackPanel { Spacing = S8 };
        if (d.Ip is not null)
        {
            actions.Children.Add(Btn("Ping", Glyph.Signal, async () =>
            {
                using var p = new Ping();
                var r = await p.SendPingAsync(d.Ip, 1000);
                AppServices.Toast($"Ping {d.Ip}", r.Status == IPStatus.Success ? $"{r.RoundtripTime} ms" : r.Status.ToString(),
                    r.Status == IPStatus.Success ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            }));
            actions.Children.Add(Btn("Mở trang quản trị (web)", Glyph.Globe, () => Windows.System.Launcher.LaunchUriAsync(new Uri($"http://{d.Ip}/")).AsTask()));
        }
        if (d.Mac is not null && d.Kind is DeviceKind.Lan or DeviceKind.SamsungTv)
            actions.Children.Add(Btn("Wake-on-LAN", Glyph.Power, async () => { await WakeOnLan.SendAsync(d.Mac, d.Ip); AppServices.Toast("Đã gửi Wake-on-LAN", d.DisplayName); }));
        if (d.Kind == DeviceKind.SamsungTv && d.Ip is not null && Host.Tvs.Get(d.Id) is null)
            actions.Children.Add(Btn("Quản lý bằng FrameLink", Glyph.Tv, async () =>
            {
                var (id, _) = await Host.Pairing.PairAsync(d.Ip);
                Host.SelectTv(id);
                AppServices.Main.RefreshTvPicker();
                AppServices.Toast("Đã ghép đôi TV", d.DisplayName);
            }, accent: true));
        if (d.Kind is DeviceKind.BtClassic or DeviceKind.Ble && d.Mac is not null && AppServices.Bluetooth is { } bt)
        {
            actions.Children.Add(Btn("Ghép đôi Bluetooth", Glyph.Bluetooth, async () => AppServices.Toast("Ghép đôi", await bt.PairAsync(d.Mac))));
            actions.Children.Add(Btn("Huỷ ghép", Glyph.Close, async () => AppServices.Toast("Huỷ ghép", await bt.UnpairAsync(d.Mac))));
            actions.Children.Add(Btn("Cài đặt Bluetooth (âm thanh)", Glyph.Settings, () => BluetoothService.OpenSettingsAsync()));
        }
        actions.Children.Add(Btn("Gộp với thiết bị khác…", Glyph.Link, () => MergeAsync(d)));
        actions.Children.Add(Btn("Xoá khỏi danh sách", Glyph.Delete, () => { Host.Devices.Delete(d.Id); ShowDetail(null); Render(); }));

        _detail.Content = Card(VStack(S12,
            HStack(S12, Icon(GlyphFor(d), 28), VStack(0, Subtitle(d.DisplayName), Caption($"{KindLabel(d.Kind)} · {d.Vendor ?? "không rõ hãng"}"))),
            Caption($"IP {d.Ip ?? "–"} · MAC {d.Mac ?? "–"}\nThấy lần đầu {Ago(d.FirstSeen)} · lần cuối {Ago(d.LastSeen)}"),
            Strong("Online 24 giờ qua"), History24h(d),
            name, tags, notes, trust, save,
            Strong("Thao tác"), actions));
    }

    /// <summary>Biểu đồ 24 ô theo giờ: xanh = có online trong giờ đó (dựng từ device_events).</summary>
    private UIElement History24h(Device d)
    {
        var now = DateTime.UtcNow;
        var start = now.AddHours(-24);
        var events = Host.Devices.Events(d.Id, start.AddDays(-7).ToString("o"), 2000).OrderBy(e => e.Ts).ToList();
        var online = new bool[24];
        bool state = events.LastOrDefault(e => DateTime.Parse(e.Ts).ToUniversalTime() < start) is { } before
                     ? before.Type is "online" or "new_device" or "command" : false;
        var idx = 0;
        var inWindow = events.Where(e => DateTime.Parse(e.Ts).ToUniversalTime() >= start).ToList();
        for (var h = 0; h < 24; h++)
        {
            var hourEnd = start.AddHours(h + 1);
            if (state) online[h] = true;
            while (idx < inWindow.Count && DateTime.Parse(inWindow[idx].Ts).ToUniversalTime() < hourEnd)
            {
                var t = inWindow[idx].Type;
                if (t is "online" or "new_device") { state = true; online[h] = true; }
                else if (t == "offline") state = false;
                idx++;
            }
        }
        if (d.IsOnline) online[23] = true;
        var bars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        for (var h = 0; h < 24; h++)
        {
            var r = new Rectangle { Width = 10, Height = 24, RadiusX = 2, RadiusY = 2, Fill = online[h] ? Solid(Success) : Res("ControlStrokeColorDefaultBrush") };
            ToolTipService.SetToolTip(r, $"{start.AddHours(h).ToLocalTime():HH}:00 – {(online[h] ? "online" : "offline")}");
            bars.Children.Add(r);
        }
        return VStack(S4, bars, Ui.Grid("*,*").Add(Caption("24 giờ trước").At(0, 0), new TextBlock { Text = "bây giờ", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right }.At(0, 1)));
    }

    private async Task MergeAsync(Device keep)
    {
        var others = Host.Devices.List(kind: keep.Kind).Where(o => o.Id != keep.Id).ToList();
        var combo = new ComboBox { ItemsSource = others.Select(o => $"{o.DisplayName} · {o.Mac} · {Ago(o.LastSeen)}").ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
        var dlg = new ContentDialog
        {
            Title = $"Gộp vào \"{keep.DisplayName}\"",
            Content = VStack(S8, Body("Chọn bản ghi trùng (ví dụ do MAC ngẫu nhiên). Lịch sử sẽ chuyển sang thiết bị này."), combo),
            PrimaryButtonText = "Gộp", CloseButtonText = "Huỷ", XamlRoot = XamlRoot,
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary || combo.SelectedIndex < 0) return;
        Host.Devices.Merge(keep.Id, others[combo.SelectedIndex].Id);
        Render();
    }

    public static string GlyphFor(Device d)
    {
        var n = (d.DisplayName + " " + d.Vendor).ToLowerInvariant();
        if (d.Kind == DeviceKind.SamsungTv) return Glyph.Tv;
        if (n.Contains("phone") || n.Contains("iphone") || n.Contains("galaxy") || n.Contains("ngẫu nhiên")) return Glyph.Phone;
        if (n.Contains("bud") || n.Contains("airpod") || n.Contains("headphone") || n.Contains("tai nghe") || n.Contains("bose") || n.Contains("jbl")) return Glyph.Headphone;
        if (n.Contains("mouse") || n.Contains("chuột") || n.Contains("mx ")) return Glyph.Mouse;
        if (n.Contains("print") || n.Contains("brother") || n.Contains("canon") || n.Contains("epson")) return Glyph.Printer;
        if (n.Contains("tp-link") || n.Contains("router") || n.Contains("ubiquiti") || n.Contains("netgear") || n.Contains("asus")) return Glyph.Router;
        return d.Kind is DeviceKind.BtClassic or DeviceKind.Ble ? Glyph.Bluetooth : Glyph.Pc;
    }

    private static string KindLabel(string k) => k switch
    {
        DeviceKind.SamsungTv => "Samsung TV",
        DeviceKind.Lan => "Wi-Fi / LAN",
        DeviceKind.BtClassic => "Bluetooth",
        DeviceKind.Ble => "Bluetooth LE",
        _ => k,
    };

    private static string TagsText(string? json)
    {
        if (string.IsNullOrEmpty(json)) return "";
        try { return string.Join(", ", System.Text.Json.JsonSerializer.Deserialize<string[]>(json) ?? Array.Empty<string>()); }
        catch { return json; }
    }

    public static string Ago(string iso)
    {
        if (!DateTime.TryParse(iso, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var t)) return "–";
        var d = DateTime.UtcNow - t;
        return d.TotalMinutes < 1 ? "vừa xong" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} phút trước"
             : d.TotalDays < 1 ? $"{(int)d.TotalHours} giờ trước" : $"{(int)d.TotalDays} ngày trước";
    }
}
