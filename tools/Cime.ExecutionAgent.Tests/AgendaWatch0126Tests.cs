using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>0126: o vigia da agenda lê o JSON da saída do agenda.sh (que pode vir com aviso antes ou stderr depois).</summary>
public class AgendaWatch0126Tests
{
    [Theory]
    [InlineData("[{\"id\":\"a\"}]", "[{\"id\":\"a\"}]")]
    [InlineData("aviso qualquer\n[{\"id\":\"a\"}]", "[{\"id\":\"a\"}]")]
    [InlineData("{\"error\":\"permission-not-asked\",\"message\":\"x\"}\nlixo do stderr", "{\"error\":\"permission-not-asked\",\"message\":\"x\"}")]
    [InlineData("tempo esgotado", null)]
    [InlineData("", null)]
    public void Extracts_the_json(string output, string? expected) => Assert.Equal(expected, AgendaWatch.ExtractJson(output));
}
