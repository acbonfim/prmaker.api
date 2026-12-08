using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;

namespace solvace.prform.Execution;

/// <summary>
/// Card 79912: correção com código passa pelo QA — PR mesclado → Dev Test in QA → a pessoa valida em QA → Ready for QA.
/// Vale também no revamp-backend, que não tem branch de QA (o PR para development é o que chega ao QA). O Claude (skill,
/// executor, MCP, especialista) nunca move um card com código para Test in Production; só com a autorização explícita de
/// uma pessoa. A tela continua livre: quem clica é a pessoa.
/// </summary>
public static class CodeCardQa
{
    public const string TestInProductionRefused =
        "Card com correção de código passa pelo QA: depois do merge ele fica em Dev Test in QA, a pessoa valida em QA " +
        "(etapa validar-qa) e o fechamento é Ready for QA — nunca Test in Production, mesmo sem branch de QA (revamp-backend). " +
        "Só mova para Test in Production com a autorização explícita da pessoa (informe em 'authorization').";

    /// <summary>Algum plano do card alterou código (etapa de código concluída) ou tem PR mesclado.</summary>
    public static bool HasCode(IEnumerable<ExecutionPlanResponse> plans) => plans.Any(p =>
        p.Steps.Any(s => s.Kind == ExecutionStepKind.Code && s.Status == ExecutionStatus.Completed)
        || p.Links.Any(l => l.Kind == ExecutionLinkKind.PullRequest && l.Status == ExecutionLinkStatus.Merged));

    public static async Task<bool> HasCodeAsync(IExecutionPlanApplication plans, string card, CancellationToken ct)
    {
        var all = new List<ExecutionPlanResponse>();
        foreach (var summary in await plans.GetByCardAsync(card, ct))
            all.Add(await plans.GetAsync(summary.Id, ct));
        return HasCode(all);
    }
}
