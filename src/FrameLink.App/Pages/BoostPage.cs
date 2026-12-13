using System.Text.Json;
using FrameLink.App.Infrastructure;
using FrameLink.Core.Protocol;
using FrameLink.Core.Services;
using FrameLink.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FrameLink.App.Infrastructure.Ui;

namespace FrameLink.App.Pages;

/// <summary>
/// Tối ưu (mục 5.3 + 9.5): nút TV Boost lớn với tiến trình từng bước, điểm trước/sau,
/// lịch tự động, danh sách giữ lại (whitelist) và lịch sử chạy.
/// </summary>
public sealed class BoostPage : PageBase
{
    private const string RuleName = "TV Boost theo lịch";
    private readonly ProgressBar _progress = new() { Maximum = 100, Height = 6 };
    private readonly TextBlock _stepText = Caption("Sẵn sàng");
    private readonly StackPanel _steps = new() { Orientation = Orientation.Horizontal, Spacing = S16 };
    private readonly TextBlock _result = Subtitle("");
    private readonly CheckBox _cold = new() { Content = "Khởi động lại sạch (cold reboot): tắt hẳn → chờ 15 giây → bật lại bằng Wake-on-LAN" };
    private readonly ToggleSwitch _schedOn = new() { Header = "Chạy tự động hằng ngày", OnContent = "Bật", OffContent = "Tắt" };
    private readonly TimePicker _schedTime = new() { ClockIdentifier = "24HourClock", MinuteIncrement = 5 };
    private readonly CheckBox _schedCold = new() { Content = "Kèm cold reboot" };
    private readonly StackPanel _whitelist = new() { Spacing = S4 };
    private readonly StackPanel _history = new() { Spacing = S4 };
    private readonly Button _boostBtn;
    private bool _loading;

    public BoostPage()
    {
        _boostBtn = new Button
        {
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            Padding = new Thickness(S32, S16, S32, S16),
            Content = HStack(S12, Icon(Glyph.Boost, 28), VStack(0, Ui.Text("TV Boost", 20, true), Caption("Dọn app nền để TV mượt hơn"))),
        };
        _boostBtn.Click += (_, _) => Ui.Run(RunBoostAsync, _boostBtn);
        SetSteps(-1);

        _schedOn.Toggled += (_, _) => SaveSchedule();
        _schedTime.SelectedTimeChanged += (_, _) => SaveSchedule();
        _schedCold.Click += (_, _) => SaveSchedule();

        var main = Card(VStack(S16, HStack(S24, _boostBtn, VStack(S8, _cold, Caption("Không có API giải phóng RAM trực tiếp; TV Boost tự động hoá những thao tác TV vốn có."))),
            _steps, _progress, _stepText, _result), S24);

        var schedule = Section("Lịch tự động", VStack(S12, _schedOn, HStack(S16, _schedTime, _schedCold),
            Caption("Chỉ chạy khi TV không đang phát nội dung. FrameLink cần đang chạy (thu nhỏ xuống khay).")));

        var care = Section("Chăm sóc thiết bị (Device Care) · Beta", VStack(S8,
            Body("Đường dẫn menu khác nhau theo năm model nên FrameLink không bấm thay. Mở Cài đặt trên TV rồi chọn: Hỗ trợ → Chăm sóc thiết bị → Bắt đầu."),
            HStack(S8, Btn("Mở Cài đặt trên TV", Glyph.Settings, () => RequireSession().RunAsync((c, t) => c.SendKeyAsync(SamsungKeys.Menu, t))),
                Btn("Ghi macro riêng…", Glyph.Record, () => AppServices.Main.Navigate("remote")))));

        var cols = Ui.Grid("*,*", colSpacing: S16);
        cols.Add(Section("Giữ lại khi Boost (whitelist)", _whitelist).At(0, 0), Section("Lịch sử chạy", _history).At(0, 1));

        Content = PageScroll("Tối ưu", VStack(S16, main, schedule, care, cols));
    }

    public override void OnShown()
    {
        LoadSchedule();
        RenderWhitelist();
        RenderHistory();
    }

    private void SetSteps(int active)
    {
        string[] names = { "Quét", "Đóng app", "Khởi động lại", "Xong" };
        _steps.Children.Clear();
        for (var i = 0; i < names.Length; i++)
        {
            var done = i < active;
            var color = done ? Success : i == active ? FrameGold : Neutral;
            _steps.Children.Add(HStack(S8, Icon(done ? Glyph.Ok : Glyph.Clock, 14, Solid(color)), Ui.Text(names[i], wrap: false, fg: Solid(color))));
        }
    }

