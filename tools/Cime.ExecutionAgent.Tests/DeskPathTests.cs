using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>0099 (ajustes 2): pedidos de épico (E…) rodam na pasta neutra da Mesa (~/.prmake/desk), sem workspace.</summary>
[Collection("env")]
public class DeskPathTests
{
    [Theory]
    [InlineData("E12", true)]
    [InlineData("e7", true)]
    [InlineData("#E345", true)]
    [InlineData(" E1 ", true)]
    [InlineData("78161", false)]
    [InlineData("E", false)]
    [InlineData("E12a", false)]
    [InlineData("EX12", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    // 0116: conversa a mais do épico também é da Mesa.
    [InlineData("E12~2", true)]
    [InlineData("78161~2", false)]
    [InlineData("PRMAKE~3", false)]
    public void Epic_key_is_recognized_like_the_server(string? card, bool expected) =>
        Assert.Equal(expected, Paths.IsEpicKey(card));

    [Fact]
    public void Desk_root_lives_under_prmake_home_and_is_created()
    {
        var home = Path.Combine(Path.GetTempPath(), "prmake-desk-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("PRMAKE_HOME", home);
        try
        {
            var desk = Paths.EnsureDeskRoot();
            Assert.Equal(Path.Combine(home, "desk"), desk);
            Assert.True(Directory.Exists(desk));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PRMAKE_HOME", null);
            if (Directory.Exists(home)) Directory.Delete(home, true);
        }
    }

    /// <summary>0123: a conversa do Mako (MAKO-&lt;32 hex&gt;) roda na pasta neutra dele, sem repositórios.</summary>
    [Theory]
    [InlineData("MAKO-0f8fad5bd9cb469fa16570867728950e", true)]
    [InlineData("#mako-0F8FAD5BD9CB469FA16570867728950E", true)]
    [InlineData("MAKO-123", false)]
    [InlineData("E123", false)]
    [InlineData("78123", false)]
    public void Mako_key(string card, bool expected) => Assert.Equal(expected, Paths.IsMakoKey(card));
}
