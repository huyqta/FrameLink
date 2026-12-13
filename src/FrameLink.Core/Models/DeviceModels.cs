namespace FrameLink.Core.Models;

public static class DeviceKind
{
    public const string SamsungTv = "samsung_tv";
    public const string Lan = "lan";
    public const string BtClassic = "bt_classic";
    public const string Ble = "ble";
}

public static class TrustLevel
{
    public const string Trusted = "trusted";
    public const string Unknown = "unknown";
    public const string Blocked = "blocked";
}

/// <summary>Một dòng trong bảng devices.</summary>
public sealed class Device
{
    public long Id { get; set; }
    public string Kind { get; set; } = DeviceKind.Lan;
    public string DisplayName { get; set; } = "";
    public string? Mac { get; set; }
    public string? Ip { get; set; }
    public string? Vendor { get; set; }
    public string? Icon { get; set; }
    public string? Tags { get; set; }
    public string Trust { get; set; } = TrustLevel.Unknown;
    public int? BatteryPct { get; set; }
    public int? Rssi { get; set; }
    public string FirstSeen { get; set; } = "";
    public string LastSeen { get; set; } = "";
    public bool IsOnline { get; set; }
    public string? Notes { get; set; }
}

/// <summary>Kết quả thô từ một nguồn phát hiện (ARP, ping, BLE…), trước khi ghi vào DB.</summary>
public sealed record DiscoveredDevice(
    string Kind,
    string? Mac,
    string? Ip,
    string? Name,
    string? Vendor,
    int? Rssi = null,
    int? BatteryPct = null);
