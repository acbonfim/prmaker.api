using System.Text;
using System.Text.Json;
using solvace.executionplans.application.Contracts;
using solvace.governance.application.Contracts;
using solvace.prform.Skills;

namespace solvace.prform.Governance;

/// <summary>
/// 0112: o que o Especialista do PRMake recebe no contexto — skills na versão vigente (com os ajustes), as mudanças recentes,
/// as ações personalizadas e o modo da governança. O detalhe ele lê com as ferramentas <c>prmake_gov_*</c>.
/// </summary>
public class PrmakeGovernanceContext(SkillsService skills, SmartActionsService actions, IGovernancePolicyProvider policy) : IPrmakeGovernanceContext
{
    public async Task<string> MarkdownAsync(CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        var mode = (await policy.GetAsync(cancellationToken)).Settings.Mode;
        sb.AppendLine($"## Governança (modo {mode})");
        sb.AppendLine().AppendLine("## Skills (versão vigente)");
        foreach (var s in await skills.StatesAsync(cancellationToken))
            sb.AppendLine($"- {s.Info.Name} v{s.Info.Version}" + (s.Overrides > 0
                ? $" — deploy {s.BaseVersion} + {s.Overrides} ajuste(s){(s.Missing.Count > 0 ? $", {s.Missing.Count} com seção que sumiu" : string.Empty)}"
                : string.Empty));

        var catalog = JsonSerializer.SerializeToElement(await actions.ListAsync(cancellationToken), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var custom = catalog.GetProperty("actions").EnumerateArray()
            .Where(a => a.GetProperty("customized").GetInt32() > 0)
            .Select(a => $"{a.GetProperty("name").GetString()} ({a.GetProperty("customized").GetInt32()})").ToList();
        sb.AppendLine().AppendLine("## Ações inteligentes personalizadas");
        sb.AppendLine(custom.Count == 0 ? "Nenhuma — todas no padrão." : string.Join("; ", custom));

        var history = await actions.HistoryAsync(10, cancellationToken);
        if (history.Count > 0)
        {
            sb.AppendLine().AppendLine("## Mudanças recentes (prmake_gov_history para o detalhe)");
            foreach (var h in history)
            {
                var e = JsonSerializer.SerializeToElement(h, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                sb.AppendLine($"- {e.GetProperty("at").GetDateTimeOffset():dd/MM HH:mm} {e.GetProperty("by").GetString()}: {e.GetProperty("title").GetString()}");
            }
        }
        sb.AppendLine().AppendLine("Leia com prmake_gov_skills / prmake_gov_skill / prmake_gov_actions / prmake_gov_tools / prmake_flows antes de responder; " +
                                   "grave só o pedido, com prévia e confirmação.");
        return sb.ToString();
    }
}
