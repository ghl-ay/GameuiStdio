using GameUIStudio.Host;
using GameUIStudio.Host.Services;
using GameUIStudio.Host.Services.Workbench;
using System.Net;
using System.Net.NetworkInformation;
using Xunit;

namespace GameUIStudio.Host.Tests;

public sealed class NetworkBindingTests
{
    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("172.20.1.2")]
    [InlineData("192.168.50.2")]
    [InlineData("100.64.0.1")]
    public void LanAddressPolicyAcceptsPrivateOrCgnatAddresses(string address)
    {
        LanAddressPolicy.ValidateUnicast(IPAddress.Parse(address));
    }

    [Theory]
    [InlineData("not-an-ip")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("0.0.0.0")]
    [InlineData("255.255.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("8.8.8.8")]
    public async Task StudioServerRejectsInvalidLanAddress(string lanAddress)
    {
        using var temp = new TempDirectory();
        var store = new WorkbenchStore(temp.Path);
        store.Initialize();
        await using var runner = new GenerationRunner(store, () => new HostConfig());
        await runner.StartAsync();
        await using var server = new StudioServer(store, runner);

        await Assert.ThrowsAsync<ArgumentException>(() => server.StartAsync(lanAddress));
        Assert.False(server.IsRunning);
    }

    [Fact]
    public void HostConfigDefaultsToAutomaticInterfaceSelection()
    {
        Assert.True(new HostConfig().AutoSelectLanInterface);
    }

    [Fact]
    public void EndpointSelectorPrefersDefaultRouteOverStalePreferredInterface()
    {
        var ethernet = new LanNetworkEndpoint(
            "192.168.50.2", "192.168.50.0/24", "以太网 2", "Realtek Gaming 2.5GbE",
            NetworkInterfaceType.Ethernet, 12, HasDefaultGateway: false, IsVirtual: false);
        var wifi = new LanNetworkEndpoint(
            "192.168.100.14", "192.168.100.0/24", "WLAN 2", "Realtek Wireless LAN",
            NetworkInterfaceType.Wireless80211, 10, HasDefaultGateway: true, IsVirtual: false);

        var selected = LanNetworkEndpointSelector.Select([ethernet, wifi], 10, "以太网 2");

        Assert.Equal("WLAN 2", selected?.InterfaceAlias);
    }

    [Fact]
    public void EndpointSelectorPrefersPhysicalNetworkOverVirtualDefaultRoute()
    {
        var ethernet = new LanNetworkEndpoint(
            "192.168.50.2", "192.168.50.0/24", "以太网 2", "Realtek Gaming 2.5GbE",
            NetworkInterfaceType.Ethernet, 12, HasDefaultGateway: false, IsVirtual: false);
        var virtualDefault = new LanNetworkEndpoint(
            "192.168.56.1", "192.168.56.0/24", "以太网 3", "VirtualBox Host-Only Ethernet Adapter",
            NetworkInterfaceType.Ethernet, 20, HasDefaultGateway: true, IsVirtual: true);

        var selected = LanNetworkEndpointSelector.Select([virtualDefault, ethernet], 20);

        Assert.Equal("以太网 2", selected?.InterfaceAlias);
    }

    [Fact]
    public void EndpointSelectorUsesPreferredAliasAsTieBreaker()
    {
        var ethernet = new LanNetworkEndpoint(
            "192.168.50.2", "192.168.50.0/24", "以太网 2", "Realtek Gaming 2.5GbE",
            NetworkInterfaceType.Ethernet, 12, HasDefaultGateway: false, IsVirtual: false);
        var wifi = new LanNetworkEndpoint(
            "192.168.100.14", "192.168.100.0/24", "WLAN 2", "Realtek Wireless LAN",
            NetworkInterfaceType.Wireless80211, 10, HasDefaultGateway: false, IsVirtual: false);

        var selected = LanNetworkEndpointSelector.Select([ethernet, wifi], null, "WLAN 2");

        Assert.Equal("WLAN 2", selected?.InterfaceAlias);
    }
}
