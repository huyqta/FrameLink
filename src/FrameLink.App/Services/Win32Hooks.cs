using System.Runtime.InteropServices;

namespace FrameLink.App.Services;

/// <summary>
/// Hotkey toàn cục (RegisterHotKey) + sự kiện khoá/mở khoá máy (WTS) qua subclass cửa sổ chính.
/// Chỉ hoạt động trong phiên người dùng hiện tại, không mở cổng mạng nào (mục 8).
/// </summary>
public sealed class Win32Hooks : IDisposable
{
    private const uint WM_HOTKEY = 0x0312, WM_WTSSESSION_CHANGE = 0x02B1;
    private const int WTS_SESSION_LOCK = 7, WTS_SESSION_UNLOCK = 8;
    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_NOREPEAT = 0x4000;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData);

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr refData);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("wtsapi32.dll")] private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

    private readonly IntPtr _hwnd;
    private readonly SubclassProc _proc; // giữ tham chiếu để GC không thu hồi delegate
    private readonly Dictionary<int, Action> _hotkeys = new();
    private int _nextId = 1;

    public event Action? SessionLocked;
    public event Action? SessionUnlocked;

    public Win32Hooks(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _proc = WndProc;
        SetWindowSubclass(hwnd, _proc, (UIntPtr)0xF1A3, UIntPtr.Zero);
        WTSRegisterSessionNotification(hwnd, 0);
    }

    /// <returns>false nếu tổ hợp phím đã bị ứng dụng khác chiếm.</returns>
    public bool Register(uint modifiers, uint vk, Action action)
    {
        var id = _nextId++;
        if (!RegisterHotKey(_hwnd, id, modifiers | MOD_NOREPEAT, vk)) return false;
        _hotkeys[id] = action;
        return true;
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData)
    {
        if (msg == WM_HOTKEY && _hotkeys.TryGetValue(wParam.ToInt32(), out var a)) a();
        else if (msg == WM_WTSSESSION_CHANGE)
        {
            if (wParam.ToInt32() == WTS_SESSION_LOCK) SessionLocked?.Invoke();
            else if (wParam.ToInt32() == WTS_SESSION_UNLOCK) SessionUnlocked?.Invoke();
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        foreach (var id in _hotkeys.Keys) UnregisterHotKey(_hwnd, id);
        WTSUnRegisterSessionNotification(_hwnd);
        RemoveWindowSubclass(_hwnd, _proc, (UIntPtr)0xF1A3);
    }
}
