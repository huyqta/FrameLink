using CommunityToolkit.Mvvm.Input;
using FrameLink.App.Infrastructure;
using FrameLink.App.Popups;
using FrameLink.App.Services;
using FrameLink.Core;
using FrameLink.Core.Logging;
using FrameLink.Core.Protocol;
using H.NotifyIcon;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.XamlTypeInfo;

namespace FrameLink.App;

/// <summary>
/// Điểm vào ứng dụng. Giao diện dựng bằng C# (không file .xaml), nên App tự cung cấp
/// IXamlMetadataProvider cho các control WinUI và tự viết Main (DISABLE_XAML_GENERATED_MAIN).
/// </summary>
public sealed partial class App : Application, IXamlMetadataProvider
{
    private readonly XamlControlsXamlMetaDataProvider _provider = new();
    private MainWindow? _main;
    private MiniRemoteWindow? _mini;
    private TaskbarIcon? _tray;
    private Win32Hooks? _hooks;
    private DispatcherQueueTimer? _lanTimer;
    private bool _startInTray;

    public static new App Current => (App)Application.Current;

    [STAThread]
    public static void Main(string[] args)
    {
        // Lưới an toàn: mọi lỗi khiến app tắt đều được ghi crash.log + hiện hộp thoại, không "tắt im lặng".
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Fatal(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Task lỗi không quan sát", e.Exception); e.SetObserved(); };
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(p =>
            {
                var ctx = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(ctx);
                _ = new App { _startInTray = args.Contains("--tray") };
            });
        }
        catch (Exception ex) { Fatal(ex); }
    }

