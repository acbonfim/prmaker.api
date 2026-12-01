namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0114: item de trabalho recorrente. A pessoa (criando o item à mão, pelas Ferramentas) ou o especialista de gestão
/// combina "a cada N minutos/horas/dias/semanas/meses" a partir da primeira execução. O item não fica concluído nem
/// pendente: fica <see cref="WorkItemStatus.Recurring"/> (laranja) entre uma execução e outra — com falha, fica
/// <see cref="WorkItemStatus.Failed"/> até a próxima dar certo. A próxima execução é o <see cref="ScheduledAt"/> (o mesmo
/// tique do agendamento 0103 dispara); cada execução terminada vira uma linha em <see cref="Runs"/> com o que cada
/// sub-tarefa fez, e a seguinte começa com as sub-tarefas de novo pendentes.
/// </summary>
public partial class WorkItem
{
    public string? RecurrenceUnit { get; private set; }
    public int RecurrenceEvery { get; private set; }
    /// <summary>Semana: dias ("mon,wed,fri").</summary>
    public string? RecurrenceDays { get; private set; }
    /// <summary>Âncora: horário da primeira execução — as outras saem dela (UTC).</summary>
    public DateTimeOffset? RecurrenceAnchor { get; private set; }
    public DateTimeOffset? RecurrenceUntil { get; private set; }
    public int? RecurrenceMaxRuns { get; private set; }
    /// <summary>Execuções já iniciadas.</summary>
    public int RecurrenceRunCount { get; private set; }
    /// <summary>Recorrência encerrada (pela pessoa, pelo fim combinado ou com o item cancelado).</summary>
    public DateTimeOffset? RecurrenceEndedAt { get; private set; }
    public string? RecurrenceEndedBy { get; private set; }

    /// <summary>Execução em andamento: começou neste horário (null = nenhuma).</summary>
    public DateTimeOffset? RunStartedAt { get; private set; }
    public DateTimeOffset? RunScheduledFor { get; private set; }
    public string? RunTrigger { get; private set; }
    public string? RunActor { get; private set; }

    /// <summary>Execuções terminadas — no rastreamento só as novas (a leitura é por consulta própria).</summary>
    public List<WorkItemRun> Runs { get; private set; } = [];

    /// <summary>A regra (também depois de encerrada, para o histórico). Null = item comum.</summary>
    public WorkRecurrence? Recurrence => RecurrenceUnit is null
        ? null
        : new WorkRecurrence(RecurrenceUnit, RecurrenceEvery,
            (RecurrenceDays ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(WorkRecurrence.ParseDay),
            RecurrenceUntil, RecurrenceMaxRuns);

    /// <summary>Recorrência valendo (não encerrada).</summary>
    public bool IsRecurring => RecurrenceUnit is not null && RecurrenceEndedAt is null;

    /// <summary>Há uma execução em andamento (começou e ainda não terminou).</summary>
    public bool RunOpen => RunStartedAt is not null;

    /// <summary>"Todo dia às 08:00" (null = item comum).</summary>
    public string? RecurrenceLabel => Recurrence is { } r && RecurrenceAnchor is { } a ? r.Describe(a) : null;

    /// <summary>A próxima ocorrência ainda não começou porque a anterior está rodando/esperando alguém.</summary>
    private bool RunBusy => ActiveRequestId is not null || Status is WorkItemStatus.Queued or WorkItemStatus.Running or WorkItemStatus.Waiting
                            || Status == WorkItemStatus.Reverting;

    /// <summary>
    /// Combina (ou troca) a recorrência do item avulso parado: a primeira execução em <paramref name="firstAt"/> (já
    /// validado por quem chama), depois a regra. O item passa a ficar "recorrente" entre as execuções.
    /// </summary>
    public void SetRecurrence(WorkRecurrence rule, DateTimeOffset firstAt, string actor, Guid? actorId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (FollowsPlan)
            throw new DomainException($"O item #{Number} é do plano — só item avulso (criado à mão, pelas Ferramentas ou pelo especialista de gestão) pode repetir.");
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting)
            throw new DomainException($"O item #{Number} está {Status} — não dá para repetir. Crie um novo a partir dele.");
        if (RunBusy)
            throw new DomainException($"O item #{Number} está rodando — espere a execução terminar para mudar a recorrência.");
        var first = rule.First(firstAt);
        if (rule.Ended(first, 0))
            throw new DomainException("O fim da recorrência é antes da primeira execução.");
        var changed = RecurrenceUnit is not null;
        RecurrenceUnit = rule.Unit;
        RecurrenceEvery = rule.Every;
        RecurrenceDays = rule.Days.Count == 0 ? null : string.Join(',', rule.Days.Select(WorkRecurrence.DayCode));
        RecurrenceAnchor = firstAt.ToUniversalTime();
        RecurrenceUntil = rule.Until;
        RecurrenceMaxRuns = rule.MaxRuns;
        RecurrenceEndedAt = null;
        RecurrenceEndedBy = null;
        ScheduledAt = first;
        Parked = false;
        ScheduledById = actorId;
        ScheduledBy = Clean(actor, 200);
        if (Status == WorkItemStatus.Pending) Status = WorkItemStatus.Recurring;
        UpdatedAt = now;
        AddLog(null, actor, WorkItemLogKind.Status,
            $"{(changed ? "Recorrência alterada" : "Item recorrente")}: {rule.Describe(RecurrenceAnchor.Value)} — primeira execução em {ScheduleTime.Format(first)}.", now);
    }

