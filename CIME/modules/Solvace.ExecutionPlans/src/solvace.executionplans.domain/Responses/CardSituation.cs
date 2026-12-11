using System.Globalization;
using System.Text;
using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.domain.Responses;

/// <summary>0075: tipos de "Situação atual" do card (o que está sendo aguardado).</summary>
public static class CardSituationKind
{
    public const string None = "none";
    public const string Ticket = "ticket";
    /// <summary>Etapa de chamado da pessoa sem chamado aberto (ainda não aberto, ou o anterior fechou sem resolução).</summary>
    public const string TicketToOpen = "ticket-open";
    public const string PullRequestReview = "pr-review";
    public const string QaValidation = "qa-validation";
    public const string Answer = "answer";
    public const string User = "user";
    /// <summary>
    /// Card 79738: nada espera ninguém, mas o próximo passo tem hora marcada (conferir depois do job, da esteira...) — a
    /// etapa/sub-tarefa agendada, não "Nada aguardando; sigo".
    /// </summary>
    public const string Scheduled = "scheduled";

    /// <summary>Tipos que viram entrada na Timeline quando o card entra/sai deles (pergunta e "aguardando você" já têm a sua).</summary>
    public static bool Milestone(string? kind) => kind is Ticket or TicketToOpen or PullRequestReview or QaValidation;

    /// <summary>
    /// A situação vira entrada na Timeline e resumo na discussion? Chamado, PR, QA e — na correção — etapa prevista no
    /// plano para quem trata o card (ex.: configurar no sistema). Trava interna ("liberar permissão", VPN) não.
    /// </summary>
    public static bool Milestone(CardSituationResponse r) => Milestone(r.Kind) || (r.Kind == User && r.PlannedTask);

    /// <summary>
    /// Publica na discussion do DevOps? Em chamado, PR ou QA sempre; fora deles só atualiza o comentário que já existe
    /// (para não ficar dizendo "aguardando" depois que a espera acabou).
    /// </summary>
    public static bool PostToDevOps(CardSituationResponse r, bool hasComment) => Milestone(r) || r.Kind == Scheduled || hasComment;

    public static string Title(string kind) => kind switch
    {
        Ticket => "Aguardando chamado",
        TicketToOpen => "Aguardando abrir chamado",
        PullRequestReview => "Aguardando aprovação e merge",
        QaValidation => "Validar em QA",
        Answer => "Aguardando resposta",
        User => "Aguardando você",
        Scheduled => "Agendado",
        _ => "Nada aguardando"
    };

    public static string Icon(string kind) => kind switch
    {
        Ticket or TicketToOpen => "🎫",
        PullRequestReview => "🔀",
        QaValidation => "🧪",
        Answer => "❓",
        User => "⚠️",
        Scheduled => "⏰",
        _ => "▶️"
    };
}

