using System.Text.Json;

namespace solvace.executionplans.domain.Entities;

/// <summary>0114: como terminou uma execução de item recorrente.</summary>
public static class WorkItemRunStatus
{
    public const string Completed = "completed";
    public const string Failed = "failed";
    /// <summary>A ocorrência não rodou: a anterior ainda não tinha terminado, ou não deu para pôr na fila.</summary>
    public const string Skipped = "skipped";
    /// <summary>Uma pessoa cancelou esta execução (pulou a próxima) ou o item.</summary>
    public const string Cancelled = "cancelled";
}

/// <summary>0114: de onde veio a execução.</summary>
public static class WorkItemRunTrigger
{
    /// <summary>No horário da recorrência.</summary>
    public const string Schedule = "schedule";
    /// <summary>Alguém pediu "executar agora".</summary>
    public const string Manual = "manual";
}

/// <summary>0114: o que cada sub-tarefa fez numa execução (fotografia do fim da execução).</summary>
public sealed class WorkItemRunTask
{
    public long Number { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? Result { get; set; }
}

/// <summary>
/// 0114: histórico de execuções do item recorrente — uma linha por execução já terminada (ou ocorrência pulada/cancelada).
/// A execução em andamento fica no próprio item (<see cref="WorkItem.RunStartedAt"/>…) e vira linha ao terminar; a
/// próxima é o <see cref="WorkItem.ScheduledAt"/>. Só inserido (nunca atualizado) — o item não carrega o histórico.
/// </summary>
public class WorkItemRun
{
    public const int MaxSummaryLength = 2_000;
    public const int MaxTaskResultLength = 600;
    public const int MaxActorLength = 200;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public long Id { get; private set; }
    public Guid WorkItemId { get; private set; }
    /// <summary>Número da execução no item (1, 2, 3...); ocorrência pulada/cancelada leva 0.</summary>
    public int Sequence { get; private set; }
    public string Status { get; private set; } = WorkItemRunStatus.Completed;
    public string Trigger { get; private set; } = WorkItemRunTrigger.Schedule;
    /// <summary>Horário previsto da ocorrência (null = executar agora).</summary>
    public DateTimeOffset? ScheduledFor { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset FinishedAt { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public string? Summary { get; private set; }
    /// <summary>JSON de <see cref="WorkItemRunTask"/>.</summary>
    public string TasksJson { get; private set; } = "[]";

    protected WorkItemRun() { }

    public WorkItemRun(Guid workItemId, int sequence, string status, string trigger, DateTimeOffset? scheduledFor,
        DateTimeOffset? startedAt, DateTimeOffset finishedAt, string actor, string? summary, IEnumerable<WorkItemRunTask>? tasks)
    {
        WorkItemId = workItemId;
        Sequence = sequence;
        Status = status;
        Trigger = trigger;
        ScheduledFor = scheduledFor;
        StartedAt = startedAt;
        FinishedAt = finishedAt;
        Actor = WorkItem.Clean(actor, MaxActorLength) ?? "Sistema";
        Summary = WorkItem.Clean(summary, MaxSummaryLength);
        var list = (tasks ?? []).Select(t => new WorkItemRunTask
        {
            Number = t.Number, Title = t.Title, Kind = t.Kind, Status = t.Status,
            Result = WorkItem.Clean(t.Result, MaxTaskResultLength),
        }).ToList();
        TasksJson = JsonSerializer.Serialize(list, JsonOptions);
    }

    public IReadOnlyList<WorkItemRunTask> Tasks
    {
        get
        {
            try { return JsonSerializer.Deserialize<List<WorkItemRunTask>>(TasksJson, JsonOptions) ?? []; }
            catch (JsonException) { return []; }
        }
    }
}
