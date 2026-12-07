using System.Collections.Concurrent;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;

namespace solvace.executionplans.application;

/// <summary>
/// 0122: a etapa "Pedir aprovação no Teams" também entra em plano que já estava andando — criado antes da regra (deploy) ou
/// antes de o grupo do envio automático ficar pronto. Vale ao anexar um PR (o PRMake garante a etapa antes de enviar) e na
/// leitura do plano (com intervalo, como a sincronização dos PRs).
/// </summary>
public partial class ExecutionPlanApplication
{
    private static readonly TimeSpan TeamsStepsInterval = TimeSpan.FromSeconds(30);
    private static readonly ConcurrentDictionary<Guid, DateTimeOffset> LastTeamsSteps = new();

    public async Task<bool> EnsureTeamsApprovalStepsAsync(string cardNumber, CancellationToken cancellationToken)
    {
        if (await OpenDeliveryPlanAsync(cardNumber, cancellationToken) is not { } summary) return false;
        return await EnsureTeamsApprovalStepsAsync(summary.Id, force: true, cancellationToken);
    }

    /// <summary>Best-effort: devolve se acrescentou alguma etapa (o item espelho ganha a sub-tarefa na notificação).</summary>
    private async Task<bool> EnsureTeamsApprovalStepsAsync(Guid planId, bool force, CancellationToken cancellationToken)
    {
        if (_teams is null) return false;
        var now = DateTimeOffset.UtcNow;
        if (!force && LastTeamsSteps.TryGetValue(planId, out var last) && now - last < TeamsStepsInterval) return false;
        LastTeamsSteps[planId] = now;
        try
        {
            var peek = await _repository.GetPlanWithStepsAsync(planId, cancellationToken);
            _repository.ClearTracking();
            if (peek is null || peek.Phase != ExecutionPhase.Correction || peek.IsFinished) return false;
            var rule = await TeamsApprovalRuleAsync(cancellationToken);
            if (!WorkItemTeamsApprovalRule.NeedsPlanSteps(peek, rule)) return false;

            var added = 0;
            var plan = await MutateAsync(planId, p => { added = WorkItemTeamsApprovalRule.EnsurePlanSteps(p, rule, DateTimeOffset.UtcNow); },
                cancellationToken, SystemActor);
            if (added == 0) return false;
            await NotifyAsync(plan, ExecutionPlanRealTimeEvents.Actions.Steps, null, cancellationToken);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _repository.ClearTracking();
            return false;
        }
    }
}
