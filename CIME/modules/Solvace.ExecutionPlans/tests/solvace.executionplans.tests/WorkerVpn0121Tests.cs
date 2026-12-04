using solvace.executionplans.domain.Entities;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// 0121: VPN por executor — o pedido da tela espera o executor por 2 min, o código sai do banco quando o executor pega
/// (ou quando vence) e o estado vem do executor.
/// </summary>
public class WorkerVpn0121Tests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-04T19:00:00Z");
    private static readonly Guid Mac = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Alex = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static WorkerVpn New() => new(Mac, Alex, Now);

    [Theory]
    [InlineData("123456", "123456")]
    [InlineData(" 123 456 ", "123456")]
    [InlineData("123-456", "123456")]
    [InlineData("12345678", "12345678")]
    [InlineData("12345", null)]
    [InlineData("123456789", null)]
    [InlineData("12a456", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Code_is_normalized(string? raw, string? expected) => Assert.Equal(expected, WorkerVpn.NormalizeCode(raw));

    [Fact]
    public void Connect_needs_a_code_and_disconnect_does_not()
    {
        var vpn = New();
        Assert.Throws<DomainException>(() => vpn.Request(WorkerVpnAction.Connect, null, "Alex", Now));
        Assert.Throws<DomainException>(() => vpn.Request(WorkerVpnAction.Connect, "12", "Alex", Now));
        Assert.Throws<DomainException>(() => vpn.Request("reboot", null, "Alex", Now));
        vpn.Request(WorkerVpnAction.Disconnect, null, "Alex", Now);
        Assert.Null(vpn.CommandCode);
        Assert.True(vpn.CommandWaiting(Now));
    }

    [Fact]
    public void Claim_hands_the_code_once_and_wipes_it()
    {
        var vpn = New();
        var id = vpn.Request(WorkerVpnAction.Connect, "123 456", "Alex", Now);

        var claim = vpn.Claim(Now.AddSeconds(3));
        Assert.Equal(new WorkerVpnClaim(id, WorkerVpnAction.Connect, "123456"), claim);
        Assert.Null(vpn.CommandCode);
        Assert.True(vpn.CommandRunning(Now.AddSeconds(5)));
        Assert.Null(vpn.Claim(Now.AddSeconds(6))); // já pego: não entrega de novo
    }

    [Fact]
    public void Request_not_claimed_in_time_expires_with_the_code()
    {
        var vpn = New();
        vpn.Request(WorkerVpnAction.Connect, "123456", "Alex", Now);

        Assert.False(vpn.ExpireCommand(Now.AddMinutes(1)));
        Assert.True(vpn.ExpireCommand(Now.AddMinutes(3)));
        Assert.Null(vpn.CommandId);
        Assert.Null(vpn.CommandCode);
        Assert.Contains("não pegou", vpn.Message);
        Assert.Null(vpn.Claim(Now.AddMinutes(3)));
    }

    [Fact]
    public void Late_claim_gets_nothing_and_the_code_is_gone()
    {
        var vpn = New();
        vpn.Request(WorkerVpnAction.Connect, "123456", "Alex", Now);
        Assert.Null(vpn.Claim(Now.AddMinutes(5)));
        Assert.Null(vpn.CommandCode);
        Assert.Null(vpn.CommandId);
    }

    [Fact]
    public void New_request_replaces_the_previous_one()
    {
        var vpn = New();
        var first = vpn.Request(WorkerVpnAction.Connect, "111111", "Alex", Now);
        var second = vpn.Request(WorkerVpnAction.Connect, "222222", "Alex", Now.AddSeconds(20));
        Assert.NotEqual(first, second);
        Assert.Equal("222222", vpn.Claim(Now.AddSeconds(21))!.Code);
    }

    [Fact]
    public void Report_closes_the_command_it_answers_and_tracks_since()
    {
        var vpn = New();
        var id = vpn.Request(WorkerVpnAction.Connect, "123456", "Alex", Now);
        vpn.Claim(Now.AddSeconds(1));

        // Resposta a um pedido antigo não fecha o atual.
        vpn.Report(true, WorkerVpnState.Connecting, null, null, "alex@vpn", null, null, Guid.NewGuid(), Now.AddSeconds(2));
        Assert.Equal(id, vpn.CommandId);

        vpn.Report(true, WorkerVpnState.Connected, WorkerVpnVia.Prmake, null, "alex@vpn", null, null, id, Now.AddSeconds(9));
        Assert.Null(vpn.CommandId);
        Assert.Equal(Now.AddSeconds(9), vpn.ConnectedSince);
        Assert.Equal(WorkerVpnVia.Prmake, vpn.Via);

        // Conferência periódica mantém o começo.
        vpn.Report(true, WorkerVpnState.Connected, WorkerVpnVia.Prmake, null, "alex@vpn", null, null, null, Now.AddMinutes(5));
        Assert.Equal(Now.AddSeconds(9), vpn.ConnectedSince);

        vpn.Report(true, WorkerVpnState.Disconnected, WorkerVpnVia.Prmake, null, "alex@vpn", null, null, null, Now.AddMinutes(6));
        Assert.Null(vpn.ConnectedSince);
        Assert.Null(vpn.Via); // desconectada não tem "por onde"
    }

    [Fact]
    public void Connected_outside_keeps_the_name_and_the_start_the_executor_saw()
    {
        var vpn = New();
        var since = Now.AddHours(-2);
        vpn.Report(false, WorkerVpnState.Connected, WorkerVpnVia.System, "Solvace (IKEv2)", null, null, since, null, Now);
        Assert.Equal(since, vpn.ConnectedSince);
        Assert.Equal("Solvace (IKEv2)", vpn.ViaName);
        Assert.False(vpn.Configured);

        vpn.Report(false, WorkerVpnState.Connected, WorkerVpnVia.OpenVpnConnect, "OpenVPN Connect", null, null, null, null, Now.AddMinutes(1));
        Assert.Null(vpn.ConnectedSince); // sem a hora de verdade, não inventa "desde"

        Assert.Throws<DomainException>(() => vpn.Report(true, "flying", null, null, null, null, null, null, Now));
    }
}
