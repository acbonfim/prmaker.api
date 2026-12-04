using solvace.prform.Vpn;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0121: só o executor que já sabe cuidar da VPN recebe o pedido.</summary>
public class Vpn0121Tests
{
    [Theory]
    [InlineData("1.14.0", true)]
    [InlineData("1.14.2", true)]
    [InlineData("2.0.0", true)]
    [InlineData("1.14.0+abc123", true)]
    [InlineData("1.13.1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("dev", false)]
    public void Executor_version_gate(string? version, bool expected) => Assert.Equal(expected, VpnService.IsSupported(version));
}
