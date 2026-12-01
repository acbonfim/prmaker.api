using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;
using solvace.executionplans.domain.Requests;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.application;

/// <summary>
/// 0114: itens recorrentes. A regra nasce na criação (à mão, Ferramentas ou especialista de gestão) e a próxima execução é
/// o <see cref="WorkItem.ScheduledAt"/> — o mesmo tique do agendamento (0103) dispara, na máquina de quem combinou. Cada
/// execução recomeça as sub-tarefas e, ao terminar, vira uma linha do histórico; o item fica "recorrente" entre elas.
/// </summary>
public partial class WorkItemApplication
{
    /// <summary>Quantas execuções o histórico devolve de uma vez.</summary>
    public const int RunsPage = 50;

    /// <summary>Combina a recorrência do item recém-criado (primeira execução: o horário pedido, ou daqui a um intervalo).</summary>
    private static void ApplyRecurrence(WorkItem item, WorkRecurrenceInput input, string? firstAt, ExecutionActor actor, DateTimeOffset now)
    {
        var rule = WorkRecurrence.From(input, now);
        var first = ScheduleTime.Parse(firstAt, now) ?? ScheduleTime.Validate(rule.DefaultFirst(now), now);
        item.SetRecurrence(rule, first, actor.Name, actor.UserId, now);
    }

    public async Task<WorkItemResponse> RecurrenceAsync(long number, WorkItemRecurrenceRequest req, ExecutionActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var action = (req.Action ?? string.Empty).Trim().ToLowerInvariant();
        if (!WorkRecurrenceAction.All.Contains(action))
            throw new DomainException($"Ação inválida: '{req.Action}' (use skip-next, stop ou set).");
        if (action == WorkRecurrenceAction.Set && req.Recurrence is null)
            throw new DomainException("Informe a regra da recorrência (recurrence).");
        DateTimeOffset? skipped = null;
        var item = await MutateAsync(() => _items.GetByNumberAsync(number, ct), number, i =>
        {
            var now = DateTimeOffset.UtcNow;
            switch (action)
            {
                case WorkRecurrenceAction.SkipNext: skipped = i.SkipNext(actor.Name, req.Reason, now); break;
                case WorkRecurrenceAction.Stop: i.StopRecurrence(actor.Name, req.Reason, now); break;
                default: ApplyRecurrence(i, req.Recurrence!, req.FirstAt, actor, now); break;
            }
        }, ct);
        await NotifyAsync(item, ExecutionPlanRealTimeEvents.WorkItemActions.Status, null, ct);
        await TimelineAsync(item, action switch
        {
            WorkRecurrenceAction.SkipNext => $"Item recorrente **#{item.Number}**: {actor.Name} cancelou a execução de {ScheduleTime.Format(skipped!.Value)}" +
                                             (item.IsRecurring && item.ScheduledAt is { } next ? $" — a próxima fica para {ScheduleTime.Format(next)}." : " — era a última; recorrência encerrada."),
            WorkRecurrenceAction.Stop => $"Item recorrente **#{item.Number}**: recorrência encerrada por {actor.Name} depois de {item.RecurrenceRunCount} execução(ões).",
            _ => $"Item de trabalho **#{item.Number}** recorrente ({actor.Name}): {item.RecurrenceLabel} — próxima em {ScheduleTime.Format(item.ScheduledAt!.Value)}.",
        }, actor, ct);
        return (await ToResponsesAsync([item], ct))[0];
    }

    public async Task<WorkItemRunsResponse> RunsAsync(long number, CancellationToken ct, int limit = RunsPage)
    {
        var item = await _items.GetByNumberAsync(number, ct) ?? throw NotFound(number);
        var (runs, more) = await _items.ListRunsAsync(item.Id, Math.Clamp(limit, 1, 500), ct);
        _items.DetachWorkItems();
        return new WorkItemRunsResponse
        {
            Number = item.Number,
            Title = item.Title,
            Status = item.Status,
            Recurrence = WorkRecurrenceResponse.From(item),
            NextAt = item.IsRecurring ? item.ScheduledAt : null,
            Current = WorkItemRunResponse.Current(item),
            Runs = runs.Select(WorkItemRunResponse.From).ToList(),
            More = more,
        };
    }

    /// <summary>
    /// Tique (0103) num item recorrente: a ocorrência chegou. Com a execução anterior ainda rodando/esperando alguém, ela
    /// fica pulada no histórico; senão começa a execução (as sub-tarefas recomeçam) e a próxima é marcada.
    /// </summary>
    private async Task<bool> ReleaseRecurringAsync(WorkItem item, DateTimeOffset at, ExecutionActor actor, CancellationToken ct)
    {
        var number = item.Number;
        var busy = item.RunOpen || item.ActiveRequestId is not null
                   || item.Status is WorkItemStatus.Queued or WorkItemStatus.Running or WorkItemStatus.Waiting;
        if (busy)
        {
            var reason = item.Status == WorkItemStatus.Waiting
                ? "a execução anterior está aguardando alguém (veja a sub-tarefa em espera)."
                : "a execução anterior ainda não terminou.";
            var skipped = await MutateAsync(() => _items.GetByNumberAsync(number, ct), number,
                i => i.SkipOccurrence(reason, actor.Name, DateTimeOffset.UtcNow), ct);
            await NotifyAsync(skipped, ExecutionPlanRealTimeEvents.WorkItemActions.Status, null, ct);
            return false;
        }
        await ExecuteCoreAsync(number, actor, ct, runNow: true, occurrence: at);
        return true;
    }

    /// <summary>A execução recorrente não chegou à fila (sem executor...): fica com falha no histórico — a próxima segue marcada.</summary>
    private async Task AbortRunAsync(long number, string why, ExecutionActor actor, CancellationToken ct)
    {
        _items.DetachWorkItems();
        var item = await MutateAsync(() => _items.GetByNumberAsync(number, ct), number, i => i.AbortRun(why, actor.Name, DateTimeOffset.UtcNow), ct);
        await NotifyAsync(item, ExecutionPlanRealTimeEvents.WorkItemActions.Status, null, ct);
    }
}
