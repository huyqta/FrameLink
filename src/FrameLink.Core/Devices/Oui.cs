namespace FrameLink.Core.Devices;

/// <summary>
/// Đoán nhà sản xuất từ 3 byte đầu MAC. Bảng rút gọn đóng gói sẵn (không tra online).
/// Có thể mở rộng bằng file oui.csv (định dạng "AABBCC,Tên") đặt cạnh database.
/// </summary>
public static class Oui
{
    private static readonly Dictionary<string, string> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        // Samsung
        ["001632"] = "Samsung", ["0016DB"] = "Samsung", ["0021D1"] = "Samsung", ["002454"] = "Samsung", ["0026E2"] = "Samsung",
        ["5C497D"] = "Samsung", ["8C79F5"] = "Samsung", ["F47B5E"] = "Samsung", ["BC148E"] = "Samsung", ["D0D003"] = "Samsung",
        ["E4E0C5"] = "Samsung", ["F8042E"] = "Samsung", ["64B5C6"] = "Samsung", ["70B13D"] = "Samsung", ["A0D0DC"] = "Samsung",
        ["7C0A3F"] = "Samsung", ["CC6EA4"] = "Samsung", ["84C0EF"] = "Samsung", ["10EC81"] = "Samsung", ["F0EE7A"] = "Samsung",
        // Apple
        ["001CB3"] = "Apple", ["3C0754"] = "Apple", ["A4B197"] = "Apple", ["F0D1A9"] = "Apple", ["DC2B2A"] = "Apple", ["BC9FEF"] = "Apple",
        // Google / Nest / Chromecast
        ["F4F5D8"] = "Google", ["54609A"] = "Google", ["F88FCA"] = "Google", ["3C5AB4"] = "Google",
        // Amazon
        ["F0272D"] = "Amazon", ["74C246"] = "Amazon", ["44650D"] = "Amazon",
        // Xiaomi
        ["286C07"] = "Xiaomi", ["64CC2E"] = "Xiaomi", ["7811DC"] = "Xiaomi",
        // Router / mạng
        ["50C7BF"] = "TP-Link", ["A42BB0"] = "TP-Link", ["98DAC4"] = "TP-Link", ["F4F26D"] = "TP-Link",
        ["E0469A"] = "Netgear", ["A040A0"] = "Netgear", ["00146C"] = "Netgear",
        ["04D9F5"] = "ASUS", ["2C56DC"] = "ASUS", ["AC220B"] = "ASUS",
        ["FCECDA"] = "Ubiquiti", ["245A4C"] = "Ubiquiti", ["788A20"] = "Ubiquiti",
        // Máy in / PC
        ["3C2AF4"] = "Brother", ["0080F0"] = "Panasonic", ["000085"] = "Canon", ["0017C8"] = "Kyocera",
        ["3CD92B"] = "HP", ["94570A"] = "HP", ["001E0B"] = "HP",
        ["F8B156"] = "Dell", ["B8CA3A"] = "Dell",
        ["00155D"] = "Microsoft (Hyper-V)", ["7C1E52"] = "Microsoft",
        ["8C8590"] = "Intel", ["A4C3F0"] = "Intel", ["3C6AA7"] = "Intel",
        ["B827EB"] = "Raspberry Pi", ["DCA632"] = "Raspberry Pi", ["E45F01"] = "Raspberry Pi",
        ["001788"] = "Philips Hue", ["ECB5FA"] = "Philips Hue",
        ["5CAAFD"] = "Sonos", ["000E58"] = "Sonos",
        ["0024E4"] = "Withings", ["18B430"] = "Nest",
        ["001A11"] = "Google", ["D83134"] = "Roku", ["B0A737"] = "Roku",
        ["001D43"] = "Sony", ["FC0FE6"] = "Sony", ["A8E3EE"] = "Sony",
        ["001E75"] = "LG", ["A816B2"] = "LG", ["CC2D8C"] = "LG",
        ["30AEA4"] = "Espressif (IoT)", ["240AC4"] = "Espressif (IoT)", ["A4CF12"] = "Espressif (IoT)",
    };

    public static void LoadExtra(string csvPath)
    {
        if (!File.Exists(csvPath)) return;
        foreach (var line in File.ReadLines(csvPath))
        {
            var parts = line.Split(',', 2);
            if (parts.Length == 2 && parts[0].Length == 6) Table[parts[0].Trim()] = parts[1].Trim();
        }
    }

    public static string? Lookup(string? mac)
    {
        if (string.IsNullOrEmpty(mac)) return null;
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length < 6) return null;
        if (IsRandomized(hex)) return "MAC ngẫu nhiên (điện thoại/laptop)";
        return Table.GetValueOrDefault(hex[..6]);
    }

    /// <summary>Bit "locally administered" (bit 1 của byte đầu) bật → MAC ngẫu nhiên theo mạng.</summary>
    public static bool IsRandomized(string hex) =>
        hex.Length >= 2 && (Convert.ToByte(hex[..2], 16) & 0x02) != 0;
}
