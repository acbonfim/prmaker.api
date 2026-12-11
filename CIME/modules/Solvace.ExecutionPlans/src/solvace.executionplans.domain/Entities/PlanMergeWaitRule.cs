using solvace.executionplans.domain.Requests;

namespace solvace.executionplans.domain.Entities;

/// <summary>
/// Card 80291: a etapa de PR do plano de correção termina quando os PRs abrem; a espera do merge é uma etapa própria
/// (<c>aguardar-merge-*</c>, tipo <see cref="WorkTaskKind.MergeWait"/>) que entra depois do pedido de aprovação no Teams. Antes a
/// etapa de PR ficava "em andamento" até o merge e a pessoa não via o PR aberto nem o pedido de aprovação seguir.
/// <list type="bullet">
/// <item>Uma por etapa de PR, fixa no lugar (<c>OrderPinned</c>): o que vem depois dela (mapa da AWS, preparar o fechamento,
/// validar em QA) só começa com os PRs mesclados.</item>
/// <item>O servidor cuida dela na sincronização dos PRs (<see cref="ExecutionPlan.ApplyMergeGate"/>): aguardando o merge enquanto há
/// PR aberto, concluída quando todos mesclam, com a pessoa quando todos fecham sem merge, reaberta quando um PR novo abre depois.</item>
/// <item>O Claude não executa nem conclui esta etapa.</item>
/// </list>
/// </summary>
public static class PlanMergeWaitRule
{
    public const string StepKeyPrefix = "aguardar-merge-";
    public const string TitlePrefix = "Aguardar o merge";

    public const string Instruction =
        "Acompanhada pelo PRMake (servidor): fica aguardando enquanto os PRs da etapa de PR estão abertos e conclui sozinha quando " +
        "todos são mesclados. Não execute nem conclua esta etapa — o que vem depois dela (fechamento, validação em QA) começa " +
        "depois do merge. PR fechado sem merge: a pessoa anexa o PR novo na etapa de PR, ou pula/conclui esta etapa.";

    private const int MaxKeyLength = 60;
    private const int MaxTitleLength = 200;

    /// <summary>Chave da espera do merge do PR <paramref name="prKey"/> (<c>pr-edv-solvace</c> → <c>aguardar-merge-edv-solvace</c>).</summary>
    public static string StepKeyFor(string prKey)
    {
        var k = (prKey ?? string.Empty).Trim().ToLowerInvariant();
        var suffix = k.StartsWith("pr-", StringComparison.Ordinal) && k.Length > 3 ? k[3..] : k;
        var key = StepKeyPrefix + suffix;
        return key.Length <= MaxKeyLength ? key : key[..MaxKeyLength].TrimEnd('-');
    }

    public static string TitleFor(string? prTitle)
    {
        var pr = prTitle?.Trim();
        var title = string.IsNullOrEmpty(pr) ? TitlePrefix : $"{TitlePrefix} — {pr}";
        return title.Length <= MaxTitleLength ? title : title[..MaxTitleLength];
    }

    public static bool IsMergeWait(ExecutionStep step) =>
        step.Key.StartsWith(StepKeyPrefix, StringComparison.Ordinal)
        || string.Equals(step.TaskKind, WorkTaskKind.MergeWait, StringComparison.OrdinalIgnoreCase);

    public static bool IsPullRequest(ExecutionStep step) =>
        WorkItemTeamsApprovalRule.IsPr(WorkTaskKind.FromStep(step.Kind, step.Executor, step.Key, step.Title, step.TaskKind));

    /// <summary>A espera do merge da etapa de PR <paramref name="prKey"/> (null = o plano não tem — segue a regra antiga: o PR espera o merge).</summary>
    public static ExecutionStep? MergeStepFor(ExecutionPlan plan, string prKey)
    {
        var key = StepKeyFor(prKey);
        return plan.Steps.FirstOrDefault(s => s.Key == key);
    }

    /// <summary>
    /// Plano de correção: cada etapa de PR ainda não terminada sem a espera do merge ganha <c>aguardar-merge-*</c> logo depois do
    /// bloco do PR (o próprio PR, os pedidos de aprovação e as outras esperas), dependendo do PR. Devolve quantas acrescentou.
    /// </summary>
    public static int EnsurePlanSteps(ExecutionPlan plan, DateTimeOffset now)
    {
        var added = 0;
        foreach (var pr in MissingFor(plan).ToList())
        {
            var ordered = plan.Steps.OrderBy(s => s.Order).ToList();
            var index = ordered.FindIndex(s => s.Key == pr.Key);
            var anchor = ordered.Skip(index + 1).FirstOrDefault(s => !InPullRequestBlock(s) && !ExecutionStatus.IsStepFinished(s.Status));
            var definition = new ExecutionStepDefinition
            {
                Key = StepKeyFor(pr.Key),
                Title = TitleFor(pr.Title),
                Description = Instruction,
                Executor = ExecutionExecutor.Claude,
                Kind = ExecutionStepKind.Task,
                TaskKind = WorkTaskKind.MergeWait,
                Repository = pr.Repository,
                DependsOn = [pr.Key],
            };
            try
            {
                plan.AddStep(definition, anchor?.Key, now, anchor is null ? TaskPosition.Last : null);
                added++;
            }
            catch (DomainException) when (anchor is not null)
            {
                try
                {
                    plan.AddStep(definition, null, now, TaskPosition.Last);
                    added++;
                }
                catch (DomainException) { /* o PR segue esperando o merge ele mesmo */ }
            }
            catch (DomainException)
            {
                // Dependências/estado não deixam a etapa nessa posição: o PR segue esperando o merge ele mesmo.
            }
        }
        return added;
    }

    public static bool NeedsPlanSteps(ExecutionPlan plan) => MissingFor(plan).Any();

    /// <summary>Etapas de PR ainda não terminadas sem a espera do merge (PR já mesclado/pulado antes da regra não ganha).</summary>
    private static IEnumerable<ExecutionStep> MissingFor(ExecutionPlan plan)
    {
        if (plan.Phase != ExecutionPhase.Correction || plan.IsFinished) yield break;
        foreach (var pr in plan.Steps.OrderBy(s => s.Order).ToList())
        {
            if (!IsPullRequest(pr) || ExecutionStatus.IsStepFinished(pr.Status)) continue;
            if (plan.Steps.Any(s => s.Key == StepKeyFor(pr.Key))) continue;
            yield return pr;
        }
    }

    /// <summary>Etapa que fica junto do PR (a espera do merge entra depois delas).</summary>
    private static bool InPullRequestBlock(ExecutionStep s) =>
        IsPullRequest(s) || IsMergeWait(s) || s.Key.StartsWith(WorkItemTeamsApprovalRule.StepKeyPrefix, StringComparison.Ordinal);
}
