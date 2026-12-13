namespace FrameLink.Core.Protocol;

public class TvException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>TV trả ms.channel.unauthorized: token bị thu hồi hoặc người dùng bấm Từ chối.</summary>
public sealed class TvUnauthorizedException() : TvException(
    "TV từ chối kết nối. Trên TV: Cài đặt → Kết nối → Trình quản lý thiết bị ngoài → Quản lý kết nối thiết bị, cho phép FrameLink rồi ghép đôi lại.");

/// <summary>Người dùng không bấm "Cho phép" trên TV kịp thời.</summary>
public sealed class TvPairingTimeoutException() : TvException(
    "Hết thời gian chờ xác nhận trên TV. Hãy bấm \"Cho phép\" trên TV khi hộp thoại hiện ra rồi thử lại.");

/// <summary>Vân tay chứng chỉ TLS của TV khác với lần ghép đôi đầu (trust-on-first-use).</summary>
public sealed class TvCertificateMismatchException(string expected, string actual) : TvException(
    $"Chứng chỉ của TV đã thay đổi (mong đợi {expected[..12]}…, nhận {actual[..12]}…). Nếu bạn vừa reset TV, hãy ghép đôi lại.")
{
    public string Expected { get; } = expected;
    public string Actual { get; } = actual;
}

public sealed class TvNotSupportedException(string feature, string hint) : TvException($"TV này không hỗ trợ {feature}. {hint}")
{
    public string Feature { get; } = feature;
}

public sealed class TvOfflineException() : TvException("TV đang tắt hoặc không phản hồi trong mạng LAN.");