    /// <summary>
    /// Começa uma execução: as sub-tarefas voltam a pendentes (o que a anterior fez já está no histórico) e, no horário da
    /// recorrência, a próxima ocorrência é marcada (ou a recorrência termina, se esta é a última).
    /// </summary>
    public void BeginRun(string trigger, DateTimeOffset? scheduledFor, string actor, DateTimeOffset now)
    {
        if (!IsRecurring)
            throw new DomainException(RecurrenceUnit is null ? $"O item #{Number} não é recorrente." : $"A recorrência do item #{Number} foi encerrada.");
        if (RunOpen || RunBusy)
            throw new DomainException($"O item #{Number} já está executando — espere terminar.");
        if (WorkItemStatus.IsClosed(Status))
            throw new DomainException($"O item #{Number} está {Status} — não dá para executar.");
        foreach (var t in Tasks.Where(t => t.Status is not (WorkTaskStatus.Cancelled or WorkTaskStatus.Reverted)))
            t.ResetForRun(now);
        RecurrenceRunCount++;
        RunStartedAt = now;
        RunScheduledFor = scheduledFor;
        RunTrigger = trigger;
        RunActor = Clean(actor, WorkItemRun.MaxActorLength);
        CompletedAt = null;
        if (trigger == WorkItemRunTrigger.Schedule)
            AdvanceNext(scheduledFor is { } s && s > now ? s : now, actor, now);
        else if (IsRecurring && Recurrence is { } rule && rule.MaxRuns is { } max && RecurrenceRunCount >= max)
            EndRecurrence(actor, $"esta é a {max}ª execução combinada", now);
        UpdatedAt = now;
        AddLog(null, actor, WorkItemLogKind.Status,
            $"Execução {RecurrenceRunCount} começou ({(trigger == WorkItemRunTrigger.Manual ? "executar agora" : $"horário {ScheduleTime.Format(scheduledFor ?? now)}")})" +
            (ScheduledAt is { } next && IsRecurring ? $" — próxima em {ScheduleTime.Format(next)}." : IsRecurring ? "." : " — é a última."), now);
    }

    /// <summary>
    /// A ocorrência chegou com a execução anterior ainda rodando/esperando alguém: não roda por cima — fica no histórico
    /// como pulada e a próxima é marcada.
    /// </summary>
    public void SkipOccurrence(string reason, string actor, DateTimeOffset now)
    {
        if (!IsRecurring || ScheduledAt is not { } at) return;
        Runs.Add(new WorkItemRun(Id, 0, WorkItemRunStatus.Skipped, WorkItemRunTrigger.Schedule, at, null, now, actor, reason, null));
        AdvanceNext(at > now ? at : now, actor, now);
        UpdatedAt = now;
        AddLog(null, actor, WorkItemLogKind.Status, $"Execução de {ScheduleTime.Format(at)} pulada: {reason}" +
            (ScheduledAt is { } next ? $" Próxima em {ScheduleTime.Format(next)}." : string.Empty), now);
    }

    /// <summary>A pessoa cancela só a próxima execução — a recorrência segue na seguinte.</summary>
    public DateTimeOffset SkipNext(string actor, string? reason, DateTimeOffset now)
    {
        if (!IsRecurring || ScheduledAt is not { } at)
            throw new DomainException($"O item #{Number} não tem próxima execução marcada.");
        var why = Clean(reason, MaxReasonLength);
        Runs.Add(new WorkItemRun(Id, 0, WorkItemRunStatus.Cancelled, WorkItemRunTrigger.Schedule, at, null, now, actor,
            why is null ? $"Cancelada por {actor}." : $"Cancelada por {actor}: {why}", null));
        AdvanceNext(at, actor, now);
        UpdatedAt = now;
        AddLog(null, actor, WorkItemLogKind.Status, $"Execução de {ScheduleTime.Format(at)} cancelada" + (why is null ? "" : $" ({why})") +
            (ScheduledAt is { } next ? $" — a próxima fica para {ScheduleTime.Format(next)}." : " — era a última; recorrência encerrada."), now);
        return at;
    }

