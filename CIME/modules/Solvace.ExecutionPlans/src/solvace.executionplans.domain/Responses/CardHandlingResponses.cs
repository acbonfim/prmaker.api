using System.Globalization;
using System.Text;
using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.domain.Responses;

/// <summary>
/// 0117 (card 79155): o tratamento do card como um todo — planos (se houver), TODOS os itens de trabalho, a situação atual e
/// o que falta para fechar no DevOps. É o contexto dos textos do fechamento (texto do PRMake, RCA, resumo PT/EN), da
/// <c>gerar-prmake</c> e do especialista, com ou sem a análise do botão.
/// </summary>
public class CardHandlingResponse
{
    public string CardNumber { get; set; } = string.Empty;
    /// <summary>O card está em tratamento no PRMake (plano ou item de tratamento).</summary>
    public bool Handled { get; set; }
    /// <summary>Tratamento sem plano registrado (quem começou, quando, de onde).</summary>
    public bool Started { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public string? StartedBy { get; set; }
    public string? Origin { get; set; }
    public string? Note { get; set; }

    public bool HasPlan { get; set; }
    public List<CardHandlingPlan> Plans { get; set; } = [];
    /// <summary>Itens que fazem a solução fora de plano (<see cref="CardHandlingRules.IsHandlingItem"/>).</summary>
    public int HandlingItems { get; set; }
    public int HandlingItemsDone { get; set; }
    /// <summary>Há item de tratamento e todos terminaram.</summary>
    public bool AllDone { get; set; }
    /// <summary>Já existe item de fechamento que não foi descartado.</summary>
    public bool HasClosingItem { get; set; }
    public List<WorkItemResponse> Items { get; set; } = [];

    public CardSituationResponse Situation { get; set; } = new();
    public string? CardType { get; set; }
    public string? CardState { get; set; }
    /// <summary>O que falta no DevOps para fechar (root cause, classificação, Bug Type, Remaining zerado); null = não lido.</summary>
    public List<string>? ClosingMissing { get; set; }

    /// <summary>Tudo em markdown — o contexto para gerar os textos.</summary>
    public string Markdown { get; set; } = string.Empty;
}

public class CardHandlingPlan
{
    public Guid Id { get; set; }
    public string Phase { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int StepsCompleted { get; set; }
    public int StepsTotal { get; set; }
}

public static class CardHandlingText
{
    private const int MaxDescription = 1_500;
    private const int MaxResult = 700;

    public static string Build(CardHandlingResponse h)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Tratamento do card {h.CardNumber}").AppendLine();
        if (h.CardType is not null || h.CardState is not null)
            sb.AppendLine($"Card: {h.CardType ?? "?"} · estado {h.CardState ?? "?"}.");
        if (h.Started)
            sb.AppendLine($"Tratamento sem a análise do botão, começado por {h.StartedBy} em {Short(h.StartedAt)}" +
                          (h.Origin == CardHandlingOrigin.Item ? " (com o primeiro item de tratamento)." : "."));
        if (!string.IsNullOrWhiteSpace(h.Note))
            sb.AppendLine().AppendLine("**Contexto de quem começou**").AppendLine(h.Note.Trim());

        if (h.Plans.Count > 0)
        {
            sb.AppendLine().AppendLine("## Planos");
            foreach (var p in h.Plans)
                sb.AppendLine($"- {p.Phase}: {p.Title} — {p.Status} ({p.StepsCompleted}/{p.StepsTotal} etapas)");
        }

        sb.AppendLine().AppendLine($"## Itens de trabalho ({h.Items.Count})");
        if (h.Items.Count == 0)
            sb.AppendLine("Nenhum.");
        foreach (var item in h.Items.OrderBy(i => i.Number))
        {
            var handling = CardHandlingRules.IsHandlingItem(item.Type, item.Status, item.PlanId);
            sb.AppendLine().AppendLine($"### #{item.Number} {item.Title}");
            sb.AppendLine($"Tipo {item.Type} · {item.Status} ({item.Progress.Done}/{item.Progress.Total}) · {Origin(item.Origin)}" +
                          (item.PlanId is null ? "" : $" · do plano ({item.PlanPhase})") +
                          (handling ? " · **faz parte da solução**" : "") +
                          (item.CancelReason is null ? "" : $" · cancelado: {item.CancelReason}"));
            if (!string.IsNullOrWhiteSpace(item.Description))
                sb.AppendLine().AppendLine(Cut(item.Description.Trim(), MaxDescription));
            foreach (var link in item.Links.Where(l => l.Kind is WorkItemLinkKind.PullRequest or WorkItemLinkKind.Branch or WorkItemLinkKind.Document))
                sb.AppendLine($"- {link.Kind}: [{link.Title ?? link.Url}]({link.Url})");
            foreach (var t in item.Tasks.OrderBy(t => t.Order))
            {
                var who = t.Executor == ExecutionExecutor.User ? " (pessoa)" : "";
                sb.AppendLine($"- #{t.Number} `{t.Kind}` {t.Title}{who} — {t.Status}");
                foreach (var l in t.Links)
                    sb.AppendLine($"  - {l.Kind}: [{l.Title ?? l.Url}]({l.Url}){(l.Status is null ? "" : $" ({l.Status})")}");
                if (!string.IsNullOrWhiteSpace(t.Result))
                    sb.AppendLine($"  - resultado: {Cut(t.Result.Trim().Replace("\n", "\n    "), MaxResult)}");
            }
        }

        sb.AppendLine().AppendLine("## Situação atual").AppendLine(h.Situation.Markdown);
        if (h.ClosingMissing is { } missing)
            sb.AppendLine().AppendLine("## Fechamento no DevOps")
                .AppendLine(missing.Count == 0 ? "Nada pendente (root cause, classificação, Bug Type e Remaining ok)." : $"Falta: {string.Join(", ", missing)}.");
        return sb.ToString().TrimEnd();
    }

    private static string Origin(string origin) => origin switch
    {
        WorkItemOrigin.Specialist => "criado pelo especialista",
        WorkItemOrigin.Analysis => "da análise",
        WorkItemOrigin.Correction => "do plano de correção",
        WorkItemOrigin.Template => "de uma ferramenta",
        _ => "criado pela pessoa",
    };

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private static string Short(DateTimeOffset? at) => at is { } a
        ? TimeZoneInfo.ConvertTime(a, CardSituation.Brasilia).ToString("dd/MM/yyyy 'às' HH:mm", CultureInfo.InvariantCulture)
        : "?";
}
