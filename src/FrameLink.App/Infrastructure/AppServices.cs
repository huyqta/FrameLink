using FrameLink.Core;
using FrameLink.Core.Logging;
using FrameLink.Core.Protocol;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace FrameLink.App.Infrastructure;

/// <summary>Điểm truy cập dùng chung trong app: host lõi, dispatcher UI, toast.</summary>
public static class AppServices
{
    public static FrameLinkHost Host { get; set; } = null!;
    public static DispatcherQueue Dispatcher { get; set; } = null!;
    public static MainWindow Main { get; set; } = null!;
    public static Services.BluetoothService? Bluetooth { get; set; }

    /// <summary>Chạy trên luồng UI (sự kiện từ lõi đến từ luồng nền).</summary>
    public static void OnUi(Action a)
    {
        if (Dispatcher.HasThreadAccess) a();
        else Dispatcher.TryEnqueue(() => a());
    }

    public static void Toast(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Success) =>
        OnUi(() => Main?.ShowToast(title, message, severity));

    public static void ShowError(Exception ex)
    {
        var (title, msg) = ex switch
        {
            TvUnauthorizedException => ("Mất quyền điều khiển TV", ex.Message),
            TvOfflineException => ("TV không phản hồi", ex.Message + " Hãy bật TV, kiểm tra cùng Wi-Fi, hoặc bật \"Bật bằng thiết bị di động\" để dùng Wake-on-LAN."),
            TvNotSupportedException => ("Tính năng không được hỗ trợ", ex.Message),
            TvException => ("Lỗi khi điều khiển TV", ex.Message),
            TimeoutException => ("TV phản hồi quá chậm", "TV không trả lời trong thời gian chờ. Thử lại, hoặc chạy TV Boost / khởi động lại TV."),
            _ => ("Đã xảy ra lỗi", ex.Message),
        };
        Log.Error(title, ex);
        Toast(title, msg, InfoBarSeverity.Error);
    }
}
