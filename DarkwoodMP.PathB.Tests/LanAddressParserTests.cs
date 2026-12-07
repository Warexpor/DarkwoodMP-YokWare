using DWMPHorde.Networking;
using Xunit;

namespace DarkwoodMP.PathB.Tests;

public class LanAddressParserTests
{
    [Fact]
    public void EmptyDefaultsToLoopbackAndDefaultPort()
    {
        Assert.True(LanAddressParser.TryParse("   ", 7788, out string host, out int port, out string error));
        Assert.Equal("127.0.0.1", host);
        Assert.Equal(7788, port);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("192.168.1.5", 7788, "192.168.1.5", 7788)]
    [InlineData("192.168.1.5:7799", 7788, "192.168.1.5", 7799)]
    [InlineData("myhost.local:1234", 7788, "myhost.local", 1234)]
    [InlineData("localhost", 7788, "localhost", 7788)]
    [InlineData("[::1]:7790", 7788, "::1", 7790)]
    [InlineData("::1", 7788, "::1", 7788)]
    public void ValidAddressesParse(string raw, int defaultPort, string expectedHost, int expectedPort)
    {
        Assert.True(LanAddressParser.TryParse(raw, defaultPort, out string host, out int port, out string error));
        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("192.168.1.5:0")]
    [InlineData("192.168.1.5:70000")]
    [InlineData("192.168.1.5:abc")]
    [InlineData(":7788")]
    [InlineData("192.168.1.5 7788")]
    [InlineData("[::1")]
    [InlineData("[notanip]:7788")]
    public void InvalidAddressesReportSpecificErrors(string raw)
    {
        Assert.False(LanAddressParser.TryParse(raw, 7788, out _, out _, out string error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
