using System.Text.Json.Nodes;
using FrameLink.App.Infrastructure;
using FrameLink.Core.Models;
using FrameLink.Core.Services;
using FrameLink.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FrameLink.App.Infrastructure.Ui;

namespace FrameLink.App.Pages;

/// <summary>Tự động hoá (mục 5.5 + 9.5): trình tạo quy tắc dạng câu "Khi […] thì […]", nút "Chạy thử", nhật ký chạy.</summary>
public sealed class AutomationPage : PageBase
{
    private static readonly (string Type, string Label)[] TriggerTypes =
    {
        ("daily", "mỗi ngày lúc"), ("interval", "mỗi N phút"), ("pc_lock", "PC khoá màn hình"),
        ("pc_unlock", "PC mở khoá"), ("bt_away", "thiết bị Bluetooth của tôi rời đi quá"),
    };
    private static readonly (string Type, string Label)[] Actions =
    {
        ("tv.art_mode", "chuyển Art Mode"), ("tv.power_off", "tắt hẳn TV"), ("tv.wake", "bật TV (WoL)"),
        ("app.launch", "mở app"), ("tv.boost", "chạy TV Boost"), ("art.rotate", "đổi tranh theo giờ"), ("key", "gửi phím"),
    };

    private readonly ComboBox _trigger = new() { ItemsSource = TriggerTypes.Select(t => t.Label).ToList(), SelectedIndex = 0 };
    private readonly TimePicker _at = new() { ClockIdentifier = "24HourClock", SelectedTime = new TimeSpan(22, 30, 0) };
    private readonly NumberBox _minutes = new() { Minimum = 1, Maximum = 1440, Value = 10, Width = 100, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
    private readonly ComboBox _btDevice = new() { PlaceholderText = "Chọn điện thoại", MinWidth = 220 };
    private readonly ComboBox _action = new() { ItemsSource = Actions.Select(a => a.Label).ToList(), SelectedIndex = 0 };
    private readonly ComboBox _app = new() { PlaceholderText = "Chọn app", MinWidth = 180 };
    private readonly TextBox _key = new() { PlaceholderText = "KEY_HOME", Width = 140 };
    private readonly TextBox _name = new() { PlaceholderText = "Tên quy tắc (tuỳ chọn)", Width = 240 };
    private readonly StackPanel _triggerParams = new() { Orientation = Orientation.Horizontal, Spacing = S8 };
    private readonly StackPanel _actionParams = new() { Orientation = Orientation.Horizontal, Spacing = S8 };
    private readonly StackPanel _rules = new() { Spacing = S8 };
    private readonly StackPanel _runs = new() { Spacing = S4 };

    public AutomationPage()
    {
        _trigger.SelectionChanged += (_, _) => UpdateParams();
        _action.SelectionChanged += (_, _) => UpdateParams();

        var sentence = new StackPanel { Orientation = Orientation.Horizontal, Spacing = S8 };
        sentence.Children.Add(Strong("Khi"));
        sentence.Children.Add(_trigger);
        sentence.Children.Add(_triggerParams);
        sentence.Children.Add(Strong("thì"));
        sentence.Children.Add(_action);
        sentence.Children.Add(_actionParams);
        foreach (var c in sentence.Children.OfType<FrameworkElement>()) c.VerticalAlignment = VerticalAlignment.Center;

        var builder = Section("Tạo quy tắc", VStack(S12,
            new ScrollViewer { Content = sentence, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled },
            HStack(S8, _name, Btn("Chạy thử", Glyph.Play, TestAsync), Btn("Thêm quy tắc", Glyph.Add, Add, accent: true)),
            Caption("Ví dụ: Khi thiết bị Bluetooth của tôi rời đi quá 10 phút thì tắt hẳn TV. FrameLink cần đang chạy (có thể thu nhỏ xuống khay).")));

        var cols = Ui.Grid("3*,2*", colSpacing: S16);
        cols.Add(Section("Quy tắc", _rules).At(0, 0), Section("Nhật ký chạy", _runs).At(0, 1));
        Content = PageScroll("Tự động hoá", VStack(S16, builder, cols));
        UpdateParams();
        Host.Automation.RuleExecuted += (_, _) => AppServices.OnUi(RenderRuns);
    }

    public override void OnShown()
    {
        _app.Items.Clear();
        if (Session is { } s) foreach (var a in Host.Apps.List(s.Profile.DeviceId)) _app.Items.Add(a.DisplayName);
        _btDevice.Items.Clear();
        foreach (var d in Host.Devices.List().Where(d => d.Kind is DeviceKind.Ble or DeviceKind.BtClassic && d.Mac is not null))
            _btDevice.Items.Add(new ComboBoxItem { Content = $"{d.DisplayName} ({d.Mac})", Tag = d.Mac });
        RenderRules();
        RenderRuns();
    }

    private void UpdateParams()
    {
        _triggerParams.Children.Clear();
        switch (TriggerTypes[Math.Max(0, _trigger.SelectedIndex)].Type)
        {
            case "daily": _triggerParams.Children.Add(_at); break;
            case "interval": _triggerParams.Children.Add(_minutes); _triggerParams.Children.Add(Body("phút")); break;
            case "bt_away":
                _triggerParams.Children.Add(_minutes); _triggerParams.Children.Add(Body("phút:"));
                _triggerParams.Children.Add(_btDevice); break;
        }
        _actionParams.Children.Clear();
        switch (Actions[Math.Max(0, _action.SelectedIndex)].Type)
        {
            case "app.launch": _actionParams.Children.Add(_app); break;
            case "key": _actionParams.Children.Add(_key); break;
        }
        foreach (var c in _triggerParams.Children.Concat(_actionParams.Children).OfType<FrameworkElement>()) c.VerticalAlignment = VerticalAlignment.Center;
    }

    private AutomationRecord Build()
    {
        var t = TriggerTypes[Math.Max(0, _trigger.SelectedIndex)];
        var a = Actions[Math.Max(0, _action.SelectedIndex)];
        object trigger = t.Type switch
        {
            "daily" => new { type = "daily", at = (_at.SelectedTime ?? TimeSpan.Zero).ToString(@"hh\:mm") },
            "interval" => new { type = "interval", minutes = (int)_minutes.Value },
            "bt_away" => new { type = "bt_away", minutes = (int)_minutes.Value,
                address = (_btDevice.SelectedItem as ComboBoxItem)?.Tag as string ?? throw new InvalidOperationException("Chọn thiết bị Bluetooth (cần bật quét Bluetooth ở trang Thiết bị).") },
            _ => new { type = t.Type },
        };
        object action = a.Type switch
        {
            "app.launch" => new { type = a.Type, app = _app.SelectedItem as string ?? throw new InvalidOperationException("Chọn app cần mở.") },
            "key" => new { type = a.Type, key = _key.Text.Trim().ToUpperInvariant() },
            _ => new { type = a.Type },
        };
        var desc = $"Khi {t.Label}{TriggerSuffix(trigger)} thì {a.Label}{ActionSuffix(action)}";
        return new AutomationRecord
        {
            Name = string.IsNullOrWhiteSpace(_name.Text) ? desc : _name.Text.Trim(),
            Enabled = true,
            Trigger = AutomationEngine.Json(trigger),
            Actions = AutomationEngine.Json(new[] { action }),
        };
    }

    private static string TriggerSuffix(object t) => JsonNode.Parse(AutomationEngine.Json(t)) is JsonObject o
        ? (o["at"] is { } at ? $" {at}" : o["minutes"] is { } m ? $" {m} phút" : "") : "";

    private static string ActionSuffix(object a) => JsonNode.Parse(AutomationEngine.Json(a)) is JsonObject o
        ? (o["app"] is { } app ? $" {app}" : o["key"] is { } k ? $" {k}" : "") : "";

    private void Add()
    {
        Host.Automations.Save(Build());
        _name.Text = "";
        RenderRules();
    }

    /// <summary>Chạy thử quy tắc đang soạn: lưu tạm ở trạng thái tắt, chạy, báo kết quả, rồi xoá.</summary>
    private async Task TestAsync()
    {
        var r = Build();
        r.Enabled = false;
        r.Name = "[Chạy thử] " + r.Name;
        r.Id = Host.Automations.Save(r);
        string? result = null;
        void Capture(string name, string status) { if (name == r.Name) result = status; }
        Host.Automation.RuleExecuted += Capture;
        try { await Host.Automation.ExecuteAsync(r); }
        finally
        {
            Host.Automation.RuleExecuted -= Capture;
            Host.Automations.Delete(r.Id);
        }
        AppServices.Toast("Kết quả chạy thử", result ?? "", result?.StartsWith("ok") == true ? InfoBarSeverity.Success : InfoBarSeverity.Error);
    }

    private void RenderRules()
    {
        _rules.Children.Clear();
        var rules = Host.Automations.List();
        if (rules.Count == 0) _rules.Children.Add(Caption("Chưa có quy tắc nào."));
        foreach (var r in rules)
        {
            var rule = r;
            var toggle = new ToggleSwitch { IsOn = rule.Enabled, OnContent = "", OffContent = "", MinWidth = 0 };
            toggle.Toggled += (_, _) => { rule.Enabled = toggle.IsOn; Host.Automations.Save(rule); };
            var row = Ui.Grid("Auto,*,Auto,Auto", colSpacing: S8);
            row.Add(toggle.At(0, 0),
                VStack(0, Strong(rule.Name), Caption(rule.LastRun is null ? "Chưa chạy" : $"Chạy lần cuối {DevicesPage.Ago(rule.LastRun)}")).At(0, 1),
                IconBtn(Glyph.Play, "Chạy thử ngay", async () => { await Host.Automation.ExecuteAsync(rule); RenderRules(); RenderRuns(); }, 36).At(0, 2),
                IconBtn(Glyph.Delete, "Xoá", () => { Host.Automations.Delete(rule.Id); RenderRules(); return Task.CompletedTask; }, 36).At(0, 3));
            _rules.Children.Add(row);
        }
    }

    private void RenderRuns()
    {
        _runs.Children.Clear();
        var runs = Host.Automations.Runs(30);
        if (runs.Count == 0) _runs.Children.Add(Caption("Chưa có lần chạy nào."));
        foreach (var r in runs)
        {
            _runs.Children.Add(HStack(S8,
                Icon(r.Status == "ok" ? Glyph.Ok : Glyph.Warning, 12, Solid(r.Status == "ok" ? Success : Critical)),
                Caption($"{DateTime.Parse(r.StartedAt).ToLocalTime():dd/MM HH:mm}"),
                Ui.Text($"{r.AutomationName}: {r.Detail}", 12)));
        }
    }
}
