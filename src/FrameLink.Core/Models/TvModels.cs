using System.Text.Json.Serialization;

namespace FrameLink.Core.Models;

/// <summary>Trạng thái vòng đời kết nối (mục 4.4 tài liệu thiết kế).</summary>
public enum TvConnectionState
{
    Discovered,
    Pairing,
    Connected,
    Reconnecting,
    Offline,
    /// <summary>Token bị thu hồi / TV từ chối: cần ghép đôi lại.</summary>
    Unauthorized,
}

/// <summary>Địa chỉ và cổng của một TV. Cổng/scheme cấu hình được để test với TV giả lập.</summary>
public sealed record TvEndpoint(string Host, int RestPort = 8001, int WsPort = 8002, bool UseTls = true)
{
    public Uri RestBase => new($"http://{Host}:{RestPort}/api/v2/");
    public string WsScheme => UseTls ? "wss" : "ws";
}

/// <summary>Thông tin TV trả về từ GET :8001/api/v2/ (trường "device").</summary>
public sealed class TvDeviceInfo
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? ModelName { get; set; }
    public string? Model { get; set; }
    public string? FirmwareVersion { get; set; }
    public string? WifiMac { get; set; }
    public string? Ip { get; set; }
    public string? PowerState { get; set; }
    public bool FrameTvSupport { get; set; }
    public bool TokenAuthSupport { get; set; }
    public bool DeveloperMode { get; set; }
    public string? Os { get; set; }
    public string? Resolution { get; set; }
    public bool TouchPadSupport { get; set; }
    public bool VoiceSupport { get; set; }

    /// <summary>Năm model đoán từ ký tự trong chuỗi model ("22_PONTUSM_FTV" → 2022).</summary>
    public int? ModelYear
    {
        get
        {
            if (Model is { Length: >= 2 } m && int.TryParse(m[..2], out var yy)) return 2000 + yy;
            return null;
        }
    }

    public bool IsOn => !string.Equals(PowerState, "standby", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Những gì TV này thực sự hỗ trợ (feature detection, lưu JSON trong tv_profiles.capabilities).</summary>
public sealed class TvCapabilities
{
    [JsonPropertyName("remote")] public bool Remote { get; set; }
    [JsonPropertyName("app_list")] public bool AppList { get; set; }
    [JsonPropertyName("launch_ws")] public bool? LaunchWs { get; set; }
    [JsonPropertyName("launch_rest")] public bool? LaunchRest { get; set; }
    [JsonPropertyName("art")] public bool Art { get; set; }
    [JsonPropertyName("touchpad")] public bool TouchPad { get; set; }
    [JsonPropertyName("wol")] public bool WakeOnLan { get; set; }
    [JsonPropertyName("art_api_version")] public string? ArtApiVersion { get; set; }
}

public sealed class TvApp
{
    public string AppId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>2 = DEEP_LINK, 4 = NATIVE_LAUNCH (theo dữ liệu ed.installedApp.get).</summary>
    public int AppType { get; set; }
    public string? IconPath { get; set; }

    // Thuộc tính chỉ lưu cục bộ trong FrameLink
    public string? Alias { get; set; }
    public bool IsFavorite { get; set; }
    public bool IsHidden { get; set; }
    public bool KeepAlive { get; set; }
    public int? SortOrder { get; set; }
    public string? LastLaunched { get; set; }
    public int LaunchCount { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(Alias) ? Name : Alias!;
}

public sealed record TvAppStatus(string AppId, bool Running, bool Visible, string? Name, string? Version);

/// <summary>Một TV đã lưu (devices + tv_profiles).</summary>
public sealed class TvProfile
{
    public long DeviceId { get; set; }
    public string DisplayName { get; set; } = "Samsung TV";
    public string Ip { get; set; } = "";
    public string? ModelName { get; set; }
    public string? Firmware { get; set; }
    public string? WifiMac { get; set; }
    public string? TokenRef { get; set; }
    public string? CertSha256 { get; set; }
    public TvCapabilities Capabilities { get; set; } = new();
    public string? SmartThingsId { get; set; }
    public string? LastColdReboot { get; set; }
}
