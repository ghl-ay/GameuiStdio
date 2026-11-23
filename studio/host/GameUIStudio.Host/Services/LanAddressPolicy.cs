using System.Net;

namespace GameUIStudio.Host;

public static class LanAddressPolicy
{
    public static void ValidateUnicast(IPAddress address, string? parameterName = null)
    {
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            IPAddress.IsLoopback(address) ||
            address.Equals(IPAddress.Any) ||
            address.Equals(IPAddress.Broadcast) ||
            IsMulticast(address) ||
            address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
        {
            throw new ArgumentException("局域网监听地址必须是有效的 IPv4 单播地址。", parameterName);
        }

        if (!IsPrivateOrCgnat(address))
            throw new ArgumentException("局域网监听地址必须属于 RFC1918 或 CGNAT 私有网段。", parameterName);
    }

    public static bool IsPrivateOrCgnat(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4 &&
               (bytes[0] == 10 ||
                bytes[0] == 192 && bytes[1] == 168 ||
                bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
                bytes[0] == 100 && bytes[1] is >= 64 and <= 127);
    }

    public static bool IsMulticast(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] is >= 224 and <= 239;
    }
}
