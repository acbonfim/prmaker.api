namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0117 (card 79155): o card está em tratamento no PRMake sem plano — a pessoa trouxe a análise pronta e seguiu por itens de
/// trabalho (ex.: paliativo no banco com chamado + correção pontual de código). Guarda o que o plano guardaria para o card:
/// quem começou, a escolha de publicar a situação neste card e o comentário da situação na discussion do DevOps. Um por card.
/// </summary>
public class CardHandling
{
    public const int MaxNoteLength = 2_000;
    public const int MaxPostedTextLength = 20_000;

    public string CardNumber { get; private set; } = string.Empty;
    public DateTimeOffset StartedAt { get; private set; }
    public Guid? StartedByUserId { get; private set; }
    public string StartedBy { get; private set; } = string.Empty;
    /// <summary><see cref="CardHandlingOrigin"/>.</summary>
    public string Origin { get; private set; } = CardHandlingOrigin.Item;
    /// <summary>O que a pessoa contou ao começar (ex.: "análise feita fora; paliativo no banco + correção pontual").</summary>
    public string? Note { get; private set; }

    /// <summary>Publicar sozinho a situação neste card (null = preferência de quem começou / padrão global).</summary>
    public bool? SituationAutoPost { get; private set; }
    public int? SituationCommentId { get; private set; }
    public string? SituationPostedText { get; private set; }
    public DateTimeOffset? SituationPostedAt { get; private set; }
    public string? SituationPostedBy { get; private set; }

    /// <summary>As sugestões do começo (estimativa inicial, publicar a situação) já foram avaliadas.</summary>
    public DateTimeOffset? SuggestedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    protected CardHandling() { }

    public CardHandling(string cardNumber, string origin, Guid? userId, string by, string? note, DateTimeOffset now)
    {
        CardNumber = cardNumber.Trim();
        if (CardNumber.Length is 0 or > 100)
            throw new DomainException("Informe o número do card.");
        Origin = CardHandlingOrigin.All.Contains(origin) ? origin : CardHandlingOrigin.Item;
        StartedByUserId = userId;
        StartedBy = Cut(string.IsNullOrWhiteSpace(by) ? "PRMake" : by.Trim(), 200);
        Note = string.IsNullOrWhiteSpace(note) ? null : Cut(note.Trim(), MaxNoteLength);
        StartedAt = UpdatedAt = now;
    }

    /// <summary>Começo pedido de novo (pela tela/especialista) num card que já estava em tratamento: só acrescenta o contexto.</summary>
    public void AddNote(string? note, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(note)) return;
        var text = note.Trim();
        Note = Cut(Note is null ? text : $"{Note}\n\n{text}", MaxNoteLength);
        UpdatedAt = now;
    }

    public void SetSituationAutoPost(bool? autoPost, DateTimeOffset now)
    {
        SituationAutoPost = autoPost;
        UpdatedAt = now;
    }

    public void SetSituationPosted(int commentId, string markdown, string by, DateTimeOffset at)
    {
        SituationCommentId = commentId;
        SituationPostedText = Cut(markdown, MaxPostedTextLength);
        SituationPostedBy = Cut(by, 200);
        SituationPostedAt = at;
        UpdatedAt = at;
    }

    public void MarkSuggested(DateTimeOffset now)
    {
        SuggestedAt = now;
        UpdatedAt = now;
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];
}

public static class CardHandlingOrigin
{
    /// <summary>Nasceu sozinho com o 1º item de tratamento do card.</summary>
    public const string Item = "item";
    /// <summary>A pessoa (tela) ou o especialista começou o tratamento sem a análise do botão.</summary>
    public const string Manual = "manual";
    /// <summary>Card que já tinha itens de tratamento antes da 0117 (registrado na 1ª leitura).</summary>
    public const string Legacy = "legacy";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Item, Manual, Legacy };
}

/// <summary>
/// 0117: o que conta como tratamento do card sem plano. Item de tratamento faz a solução (correção, implementação, ajuste,
/// dados, chamado, PR, fechamento); investigação, texto, revisão, validação e reprodução não. Espelho de plano é do plano.
/// A mesma regra está no front (<c>isHandlingItem</c>).
/// </summary>
public static class CardHandlingRules
{
    public static readonly IReadOnlySet<string> HandlingTypes = new HashSet<string>
    {
        WorkItemType.Fix, WorkItemType.Implementation, WorkItemType.Adjustment, WorkItemType.Data, WorkItemType.Ticket,
        WorkItemType.PullRequest, WorkItemType.Closing, WorkItemType.Bug, WorkItemType.UserStory,
    };

    private static readonly IReadOnlySet<string> Discarded = new HashSet<string>
    {
        WorkItemStatus.Failed, WorkItemStatus.Cancelled, WorkItemStatus.Reverting, WorkItemStatus.Reverted,
    };

    /// <summary>Item que trata o card fora de um plano.</summary>
    public static bool IsHandlingItem(string type, string status, Guid? planId) =>
        planId is null && HandlingTypes.Contains(type) && !Discarded.Contains(status);

    /// <summary>Item de tratamento que já terminou (concluído) — os descartados nem contam.</summary>
    public static bool IsDone(string status) => status == WorkItemStatus.Completed;

    /// <summary>Card do DevOps (número) — épico (E123) e a conversa do PRMake não têm tratamento.</summary>
    public static bool IsDevOpsCard(string card) => card.Length is > 0 and <= 12 && card.All(char.IsDigit);
}
