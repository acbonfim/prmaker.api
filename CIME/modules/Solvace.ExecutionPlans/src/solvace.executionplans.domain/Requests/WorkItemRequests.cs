using System.Text.Json;
using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.domain.Requests;

/// <summary>0085: sub-tarefa ao criar/editar um item. <see cref="Number"/> (só na edição) mantém a sub-tarefa existente.</summary>
public class WorkTaskInput
{
    public long? Number { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Kind { get; set; }
    /// <summary>claude | user (padrão claude).</summary>
    public string? Executor { get; set; }
    public Dictionary<string, string>? Params { get; set; }
    /// <summary>Etapa do plano que a sub-tarefa espelha (itens gerados do plano).</summary>
    public string? StepKey { get; set; }
    /// <summary>Card 78680: números (#n) das sub-tarefas do item que precisam terminar antes desta (item avulso).</summary>
    public List<long>? DependsOn { get; set; }
    /// <summary>
    /// 0103: já nasce agendada — pausada até este horário (ISO-8601; sem fuso = Brasília; ou relativo <c>+2h30m</c>). As
    /// independentes seguem; esta e as que dependem dela esperam o horário.
    /// </summary>
    public string? ScheduledAt { get; set; }
}

/// <summary>0085: <c>POST WorkItems/card/{card}</c>.</summary>
public class CreateWorkItemRequest
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    /// <summary>Tipo do item (WorkItemTypes: task, pull-request, review, fix...; padrão: o do modelo ou task). bug/user-story → fix/implementation.</summary>
    public string? Type { get; set; }
    public string? TemplateKey { get; set; }
    public List<WorkTaskInput> Tasks { get; set; } = [];
    /// <summary>Cria mesmo com outro item igual (mesmo fingerprint) no card — exige <see cref="DuplicateReason"/>.</summary>
    public bool AllowDuplicate { get; set; }
    public string? DuplicateReason { get; set; }
    /// <summary>MCP: fase do plano que criou (analysis|correction) — define a origem quando não é o especialista.</summary>
    public string? PlanPhase { get; set; }
    /// <summary>Plano ao qual o item fica ligado (opcional).</summary>
    public Guid? PlanId { get; set; }
    /// <summary>0103: item agendado — o PRMake executa sozinho neste horário (ISO-8601; sem fuso = Brasília; ou <c>+2h30m</c>).</summary>
    public string? ScheduledAt { get; set; }
    /// <summary>0103: item em espera sem data (opcional) — só roda quando alguém executar ou agendar.</summary>
    public bool Parked { get; set; }
    /// <summary>
    /// 0114: item recorrente — repete na regra a partir da primeira execução (<see cref="ScheduledAt"/>; sem ela, daqui a um
    /// intervalo). Só item avulso.
    /// </summary>
    public WorkRecurrenceInput? Recurrence { get; set; }
}

/// <summary>0114: regra de recorrência como chega da tela/MCP.</summary>
public class WorkRecurrenceInput
{
    /// <summary>minute | hour | day | week | month.</summary>
    public string? Unit { get; set; }
    /// <summary>A cada quantos (padrão 1).</summary>
    public int? Every { get; set; }
    /// <summary>Semana: dias (mon, tue, wed, thu, fri, sat, sun).</summary>
    public List<string>? Days { get; set; }
    /// <summary>Não roda depois disto (ISO-8601; sem fuso = Brasília).</summary>
    public string? Until { get; set; }
    /// <summary>Encerra depois de tantas execuções.</summary>
    public int? MaxRuns { get; set; }
}

/// <summary>0114: <c>POST WorkItems/{number}/recurrence</c>.</summary>
public class WorkItemRecurrenceRequest
{
    /// <summary>skip-next (cancela só a próxima execução) | stop (encerra a recorrência) | set (combina/troca a regra).</summary>
    public string? Action { get; set; }
    /// <summary>set: a regra.</summary>
    public WorkRecurrenceInput? Recurrence { get; set; }
    /// <summary>set: primeira execução (ISO-8601; sem fuso = Brasília; ou +2h). Sem ela, daqui a um intervalo.</summary>
    public string? FirstAt { get; set; }
    public string? Reason { get; set; }
}

