using System.Net;
using System.Net.Sockets;
using System.Text;
using FrameLink.Core.Connectors;
using FrameLink.Core.Logging;
using FrameLink.Core.Models;

namespace FrameLink.Core.Discovery;

public sealed record DiscoveredTv(string Ip, TvDeviceInfo Info);

/// <summary>
/// Tìm Samsung TV trong LAN bằng SSDP (UDP 239.255.255.250:1900), sau đó xác nhận bằng GET :8001/api/v2/.
/// </summary>
public static class SsdpDiscovery
{
    private static readonly string[] SearchTargets =
    {
        "urn:samsung.com:device:RemoteControlReceiver:1",
        "urn:dial-multiscreen-org:service:dial:1",
    };

    public static async Task<IReadOnlyList<DiscoveredTv>> DiscoverAsync(TimeSpan duration, CancellationToken ct = default)
    {
        var ips = await SearchAsync(duration, ct).ConfigureAwait(false);
        var results = new List<DiscoveredTv>();
        await Parallel.ForEachAsync(ips, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (ip, c) =>
        {
            var info = await ProbeAsync(ip, c).ConfigureAwait(false);
            if (info is not null)
                lock (results) results.Add(new DiscoveredTv(ip, info));
        }).ConfigureAwait(false);
        return results.OrderBy(r => r.Ip).ToList();
    }

    /// <summary>Kiểm tra một IP có phải Samsung TV không (dùng cho "Nhập IP thủ công").</summary>
    public static async Task<TvDeviceInfo?> ProbeAsync(string ip, CancellationToken ct = default, int restPort = 8001)
    {
        await using var c = new SamsungTvConnector(new TvEndpoint(ip, restPort), http: new HttpClient { Timeout = TimeSpan.FromSeconds(2) });
        var info = await c.GetDeviceInfoAsync(ct).ConfigureAwait(false);
        if (info is null) return null;
        // Chỉ nhận thiết bị chạy Tizen của Samsung
        if (info.Os is not null && !info.Os.Contains("Tizen", StringComparison.OrdinalIgnoreCase)) return null;
        info.Ip ??= ip;
        return info;
    }

    /// <summary>Gửi M-SEARCH và gom các IP trả lời trong khoảng thời gian cho trước.</summary>
    public static async Task<IReadOnlyCollection<string>> SearchAsync(TimeSpan duration, CancellationToken ct = default)
    {
        var found = new HashSet<string>();
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
        var group = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);

        foreach (var st in SearchTargets)
        {
            var req = "M-SEARCH * HTTP/1.1\r\n" +
                      "HOST: 239.255.255.250:1900\r\n" +
                      "MAN: \"ssdp:discover\"\r\n" +
                      "MX: 2\r\n" +
                      $"ST: {st}\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(req);
            try { await udp.SendAsync(bytes, group, ct).ConfigureAwait(false); }
            catch (SocketException ex) { Log.Warn($"SSDP gửi thất bại: {ex.Message}"); }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(duration);
        try
        {
            while (true)
            {
                var r = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                var text = Encoding.ASCII.GetString(r.Buffer);
                if (text.Contains("samsung", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("dial", StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(r.RemoteEndPoint.Address.ToString());
                }
            }
        }
        catch (OperationCanceledException) { }
        return found;
    }
}
