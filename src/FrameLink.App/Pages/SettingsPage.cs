using System.IO.Compression;
using FrameLink.App.Infrastructure;
using FrameLink.App.Services;
using FrameLink.Core.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using static FrameLink.App.Infrastructure.Ui;

namespace FrameLink.App.Pages;

/// <summary>Cài đặt (mục 9.2): TV đã ghép, phím tắt, khởi động, quyền riêng tư, sao lưu/khôi phục, chẩn đoán.</summary>
public sealed class SettingsPage : PageBase
{
    private readonly StackPanel _tvs = new() { Spacing = S8 };
    private readonly ToggleSwitch _startup = new() { Header = "Khởi động cùng Windows", OnContent = "Bật", OffContent = "Tắt" };
    private readonly ToggleSwitch _tray = new() { Header = "Đóng cửa sổ = thu nhỏ xuống khay", OnContent = "Bật", OffContent = "Tắt" };
    private readonly ToggleSwitch _lan = new() { Header = "Cho phép quét thiết bị LAN (subnet hiện tại)", OnContent = "Bật", OffContent = "Tắt" };
    private readonly ToggleSwitch _ble = new() { Header = "Quét Bluetooth LE xung quanh (RSSI, nhận biết điện thoại rời đi)", OnContent = "Bật", OffContent = "Tắt" };
    private readonly NumberBox _retention = new() { Header = "Giữ lịch sử thiết bị (ngày)", Minimum = 7, Maximum = 365, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
    private bool _loading;

    public SettingsPage()
    {
        _startup.Toggled += (_, _) => { if (!_loading) Ui.Run(() => { StartupService.Set(_startup.IsOn); return Task.CompletedTask; }); };
        _tray.Toggled += (_, _) => { if (!_loading) Host.Settings.Set("minimize_to_tray", _tray.IsOn.ToString().ToLowerInvariant()); };
        _lan.Toggled += (_, _) =>
        {
            if (_loading) return;
            Host.Settings.Set("lan_scan_enabled", _lan.IsOn.ToString().ToLowerInvariant());
            if (_lan.IsOn) App.Current.StartBackgroundScanning();
        };
        _ble.Toggled += (_, _) =>
        {
            if (_loading) return;
            Host.Settings.Set("ble_scan_enabled", _ble.IsOn.ToString().ToLowerInvariant());
            if (_ble.IsOn) AppServices.Bluetooth?.Start(true); else AppServices.Bluetooth?.StopBleScan();
        };
        _retention.ValueChanged += (_, _) => { if (!_loading && !double.IsNaN(_retention.Value)) Host.Settings.Set("events_retention_days", ((int)_retention.Value).ToString()); };

        var hotkeys = VStack(S4,
            Row("Ctrl+Alt+↑ / ↓", "Âm lượng TV"), Row("Ctrl+Alt+A", "Art Mode (nhấn ngắn nút nguồn)"),
            Row("Ctrl+Alt+R", "Mở mini remote"), Row("Ctrl+Alt+H", "Home trên TV"),
            Row("Ctrl+1 … Ctrl+7, Ctrl+,", "Chuyển trang trong FrameLink"),
            Caption("Hotkey toàn cục chỉ hoạt động trong phiên Windows của bạn. Macro có thể gán thêm hotkey dạng Ctrl+Alt+<phím>."));

        Content = PageScroll("Cài đặt", VStack(S16,
            Section("TV đã ghép", _tvs, Btn("Thêm TV", Glyph.Add, () => AppServices.Main.ShowOnboarding(), accent: true)),
            Section("Chung", VStack(S12, _startup, _tray)),
            Section("Phím tắt", hotkeys),
            Section("Quyền riêng tư", VStack(S12, _lan, _ble, _retention,
                Caption("Không có telemetry. Mọi dữ liệu nằm trên máy này (%LOCALAPPDATA%\\FrameLink). Token TV lưu trong Windows Credential Locker, không nằm trong database."))),
            Section("Sao lưu / khôi phục", VStack(S8, HStack(S8, Btn("Xuất JSON", Glyph.Save, ExportAsync), Btn("Nhập JSON", Glyph.Folder, ImportAsync)),
                Caption("Bản sao lưu không chứa token; sau khi khôi phục trên máy mới cần ghép đôi lại TV."))),
            Section("Chẩn đoán", HStack(S8, Btn("Mở thư mục log", Glyph.Folder, () => Windows.System.Launcher.LaunchFolderPathAsync(Path.Combine(Host.DataDirectory, "logs")).AsTask()),
                Btn("Xuất file chẩn đoán", Glyph.Upload, ExportDiagnosticsAsync))),
            Section("Giới thiệu", VStack(S8, Body($"FrameLink {typeof(App).Assembly.GetName().Version}"),
                Caption("Samsung không công bố tài liệu chính thức cho API điều khiển TV từ máy tính. FrameLink dùng giao thức do cộng đồng phân tích ngược (samsungtvws, Home Assistant) và tự dò khả năng của từng TV; một số tính năng có thể thay đổi theo firmware.")))));
    }

    private static UIElement Row(string keys, string what) => Ui.Grid("220,*").Add(Strong(keys).At(0, 0), Body(what).At(0, 1));

    public override void OnShown()
    {
        _loading = true;
        _startup.IsOn = StartupService.IsEnabled;
        _tray.IsOn = Host.Settings.GetBool("minimize_to_tray", true);
        _lan.IsOn = Host.Settings.GetBool("lan_scan_enabled");
        _ble.IsOn = Host.Settings.GetBool("ble_scan_enabled");
        _retention.Value = Host.Settings.GetInt("events_retention_days", 90);
        _loading = false;
        RenderTvs();
    }

    private void RenderTvs()
    {
        _tvs.Children.Clear();
        var list = Host.Tvs.List();
        if (list.Count == 0) _tvs.Children.Add(Caption("Chưa ghép TV nào."));
        foreach (var t in list)
        {
            var tv = t;
            var current = tv.DeviceId == Host.CurrentTvId;
            var caps = tv.Capabilities;
            var row = Ui.Grid("Auto,*,Auto,Auto,Auto", colSpacing: S8);
            row.Add(Icon(Glyph.Tv, 24).At(0, 0),
                VStack(0, Strong(tv.DisplayName + (current ? "  (đang chọn)" : "")),
                    Caption($"{tv.ModelName} · {tv.Ip} · firmware {tv.Firmware} · Art {(caps.Art ? "✓" : "✗")} · App {(caps.AppList ? "✓" : "✗")} · WoL {(caps.WakeOnLan ? "✓" : "✗")}")).At(0, 1),
                Btn("Chọn", null, () => { Host.SelectTv(tv.DeviceId); AppServices.Main.RefreshTvPicker(); RenderTvs(); }).At(0, 2),
                Btn("Ghép lại", Glyph.Link, async () =>
                {
                    Host.Tvs.ClearCertificate(tv.DeviceId);
                    await Host.Pairing.PairAsync(tv.Ip);
                    await Host.ResetSessionAsync(tv.DeviceId);
                    AppServices.Toast("Đã ghép lại", tv.DisplayName);
                    RenderTvs();
                }).At(0, 3),
                Btn("Xoá", Glyph.Delete, async () =>
                {
                    var dlg = new ContentDialog { Title = $"Xoá {tv.DisplayName}?", Content = "Xoá TV khỏi FrameLink (danh sách app, ảnh đã đồng bộ, token). TV không bị thay đổi.", PrimaryButtonText = "Xoá", CloseButtonText = "Huỷ", XamlRoot = XamlRoot };
                    if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
                    await Host.ResetSessionAsync(tv.DeviceId);
                    if (tv.TokenRef is not null) Host.Secrets.Remove(tv.TokenRef);
                    Host.Devices.Delete(tv.DeviceId);
                    Host.CurrentTvId = Host.Tvs.List().FirstOrDefault()?.DeviceId;
                    AppServices.Main.RefreshTvPicker();
                    RenderTvs();
                }).At(0, 4));
            _tvs.Children.Add(row);
        }
    }

    private static nint Hwnd => WinRT.Interop.WindowNative.GetWindowHandle(AppServices.Main);

    private async Task ExportAsync()
    {
        var picker = new FileSavePicker { SuggestedFileName = $"framelink-backup-{DateTime.Now:yyyyMMdd}" };
        picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        await File.WriteAllTextAsync(file.Path, Host.Backup.Export());
        AppServices.Toast("Đã xuất bản sao lưu", file.Path);
    }

    private async Task ImportAsync()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".json");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        var dlg = new ContentDialog { Title = "Khôi phục từ bản sao lưu?", Content = "Cấu hình hiện tại (TV, app, nhóm, macro, quy tắc, cài đặt) sẽ bị thay thế.", PrimaryButtonText = "Khôi phục", CloseButtonText = "Huỷ", XamlRoot = XamlRoot };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        var n = Host.Backup.Import(await File.ReadAllTextAsync(file.Path));
        AppServices.Main.RefreshTvPicker();
        AppServices.Toast("Đã khôi phục", $"{n} bản ghi. Hãy ghép đôi lại TV nếu đây là máy mới.");
        OnShown();
    }

    /// <summary>Gói log (đã che token, MAC giữ 3 byte đầu) thành zip để gửi khi cần hỗ trợ.</summary>
    private async Task ExportDiagnosticsAsync()
    {
        var picker = new FileSavePicker { SuggestedFileName = $"framelink-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}" };
        picker.FileTypeChoices.Add("Zip", new List<string> { ".zip" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        await Task.Run(() =>
        {
            using var zip = ZipFile.Open(file.Path, ZipArchiveMode.Create);
            foreach (var log in Directory.EnumerateFiles(Path.Combine(Host.DataDirectory, "logs"), "*.log"))
            {
                var entry = zip.CreateEntry(Path.GetFileName(log));
                using var w = new StreamWriter(entry.Open());
                using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var r = new StreamReader(fs);
                while (r.ReadLine() is { } line) w.WriteLine(Log.Redact(line));
            }
            var info = zip.CreateEntry("tv-profiles.txt");
            using var iw = new StreamWriter(info.Open());
            foreach (var t in Host.Tvs.List())
                iw.WriteLine(Log.Redact($"{t.ModelName} fw={t.Firmware} caps={System.Text.Json.JsonSerializer.Serialize(t.Capabilities)} mac={t.WifiMac}"));
        });
        AppServices.Toast("Đã xuất file chẩn đoán", file.Path);
    }
}
