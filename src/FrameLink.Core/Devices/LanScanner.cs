using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using FrameLink.Core.Discovery;
using FrameLink.Core.Logging;
using FrameLink.Core.Models;
using FrameLink.Core.Storage;

namespace FrameLink.Core.Devices;

public sealed record LanScanResult(IReadOnlyList<Device> Online, IReadOnlyList<Device> NewDevices, int WentOffline);

/// <summary>
/// Quét thiết bị LAN (mục 6.1): ping song song trong subnet hiện tại (opt-in) → đọc bảng ARP
/// → đoán nhà sản xuất qua OUI → tên qua reverse DNS → nhận Samsung TV qua SSDP/REST.
/// Không quét cổng hàng loạt.
/// </summary>
public sealed partial class LanScanner(DeviceRepository devices)
{
    public event Action<Device>? NewDeviceFound;

    public async Task<LanScanResult> ScanAsync(bool pingSweep, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var started = Database.Now();
        if (pingSweep) await PingSweepAsync(progress, ct).ConfigureAwait(false);

        var arp = ReadArpTable();
        var ssdp = await SsdpDiscovery.SearchAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);

        var online = new List<Device>();
        var fresh = new List<Device>();
        await Parallel.ForEachAsync(arp, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct }, async (e, c) =>
        {
            var name = await ReverseDnsAsync(e.Ip, c).ConfigureAwait(false);
            var vendor = Oui.Lookup(e.Mac);
            var kind = DeviceKind.Lan;
            // Chỉ hỏi REST :8001 với thiết bị Samsung hoặc trả lời SSDP → không quét cổng bừa bãi
            if (vendor == "Samsung" || ssdp.Contains(e.Ip))
            {
                var tv = await SsdpDiscovery.ProbeAsync(e.Ip, c).ConfigureAwait(false);
                if (tv is not null)
                {
                    kind = DeviceKind.SamsungTv;
                    name = Storage.TvRepository.CleanName(tv.Name) ?? tv.ModelName ?? name;
                    vendor = "Samsung";
                }
            }
            var (dev, isNew) = devices.Upsert(new DiscoveredDevice(kind, e.Mac, e.Ip, name, vendor));
            lock (online)
            {
                online.Add(dev);
                if (isNew) fresh.Add(dev);
            }
        }).ConfigureAwait(false);

        var offline = devices.MarkMissingOffline(new[] { DeviceKind.Lan, DeviceKind.SamsungTv }, started);
        foreach (var d in fresh) NewDeviceFound?.Invoke(d);
        Log.Info($"Quét LAN: {online.Count} online, {fresh.Count} mới, {offline} vừa offline");
        return new LanScanResult(online, fresh, offline);
    }

    public sealed record ArpEntry(string Ip, string Mac);

    public static IReadOnlyList<ArpEntry> ReadArpTable()
    {
        try
        {
            if (File.Exists("/proc/net/arp")) return ParseLinuxArp(File.ReadAllText("/proc/net/arp"));
            var psi = new ProcessStartInfo("arp", "-a") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return ParseWindowsArp(output);
        }
        catch (Exception ex)
        {
            Log.Warn($"Không đọc được bảng ARP: {ex.Message}");
            return Array.Empty<ArpEntry>();
        }
    }

    [GeneratedRegex(@"^\s*(\d+\.\d+\.\d+\.\d+)\s+([0-9a-fA-F]{2}(?:-[0-9a-fA-F]{2}){5})\s+(\w+)", RegexOptions.Multiline)]
    private static partial Regex WinArpRx();

    /// <summary>Định dạng "  192.168.1.1          aa-bb-cc-dd-ee-ff     dynamic" của Windows.</summary>
    public static IReadOnlyList<ArpEntry> ParseWindowsArp(string text) =>
        WinArpRx().Matches(text)
            .Where(m => m.Groups[3].Value.Equals("dynamic", StringComparison.OrdinalIgnoreCase) || m.Groups[3].Value.Equals("động", StringComparison.OrdinalIgnoreCase))
            .Select(m => new ArpEntry(m.Groups[1].Value, DeviceRepository.NormalizeMac(m.Groups[2].Value)!))
            .Where(e => !IsMulticastOrBroadcast(e.Mac))
            .DistinctBy(e => e.Ip)
            .ToList();

    public static IReadOnlyList<ArpEntry> ParseLinuxArp(string text) =>
        text.Split('\n').Skip(1)
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length >= 4 && p[3] != "00:00:00:00:00:00")
            .Select(p => new ArpEntry(p[0], DeviceRepository.NormalizeMac(p[3])!))
            .Where(e => !IsMulticastOrBroadcast(e.Mac))
            .ToList();

    private static bool IsMulticastOrBroadcast(string mac) =>
        mac.StartsWith("FF:FF:FF", StringComparison.OrdinalIgnoreCase) || mac.StartsWith("01:00:5E", StringComparison.OrdinalIgnoreCase);

    /// <summary>Ping toàn bộ subnet /24 (hoặc nhỏ hơn) của các card mạng đang hoạt động để điền bảng ARP.</summary>
    public static async Task PingSweepAsync(IProgress<int>? progress, CancellationToken ct)
    {
        var targets = LocalSubnetHosts().ToList();
        var done = 0;
        await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = 64, CancellationToken = ct }, async (ip, _) =>
        {
            using var ping = new Ping();
            try { await ping.SendPingAsync(ip, 400).ConfigureAwait(false); } catch { }
            var n = Interlocked.Increment(ref done);
            if (n % 16 == 0) progress?.Report(n * 100 / targets.Count);
        }).ConfigureAwait(false);
        progress?.Report(100);
    }

    public static IEnumerable<IPAddress> LocalSubnetHosts()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask is null) continue;
                var prefix = ua.PrefixLength < 24 ? 24 : ua.PrefixLength; // giới hạn tối đa 254 host
                var ip = BitConverter.ToUInt32(Enumerable.Reverse(ua.Address.GetAddressBytes()).ToArray());
                var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
                var network = ip & mask;
                var count = (1u << (32 - prefix)) - 2;
                for (uint i = 1; i <= count; i++)
                {
                    var host = network + i;
                    if (host == ip) continue;
                    yield return new IPAddress(Enumerable.Reverse(BitConverter.GetBytes(host)).ToArray());
                }
            }
        }
    }

    private static async Task<string?> ReverseDnsAsync(string ip, CancellationToken ct)
    {
        try
        {
            var t = Dns.GetHostEntryAsync(ip, ct);
            var done = await Task.WhenAny(t, Task.Delay(800, ct)).ConfigureAwait(false);
            if (done != t) return null;
            var name = (await t.ConfigureAwait(false)).HostName;
            return name == ip ? null : name.Split('.')[0];
        }
        catch { return null; }
    }
}
