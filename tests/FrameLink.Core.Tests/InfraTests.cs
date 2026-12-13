using FrameLink.Core.Devices;
using FrameLink.Core.Logging;
using FrameLink.Core.Models;
using FrameLink.Core.Net;
using FrameLink.Core.Storage;

namespace FrameLink.Core.Tests;

public class InfraTests
{
    [Fact]
    public void Magic_packet_is_6xFF_plus_16_mac()
    {
        var p = WakeOnLan.BuildMagicPacket("64-1c-ae-11-22-33");
        Assert.Equal(102, p.Length);
        Assert.All(p[..6], b => Assert.Equal(0xFF, b));
        Assert.Equal(new byte[] { 0x64, 0x1C, 0xAE, 0x11, 0x22, 0x33 }, p[96..102]);
        Assert.Throws<ArgumentException>(() => WakeOnLan.BuildMagicPacket("zz"));
    }

    [Fact]
    public void Parses_windows_arp_output()
    {
        const string text = """

            Interface: 192.168.1.15 --- 0x12
              Internet Address      Physical Address      Type
              192.168.1.1           50-c7-bf-aa-bb-cc     dynamic
              192.168.1.20          64-1c-ae-11-22-33     dynamic
              192.168.1.255         ff-ff-ff-ff-ff-ff     static
              224.0.0.22            01-00-5e-00-00-16     static
            """;
        var e = LanScanner.ParseWindowsArp(text);
        Assert.Equal(2, e.Count);
        Assert.Equal("64:1C:AE:11:22:33", e[1].Mac);
    }

    [Fact]
    public void Parses_linux_arp_table()
    {
        const string text = "IP address       HW type     Flags       HW address            Mask     Device\n" +
                            "192.168.1.1      0x1         0x2         50:c7:bf:aa:bb:cc     *        wlan0\n" +
                            "192.168.1.9      0x1         0x0         00:00:00:00:00:00     *        wlan0\n";
        var e = LanScanner.ParseLinuxArp(text);
        Assert.Single(e);
        Assert.Equal("TP-Link", Oui.Lookup(e[0].Mac));
    }

    [Fact]
    public void Oui_detects_randomized_mac()
    {
        Assert.Equal("Samsung", Oui.Lookup("5C:49:7D:00:00:01"));
        Assert.StartsWith("MAC ngẫu nhiên", Oui.Lookup("DA:A1:19:00:00:01"));
    }

    [Fact]
    public void Migrations_are_idempotent_and_devices_upsert()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fl-db-" + Guid.NewGuid().ToString("N")[..8]);
        var db = new Database(Path.Combine(dir, "t.db"));
        Assert.Equal(2, db.Migrate());
        Assert.Equal(2, db.Migrate());
        var repo = new DeviceRepository(db);
        var (d1, n1) = repo.Upsert(new DiscoveredDevice(DeviceKind.Lan, "aa-bb-cc-dd-ee-ff", "10.0.0.5", "laptop", null));
        var (d2, n2) = repo.Upsert(new DiscoveredDevice(DeviceKind.Lan, "AA:BB:CC:DD:EE:FF", "10.0.0.6", null, "Dell"));
        Assert.True(n1);
        Assert.False(n2);
        Assert.Equal(d1.Id, d2.Id);
        Assert.Equal("10.0.0.6", d2.Ip);
        Assert.Equal("laptop", d2.DisplayName);

        repo.Update(d1.Id, trust: TrustLevel.Trusted);
        Assert.Single(repo.List(trust: TrustLevel.Trusted));
        Assert.Equal(1, repo.MarkMissingOffline(new[] { DeviceKind.Lan }, "9999"));
        Assert.Contains(repo.Events(d1.Id, "2000"), e => e.Type == "offline");
        Assert.Equal(2, new SettingsRepository(db).GetInt("missing", 2));
        Assert.Equal(90, new SettingsRepository(db).GetInt("events_retention_days", 0));
    }

    [Fact]
    public void Log_redacts_tokens_and_macs()
    {
        var s = Log.Redact("wss://x?name=Rg&token=12345678 mac 64:1C:AE:11:22:33 {\"token\":\"abcdef\"}");
        Assert.DoesNotContain("12345678", s);
        Assert.DoesNotContain("abcdef", s);
        Assert.Contains("64:1C:AE:xx:xx:xx", s);
    }

    [Fact]
    public void Parses_device_info_with_nested_is_support()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"device":{"FrameTVSupport":"true","PowerState":"standby","modelName":"QE65LS03D","model":"24_PONTUSL_FTV","wifiMac":"aa:bb"},
             "isSupport":"{\"remote_touchPad\":\"true\"}"}
            """);
        var info = FrameLink.Core.Connectors.SamsungTvConnector.ParseDeviceInfo(doc.RootElement);
        Assert.True(info.FrameTvSupport);
        Assert.False(info.IsOn);
        Assert.True(info.TouchPadSupport);
        Assert.Equal(2024, info.ModelYear);
    }
}

public class BackupTests
{
    [Fact]
    public async Task Export_then_import_restores_configuration()
    {
        await using var t = await TestHost.StartAsync();
        var s = await t.PairAsync();
        t.Host.Catalog.SetFavorite(s, "111299001912", true);
        t.Host.Macros.Save(new Macro { Name = "Home", Steps = "[{\"key\":\"KEY_HOME\"}]" });
        var json = t.Host.Backup.Export();
        Assert.DoesNotContain("12345678", json); // không chứa token

        t.Host.Macros.Delete(t.Host.Macros.List()[0].Id);
        t.Host.Catalog.SetFavorite(s, "111299001912", false);
        Assert.True(t.Host.Backup.Import(json) > 5);
        Assert.Single(t.Host.Macros.List());
        Assert.True(t.Host.Apps.Get(s.Profile.DeviceId, "111299001912")!.IsFavorite);
        Assert.Throws<InvalidDataException>(() => t.Host.Backup.Import("{\"format\":\"x\"}"));
    }
}
