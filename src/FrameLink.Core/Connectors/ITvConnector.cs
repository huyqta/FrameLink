using FrameLink.Core.Models;

namespace FrameLink.Core.Connectors;

/// <summary>
/// Tầng kết nối trừu tượng (mục 2–3 tài liệu). Khi firmware đổi giao thức chỉ cần thay implementation.
/// </summary>
public interface ITvConnector : IAsyncDisposable
{
    TvEndpoint Endpoint { get; }
    bool IsConnected { get; }
    event Action<Exception?>? Disconnected;

    /// <summary>Mở kênh remote. Lần đầu TV sẽ hỏi "Cho phép?" → trả về token mới (hoặc null nếu TV không dùng token).</summary>
    Task<string?> ConnectAsync(string? token, CancellationToken ct = default);

    Task<TvDeviceInfo?> GetDeviceInfoAsync(CancellationToken ct = default);

    Task SendKeyAsync(string key, CancellationToken ct = default);
    Task HoldKeyAsync(string key, TimeSpan duration, CancellationToken ct = default);
    Task SendTextAsync(string text, CancellationToken ct = default);
    Task MoveCursorAsync(int dx, int dy, CancellationToken ct = default);

    Task<IReadOnlyList<TvApp>> GetInstalledAppsAsync(CancellationToken ct = default);
    /// <summary>Mở app; trả về kênh đã dùng thành công ("ws" hoặc "rest").</summary>
    Task<string> LaunchAppAsync(TvApp app, string? deepLinkMeta = null, CancellationToken ct = default);
    Task<TvAppStatus?> GetAppStatusAsync(string appId, CancellationToken ct = default);
    Task<bool> CloseAppAsync(string appId, CancellationToken ct = default);
    Task OpenBrowserAsync(string url, CancellationToken ct = default);

    /// <summary>Đo độ trễ một request REST (ms); null nếu TV không phản hồi.</summary>
    Task<int?> PingAsync(CancellationToken ct = default);
}
