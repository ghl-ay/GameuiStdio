using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace GameUIStudio.Host.Services;

public sealed record LanNetworkEndpoint(
    string Address,
    string Subnet,
    string InterfaceAlias,
    string Description,
    NetworkInterfaceType InterfaceType,
    int InterfaceIndex,
    bool HasDefaultGateway,
    bool IsVirtual,
    bool IsDefaultRoute = false);

public static class LanNetworkEndpointSelector
{
    // GetBestInterface consults the route table without sending traffic. The exact public
    // address is irrelevant; any globally routable IPv4 address selects the default route.
    private const uint RouteProbeAddress = 0x01010101;

    public static IReadOnlyList<LanNetworkEndpoint> GetAvailableEndpoints()
    {
        var defaultInterfaceIndex = TryGetDefaultRouteInterfaceIndex();
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up &&
                              network.NetworkInterfaceType is not NetworkInterfaceType.Loopback and not NetworkInterfaceType.Tunnel)
            .Select(TryCreateEndpoint)
            .Where(endpoint => endpoint is not null)
            .Cast<LanNetworkEndpoint>()
            .Select(endpoint => endpoint with
            {
                IsDefaultRoute = defaultInterfaceIndex.HasValue &&
                                 endpoint.InterfaceIndex == defaultInterfaceIndex.Value,
            })
            .OrderByDescending(endpoint => !endpoint.IsVirtual)
            .ThenByDescending(endpoint => endpoint.IsDefaultRoute)
            .ThenByDescending(endpoint => endpoint.HasDefaultGateway)
            .ThenBy(endpoint => endpoint.InterfaceAlias, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static LanNetworkEndpoint? ResolveFromSystem(string? preferredAlias = null)
    {
        var endpoints = GetAvailableEndpoints();
        var defaultInterfaceIndex = endpoints.FirstOrDefault(endpoint => endpoint.IsDefaultRoute)?.InterfaceIndex;
        return Select(endpoints, defaultInterfaceIndex, preferredAlias);
    }

    public static LanNetworkEndpoint? Select(
        IEnumerable<LanNetworkEndpoint> endpoints,
        int? defaultInterfaceIndex,
        string? preferredAlias = null)
    {
        return endpoints
            .OrderByDescending(endpoint => !endpoint.IsVirtual)
            .ThenByDescending(endpoint => defaultInterfaceIndex.HasValue &&
                                          endpoint.InterfaceIndex == defaultInterfaceIndex.Value)
            .ThenByDescending(endpoint => endpoint.HasDefaultGateway)
            .ThenByDescending(endpoint => !string.IsNullOrWhiteSpace(preferredAlias) &&
                                          string.Equals(endpoint.InterfaceAlias, preferredAlias, StringComparison.OrdinalIgnoreCase))
            .ThenBy(endpoint => endpoint.InterfaceType == NetworkInterfaceType.Ethernet ? 0 : 1)
            .FirstOrDefault();
    }

    private static LanNetworkEndpoint? TryCreateEndpoint(NetworkInterface network)
    {
        if (!TryGetIpv4Endpoint(network, out var address, out var subnet)) return null;

        var properties = network.GetIPProperties();
        var hasDefaultGateway = properties.GatewayAddresses.Any(gateway =>
            gateway.Address.AddressFamily == AddressFamily.InterNetwork &&
            !gateway.Address.Equals(IPAddress.Any));

        return new LanNetworkEndpoint(
            address,
            subnet,
            network.Name,
            network.Description,
            network.NetworkInterfaceType,
            GetInterfaceIndex(properties),
            hasDefaultGateway,
            IsVirtualNetwork(network));
    }

    private static int GetInterfaceIndex(IPInterfaceProperties properties)
    {
        try
        {
            return properties.GetIPv4Properties()?.Index ?? -1;
        }
        catch (NetworkInformationException)
        {
            return -1;
        }
    }

    private static bool TryGetIpv4Endpoint(NetworkInterface network, out string address, out string subnet)
    {
        foreach (var unicast in network.GetIPProperties().UnicastAddresses)
        {
            if (unicast.Address.AddressFamily != AddressFamily.InterNetwork ||
                IPAddress.IsLoopback(unicast.Address) ||
                unicast.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal) ||
                !LanAddressPolicy.IsPrivateOrCgnat(unicast.Address))
            {
                continue;
            }

            var prefix = unicast.PrefixLength;
            if (prefix is < 1 or > 32) continue;
            var mask = uint.MaxValue << (32 - prefix);
            var bytes = unicast.Address.GetAddressBytes();
            var value = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
            var networkValue = value & mask;
            var networkAddress = new IPAddress(new[]
            {
                (byte)(networkValue >> 24),
                (byte)(networkValue >> 16),
                (byte)(networkValue >> 8),
                (byte)networkValue,
            });

            address = unicast.Address.ToString();
            subnet = $"{networkAddress}/{prefix}";
            return true;
        }

        address = "";
        subnet = "";
        return false;
    }

    private static bool IsVirtualNetwork(NetworkInterface network)
    {
        if (network.NetworkInterfaceType is NetworkInterfaceType.Tunnel or NetworkInterfaceType.Loopback)
            return true;

        var description = $"{network.Name} {network.Description}".ToLowerInvariant();
        return description.Contains("virtual") ||
               description.Contains("vmware") ||
               description.Contains("virtualbox") ||
               description.Contains("hyper-v") ||
               description.Contains("vethernet") ||
               description.Contains("wi-fi direct") ||
               description.Contains("wan miniport") ||
               description.Contains("kernel debug") ||
               description.Contains("tap-windows") ||
               description.Contains("wintun") ||
               description.Contains("wireguard") ||
               description.Contains("openvpn") ||
               description.Contains("tailscale") ||
               description.Contains("zerotier") ||
               description.Contains("vpn");
    }

    private static int? TryGetDefaultRouteInterfaceIndex()
    {
        try
        {
            return GetBestInterface(RouteProbeAddress, out var index) == 0 && index > 0
                ? (int)index
                : null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetBestInterface(uint destinationAddress, out uint bestInterfaceIndex);
}
