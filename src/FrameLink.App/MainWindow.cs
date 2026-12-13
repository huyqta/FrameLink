using FrameLink.App.Infrastructure;
using FrameLink.App.Pages;
using FrameLink.Core.Models;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using static FrameLink.App.Infrastructure.Ui;

namespace FrameLink.App;

/// <summary>
/// Cửa sổ chính (mục 9.2): thanh trạng thái TV luôn hiển thị phía trên, NavigationView bên trái,
/// nền Mica, toast góc dưới phải, phím tắt Ctrl+1…7 / Ctrl+,.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly Grid _root = new();
    private readonly Grid _shell = new();
    private readonly NavigationView _nav = new();
    private readonly ComboBox _tvPicker = new() { MinWidth = 220, PlaceholderText = "Chưa có TV" };
    private readonly Microsoft.UI.Xaml.Shapes.Ellipse _dot;
    private readonly TextBlock _statusText;
    private readonly Button _actionBtn;
    private readonly InfoBar _toast = new() { IsOpen = false, MaxWidth = 420, Margin = new Thickness(S16) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Dictionary<string, PageBase> _pages = new();
    private readonly Dictionary<string, Func<PageBase>> _factories = new()
    {
        ["dashboard"] = () => new DashboardPage(),
        ["remote"] = () => new RemotePage(),
        ["apps"] = () => new AppsPage(),
        ["boost"] = () => new BoostPage(),
        ["art"] = () => new ArtPage(),
        ["devices"] = () => new DevicesPage(),
        ["automation"] = () => new AutomationPage(),
        ["settings"] = () => new SettingsPage(),
    };
    private string _current = "dashboard";
    private bool _updatingPicker;

    public bool ReallyClose { get; set; }

    public MainWindow()
    {
        Title = "FrameLink";
        SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "FrameLink.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));

        // ── Thanh trạng thái trên cùng ──
        var status = StatusDot(Neutral, "Chưa kết nối", out _dot, out _statusText);
        _actionBtn = Btn("Bật TV", Glyph.Power, OnStatusActionAsync);
        _actionBtn.Visibility = Visibility.Collapsed;
        _tvPicker.SelectionChanged += (_, _) =>
        {
            if (_updatingPicker || _tvPicker.SelectedItem is not ComboBoxItem { Tag: long id }) return;
            AppServices.Host.SelectTv(id);
            Ui.Run(async () => { await AppServices.Host.GetSession()!.StartAsync(); UpdateStatus(); });
            CurrentPage?.OnShown();
        };
        var bar = Ui.Grid("Auto,*,Auto,Auto", colSpacing: S16);
        bar.Padding = new Thickness(S16, S8, S16, S8);
        bar.Add(HStack(S12, Icon(Glyph.Tv, 18), _tvPicker).At(0, 0), status.At(0, 2), _actionBtn.At(0, 3));
        status.VerticalAlignment = VerticalAlignment.Center;

        // ── Thanh điều hướng ──
        _nav.PaneDisplayMode = NavigationViewPaneDisplayMode.Left;
        _nav.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
        _nav.IsSettingsVisible = false;
        _nav.OpenPaneLength = 220;
        AddNav("Tổng quan", Glyph.Home, "dashboard", "Ctrl+1");
        AddNav("Điều khiển", Glyph.Remote, "remote", "Ctrl+2");
        AddNav("Ứng dụng", Glyph.Apps, "apps", "Ctrl+3");
        AddNav("Tối ưu", Glyph.Boost, "boost", "Ctrl+4");
        AddNav("Art Studio", Glyph.Art, "art", "Ctrl+5");
        AddNav("Thiết bị", Glyph.Devices, "devices", "Ctrl+6");
        AddNav("Tự động hoá", Glyph.Automation, "automation", "Ctrl+7");
        _nav.FooterMenuItems.Add(new NavigationViewItem { Content = "Cài đặt", Icon = new FontIcon { Glyph = Glyph.Settings }, Tag = "settings" });
        _nav.SelectionChanged += (_, e) =>
        {
            if (e.SelectedItemContainer?.Tag is string tag) Navigate(tag, fromNav: true);
        };

        _shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _shell.Add(bar.At(0, 0), _nav.At(1, 0));

        _toast.HorizontalAlignment = HorizontalAlignment.Right;
        _toast.VerticalAlignment = VerticalAlignment.Bottom;
        _toastTimer.Tick += (_, _) => { _toast.IsOpen = false; _toastTimer.Stop(); };
        _root.Children.Add(_shell);
        _root.Children.Add(_toast);
        Content = _root;

        AddAccelerators();
        _statusTimer.Tick += (_, _) => UpdateStatus();
        _statusTimer.Start();

        AppServices.Host.TvStateChanged += (_, _) => AppServices.OnUi(() =>
        {
            UpdateStatus();
            CurrentPage?.OnTvStateChanged();
        });

        // Đóng cửa sổ = thu xuống khay (app vẫn chạy lịch TV Boost / đổi tranh)
        AppWindow.Closing += (_, e) =>
        {
            if (ReallyClose || !AppServices.Host.Settings.GetBool("minimize_to_tray", true)) return;
            e.Cancel = true;
            AppWindow.Hide();
        };
    }

    private PageBase? CurrentPage => _pages.GetValueOrDefault(_current);

    private void AddNav(string text, string glyph, string tag, string shortcut)
    {
        var item = new NavigationViewItem { Content = text, Icon = new FontIcon { Glyph = glyph }, Tag = tag };
        ToolTipService.SetToolTip(item, $"{text} ({shortcut})");
        _nav.MenuItems.Add(item);
    }

    private void AddAccelerators()
    {
        string[] order = { "dashboard", "remote", "apps", "boost", "art", "devices", "automation" };
        for (var i = 0; i < order.Length; i++)
        {
            var tag = order[i];
            var acc = new KeyboardAccelerator { Key = VirtualKey.Number1 + i, Modifiers = VirtualKeyModifiers.Control };
            acc.Invoked += (_, e) => { Navigate(tag); e.Handled = true; };
            _root.KeyboardAccelerators.Add(acc);
        }
        var settings = new KeyboardAccelerator { Key = (VirtualKey)0xBC, Modifiers = VirtualKeyModifiers.Control }; // Ctrl+,
        settings.Invoked += (_, e) => { Navigate("settings"); e.Handled = true; };
        _root.KeyboardAccelerators.Add(settings);
        _root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    public void Navigate(string tag, bool fromNav = false)
    {
        if (!_factories.ContainsKey(tag)) return;
        _current = tag;
        if (!_pages.TryGetValue(tag, out var page))
        {
            page = _factories[tag]();
            _pages[tag] = page;
        }
        _nav.Content = page;
        if (!fromNav)
        {
            var item = _nav.MenuItems.Concat(_nav.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
            if (item is not null && !ReferenceEquals(_nav.SelectedItem, item)) _nav.SelectedItem = item;
        }
        page.OnShown();
    }

    /// <summary>Hiện màn hình onboarding (lần đầu hoặc khi thêm TV).</summary>
    public void ShowOnboarding()
    {
        var onboarding = new OnboardingPage(() =>
        {
            _root.Children.Clear();
            _root.Children.Add(_shell);
            _root.Children.Add(_toast);
            RefreshTvPicker();
            Navigate("dashboard");
            Ui.Run(async () => { var s = AppServices.Host.GetSession(); if (s is not null) await s.StartAsync(); UpdateStatus(); });
        });
        _root.Children.Clear();
        _root.Children.Add(onboarding);
        _root.Children.Add(_toast);
    }

    public void ShowShell()
    {
        RefreshTvPicker();
        Navigate("dashboard");
        UpdateStatus();
    }

    public void RefreshTvPicker()
    {
        _updatingPicker = true;
        _tvPicker.Items.Clear();
        foreach (var tv in AppServices.Host.Tvs.List())
        {
            var item = new ComboBoxItem { Content = $"{tv.DisplayName}  ·  {tv.ModelName}", Tag = tv.DeviceId };
            _tvPicker.Items.Add(item);
            if (tv.DeviceId == AppServices.Host.CurrentTvId) _tvPicker.SelectedItem = item;
        }
        _updatingPicker = false;
    }

    /// <summary>Bảng trạng thái mục 9.6: chấm màu + chữ + hành động gợi ý.</summary>
    public void UpdateStatus()
    {
        var s = AppServices.Host.GetSession();
        if (s is null)
        {
            SetStatus(Neutral, "Chưa ghép đôi TV", null);
            return;
        }
        switch (s.State)
        {
            case TvConnectionState.Connected:
                SetStatus(Success, $"Đã kết nối · {s.LatencyMs?.ToString() ?? "–"} ms", null);
                break;
            case TvConnectionState.Reconnecting:
            case TvConnectionState.Pairing:
            case TvConnectionState.Discovered:
                SetStatus(Caution, "Đang kết nối lại… lệnh sẽ gửi khi TV phản hồi", null);
                break;
            case TvConnectionState.Offline:
                SetStatus(Neutral, "TV tắt / ngoại tuyến", "Bật TV");
                break;
            case TvConnectionState.Unauthorized:
                SetStatus(Critical, "Mất quyền điều khiển", "Ghép đôi lại");
                break;
        }
    }

    private void SetStatus(Windows.UI.Color c, string text, string? action)
    {
        _dot.Fill = Solid(c);
        _statusText.Text = text;
        _actionBtn.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        if (action is not null) _actionBtn.Content = HStack(S8, Icon(action == "Bật TV" ? Glyph.Power : Glyph.Link), Ui.Text(action, wrap: false));
        _actionBtn.Tag = action;
    }

    private async Task OnStatusActionAsync()
    {
        var s = AppServices.Host.GetSession();
        if (s is null) return;
        if ((string?)_actionBtn.Tag == "Ghép đôi lại")
        {
            AppServices.Host.Tvs.ClearCertificate(s.Profile.DeviceId);
            await AppServices.Host.Pairing.PairAsync(s.Profile.Ip);
            await AppServices.Host.ResetSessionAsync(s.Profile.DeviceId);
            await AppServices.Host.GetSession()!.StartAsync();
            AppServices.Toast("Đã ghép đôi lại", "FrameLink đã có quyền điều khiển TV.");
        }
        else
        {
            await s.WakeAsync();
            AppServices.Toast("Đã gửi lệnh bật TV", "Nếu TV không bật: trên TV bật Cài đặt → Chung → Trình quản lý thiết bị ngoài → \"Bật bằng thiết bị di động\".", InfoBarSeverity.Informational);
        }
        UpdateStatus();
    }

    public void ShowToast(string title, string message, InfoBarSeverity severity)
    {
        _toast.Title = title;
        _toast.Message = message;
        _toast.Severity = severity;
        _toast.IsOpen = true;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(severity == InfoBarSeverity.Error ? 10 : 4);
        _toastTimer.Start();
    }

    public void BringToFront()
    {
        AppWindow.Show();
        Activate();
    }
}