    /// <summary>
    /// Encerra a recorrência: nada mais é marcado. Parado, o item fecha como um item comum (concluído se a última execução
    /// terminou; pendente se nunca rodou); rodando, termina a execução atual e fecha.
    /// </summary>
    public void StopRecurrence(string actor, string? reason, DateTimeOffset now)
    {
        if (!IsRecurring)
            throw new DomainException(RecurrenceUnit is null ? $"O item #{Number} não é recorrente." : $"A recorrência do item #{Number} já foi encerrada.");
        var why = Clean(reason, MaxReasonLength);
        EndRecurrence(actor, why ?? $"encerrada por {actor}", now);
        if (Status == WorkItemStatus.Recurring)
            Recalculate(actor, now, failedUndo: false);
        UpdatedAt = now;
    }

    /// <summary>A execução recorrente não chegou à fila: falha no histórico (a próxima ocorrência segue marcada).</summary>
    public void AbortRun(string why, string actor, DateTimeOffset now)
    {
        if (!RunOpen) return;
        var text = $"Não começou: {why}";
        if (Status != WorkItemStatus.Failed) SetStatusCore(WorkItemStatus.Failed, actor, text, now);
        SettleRun(actor, text, now);
        UpdatedAt = now;
    }

    private void EndRecurrence(string actor, string why, DateTimeOffset now)
    {
        RecurrenceEndedAt = now;
        RecurrenceEndedBy = Clean(actor, 200);
        ScheduledAt = null;
        Parked = false;
        AddLog(null, actor, WorkItemLogKind.Status, $"Recorrência encerrada ({why}) depois de {RecurrenceRunCount} execução(ões).", now);
    }

    /// <summary>Marca a próxima ocorrência depois de <paramref name="from"/> — ou encerra, se acabou.</summary>
    private void AdvanceNext(DateTimeOffset from, string actor, DateTimeOffset now)
    {
        if (Recurrence is not { } rule || RecurrenceAnchor is not { } anchor) return;
        var next = rule.NextAfter(anchor, from);
        // Atrasou muito (executor desligado): não recupera as perdidas — segue da próxima depois de agora.
        if (next <= now) next = rule.NextAfter(anchor, now);
        if (rule.Ended(next, RecurrenceRunCount))
        {
            EndRecurrence(actor, rule.MaxRuns is { } m && RecurrenceRunCount >= m ? $"{m} execuções combinadas" : "chegou a data final", now);
            return;
        }
        ScheduledAt = next;
    }

    /// <summary>O status mudou: a execução em andamento terminou (concluída, com falha, cancelada)? Vira linha no histórico.</summary>
    private void SettleRun(string actor, string? text, DateTimeOffset now)
    {
        if (!RunOpen) return;
        var outcome = Status switch
        {
            WorkItemStatus.Recurring or WorkItemStatus.Completed => WorkItemRunStatus.Completed,
            WorkItemStatus.Failed => WorkItemRunStatus.Failed,
            WorkItemStatus.Cancelled or WorkItemStatus.Reverted or WorkItemStatus.Reverting => WorkItemRunStatus.Cancelled,
            _ => null,
        };
        if (outcome is null) return;
        var tasks = OrderedTasks.Select(t => new WorkItemRunTask
        {
            Number = t.Number, Title = t.Title, Kind = t.Kind, Status = t.Status, Result = t.Result,
        }).ToList();
        var summary = text ?? outcome switch
        {
            WorkItemRunStatus.Completed => $"{tasks.Count(t => WorkTaskStatus.IsDone(t.Status))} de {tasks.Count} sub-tarefa(s) concluída(s).",
            WorkItemRunStatus.Failed => tasks.FirstOrDefault(t => t.Status == WorkTaskStatus.Failed) is { } f
                ? $"Falhou em #{f.Number} {f.Title}" + (string.IsNullOrWhiteSpace(f.Result) ? "." : $": {Short(f.Result!, 400)}")
                : "A execução terminou sem concluir as sub-tarefas.",
            _ => CancelReason is { } r ? $"Cancelada: {r}" : "Cancelada.",
        };
        Runs.Add(new WorkItemRun(Id, RecurrenceRunCount, outcome, RunTrigger ?? WorkItemRunTrigger.Schedule, RunScheduledFor,
            RunStartedAt, now, RunActor ?? actor, summary, tasks));
        RunStartedAt = null;
        RunScheduledFor = null;
        RunTrigger = null;
        RunActor = null;
    }

    /// <summary>Recorrente parado entre execuções: o concluído/pendente do cálculo vira "recorrente".</summary>
    private string RecurringStatus(string status) =>
        IsRecurring && !RunOpen && status is WorkItemStatus.Completed or WorkItemStatus.Pending ? WorkItemStatus.Recurring
        : IsRecurring && RunOpen && status == WorkItemStatus.Completed ? WorkItemStatus.Recurring
        : status;
}
