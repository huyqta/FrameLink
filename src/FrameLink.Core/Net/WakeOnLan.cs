using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FrameLink.Core.Net;

/// <summary>Gửi magic packet Wake-on-LAN (6×0xFF + 16×MAC) tới broadcast, cổng 9 và 7.</summary>
public static class WakeOnLan
{
    public static byte[] BuildMagicPacket(string mac)
    {
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12) throw new ArgumentException($"Địa chỉ MAC không hợp lệ: {mac}", nameof(mac));
        var macBytes = Convert.FromHexString(hex);
        var packet = new byte[6 + 16 * 6];
        for (var i = 0; i < 6; i++) packet[i] = 0xFF;
        for (var i = 0; i < 16; i++) Buffer.BlockCopy(macBytes, 0, packet, 6 + i * 6, 6);
        return packet;
    }

    public static async Task SendAsync(string mac, string? targetIp = null, CancellationToken ct = default)
    {
        var packet = BuildMagicPacket(mac);
        using var udp = new UdpClient { EnableBroadcast = true };
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        targets.AddRange(GetSubnetBroadcasts());
        // Gửi thêm unicast tới IP cũ: một số router không chuyển broadcast qua Wi-Fi.
        if (targetIp is not null && IPAddress.TryParse(targetIp, out var ip)) targets.Add(ip);

        foreach (var t in targets.Distinct())
        foreach (var port in new[] { 9, 7 })
        {
            try { await udp.SendAsync(packet, new IPEndPoint(t, port), ct).ConfigureAwait(false); }
            catch (SocketException) { /* bỏ qua interface không gửi được */ }
        }
    }

    private static IEnumerable<IPAddress> GetSubnetBroadcasts()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask is null) continue;
                var ip = ua.Address.GetAddressBytes();
                var mask = ua.IPv4Mask.GetAddressBytes();
                var b = new byte[4];
                for (var i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                yield return new IPAddress(b);
            }
        }
    }
}