    /// <summary>Ghi lỗi chí mạng ra %LOCALAPPDATA%\FrameLink\crash.log và báo bằng MessageBox Win32 (không cần XAML).</summary>
    internal static void Fatal(Exception? ex)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrameLink", "crash.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] FrameLink {typeof(App).Assembly.GetName().Version} / {Environment.OSVersion}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { /* không ghi được log thì vẫn hiện hộp thoại */ }
        MessageBoxW(IntPtr.Zero,
            $"FrameLink gặp lỗi và phải đóng.\n\n{ex?.GetType().Name}: {ex?.Message}\n\nChi tiết đã lưu tại:\n{path}",
            "FrameLink – lỗi", 0x10 /* MB_ICONERROR */);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public App()
    {
        UnhandledException += (_, e) =>
        {
            Log.Error("Lỗi không xử lý", e.Exception);
            e.Handled = true;
            AppServices.ShowError(e.Exception);
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { Launch(); }
        catch (Exception ex) { Fatal(ex); Environment.Exit(1); }
    }

    private void Launch()
    {
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        AppServices.Dispatcher = DispatcherQueue.GetForCurrentThread();
        AppServices.Host = new FrameLinkHost(secrets: new PasswordVaultSecretStore());
        Log.Info("FrameLink khởi động");

        _main = new MainWindow();
        AppServices.Main = _main;

        if (AppServices.Host.Tvs.List().Count == 0) _main.ShowOnboarding();
        else _main.ShowShell();

        if (!_startInTray) _main.Activate();

        // Phần phụ: lỗi ở đây chỉ ghi log, không được làm sập cửa sổ chính.
        NonFatal("khay hệ thống", CreateTray);
        NonFatal("phím tắt", RegisterHotkeys);
        NonFatal("tác vụ nền", StartBackground);
    }

    private static void NonFatal(string what, Action a)
    {
        try { a(); }
        catch (Exception ex) { Log.Error($"Không khởi tạo được {what}", ex); }
    }

    // ───────────────────────── Nền: phiên TV, automation, quét ─────────────────────────

    private void StartBackground()
    {
        var host = AppServices.Host;
        Ui.Run(async () =>
        {
            foreach (var s in host.AllSessions()) await s.StartAsync();
            _main?.UpdateStatus();
        });

        host.Automation.RuleExecuted += (name, status) =>
        {
            if (status.StartsWith("error")) AppServices.Toast($"Quy tắc \"{name}\" lỗi", status, InfoBarSeverity.Error);
        };
        host.Automation.Start();

        host.Lan.NewDeviceFound += d => AppServices.Toast("Thiết bị lạ vừa vào mạng",
            $"{d.DisplayName} · {d.Ip} · {d.Vendor ?? "không rõ hãng"}", InfoBarSeverity.Warning);

        StartBackgroundScanning();
    }

    /// <summary>Bluetooth + quét LAN định kỳ (5 phút) – chỉ khi người dùng đã cho phép (opt-in).</summary>
    public void StartBackgroundScanning()
    {
        var host = AppServices.Host;
        if (!host.Settings.GetBool("lan_scan_enabled")) return;

        if (AppServices.Bluetooth is null)
        {
            try
            {
                AppServices.Bluetooth = new BluetoothService(host.Devices, addr => host.Automation.ReportBluetoothSeen(addr));
                AppServices.Bluetooth.Start(host.Settings.GetBool("ble_scan_enabled"));
            }
            catch (Exception ex) { Log.Warn($"Không khởi động được Bluetooth: {ex.Message}"); }
        }

        if (_lanTimer is null)
        {
            _lanTimer = AppServices.Dispatcher.CreateTimer();
            _lanTimer.Interval = TimeSpan.FromMinutes(5);
            _lanTimer.Tick += (_, _) => _ = Task.Run(() => host.Lan.ScanAsync(pingSweep: false));
            _lanTimer.Start();
            _ = Task.Run(() => host.Lan.ScanAsync(pingSweep: false));
        }
    }

    // ───────────────────────── Khay hệ thống + mini remote ─────────────────────────

    private void CreateTray()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(new MenuFlyoutItem { Text = "Mở FrameLink", Command = new RelayCommand(ShowMain) });
        menu.Items.Add(new MenuFlyoutItem { Text = "Mini remote", Command = new RelayCommand(ShowMiniRemote) });
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem { Text = "Art Mode", Command = new RelayCommand(() => SendKey(SamsungKeys.Power)) });
        menu.Items.Add(new MenuFlyoutItem { Text = "TV Boost", Command = new RelayCommand(() => { ShowMain(); _main?.Navigate("boost"); }) });
        menu.Items.Add(new MenuFlyoutItem { Text = "Bật TV (Wake-on-LAN)", Command = new RelayCommand(() => Ui.Run(() => AppServices.Host.GetSession()?.WakeAsync() ?? Task.CompletedTask)) });
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem { Text = "Thoát", Command = new RelayCommand(ExitApp) });

        _tray = new TaskbarIcon
        {
            ToolTipText = "FrameLink",
            Icon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "FrameLink.ico")),
            ContextFlyout = menu,
            ContextMenuMode = ContextMenuMode.PopupMenu,
            LeftClickCommand = new RelayCommand(ShowMiniRemote),
            NoLeftClickDelay = true,
        };
        _tray.ForceCreate();
    }

    private void ShowMain() => _main?.BringToFront();

    private void ShowMiniRemote()
    {
        _mini ??= new MiniRemoteWindow();
        _mini.ShowNearTray();
    }

    private static void SendKey(string key) =>
        Ui.Run(() => AppServices.Host.GetSession() is { } s ? s.RunAsync((c, t) => c.SendKeyAsync(key, t)) : Task.CompletedTask);

    // ───────────────────────── Hotkey toàn cục + khoá máy ─────────────────────────

    private void RegisterHotkeys()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_main);
        _hooks = new Win32Hooks(hwnd);
        const uint CA = Win32Hooks.MOD_CONTROL | Win32Hooks.MOD_ALT;
        var failed = new List<string>();
        if (!_hooks.Register(CA, 0x26, () => SendKey(SamsungKeys.VolumeUp))) failed.Add("Ctrl+Alt+↑");
        if (!_hooks.Register(CA, 0x28, () => SendKey(SamsungKeys.VolumeDown))) failed.Add("Ctrl+Alt+↓");
        if (!_hooks.Register(CA, 'A', () => SendKey(SamsungKeys.Power))) failed.Add("Ctrl+Alt+A");
        if (!_hooks.Register(CA, 'H', () => SendKey(SamsungKeys.Home))) failed.Add("Ctrl+Alt+H");
        if (!_hooks.Register(CA, 'R', ShowMiniRemote)) failed.Add("Ctrl+Alt+R");
        if (failed.Count > 0) Log.Warn($"Hotkey đã bị ứng dụng khác dùng: {string.Join(", ", failed)}");
        RegisterMacroHotkeys();

        _hooks.SessionLocked += () => _ = AppServices.Host.Automation.RaiseAsync("pc_lock");
        _hooks.SessionUnlocked += () => _ = AppServices.Host.Automation.RaiseAsync("pc_unlock");
    }

    /// <summary>Gán hotkey dạng "Ctrl+Alt+1" cho macro.</summary>
    public void RegisterMacroHotkeys()
    {
        if (_hooks is null) return;
        foreach (var m in AppServices.Host.Macros.List().Where(m => !string.IsNullOrWhiteSpace(m.Hotkey)))
        {
            if (!TryParseHotkey(m.Hotkey!, out var mods, out var vk)) continue;
            var macro = m;
            _hooks.Register(mods, vk, () => Ui.Run(() =>
                AppServices.Host.GetSession() is { } s ? FrameLink.Core.Services.MacroPlayer.PlayAsync(s, macro) : Task.CompletedTask));
        }
    }

    internal static bool TryParseHotkey(string text, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": mods |= Win32Hooks.MOD_CONTROL; break;
                case "alt": mods |= Win32Hooks.MOD_ALT; break;
                case "shift": mods |= Win32Hooks.MOD_SHIFT; break;
                default:
                    if (part.Length == 1 && char.IsAsciiLetterOrDigit(part[0])) vk = char.ToUpperInvariant(part[0]);
                    else if (part.Length is 2 or 3 && (part[0] == 'F' || part[0] == 'f') && int.TryParse(part[1..], out var f) && f is >= 1 and <= 12) vk = (uint)(0x70 + f - 1);
                    else return false;
                    break;
            }
        }
        return mods != 0 && vk != 0;
    }

    private void ExitApp()
    {
        _hooks?.Dispose();
        AppServices.Bluetooth?.Dispose();
        _tray?.Dispose();
        if (_main is not null)
        {
            _main.ReallyClose = true;
            _main.Close();
        }
        _mini?.Close();
        AppServices.Host.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
        Application.Current.Exit();
    }

    public IXamlType GetXamlType(Type type) => _provider.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _provider.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _provider.GetXmlnsDefinitions();
}
