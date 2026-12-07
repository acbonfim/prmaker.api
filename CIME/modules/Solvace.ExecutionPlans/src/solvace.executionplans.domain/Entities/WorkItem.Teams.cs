namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0122: sub-tarefas executadas pelo servidor (<see cref="WorkTaskKind.IsServerRun"/>, hoje a mensagem no Teams). Chega a vez
/// dela quando todas as anteriores na ordem já saíram da fila (feitas, puladas, canceladas) e nada a pausa — o servidor envia
/// e conclui (ou marca a falha, com "Tentar de novo").
/// </summary>
public partial class WorkItem
{
    /// <summary>
    /// Sub-tarefa do servidor que já pode rodar (null = nenhuma): pendente/em andamento, sem pausa e
    /// <list type="bullet">
    /// <item>pedido de aprovação do PR: a sub-tarefa do PR dela já começou (em andamento, aguardando o merge ou terminada) — a
    /// etapa de PR do plano só conclui no merge e pode seguir "em andamento" com o PR já aberto, e o pedido vai assim que o PR
    /// abre (sem PR registrado ainda, a aplicação espera);</item>
    /// <item>as demais: todas as anteriores na ordem já saíram da fila.</item>
    /// </list>
    /// </summary>
    public WorkItemTask? DueServerTask
    {
        get
        {
            if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting)
                return null;
            var ordered = OrderedTasks.ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var t = ordered[i];
                if (!WorkTaskKind.IsServerRun(t.Kind) || t.Status is not (WorkTaskStatus.Pending or WorkTaskStatus.Running)
                    || t.Held || HeldBlocker(t) is not null)
                    continue;
                if (IsTeamsApproval(t) && PullRequestTaskFor(t) is { } pr)
                {
                    if (pr.Status is WorkTaskStatus.Running or WorkTaskStatus.Waiting || IsSettled(pr)) return t;
                    continue;
                }
                if (ordered.Take(i).All(IsSettled)) return t;
            }
            return null;
        }
    }

    /// <summary>Só sobraram sub-tarefas do servidor por fazer (o executor não teria o que fazer).</summary>
    public bool OnlyServerTasksLeft
    {
        get
        {
            var open = Tasks.Where(t => !IsSettled(t)).ToList();
            return open.Count > 0 && open.All(t => WorkTaskKind.IsServerRun(t.Kind));
        }
    }

    /// <summary>Pedido de aprovação no Teams (modelo <c>pr-approval</c>, ou a etapa automática do plano).</summary>
    public static bool IsTeamsApproval(WorkItemTask t) =>
        WorkItemTeamsApprovalRule.IsApproval(t.Kind, t.Params)
        || WorkTaskKind.IsServerRun(t.Kind) && t.StepKey is { } k && k.StartsWith(WorkItemTeamsApprovalRule.StepKeyPrefix, StringComparison.Ordinal);

    /// <summary>A sub-tarefa de PR anterior a <paramref name="task"/> (a do param <c>pr</c> = <c>#n</c>, senão a mais próxima antes dela).</summary>
    public WorkItemTask? PullRequestTaskFor(WorkItemTask task)
    {
        if (task.Params.TryGetValue("pr", out var pr) && long.TryParse(pr?.Trim().TrimStart('#'), out var n)
            && Tasks.FirstOrDefault(t => t.Number == n) is { } explicitTask)
            return explicitTask;
        return OrderedTasks.TakeWhile(t => !ReferenceEquals(t, task)).LastOrDefault(t => WorkItemTeamsApprovalRule.IsPr(t.Kind));
    }

    /// <summary>
    /// Troca grupo/modelo/título/texto da mensagem do Teams (vale também no espelho do plano: o plano não guarda params). Só
    /// sub-tarefa ainda não enviada: pendente, pausada/agendada, aguardando ou com falha.
    /// </summary>
    public WorkItemTask SetTeamsParams(long taskNumber, IReadOnlyDictionary<string, string?> changes, string actor, DateTimeOffset now)
    {
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting)
            throw new DomainException($"O item #{Number} está {Status} — a mensagem não muda mais.");
        var task = FindTask(taskNumber);
        if (!WorkTaskKind.IsServerRun(task.Kind))
            throw new DomainException($"A sub-tarefa #{taskNumber} não é de mensagem no Teams.");
        if (task.Status is not (WorkTaskStatus.Pending or WorkTaskStatus.Waiting or WorkTaskStatus.Failed))
            throw new DomainException($"A sub-tarefa #{taskNumber} está {task.Status} — só dá para trocar antes do envio (ou depois de uma falha).");
        var values = task.Params;
        foreach (var (key, value) in changes)
        {
            if (string.IsNullOrWhiteSpace(value)) values.Remove(key);
            else values[key] = value.Trim();
        }
        task.ReplaceParams(values, now);
        UpdatedAt = now;
        var group = values.TryGetValue("groupName", out var g) ? g : values.GetValueOrDefault("group");
        AddLog(task.Number, actor, WorkItemLogKind.Updated, $"#{task.Number} {task.Title}: mensagem do Teams ajustada{(string.IsNullOrWhiteSpace(group) ? "" : $" (grupo {group})")}.", now);
        return task;
    }
}
