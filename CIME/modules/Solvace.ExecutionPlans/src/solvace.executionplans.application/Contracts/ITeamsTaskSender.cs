using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.application.Contracts;

/// <summary>
/// 0122: envio da sub-tarefa <c>teams-message</c> pelo servidor e a regra do pedido de aprovação automático — implementado no
/// host (grupos, modelos e PRs ficam no schema <c>prform</c>). Erro que a pessoa resolve (grupo inativo, URL vencida, PR em
/// rascunho) → <see cref="DomainException"/> com o texto para a tela.
/// </summary>
public interface ITeamsTaskSender
{
    Task<WorkItemTeamsApprovalRule.Settings> GetApprovalRuleAsync(CancellationToken ct);

    Task<TeamsTaskSendResult> SendAsync(TeamsTaskSendRequest request, CancellationToken ct);
}

/// <param name="Params">Params da sub-tarefa (<c>group</c>, <c>template</c>, <c>title</c>, <c>message</c>...).</param>
/// <param name="Approval">Pedido de aprovação de PR (modelo do sistema) — usa <paramref name="Prs"/>.</param>
/// <param name="Prs">PRs abertos pela sub-tarefa do PR anterior (vazio = nenhum).</param>
public sealed record TeamsTaskSendRequest(
    string CardNumber,
    long ItemNumber,
    string ItemTitle,
    long TaskNumber,
    string TaskTitle,
    IReadOnlyDictionary<string, string> Params,
    bool Approval,
    IReadOnlyList<TeamsTaskPr> Prs,
    Guid? ActorId,
    string ActorName);

public sealed record TeamsTaskPr(string? Repository, int? Number, string? Url);

/// <param name="Summary">Resultado da sub-tarefa (pt-BR, para a tela).</param>
public sealed record TeamsTaskSendResult(int GroupId, string GroupName, string Summary, IReadOnlyList<TeamsTaskPr> Prs);

/// <summary>0122: sub-tarefa aberta que usa um grupo do Teams (bloqueia remover o grupo).</summary>
public sealed record TeamsGroupUsage(string CardNumber, long ItemNumber, long TaskNumber, string Title, string Status,
    DateTimeOffset? ScheduledAt, bool Recurring);
