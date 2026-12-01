using Microsoft.Extensions.Caching.Memory;
using solvace.executionplans.application.Contracts;
using solvace.governance.domain;

namespace solvace.prform.Governance;

/// <summary>
/// A governança vale para os cards tratados pelo PRMake (pedido de 2026-12-01: "nosso desenvolvimento aqui do PRMake não
/// deveria contar"). Sessões abertas pelo próprio PRMake (executor, especialista) sempre contam. No terminal (hook), só
/// quando o card da sessão (branch ou <c>PRMAKE_CARD</c>) tem plano ou item de trabalho no PRMake — sessão sem card ou com
/// um card que o PRMake não trata não é avaliada nem entra na trilha.
/// </summary>
public class GovernanceCardScope(IExecutionPlanApplication plans, IWorkItemRepository items, IMemoryCache cache)
{
    private static readonly TimeSpan Tracked = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan NotTracked = TimeSpan.FromMinutes(5);

    /// <summary>A ação conta para a governança?</summary>
    public async Task<bool> InScopeAsync(string source, int? card, CancellationToken ct)
    {
        if (!IsTerminal(source)) return true;
        if (card is not > 0) return false;
        return await TracksAsync(card.Value, ct);
    }

    /// <summary>Só o terminal (hook) depende do card; executor, especialista, MCP e tela já são o PRMake trabalhando.</summary>
    public static bool IsTerminal(string source) => source == GovernanceSource.Hook;

    private async Task<bool> TracksAsync(int card, CancellationToken ct)
    {
        var key = $"gov-scope:{card}";
        if (cache.TryGetValue(key, out bool known)) return known;
        var number = card.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var tracked = (await plans.GetByCardAsync(number, ct)).Count > 0 || (await items.ListByCardAsync(number, ct)).Count > 0;
        cache.Set(key, tracked, tracked ? Tracked : NotTracked);
        return tracked;
    }
}