public static class WorkRecurrenceAction
{
    public const string Set = "set";
    public const string SkipNext = "skip-next";
    public const string Stop = "stop";
    public static readonly IReadOnlySet<string> All = new HashSet<string> { Set, SkipNext, Stop };
}

/// <summary>0103: <c>POST WorkItems/{number}/schedule</c> — agenda, deixa em espera sem data ou tira o agendamento do item.</summary>
public class WorkItemScheduleRequest
{
    /// <summary>set (agendar para <see cref="At"/>) | park (em espera, sem data) | clear (tira; fica pendente, roda ao executar).</summary>
    public string? Action { get; set; }
    /// <summary>set: ISO-8601 (sem fuso = Brasília) ou relativo (<c>+2h30m</c>).</summary>
    public string? At { get; set; }
}

public static class WorkScheduleAction
{
    public const string Set = "set";
    public const string Park = "park";
    public const string Clear = "clear";
    /// <summary>MCP: tira o agendamento e executa agora.</summary>
    public const string RunNow = "run-now";
    public static readonly IReadOnlySet<string> All = new HashSet<string> { Set, Park, Clear, RunNow };
}

/// <summary><c>POST WorkItems/{number}/execute</c>.</summary>
public class ExecuteWorkItemRequest
{
    /// <summary>0103: executar agora mesmo agendado/em espera (tira o agendamento).</summary>
    public bool RunNow { get; set; }
}

/// <summary>0094: <c>POST WorkItems/card/{card}/related</c> — adiciona um relatado à mão (número de item ou sub-tarefa).</summary>
public class AddRelatedRequest
{
    public long Number { get; set; }
}

/// <summary>0085: <c>PUT WorkItems/{number}</c> (só item pendente).</summary>
public class UpdateWorkItemRequest
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    /// <summary>null = mantém as sub-tarefas.</summary>
    public List<WorkTaskInput>? Tasks { get; set; }
}

/// <summary>0085: <c>POST WorkItems/tasks/{taskNumber}/{action}</c>.</summary>
public class WorkTaskActionRequest
{
    /// <summary>Resultado (markdown) — em fail, o motivo.</summary>
    public string? Result { get; set; }
    /// <summary>Saídas (objeto JSON livre: pr, branch, commit...).</summary>
    public JsonElement? Output { get; set; }
    /// <summary>Como desfazer o que a sub-tarefa fez (gravado ao concluir).</summary>
    public WorkTaskUndo? Undo { get; set; }
    /// <summary>Links a acrescentar ao item (PR aberto, branch criada...).</summary>
    public List<WorkItemLink>? Links { get; set; }
    /// <summary>
    /// 0113: skip/cancel de sub-tarefa espelho substituída por outra (<c>#n</c> da sub-tarefa ou chave da etapa) — quem
    /// dependia da pulada passa a depender da substituta.
    /// </summary>
    public string? ReplacedBy { get; set; }
}

/// <summary>"Já resolvi": <c>POST WorkItems/tasks/{taskNumber}/resolve</c>.</summary>
public class WorkTaskResolveRequest
{
    /// <summary>O que a pessoa fez (opcional) — vai para o resultado da sub-tarefa, o Claude lê ao retomar.</summary>
    public string? Note { get; set; }
}

/// <summary>Chamado na Bancada: <c>POST WorkItems/tasks/{taskNumber}/ticket</c>.</summary>
public class WorkTaskTicketRequest
{
    /// <summary>Link (ou número) do chamado.</summary>
    public string? Url { get; set; }
    public string? Title { get; set; }
}

/// <summary>Chamado na Bancada: <c>PUT WorkItems/tasks/{taskNumber}/ticket</c>.</summary>
public class WorkTaskTicketStatusRequest
{
    /// <summary>open | resolved | closed.</summary>
    public string? Status { get; set; }
    /// <summary>Link do plano (sub-tarefa espelho com mais de um chamado); vazio = o mais recente.</summary>
    public Guid? LinkId { get; set; }
}

