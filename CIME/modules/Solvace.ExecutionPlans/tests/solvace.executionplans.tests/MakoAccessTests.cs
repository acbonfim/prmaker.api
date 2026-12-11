using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// Bloco "Seus acessos" do pacote do Mako — a fonte única para ele dizer o que consegue: integrações lidas agora, máquina só
/// pelo verificador, perfil gestão sem banco/AWS e, sem fonte, nem afirma nem nega.
/// </summary>
public class MakoAccessTests
{
    private static readonly MakoIntegrationState[] Integrations =
    [
        new("GitHub", true, false, "acbonfim", null),
        new("Sentry", false, true, null, null),
        new("Azure DevOps", true, false, null, "a conexão expirou — conecte de novo em Minhas integrações")
    ];

    [Fact]
    public void Lists_each_integration_with_its_state()
    {
        var md = MakoAccess.Markdown(["admin", "support"], Integrations);

        Assert.Contains("Perfil desenvolvimento (papéis: admin, support)", md);
        Assert.Contains("- GitHub: configurada (conta acbonfim)", md);
        Assert.Contains("- Sentry: NÃO configurada (opcional) → a pessoa liga em Minhas integrações → Sentry", md);
        Assert.Contains("- Azure DevOps: configurada, mas SEM USO AGORA (a conexão expirou", md);
    }

    [Fact]
    public void Dev_profile_points_to_the_machine_check_before_claiming()
    {
        var md = MakoAccess.Markdown(["support"], Integrations);

        Assert.Contains(MakoAccess.MachineCheck + " banco <ambiente>", md);
        Assert.Contains("nunca chute, nunca negue sem testar", md);
        Assert.DoesNotContain("NÃO fazem parte", md);
    }

    [Fact]
    public void Management_profile_has_no_database_or_aws()
    {
        var md = MakoAccess.Markdown(["gestor"], Integrations);

        Assert.Contains("Perfil gestão", md);
        Assert.Contains("banco dos clientes e AWS da máquina NÃO fazem parte dos seus acessos", md);
        Assert.DoesNotContain(MakoAccess.MachineCheck, md);
    }

    [Fact]
    public void Unknown_sources_are_neither_claimed_nor_denied()
    {
        var md = MakoAccess.Markdown(null, null);

        Assert.Contains("Papéis: não deu para ler agora", md);
        Assert.Contains("não afirme nem negue sem testar", md);
    }
}
