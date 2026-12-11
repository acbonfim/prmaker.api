using System.Text;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.application;

/// <summary>
/// Bloco "Seus acessos" do pacote do Mako — a fonte única para ele responder o que consegue fazer. O que é do servidor
/// (papel, integrações pessoais) vem lido agora; o que é da máquina (banco, AWS, gh) só o verificador da skill diz
/// (<see cref="MachineCheck"/>). Sem fonte = não afirma nem nega.
/// </summary>
public static class MakoAccess
{
    /// <summary>Verificador da máquina na skill do Mako (resumo; <c>banco &lt;ambiente&gt;</c> testa um banco).</summary>
    public const string MachineCheck = "bash ~/.claude/skills/mako/scripts/acessos.sh";

    public static string Markdown(IReadOnlyList<string>? roles, IReadOnlyList<MakoIntegrationState>? integrations)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Seus acessos (fonte única — sobre o que você consegue, responda só por aqui)");
        var management = roles is { Count: > 0 } && MakoCatalog.ProfileOf(roles) == MakoCatalog.Management;
        sb.AppendLine(roles is { Count: > 0 }
            ? $"Perfil {(management ? "gestão" : "desenvolvimento")} (papéis: {string.Join(", ", roles)})."
            : "Papéis: não deu para ler agora — não afirme o que depende do papel sem testar.");
        sb.AppendLine("- Sempre: conversa, feed, tarefas e memória do Mako; PRMake (itens de trabalho, épicos, regras, Timeline) com o " +
                      "papel da pessoa; Base Solvace e engenharia reversa.");

        if (integrations is null)
            sb.AppendLine("- Integrações (DevOps, GitHub, Sentry…): não deu para ler agora — não afirme nem negue sem testar com uma leitura.");
        else if (integrations.Count == 0)
            sb.AppendLine("- Integrações: nenhuma integração pessoal cadastrada no PRMake.");
        else
            foreach (var i in integrations.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine($"- {i.Name}: " + (i.Configured
                    ? i.Problem is { Length: > 0 } problem
                        ? $"configurada, mas SEM USO AGORA ({problem})"
                        : $"configurada{(i.Account is { Length: > 0 } a ? $" (conta {a})" : string.Empty)}"
                    : $"NÃO configurada{(i.Optional ? " (opcional)" : string.Empty)} → a pessoa liga em Minhas integrações → {i.Name}"));

        if (management)
            sb.AppendLine("- Perfil gestão: banco dos clientes e AWS da máquina NÃO fazem parte dos seus acessos — use o retrato de deploy " +
                          "gravado no PRMake, o Sentry e o código pelo GitHub do PRMake; consulta a banco vira item de trabalho para um dev.");
        else
            sb.AppendLine($"- Máquina (banco, AWS, GitHub da linha de comando): o servidor não sabe — rode `{MachineCheck}` antes de " +
                          $"afirmar; um banco específico só vale depois de `{MachineCheck} banco <ambiente>` dar OK.");
        sb.AppendLine("- Código: só pelo GitHub do PRMake (a sua sessão não abre repositórios da máquina). Nunca escreve em banco, " +
                      "nunca aprova nem mescla PR.");
        sb.AppendLine("Regra: afirme só o que está neste bloco ou o que você testou NESTA vez; o resto, teste antes (leitura) ou diga " +
                      "que não verificou — nunca chute, nunca negue sem testar.");
        return sb.ToString();
    }
}