/// <summary>0085: <c>POST WorkItems/{number}/cancel</c> e <c>POST ExecutionPlan/{id}/cancel</c>.</summary>
public class CancelWorkItemRequest
{
    public string? Reason { get; set; }
    public bool Undo { get; set; }
}

/// <summary><c>POST WorkItems/{number}/reopen</c> — reabre item avulso concluído/cancelado/com falha para refazer ou acrescentar.</summary>
public class ReopenWorkItemRequest
{
    /// <summary>Sub-tarefas que voltam a pendente para serem refeitas (vazio = só reabrir, para acrescentar sub-tarefa).</summary>
    public List<long>? Redo { get; set; }
    /// <summary>Motivo (vai para o item, para o resultado das sub-tarefas refeitas e para a Timeline).</summary>
    public string? Reason { get; set; }
    /// <summary>Já executar o item depois de reabrir.</summary>
    public bool Execute { get; set; }
}

/// <summary><c>POST WorkItems/{number}/tasks</c> — sub-tarefas a mais num item avulso aberto.</summary>
public class AddWorkTasksRequest
{
    public List<WorkTaskInput> Tasks { get; set; } = [];
    /// <summary>Número da sub-tarefa pendente antes da qual entram (vazio = no fim).</summary>
    public long? Before { get; set; }
    /// <summary>Card 78680: <c>first</c> = antes da primeira ainda não feita (vale quando não há <see cref="Before"/>).</summary>
    public string? Position { get; set; }
    /// <summary>Já executar o item depois de acrescentar.</summary>
    public bool Execute { get; set; }
}

/// <summary>
/// Card 78680: <c>POST WorkItems/tasks/{n}/control</c> — mexer numa sub-tarefa (avulsa ou espelho do plano): mudar a
/// ordem, pausar, continuar ou cancelar só ela, sem cancelar o item.
/// </summary>
public class WorkTaskControlRequest
{
    /// <summary>move | pause | resume | cancel | schedule (0103).</summary>
    public string? Action { get; set; }
    /// <summary>
    /// 0103, schedule: até quando fica pausada — no horário continua sozinha (ISO-8601; sem fuso = Brasília; ou relativo
    /// <c>+2h30m</c>). Numa agendada, <c>pause</c> tira a data (fica pausada) e <c>resume</c> executa agora.
    /// </summary>
    public string? At { get; set; }
    /// <summary>move: first | last | up | down | before.</summary>
    public string? Position { get; set; }
    /// <summary>move before: número da sub-tarefa ainda não feita antes da qual ela passa.</summary>
    public long? Before { get; set; }
    public string? Reason { get; set; }
    /// <summary>cancel com sub-tarefas que dependem dela: <c>cancel</c> (cancela junto) | <c>keep</c> (seguem sem ela).</summary>
    public string? Dependents { get; set; }
    /// <summary>
    /// 0113, cancel: a sub-tarefa foi substituída por outra (<c>#n</c> ou, no plano, a chave da etapa) — quem dependia dela
    /// passa a depender da substituta (dispensa <see cref="Dependents"/>).
    /// </summary>
    public string? ReplacedBy { get; set; }
    /// <summary>Retomar a execução depois (padrão: só se o item já tinha começado).</summary>
    public bool? Execute { get; set; }
}

public static class WorkTaskControl
{
    public const string Move = "move";
    public const string Pause = "pause";
    public const string Resume = "resume";
    public const string Cancel = "cancel";
    public const string Schedule = "schedule";
    public static readonly IReadOnlySet<string> All = new HashSet<string> { Move, Pause, Resume, Cancel, Schedule };

    public const string DependentsCancel = "cancel";
    public const string DependentsKeep = "keep";
}

/// <summary>0122: <c>PATCH WorkItems/tasks/{n}/teams</c> — grupo/modelo/texto da mensagem no Teams (null = mantém; "" = tira).</summary>
public class WorkTaskTeamsRequest
{
    /// <summary>Id do grupo do Teams.</summary>
    public string? Group { get; set; }
    public string? GroupName { get; set; }
    /// <summary>Id do modelo, <c>pr-approval</c> ou "" (sem modelo).</summary>
    public string? Template { get; set; }
    public string? Title { get; set; }
    public string? Message { get; set; }
}