    private async Task RunBoostAsync()
    {
        var s = RequireSession();
        if (_cold.IsChecked == true)
        {
            var playing = (await Host.Catalog.RunningAppsAsync(s)).Any(r => r.Visible);
            var dlg = new ContentDialog
            {
                Title = "Khởi động lại TV?",
                Content = playing ? "TV đang phát nội dung. Cold reboot sẽ tắt hẳn TV khoảng 30–60 giây." : "TV sẽ tắt hẳn rồi bật lại sau khoảng 30–60 giây.",
                PrimaryButtonText = "Khởi động lại", CloseButtonText = "Huỷ", XamlRoot = XamlRoot,
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        }

        _result.Text = "";
        var progress = new Progress<BoostProgress>(p =>
        {
            _progress.Value = p.Percent ?? _progress.Value;
            _stepText.Text = p.Message;
            SetSteps(p.Step switch
            {
                BoostStep.Scanning => 0,
                BoostStep.Closing => 1,
                BoostStep.ColdReboot or BoostStep.WaitingForTv => 2,
                _ => 4,
            });
        });
        var r = await Host.Boost.RunAsync(s, new BoostOptions { ColdReboot = _cold.IsChecked == true }, progress);
        _result.Text = r.SkippedReason ?? $"Điểm sức khoẻ: {r.ScoreBefore} → {r.ScoreAfter}";
        AppServices.Toast("TV Boost xong", r.ClosedApps.Count == 0 ? "Không có app nền cần đóng." : "Đã đóng: " + string.Join(", ", r.ClosedApps));
        RenderHistory();
    }

    private AutomationRecord? Rule() => Host.Automations.List().FirstOrDefault(a => a.Name == RuleName);

    private void LoadSchedule()
    {
        _loading = true;
        var r = Rule();
        _schedOn.IsOn = r?.Enabled == true;
        var at = Host.Settings.Get("boost_schedule", "03:00");
        _schedTime.SelectedTime = TimeSpan.TryParse(at, out var t) ? t : new TimeSpan(3, 0, 0);
        _schedCold.IsChecked = Host.Settings.GetBool("boost_cold_reboot");
        _loading = false;
    }

    private void SaveSchedule()
    {
        if (_loading) return;
        var at = (_schedTime.SelectedTime ?? new TimeSpan(3, 0, 0)).ToString(@"hh\:mm");
        Host.Settings.Set("boost_schedule", at);
        Host.Settings.Set("boost_cold_reboot", (_schedCold.IsChecked == true).ToString().ToLowerInvariant());
        var r = Rule() ?? new AutomationRecord { Name = RuleName };
        r.Enabled = _schedOn.IsOn;
        r.Trigger = AutomationEngine.Json(new { type = "daily", at });
        r.Actions = AutomationEngine.Json(new[] { new { type = "tv.boost", coldReboot = _schedCold.IsChecked == true } });
        Host.Automations.Save(r);
    }

    private void RenderWhitelist()
    {
        _whitelist.Children.Clear();
        var s = Session;
        if (s is null) return;
        var apps = Host.Apps.List(s.Profile.DeviceId);
        if (apps.Count == 0) { _whitelist.Children.Add(Caption("Đồng bộ danh sách app ở trang Ứng dụng trước.")); return; }
        foreach (var a in apps)
        {
            var app = a;
            var cb = new CheckBox { Content = app.DisplayName, IsChecked = app.KeepAlive };
            cb.Click += (_, _) => Host.Catalog.SetKeepAlive(s, app.AppId, cb.IsChecked == true);
            _whitelist.Children.Add(cb);
        }
    }

    private void RenderHistory()
    {
        _history.Children.Clear();
        var s = Session;
        if (s is null) return;
        var runs = Host.Devices.Events(s.Profile.DeviceId, DateTime.UtcNow.AddDays(-30).ToString("o"), 200)
            .Where(e => e.Type == "command" && e.Payload?.Contains("tv.boost") == true).Take(15).ToList();
        if (runs.Count == 0) { _history.Children.Add(Caption("Chưa chạy lần nào.")); return; }
        foreach (var e in runs)
        {
            using var doc = JsonDocument.Parse(e.Payload!);
            var p = doc.RootElement;
            var closed = p.TryGetProperty("closed", out var c) ? c.GetArrayLength() : 0;
            var reboot = p.TryGetProperty("rebooted", out var rb) && rb.GetBoolean();
            var before = p.TryGetProperty("before", out var b) ? b.GetInt32() : 0;
            var after = p.TryGetProperty("after", out var af) ? af.GetInt32() : 0;
            var when = DateTime.Parse(e.Ts).ToLocalTime();
            _history.Children.Add(Ui.Grid("140,*,Auto", colSpacing: S8).Add(
                Caption(when.ToString("dd/MM HH:mm")).At(0, 0),
                Body($"Đóng {closed} app{(reboot ? " · cold reboot" : "")}").At(0, 1),
                Strong($"{before} → {after}").At(0, 2)));
        }
    }
}