public class CardSituationPullRequest
{
    public string? Repository { get; set; }
    public int? Number { get; set; }
    public string Url { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? TargetBranch { get; set; }
    public string? Status { get; set; }
    public bool IsQa { get; set; }
    public string? Checks { get; set; }
    public int? Approvals { get; set; }
    public int? ChangesRequested { get; set; }
    public string? ReviewersPending { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
    public DateTimeOffset? MergedAt { get; set; }
}

public class CardSituationTicket
{
    public string Url { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? Status { get; set; }
    public string? StepTitle { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
    public string OpenedBy { get; set; } = string.Empty;
    public List<string> Files { get; set; } = [];
}

/// <summary>
/// 0075: "Situação atual" do card — em que pé está, o que é aguardado, desde quando, de quem e o que vem depois. Os
/// fatos saem do plano (sem IA); o <see cref="Handoff"/> é o contexto que a skill deixou ao entrar em espera.
/// </summary>
public class CardSituationResponse
{
    public string CardNumber { get; set; } = string.Empty;
    public string Kind { get; set; } = CardSituationKind.None;
    public string Title { get; set; } = CardSituationKind.Title(CardSituationKind.None);
    public string Icon { get; set; } = CardSituationKind.Icon(CardSituationKind.None);
    /// <summary>r5 (1.5): como chamar a entrega nos textos — "correção" (Bug) ou "implementação" (User Story).</summary>
    public string Delivery { get; set; } = "correção";
    public DateTimeOffset? Since { get; set; }
    /// <summary>Card 79738: horário do próximo passo agendado (a etapa/sub-tarefa principal quando o tipo é <c>scheduled</c>).</summary>
    public DateTimeOffset? ScheduledAt { get; set; }
    /// <summary>Card 79738: o que está agendado, em ordem de horário ("08/12 às 10:00 — Conferir a geração").</summary>
    public List<string> Scheduled { get; set; } = [];
    /// <summary>Outras esperas ao mesmo tempo (ex.: chamado e PR), além da principal.</summary>
    public List<string> AlsoWaiting { get; set; } = [];

    public Guid? PlanId { get; set; }
    public string? Phase { get; set; }
    public string? PlanTitle { get; set; }
    public string? PlanStatus { get; set; }
    public string? StepKey { get; set; }
    public string? StepTitle { get; set; }
    /// <summary>Arquivos da etapa principal (no chamado a abrir: o texto do chamado e o script).</summary>
    public List<string> StepFiles { get; set; } = [];

    public List<string> Done { get; set; } = [];
    public List<CardSituationPullRequest> PullRequests { get; set; } = [];
    public List<CardSituationTicket> Tickets { get; set; } = [];
    public List<string> Questions { get; set; } = [];
    public List<string> UserSteps { get; set; } = [];
    /// <summary>
    /// As mesmas etapas para o resumo publicado: o título e, só quando cabe na discussion (<see cref="PublicVoice"/>), o motivo
    /// da espera — o motivo costuma ser instrução da tela do PRMake ("clique em Já resolvi").
    /// </summary>
    public List<string> UserStepsPublic { get; set; } = [];
    /// <summary>Motivo da espera da etapa principal quando cabe na discussion (<see cref="PublicVoice"/>); senão null.</summary>
    public string? StepNote { get; set; }
    /// <summary>Correção esperando uma etapa prevista no plano para quem trata o card (não uma trava da skill).</summary>
    public bool PlannedTask { get; set; }

    public DateTimeOffset? DevTestInQaAt { get; set; }
    public string? DevTestInQaError { get; set; }
    /// <summary>Roteiro de validação em QA: o checkpoint de <c>impacto-na-base</c> (o que mais usa os pontos alterados).</summary>
    public string? QaChecklist { get; set; }

    public string? DevOpsState { get; set; }
    public string? DevOpsColumn { get; set; }

    public string? Handoff { get; set; }
    public DateTimeOffset? HandoffAt { get; set; }
    public string? HandoffBy { get; set; }

    public string? Next { get; set; }

    /// <summary>
    /// Card 79047: o caminho até aqui quando a entrega voltou para ajuste — a 1ª rodada de PRs mesclada e publicada, os
    /// ajustes pedidos depois (validação em QA, review) e os PRs novos. Vazio com uma rodada só (o resto já conta a história).
    /// </summary>
    public List<string> History { get; set; } = [];
    /// <summary>Há mais de uma rodada de PRs (a entrega mesclada voltou com ajuste em PRs novos).</summary>
    public bool Rework { get; set; }

    /// <summary>0076: a publicação na discussion é automática para este card (preferência do dono do plano ou padrão global).</summary>
    public bool AutoPost { get; set; }
    /// <summary>0078: de onde vem o modo: card (escolhido para este card) | user (preferência do dono) | global.</summary>
    public string AutoPostSource { get; set; } = "global";
    /// <summary>0076: o último resumo publicado na discussion.</summary>
    public DateTimeOffset? PublishedAt { get; set; }
    public string? PublishedBy { get; set; }
    public string? PublishedMarkdown { get; set; }
    /// <summary>0076: há um resumo diferente do publicado, pronto para a discussion.</summary>
    public bool PublishPending { get; set; }

    /// <summary>Resumo pronto para copiar/handover/Timeline.</summary>
    public string Markdown { get; set; } = string.Empty;
}

public static class CardSituation
{
    private const int MaxChecklistLength = 2_000;
    /// <summary>
    /// Folga do contexto da passagem: gravado até 10 min antes da mudança de situação ainda vale (a skill pode gravá-lo logo
    /// antes de anexar o PR/chamado).
    /// </summary>
    private static readonly TimeSpan HandoffGrace = TimeSpan.FromMinutes(10);

    /// <param name="isQaBranch">A branch de destino é a de QA (config do PRMake)?</param>
    public static CardSituationResponse Build(ExecutionPlan? plan, IReadOnlyList<ExecutionLink> links, IReadOnlyList<ExecutionQuestion> questions,
        IReadOnlyList<ExecutionArtifact> artifacts, Func<string?, bool> isQaBranch, string cardNumber)
    {
        var r = new CardSituationResponse { CardNumber = cardNumber, Delivery = PlanTerms.Delivery(plan?.Kind) };
        if (plan is null)
            return Finish(r);

        r.PlanId = plan.Id;
        r.Phase = plan.Phase;
        r.PlanTitle = plan.Title;
        r.PlanStatus = plan.Status;
        r.Handoff = plan.Handoff;
        r.HandoffAt = plan.HandoffAt;
        r.HandoffBy = plan.HandoffBy;
        var now = DateTimeOffset.UtcNow;
        r.DevTestInQaAt = plan.DevTestInQaAt;
        r.PublishedAt = plan.SituationPostedAt;
        r.PublishedBy = plan.SituationPostedBy;
        r.PublishedMarkdown = plan.SituationPostedText;
        r.DevTestInQaError = plan.DevTestInQaAt is null ? plan.DevTestInQaError : null;
        r.Done = plan.Steps.Where(s => s.Status == ExecutionStatus.Completed).OrderBy(s => s.Order).Select(s => s.Title).ToList();

        var titles = plan.Steps.ToDictionary(s => s.Key, s => s.Title);
        r.PullRequests = links.Where(l => l.Kind == ExecutionLinkKind.PullRequest && l.Status != ExecutionLinkStatus.Closed)
            .OrderBy(l => l.CreatedAt)
            .Select(l => new CardSituationPullRequest
            {
                Repository = l.Repository, Number = l.PullRequestNumber, Url = l.Url, Title = l.DisplayName, TargetBranch = l.TargetBranch,
                Status = l.Status, IsQa = isQaBranch(l.TargetBranch), Checks = l.ChecksStatus, Approvals = l.Approvals,
                ChangesRequested = l.ChangesRequested, ReviewersPending = l.ReviewersPending, OpenedAt = l.CreatedAt,
                MergedAt = l.Status == ExecutionLinkStatus.Merged ? l.StatusChangedAt : null
            }).ToList();
        // 0113: chamado de etapa pulada/cancelada (substituída por outra) não é mais espera do card.
        var cancelledSteps = plan.Steps.Where(s => s.Status == ExecutionStatus.Cancelled).Select(s => s.Key).ToHashSet();
        r.Tickets = links.Where(l => l.Kind == ExecutionLinkKind.Ticket && l.Status == ExecutionLinkStatus.Open
                                     && !cancelledSteps.Contains(l.StepKey))
            .OrderBy(l => l.CreatedAt)
            .Select(l => new CardSituationTicket
            {
                Url = l.Url, Title = l.DisplayName, Status = l.Status, OpenedAt = l.CreatedAt, OpenedBy = l.CreatedBy,
                StepTitle = titles.GetValueOrDefault(l.StepKey),
                Files = artifacts.Where(a => a.NoteId is null && a.StepKey == l.StepKey).Select(a => a.Name).OrderBy(n => n).ToList()
            }).ToList();
        var open = questions.Where(q => q.Status == ExecutionQuestionStatus.Open).OrderBy(q => q.Order).ToList();
        r.Questions = open.Select(q => $"{q.Order}. {FirstLine(q.Text)}").ToList();

        BuildHistory(r, plan);

        if (plan.IsFinished || plan.Status == ExecutionStatus.Failed)
            return Finish(r);

        var pending = plan.StepsPendingForUser().ToList();
        var qaStep = plan.QaValidationStep;
        var qaMerged = r.PullRequests.Any(p => p.IsQa && p.Status == ExecutionLinkStatus.Merged);
        var waits = new List<(string Kind, DateTimeOffset? Since, ExecutionStep? Step)>();

        // Validação em QA na frente só quando nada antes dela falta (ex.: o chamado de dados ainda aberto vem primeiro).
        var qaWait = qaStep is not null && !ExecutionStatus.IsStepFinished(qaStep.Status) && (plan.DevTestInQaAt is not null || qaMerged || pending.Contains(qaStep))
            ? (CardSituationKind.QaValidation, plan.DevTestInQaAt ?? r.PullRequests.Where(p => p.IsQa).Max(p => p.MergedAt) ?? qaStep.UpdatedAt, (ExecutionStep?)qaStep)
            : ((string, DateTimeOffset?, ExecutionStep?)?)null;
        var qaReady = qaStep is not null && plan.EffectiveDependsOn(qaStep).All(k => plan.Steps.FirstOrDefault(s => s.Key == k) is not { } d || ExecutionStatus.IsStepFinished(d.Status));
        if (qaWait is { } first && qaReady)
            waits.Add(first);

        var ticketSteps = plan.Steps.Where(s => s.Kind == ExecutionStepKind.Ticket && !ExecutionStatus.IsStepFinished(s.Status)
                                                && links.Any(l => l.StepKey == s.Key && l.Kind == ExecutionLinkKind.Ticket && l.Status == ExecutionLinkStatus.Open)).ToList();
        if (ticketSteps.Count > 0)
            waits.Add((CardSituationKind.Ticket, r.Tickets.Min(t => (DateTimeOffset?)t.OpenedAt), ticketSteps[0]));

        // Chamado da pessoa ainda por abrir (na vez dela, sem chamado aberto): "Aguardando abrir chamado".
        var toOpen = pending.Where(s => s.Kind == ExecutionStepKind.Ticket && !ticketSteps.Contains(s)).ToList();
        if (toOpen.Count > 0)
            waits.Add((CardSituationKind.TicketToOpen, toOpen.Min(s => (DateTimeOffset?)s.UpdatedAt), toOpen[0]));

        // Card 80291: PR já concluído (aberto) com a espera do merge ainda não terminada também aguarda aprovação e merge.
        var prSteps = plan.Steps.Where(s => s.Kind == ExecutionStepKind.PullRequest
                                            && (!ExecutionStatus.IsStepFinished(s.Status)
                                                || PlanMergeWaitRule.MergeStepFor(plan, s.Key) is { } merge && !ExecutionStatus.IsStepFinished(merge.Status))
                                            && links.Any(l => l.StepKey == s.Key && l.Kind == ExecutionLinkKind.PullRequest && l.Status == ExecutionLinkStatus.Open)).ToList();
        if (prSteps.Count > 0)
            waits.Add((CardSituationKind.PullRequestReview,
                r.PullRequests.Where(p => p.Status == ExecutionLinkStatus.Open).Min(p => (DateTimeOffset?)p.OpenedAt), prSteps[0]));

        if (open.Count > 0)
            waits.Add((CardSituationKind.Answer, open.Min(q => q.CreatedAt), null));

        var userSteps = pending.Where(s => s != qaStep && !ticketSteps.Contains(s) && !toOpen.Contains(s)).ToList();
        r.UserSteps = userSteps.Select(s => s.Status == ExecutionStatus.Waiting && s.StatusReason is not null ? $"{s.Title}: {s.StatusReason}" : s.Title).ToList();
        r.UserStepsPublic = userSteps.Select(s => s.Status == ExecutionStatus.Waiting && s.StatusReason is not null && PublicVoice.IsClean(s.StatusReason)
            ? $"{s.Title}: {s.StatusReason}" : s.Title).ToList();
        if (userSteps.Count > 0)
        {
            // Etapa do usuário prevista no plano de correção (configurar, validar...) primeiro; trava da skill depois.
            var planned = plan.Phase == ExecutionPhase.Correction ? userSteps.FirstOrDefault(s => s.Executor == ExecutionExecutor.User) : null;
            waits.Add((CardSituationKind.User, userSteps.Min(s => (DateTimeOffset?)s.UpdatedAt), planned ?? userSteps[0]));
            r.PlannedTask = planned is not null && waits.Count == 1;
        }
        // Card 79738: agendada = pausada até o horário — sem ninguém para esperar, o próximo passo é ela (e não "sigo").
        var scheduled = plan.Steps.Where(s => s is { Held: true, ScheduledAt: not null } && !ExecutionStatus.IsStepFinished(s.Status))
            .OrderBy(s => s.ScheduledAt).ToList();
        r.Scheduled = scheduled.Select(s => $"{Short(s.ScheduledAt!.Value)} — {s.Title}").ToList();
        if (scheduled.Count > 0)
            waits.Add((CardSituationKind.Scheduled, scheduled[0].UpdatedAt, scheduled[0]));
        if (qaWait is { } last && !qaReady)
            waits.Add(last);

        if (waits.Count > 0)
        {
            var main = waits[0];
            r.Kind = main.Kind;
            r.Since = main.Since;
            r.StepKey = main.Step?.Key;
            r.StepTitle = main.Step?.Title;
            r.ScheduledAt = main.Kind == CardSituationKind.Scheduled ? main.Step?.ScheduledAt : null;
            if (main.Step is { Status: ExecutionStatus.Waiting, StatusReason: { } reason } && PublicVoice.IsClean(reason))
                r.StepNote = reason.Trim();
            if (main.Kind == CardSituationKind.TicketToOpen && main.Step is { } step)
                r.StepFiles = artifacts.Where(a => a.NoteId is null && a.StepKey == step.Key).Select(a => a.Name).OrderBy(n => n).ToList();
            r.AlsoWaiting = waits.Skip(1).Select(w => CardSituationKind.Title(w.Kind)).Distinct().ToList();
        }
        if (r.Kind == CardSituationKind.QaValidation)
        {
            var checklist = plan.Steps.FirstOrDefault(s => s.Key == "impacto-na-base")?.Checkpoint?.Trim();
            r.QaChecklist = checklist is { Length: > MaxChecklistLength } ? checklist[..MaxChecklistLength] + "…" : checklist;
        }
        r.Next = NextText(r, plan);
        if (HandoffOutdated(plan, r.Kind, now))
        {
            // O contexto foi escrito para uma espera que já mudou (PR mesclado, chamado anexado...): não repete texto velho.
            r.Handoff = null;
            r.HandoffAt = null;
            r.HandoffBy = null;
        }
        return Finish(r);
    }

    /// <summary>
    /// 0117 (card 79155): situação do card tratado só pelos itens de trabalho (sem plano) — os mesmos tipos do plano, lidos
    /// das sub-tarefas dos itens de tratamento: chamado aberto, chamado por abrir, PR esperando o merge e o que espera a
    /// pessoa. Feito = itens concluídos.
    /// </summary>
    public static CardSituationResponse BuildFromItems(string cardNumber, IReadOnlyList<WorkItemResponse> items, string delivery = "correção")
    {
        var r = new CardSituationResponse { CardNumber = cardNumber, Delivery = delivery };
        var handling = items.Where(i => CardHandlingRules.IsHandlingItem(i.Type, i.Status, i.PlanId)).OrderBy(i => i.Number).ToList();
        if (handling.Count == 0)
            return Finish(r);

        r.Done = handling.Where(i => CardHandlingRules.IsDone(i.Status)).Select(i => $"#{i.Number} {i.Title}").ToList();
        var open = handling.Where(i => !CardHandlingRules.IsDone(i.Status))
            .SelectMany(i => i.Tasks.OrderBy(t => t.Order).Select(t => (Item: i, Task: t)))
            .Where(x => x.Task.Status is WorkTaskStatus.Pending or WorkTaskStatus.Running or WorkTaskStatus.Waiting)
            .ToList();
        var waits = new List<(string Kind, DateTimeOffset? Since, string Title, string? Note)>();

        foreach (var (item, task) in open.Where(x => x.Task.Kind == WorkTaskKind.Ticket))
        {
            if (task.Links.FirstOrDefault(l => l.Kind == ExecutionLinkKind.Ticket) is { } ticket && ticket.Status == ExecutionLinkStatus.Open)
                r.Tickets.Add(new CardSituationTicket
                {
                    Url = ticket.Url, Title = ticket.Title ?? "chamado", Status = ticket.Status,
                    StepTitle = $"#{task.Number} {task.Title}", OpenedAt = task.StartedAt ?? item.UpdatedAt, OpenedBy = item.CreatedByName,
                });
            else if (task.Executor == ExecutionExecutor.User && task.Status == WorkTaskStatus.Waiting)
                waits.Add((CardSituationKind.TicketToOpen, task.StartedAt ?? item.UpdatedAt, $"#{task.Number} {task.Title}", null));
        }
        if (r.Tickets.Count > 0)
            waits.Insert(0, (CardSituationKind.Ticket, r.Tickets.Min(t => (DateTimeOffset?)t.OpenedAt), r.Tickets[0].StepTitle!, null));

        foreach (var (item, task) in open.Where(x => x.Task.Kind == WorkTaskKind.PullRequest && x.Task.Status == WorkTaskStatus.Waiting))
        {
            var pr = item.Links.LastOrDefault(l => l.Kind == WorkItemLinkKind.PullRequest);
            r.PullRequests.Add(new CardSituationPullRequest
            {
                Url = pr?.Url ?? string.Empty, Title = pr?.Title ?? task.Title, Status = ExecutionLinkStatus.Open,
                Repository = task.Params.GetValueOrDefault("repository"), TargetBranch = task.Params.GetValueOrDefault("target"),
                OpenedAt = task.StartedAt ?? item.UpdatedAt,
            });
            waits.Add((CardSituationKind.PullRequestReview, task.StartedAt ?? item.UpdatedAt, $"#{task.Number} {task.Title}", null));
        }

        var user = open.Where(x => x.Task.Status == WorkTaskStatus.Waiting && x.Task.Kind is not (WorkTaskKind.Ticket or WorkTaskKind.PullRequest)
                                   && (x.Task.Executor == ExecutionExecutor.User || x.Task.WaitingOn is "user" or "answer")).ToList();
        foreach (var (_, task) in user)
        {
            var note = task.Result is { } reason && PublicVoice.IsClean(reason) ? FirstLine(reason) : null;
            r.UserSteps.Add(task.Result is { } why ? $"#{task.Number} {task.Title}: {FirstLine(why)}" : $"#{task.Number} {task.Title}");
            r.UserStepsPublic.Add(note is null ? task.Title : $"{task.Title}: {note}");
        }
        if (user.Count > 0)
            waits.Add((CardSituationKind.User, user.Min(x => x.Task.StartedAt ?? x.Item.UpdatedAt), $"#{user[0].Task.Number} {user[0].Task.Title}",
                user[0].Task.Result is { } n && PublicVoice.IsClean(n) ? FirstLine(n) : null));

        // Card 79738: item ou sub-tarefa agendada — o próximo passo tem hora marcada.
        var scheduled = handling.Where(i => !CardHandlingRules.IsDone(i.Status))
            .SelectMany(i => (i.ScheduledAt is { } itemAt ? [(At: itemAt, Since: i.UpdatedAt, Title: $"#{i.Number} {i.Title}")] : Array.Empty<(DateTimeOffset At, DateTimeOffset Since, string Title)>())
                .Concat(i.Tasks.Where(t => t is { Held: true, ScheduledAt: not null } && t.Status is WorkTaskStatus.Pending or WorkTaskStatus.Waiting)
                    .Select(t => (At: t.ScheduledAt!.Value, Since: i.UpdatedAt, Title: $"#{t.Number} {t.Title}"))))
            .OrderBy(x => x.At).ToList();
        r.Scheduled = scheduled.Select(x => $"{Short(x.At)} — {x.Title}").ToList();
        if (scheduled.Count > 0)
            waits.Add((CardSituationKind.Scheduled, scheduled[0].Since, scheduled[0].Title, null));

        if (waits.Count > 0)
        {
            var main = waits[0];
            r.Kind = main.Kind;
            r.Since = main.Since;
            r.StepTitle = main.Title;
            r.StepNote = main.Note;
            r.ScheduledAt = main.Kind == CardSituationKind.Scheduled ? scheduled[0].At : null;
            r.AlsoWaiting = waits.Skip(1).Select(w => CardSituationKind.Title(w.Kind)).Distinct().Where(t => t != CardSituationKind.Title(main.Kind)).ToList();
            r.Next = r.Kind switch
            {
                CardSituationKind.Ticket => $"Quando o chamado for atendido, a {r.Delivery} segue.",
                CardSituationKind.TicketToOpen => $"Abro o chamado; a {r.Delivery} segue quando ele for atendido.",
                CardSituationKind.PullRequestReview => $"Com a revisão e o merge do PR, a {r.Delivery} segue.",
                CardSituationKind.User => $"Assim que isso estiver resolvido, sigo com a {r.Delivery}.",
                CardSituationKind.Scheduled => ScheduledNext(r),
                _ => null,
            };
        }
        else if (handling.All(i => CardHandlingRules.IsDone(i.Status)))
            r.Next = "Fechamento do card: texto do PRMake, root cause, classificação, resumo PT/EN e horas.";
        return Finish(r);
    }

    /// <summary>
    /// Card 79047: rodadas de PRs — uma rodada nova começa com PR aberto depois de outro já mesclado. Com duas ou mais,
    /// o histórico conta a entrega publicada, os ajustes pedidos depois (etapas "pedido-*" que não são de PR) e os PRs novos.
    /// </summary>
    private static void BuildHistory(CardSituationResponse r, ExecutionPlan plan)
    {
        var rounds = new List<List<CardSituationPullRequest>>();
        foreach (var pr in r.PullRequests.OrderBy(p => p.OpenedAt))
        {
            if (rounds.Count == 0 || rounds[^1].Any(p => p.MergedAt is { } m && m < pr.OpenedAt))
                rounds.Add([]);
            rounds[^1].Add(pr);
        }
        if (rounds.Count < 2)
            return;

        r.Rework = true;
        var manyRepos = r.PullRequests.Select(p => p.Repository).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
        for (var i = 0; i < rounds.Count; i++)
        {
            var round = rounds[i];
            var refs = Join(round.Select(p => PrRef(p, manyRepos)));
            var opened = Short(round.Min(p => p.OpenedAt));
            // "correção"/"implementação" são femininas; o ajuste, masculino.
            var label = i == 0 ? $"A {r.Delivery}" : rounds.Count > 2 ? $"O {i}º ajuste" : "O ajuste";
            var g = i == 0 ? "a" : "o";
            string line;
            if (round.All(p => p.Status == ExecutionLinkStatus.Merged))
            {
                line = $"{label} foi nos PRs {refs}, abertos em {opened}";
                if (round.Max(p => p.MergedAt) is { } mergedAt)
                    line += $" e mesclados em {Short(mergedAt)}";
                if (round.Any(p => p.IsQa))
                    line += $"; publicad{g} em QA";
                if (i == 0 && plan.DevTestInQaAt is { } moved && round.Any(p => p.IsQa))
                    line += $" (card em Dev Test in QA desde {Short(moved)})";
                line += ".";
            }
            else
            {
                var merged = round.Where(p => p.Status == ExecutionLinkStatus.Merged).ToList();
                line = $"{label} está nos PRs {refs}, abertos em {opened}"
                       + (merged.Count > 0 ? $" ({Join(merged.Select(p => PrRef(p, manyRepos)))} já mesclado{(merged.Count > 1 ? "s" : "")})" : "")
                       + " — aguardando revisão e merge.";
            }
            r.History.Add(line);

            if (i + 1 < rounds.Count)
            {
                // O que voltou para ajuste entre esta rodada e a próxima: os pedidos feitos depois do merge dela.
                var from = round.Max(p => p.MergedAt) ?? round.Max(p => p.OpenedAt);
                var until = rounds[i + 1].Min(p => p.OpenedAt);
                var next = i + 2 < rounds.Count ? rounds[i + 2].Min(p => (DateTimeOffset?)p.OpenedAt) : null;
                var asked = plan.Steps
                    .Where(s => s.IsRequested && s.TaskKind is not ("pr" or "pr-update") && (s.StartedAt ?? s.UpdatedAt) >= from
                                && (next is null || (s.StartedAt ?? s.UpdatedAt) < next))
                    .OrderBy(s => s.Order).Select(s => Lower(s.Title.Trim().TrimEnd('.'))).ToList();
                if (asked.Count > 0)
                    r.History.Add($"Depois {(round.Any(p => p.IsQa) ? "da publicação em QA" : "do merge")}, a {r.Delivery} voltou para ajuste: {Join(asked)}.");
                else
                    r.History.Add($"Depois {(round.Any(p => p.IsQa) ? "da publicação em QA" : "do merge")}, a {r.Delivery} voltou para ajuste (PRs novos em {Short(until)}).");
            }
        }
    }

    /// <summary>
    /// O contexto da passagem é de antes da situação atual: gravado (com folga) antes de o card entrar nela — a mudança
    /// registrada (<see cref="ExecutionPlan.SituationAt"/>) ou, ainda não registrada, agora.
    /// </summary>
    public static bool HandoffOutdated(ExecutionPlan plan, string kind, DateTimeOffset now)
    {
        if (plan.HandoffAt is not { } at || plan.SituationKind is null)
            return false;
        var changedAt = plan.SituationKind == kind ? plan.SituationAt : now;
        return changedAt is { } c && at < c - HandoffGrace;
    }

    private static string? NextText(CardSituationResponse r, ExecutionPlan plan) => r.Kind switch
    {
        CardSituationKind.Ticket => $"Quando o chamado for atendido, a {r.Delivery} segue.",
        CardSituationKind.TicketToOpen => $"Abro o chamado; a {r.Delivery} segue quando ele for atendido.",
        CardSituationKind.PullRequestReview when r.Rework => "Com a revisão e o merge dos PRs do ajuste e a esteira de QA concluída, volto a validar em QA.",
        CardSituationKind.PullRequestReview => $"Com a revisão e o merge dos PRs em QA, a {r.Delivery} segue para validação.",
        CardSituationKind.QaValidation => r.DevTestInQaAt is null
            ? $"Movo o card para Dev Test in QA e valido a {r.Delivery} em QA. Em seguida o card vai para Ready for QA."
            : $"Valido a {r.Delivery} em QA. Em seguida o card vai para Ready for QA.",
        CardSituationKind.Answer => "Respondo as perguntas para a análise seguir.",
        CardSituationKind.User when r.PlannedTask => "Assim que eu concluir isso, sigo para o fechamento do card.",
        CardSituationKind.User => $"Assim que isso estiver resolvido, sigo com a {r.Delivery}.",
        CardSituationKind.Scheduled => ScheduledNext(r),
        _ => null
    };

    private static string? ScheduledNext(CardSituationResponse r) => r.ScheduledAt is { } at && r.StepTitle is not null
        ? $"Em {Short(at)} faço: {Lower(r.StepTitle.Trim().TrimEnd('.'))}."
        : null;

    /// <summary>Monta o markdown (também usado depois de completar o estado do DevOps).</summary>
    public static CardSituationResponse Finish(CardSituationResponse r)
    {
        r.Title = CardSituationKind.Title(r.Kind);
        r.Icon = CardSituationKind.Icon(r.Kind);
        r.Markdown = Markdown(r);
        return r;
    }

    private static string Headline(string kind) => kind switch
    {
        CardSituationKind.Ticket => "Aguardando o atendimento do chamado",
        CardSituationKind.TicketToOpen => "Aguardando abrir chamado",
        CardSituationKind.PullRequestReview => "Aguardando revisão e merge dos PRs",
        CardSituationKind.QaValidation => "Aguardando validação em QA",
        CardSituationKind.Answer => "Aguardando resposta",
        CardSituationKind.User => "Pendências",
        CardSituationKind.Scheduled => "Próximo passo agendado",
        _ => "Sem pendências no momento"
    };

    /// <summary>
    /// Resumo em texto corrido, como uma pessoa escreveria na discussion: o que aconteceu, o que falta e o próximo passo.
    /// Vai para a Timeline, para a discussion do DevOps, para o "Copiar resumo" e para o handover.
    /// </summary>
    public static string Markdown(CardSituationResponse r)
    {
        var sb = new StringBuilder();
        // Uma pendência só: o título dela é a manchete ("Aguardando: Conferir a geração do dia seguinte").
        var single = r.Kind == CardSituationKind.User && r.StepTitle is not null && (r.PlannedTask || r.UserStepsPublic.Count <= 1);
        var headline = single ? $"Aguardando: {r.StepTitle}"
            : r is { Kind: CardSituationKind.Scheduled, ScheduledAt: { } when } ? $"Agendado para {Short(when)}: {r.StepTitle}"
            : Headline(r.Kind);
        sb.AppendLine($"**{headline}**").AppendLine();
        var handoff = !string.IsNullOrWhiteSpace(r.Handoff);
        var manyRepos = r.PullRequests.Select(p => p.Repository).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;

        switch (r.Kind)
        {
            case CardSituationKind.QaValidation:
            {
                // Sem PR para QA (revamp-backend, card 79912): o PR para development é o que chega ao QA.
                var qa = r.PullRequests.Where(p => p.IsQa && p.Status == ExecutionLinkStatus.Merged).OrderByDescending(p => p.MergedAt).FirstOrDefault()
                         ?? (r.PullRequests.Any(p => p.IsQa) ? null : r.PullRequests.Where(p => p.Status == ExecutionLinkStatus.Merged).OrderByDescending(p => p.MergedAt).FirstOrDefault());
                var text = new StringBuilder($"A {r.Delivery} foi publicada em QA");
                if (qa?.MergedAt is { } at) text.Append($" em {Short(at)}");
                text.Append('.');
                if (r.DevTestInQaAt is { } moved)
                    text.Append($" O card está em Dev Test in QA desde {Short(moved)}.");
                else if (r.DevTestInQaError is not null)
                    text.Append($" Não foi possível mover o card para Dev Test in QA automaticamente ({r.DevTestInQaError.TrimEnd('.')}).");
                sb.AppendLine(text.ToString());
                if (r.PullRequests.Count > 0)
                    sb.AppendLine().AppendLine($"PRs mesclados: {Join(r.PullRequests.Where(p => p.Status == ExecutionLinkStatus.Merged).Select(p => PrRef(p, manyRepos)))}.");
                if (!string.IsNullOrWhiteSpace(r.QaChecklist))
                    sb.AppendLine().AppendLine("**O que validar**").AppendLine(r.QaChecklist);
                break;
            }
            case CardSituationKind.PullRequestReview:
            {
                var open = r.PullRequests.Where(p => p.Status == ExecutionLinkStatus.Open).ToList();
                var what = r.Rework ? "do ajuste" : $"da {r.Delivery}";
                sb.AppendLine(open.Count == 1 ? $"O PR {what} está aberto desde {Short(open[0].OpenedAt)}:" : $"Os PRs {what} estão abertos desde {Short(open.Min(p => p.OpenedAt))}:");
                foreach (var p in open)
                    sb.AppendLine($"- {PrRef(p, manyRepos)}: {Review(p)}");
                var merged = r.PullRequests.Where(p => p.Status == ExecutionLinkStatus.Merged).ToList();
                // Com ajuste, os mesclados são da rodada anterior — o histórico já conta.
                if (merged.Count > 0 && !r.Rework)
                    sb.AppendLine().AppendLine($"Já mesclados: {Join(merged.Select(p => PrRef(p, manyRepos)))}.");
                break;
            }
            case CardSituationKind.Ticket:
                foreach (var t in r.Tickets)
                {
                    var files = t.Files.Count == 0 ? "" : $", com {(t.Files.Count == 1 ? "o arquivo" : "os arquivos")} {Join(t.Files.Select(f => $"`{f}`"))}";
                    sb.AppendLine($"Chamado [{t.Title}]({t.Url}) aberto em {Short(t.OpenedAt)} por {t.OpenedBy}{files}.");
                }
                sb.AppendLine().AppendLine($"A {r.Delivery} segue quando o chamado for atendido.");
                break;
            case CardSituationKind.TicketToOpen:
            {
                var files = r.StepFiles.Count == 0 ? "" : $" Arquivos do chamado: {Join(r.StepFiles.Select(f => $"`{f}`"))}.";
                sb.AppendLine($"{r.StepTitle}.{files}");
                break;
            }
            case CardSituationKind.Answer:
                sb.AppendLine(r.Questions.Count == 1 ? "Há uma pergunta aguardando resposta:" : "Há perguntas aguardando resposta:");
                foreach (var q in r.Questions) sb.AppendLine($"- {q}");
                break;
            case CardSituationKind.User when r.PlannedTask:
                sb.AppendLine($"A {r.Delivery} depende disto, que eu faço fora do código, antes do fechamento.");
                if (!handoff && r.StepNote is not null)
                    sb.AppendLine().AppendLine(r.StepNote);
                AppendAlsoPending(sb, r.UserStepsPublic.Skip(1).ToList());
                break;
            case CardSituationKind.User when single:
                // O contexto (primeira pessoa) explica a espera; sem ele, o motivo só entra se cabe na discussion.
                if (!handoff && r.StepNote is not null)
                    sb.AppendLine(r.StepNote);
                break;
            case CardSituationKind.User:
                foreach (var u in r.UserStepsPublic) sb.AppendLine($"- {u}");
                break;
            case CardSituationKind.Scheduled:
                // O horário já está na manchete; com mais de um agendamento, a lista.
                if (r.Scheduled.Count > 1)
                    foreach (var line in r.Scheduled) sb.AppendLine($"- {line}");
                else
                    sb.AppendLine("Nada aguardando outra pessoa; o próximo passo tem hora marcada.");
                break;
            default:
                sb.AppendLine($"Nada aguardando; sigo com a {r.Delivery}.");
                break;
        }

        if (r.History.Count > 0)
        {
            sb.AppendLine().AppendLine("**Até aqui**");
            foreach (var h in r.History) sb.AppendLine($"- {h}");
        }
        if (r.AlsoWaiting.Count > 0)
            sb.AppendLine().AppendLine($"Também em andamento: {Join(r.AlsoWaiting.Select(Lower))}.");
        if (handoff)
            sb.AppendLine().AppendLine("**Contexto**").AppendLine(r.Handoff!.Trim());
        // Na espera de uma pendência minha (ou de um agendamento), o contexto já diz o que faço e quando: o próximo passo
        // genérico só repetiria.
        if (r.Next is not null && !(handoff && r.Kind is CardSituationKind.User or CardSituationKind.Scheduled))
            sb.AppendLine().AppendLine($"**Próximo passo:** {r.Next}");
        return sb.ToString().TrimEnd();
    }

    private static void AppendAlsoPending(StringBuilder sb, IReadOnlyList<string> items)
    {
        if (items.Count == 0) return;
        sb.AppendLine().AppendLine("Também pendente:");
        foreach (var u in items) sb.AppendLine($"- {u}");
    }

    private static string PrRef(CardSituationPullRequest p, bool withRepository)
    {
        var label = p.Number is { } n ? $"#{n}" : p.Title ?? "PR";
        var target = p.TargetBranch is null ? "" : $" ({(withRepository && p.Repository is not null ? $"{p.Repository} → " : "")}{p.TargetBranch})";
        return $"[{label}]({p.Url}){target}";
    }

    private static string Review(CardSituationPullRequest p)
    {
        var parts = new List<string>();
        parts.Add(p.Approvals switch { null => "revisão ainda não lida", 0 => "sem aprovação", 1 => "1 aprovação", var n => $"{n} aprovações" });
        if (p.ChangesRequested is > 0) parts.Add(p.ChangesRequested == 1 ? "1 pedido de alteração" : $"{p.ChangesRequested} pedidos de alteração");
        if (!string.IsNullOrWhiteSpace(p.ReviewersPending)) parts.Add($"aguardando revisão de {p.ReviewersPending}");
        var ci = p.Checks switch
        {
            ExecutionLinkChecks.Success => "CI passou",
            ExecutionLinkChecks.Failure => "CI falhou",
            ExecutionLinkChecks.Pending => "CI rodando",
            _ => null
        };
        if (ci is not null) parts.Add(ci);
        return string.Join(", ", parts) + ".";
    }

    private static string Join(IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count <= 1 ? string.Concat(list) : string.Join(", ", list.Take(list.Count - 1)) + " e " + list[^1];
    }

    private static string Lower(string title) => title.Length == 0 ? title : char.ToLowerInvariant(title[0]) + title[1..];

    private static string Short(DateTimeOffset at) =>
        TimeZoneInfo.ConvertTime(at, Brasilia).ToString("dd/MM 'às' HH:mm", CultureInfo.InvariantCulture);

    // Horário de Brasília (o time está aqui; a Timeline mostra datas assim).
    public static readonly TimeZoneInfo Brasilia = FindZone();

    private static TimeZoneInfo FindZone()
    {
        foreach (var id in new[] { "America/Sao_Paulo", "E. South America Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("BRT", TimeSpan.FromHours(-3), "BRT", "BRT");
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n', 2)[0].Trim();
        return line.Length <= 160 ? line : line[..160] + "…";
    }
}
