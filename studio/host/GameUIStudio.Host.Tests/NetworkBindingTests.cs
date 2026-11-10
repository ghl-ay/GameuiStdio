using GameUIStudio.Host;
using GameUIStudio.Host.Services.Workbench;
using System.Net;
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
}
