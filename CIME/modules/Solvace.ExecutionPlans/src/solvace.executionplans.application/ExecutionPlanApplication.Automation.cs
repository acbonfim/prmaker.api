using System.Collections.Concurrent;
using System.Text;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;

namespace solvace.executionplans.application;

/// <summary>
/// Automação do plano (0024): PRs mesclados concluem as etapas de PR (e o plano de correção), e os marcos
/// do plano vão para a Timeline do card — para ações feitas pela skill e pela tela.
/// </summary>
public partial class ExecutionPlanApplication
{
    /// <summary>Autor das mudanças automáticas (sincronização do GitHub).</summary>
    private static readonly ExecutionActor SystemActor = new(null, "PRMake", false);

    /// <summary>
    /// Só contra rajadas (tela + skill + evento de tempo real no mesmo instante). O GitHub não é consultado a
    /// cada sincronização: o módulo de PRs tem cache de 1 min por PR e lê do banco os já mesclados/fechados —
    /// então um status gravado por outra tela (ou pelo vigia) aparece no plano na próxima leitura (0025).
    /// </summary>
    private static readonly TimeSpan PullRequestSyncInterval = TimeSpan.FromSeconds(8);
    private static readonly ConcurrentDictionary<Guid, DateTimeOffset> LastPullRequestSync = new();

    private record StepSnapshot(string Status, string? Reason, string? WaitingOn);
    private record PlanSnapshot(string Status, IReadOnlyDictionary<string, StepSnapshot> Steps);

    private static PlanSnapshot Snapshot(ExecutionPlan plan) =>
        new(plan.Status, plan.Steps.ToDictionary(s => s.Key, s => new StepSnapshot(s.Status, s.StatusReason, s.WaitingOn)));

    /// <summary>
    /// Anexa às etapas de PR (uma por repositório) os PRs do card naquele repositório — abertos pela skill ou
    /// pela tela depois da criação do plano — e acompanha o status. Etapa conclui quando os PRs não fechados
    /// estão todos mesclados. 0069: acompanha também o CI dos PRs abertos — falhou (num commit novo) → marco na
    /// Timeline e retomada do card para o Claude corrigir; o resto (pendente/verde) só atualiza a tela.
    /// Best-effort: sem credencial do GitHub ou com o GitHub fora, não faz nada.
    /// </summary>
    private async Task SyncPullRequestsAsync(Guid planId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (LastPullRequestSync.TryGetValue(planId, out var last) && now - last < PullRequestSyncInterval)
            return;

        var peek = await _repository.GetPlanWithStepsAsync(planId, cancellationToken);
        List<ExecutionLink> peekLinks = peek is null ? [] : await _repository.GetLinksAsync(peek.Id, cancellationToken);
        _repository.ClearTracking();
        if (peek is null || peek.Phase != ExecutionPhase.Correction || peek.IsFinished)
            return;
        var prSteps = peek.Steps.Where(s => TracksPullRequests(peek, s, peekLinks)).ToList();
        if (prSteps.Count == 0)
            return;
        // Card 80291: etapa de PR com a espera do merge própria — sem o tratamento rodando no card, o servidor a conclui.
        var prIdle = !prSteps.Any(s => PlanMergeWaitRule.MergeStepFor(peek, s.Key) is not null && !ExecutionStatus.IsStepFinished(s.Status))
                     || await RunningSessionAsync(peek.CardNumber, cancellationToken) is null;

        IReadOnlyList<CardPullRequest> cardPrs;
        try
        {
            cardPrs = await _pullRequests.ListByCardAsync(peek.CardNumber, cancellationToken);
        }
        catch
        {
            LastPullRequestSync[planId] = now;
            return;
        }
        // Card ainda sem PR: consulta barata (só o banco) — não espera o intervalo para ver o primeiro PR.
        if (cardPrs.Count == 0)
            return;
        LastPullRequestSync[planId] = now;

        // 0069: CI dos PRs abertos das etapas de PR — lido antes da mutação (que pode repetir), com cache de 1 min.
        var checks = new Dictionary<(string Repository, int Number), CardPullRequestChecks>();
        foreach (var pr in cardPrs.Where(pr => pr.Number is not null && pr.Status == ExecutionLinkStatus.Open
                                               && prSteps.Any(s => SameRepository(pr.Repository, s.Repository!))))
        {
            try
            {
                if (await _pullRequests.GetChecksAsync(pr.Repository, pr.Number!.Value, cancellationToken) is { } ci)
                    checks[(pr.Repository, pr.Number.Value)] = ci;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Best-effort: sem CI lido, fica o último estado.
            }
        }

        var merged = new List<ExecutionLink>();
        var failedCi = new List<ExecutionLink>();
        // 0106: PRs que passaram a ter "changes requested" (ninguém pedia antes) — viram o item "Atender o review".
        var reviewRequested = new List<(ExecutionLink Link, string? HeadSha, int Count)>();
        var changed = false;
        var checksChanged = false;
        var plan = await MutateAsync(planId, async p =>
        {
            merged.Clear();
            failedCi.Clear();
            reviewRequested.Clear();
            changed = false;
            checksChanged = false;
            var links = await _repository.GetLinksAsync(p.Id, cancellationToken);
            foreach (var step in p.Steps.Where(s => TracksPullRequests(p, s, links)).ToList())
            {
                foreach (var pr in cardPrs.Where(pr => pr.Number is not null && SameRepository(pr.Repository, step.Repository!)))
                {
                    var same = links.Where(l => l.Kind == ExecutionLinkKind.PullRequest
                                                && l.PullRequestNumber == pr.Number && SameRepository(l.Repository ?? "", pr.Repository))
                        .OrderBy(l => l.CreatedBy == SystemActor.Name ? 1 : 0).ThenBy(l => l.CreatedAt)
                        .ToList();
                    // Duplicata do mesmo PR (anexado ao mesmo tempo pela sincronização e por quem abriu): fica um só,
                    // de preferência o de quem abriu; a cópia "aberta" não pode segurar a etapa para sempre.
                    foreach (var duplicate in same.Skip(1))
                    {
                        _repository.RemoveLink(duplicate);
                        links.Remove(duplicate);
                        changed = true;
                    }

                    var link = same.FirstOrDefault();
                    if (link is null)
                    {
                        // PR registrado antes do plano é de uma rodada anterior do card (já mesclado ou fechado):
                        // anexá-lo concluiria a etapa antes dos PRs desta correção.
                        if (pr.CreatedAt < p.CreatedAt)
                            continue;
                        link = new ExecutionLink(p.Id, step.Key, pr.Url, $"#{pr.Number} {pr.Repository} → {pr.BaseBranch}", ExecutionLinkKind.PullRequest,
                            false, pr.Number, pr.Repository, pr.BaseBranch, SystemActor.Name, now);
                        _repository.AddLink(link);
                        links.Add(link);
                        changed = true;
                    }
                    if (link.ChangeStatus(pr.Status, "GitHub", now))
                    {
                        changed = true;
                        if (pr.Status == ExecutionLinkStatus.Merged) merged.Add(link);
                    }
                    if (link.Status == ExecutionLinkStatus.Open && checks.TryGetValue((pr.Repository, pr.Number!.Value), out var ci))
                    {
                        // Falha nova = não estava falhando ou é outro commit (push depois da correção falhou de novo).
                        var newFailure = ci.State == ExecutionLinkChecks.Failure
                                         && (link.ChecksStatus != ExecutionLinkChecks.Failure || link.ChecksHeadSha != ci.HeadSha);
                        if (link.ChangeChecks(ci.State, ci.HeadSha, ci.Failed, now))
                        {
                            checksChanged = true;
                            if (newFailure) failedCi.Add(link);
                        }
                        // 0075: aprovações e revisores pendentes (vêm na mesma consulta do CI).
                        var hadChangesRequested = (link.ChangesRequested ?? 0) > 0;
                        if (link.ChangeReviews(ci.Approvals, ci.ChangesRequested, ci.ReviewersPending))
                        {
                            checksChanged = true;
                            if (!hadChangesRequested && ci.ChangesRequested > 0)
                                reviewRequested.Add((link, ci.HeadSha, ci.ChangesRequested));
                        }
                    }
                }

                var active = links.Where(l => l.StepKey == step.Key && l.Kind == ExecutionLinkKind.PullRequest && l.Status != ExecutionLinkStatus.Closed).ToList();
                // Card 80291: PR conclui quando abre; a espera do merge é a etapa aguardar-merge-*.
                if (PlanMergeWaitRule.MergeStepFor(p, step.Key) is { Status: not ExecutionStatus.Cancelled })
                {
                    if (p.ApplyMergeGate(step.Key, active, links.Where(l => l.StepKey == step.Key).ToList(), prIdle, SystemActor.Name, now))
                        changed = true;
                }
                else if (active.Count > 0 && active.All(l => l.Status == ExecutionLinkStatus.Merged))
                {
                    if (p.CompleteStep(step.Key, active.Count == 1 ? "PR mesclado" : $"{active.Count} PRs mesclados", SystemActor.Name, now, false) is not null)
                        changed = true;
                }
                else if (p.WaitForPullRequests(step.Key, active, SystemActor.Name, now, false) is not null)
                    changed = true;
                // 0113: todos os PRs da etapa fechados sem merge → a espera passa para a pessoa (anexar outro PR ou pular).
                else if (active.Count == 0 && p.WaitAfterClosedPullRequests(step.Key, links.Where(l => l.StepKey == step.Key).ToList(),
                             SystemActor.Name, now) is not null)
                    changed = true;
            }
            if (changed || checksChanged) p.Touch(now, fromExecutor: false);
        }, cancellationToken, SystemActor,
            // PRs mesclados (e CI que falhou) abrem o registro dos marcos (antes da etapa/plano concluídos por causa deles).
            () => merged.Count == 0 && failedCi.Count == 0 ? null : string.Join("\n",
                merged.Select(l => $"🔀 **PR mesclado**: [{l.DisplayName}]({l.Url})")
                    .Concat(failedCi.Select(l => $"❌ **CI falhou** no PR [{l.DisplayName}]({l.Url}): "
                                                 + string.Join(", ", l.FailedChecks().Where(c => !c.Preexisting).Select(c => c.Url is null ? c.Name : $"[{c.Name}]({c.Url})"))))));

        if (changed || checksChanged)
            await NotifyAsync(plan, domain.RealTime.ExecutionPlanRealTimeEvents.Actions.Link, null, cancellationToken);
        // 0106: pedido de mudanças novo → item "Atender o review do PR" + aviso na conversa + sinal de erro.
        if (reviewRequested.Count > 0 && _reviews is { } reviews)
            foreach (var (link, sha, count) in reviewRequested)
            {
                try
                {
                    await reviews.ChangesRequestedAsync(new PullRequestChangesRequested(plan.CardNumber, plan.Id, plan.CreatedByUserId,
                        link.Repository ?? string.Empty, link.PullRequestNumber ?? 0, link.Url, link.TargetBranch, sha, count), cancellationToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Best-effort: o selo "Mudanças pedidas" já aparece no PR.
                }
            }
        // CI verde/pendente só atualiza a tela; falhou → o Claude volta para corrigir.
        if (failedCi.Count > 0)
            await TriggerResumeAsync(plan, SystemActor, ExecutionRequestSource.Checks, cancellationToken);
        else if (changed)
            await TriggerResumeAsync(plan, SystemActor, ExecutionRequestSource.PullRequest, cancellationToken);
    }

    /// <summary>
    /// Etapa de PR que a sincronização acompanha: as não terminadas, (card 79047) as concluídas que ganharam PR aberto
    /// depois — o PR mesclado voltou com ajuste num PR novo, que precisa ter o status/CI lidos e segurar quem depende dela — e
    /// (card 80291) as concluídas cuja espera do merge ainda não terminou.
    /// </summary>
    private static bool TracksPullRequests(ExecutionPlan plan, ExecutionStep step, IReadOnlyCollection<ExecutionLink> links) =>
        step.Kind == ExecutionStepKind.PullRequest && step.Repository is not null
        && (!ExecutionStatus.IsStepFinished(step.Status)
            || step.Status == ExecutionStatus.Completed && links.Any(l => l.StepKey == step.Key && l.Kind == ExecutionLinkKind.PullRequest
                                                                         && l.Status == ExecutionLinkStatus.Open)
            || step.Status == ExecutionStatus.Completed && PlanMergeWaitRule.MergeStepFor(plan, step.Key) is { } merge
                                                       && !ExecutionStatus.IsStepFinished(merge.Status));

    /// <summary>"*chave*" no texto vira "*Título da etapa*".</summary>
    private static string ReplaceStepKeys(ExecutionPlan plan, string text)
    {
        foreach (var step in plan.Steps)
            text = text.Replace($"*{step.Key}*", $"*{step.Title}*");
        return text;
    }

    private static bool SameRepository(string a, string b) =>
        string.Equals(a.Trim().Split('/').Last(), b.Trim().Split('/').Last(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Marcos do plano de correção na Timeline: etapa concluída/cancelada/falhou/aguardando, plano pausado/retomado/concluído/cancelado.</summary>
    private async Task WriteMilestonesAsync(PlanSnapshot before, ExecutionPlan plan, ExecutionActor actor, string? headline, CancellationToken cancellationToken)
    {
        if (plan.Phase != ExecutionPhase.Correction)
        {
            // Análise: só a abertura e as etapas que passaram a esperar uma ação do usuário (0037).
            var analysisLines = new List<string>();
            if (headline is not null) analysisLines.Add(ReplaceStepKeys(plan, headline));
            analysisLines.AddRange(UserWaitLines(before, plan));
            if (analysisLines.Count > 0) await WriteTimelineAsync(plan, string.Join("\n", analysisLines), actor, cancellationToken);
            return;
        }

        var lines = new List<string>();
        if (headline is not null) lines.Add(ReplaceStepKeys(plan, headline));
        foreach (var step in plan.Steps.OrderBy(s => s.Order))
        {
            before.Steps.TryGetValue(step.Key, out var old);
            if (old is not null && old.Status == step.Status && old.Reason == step.StatusReason)
                continue;
            var reason = string.IsNullOrWhiteSpace(step.StatusReason) ? "" : $" — {step.StatusReason}";
            switch (step.Status)
            {
                case ExecutionStatus.Waiting when step.WaitingOn == ExecutionWaitingOn.User:
                    lines.Add(UserWaitLine(step)); break;
                case ExecutionStatus.Completed: lines.Add($"✅ Etapa concluída: **{step.Title}**{reason}"); break;
                case ExecutionStatus.Cancelled: lines.Add($"⛔ Etapa cancelada: **{step.Title}**{reason}"); break;
                case ExecutionStatus.Failed: lines.Add($"❌ Etapa falhou: **{step.Title}**{reason}"); break;
                // "Aguardando" de chamado/PR: a situação do card (0075) escreve o resumo na Timeline.
            }
        }

        if (before.Status != plan.Status)
        {
            switch (plan.Status)
            {
                case ExecutionStatus.Completed:
                    await WriteTimelineAsync(plan, await CorrectionCompletedTextAsync(plan, lines, cancellationToken), actor, cancellationToken);
                    return;
                case ExecutionStatus.Paused: lines.Add($"⏸️ {PlanTerms.DeliveryPlanTitle(plan.Kind)} **pausado** por {actor.Name}"); break;
                case ExecutionStatus.Running when before.Status == ExecutionStatus.Paused: lines.Add($"▶️ {PlanTerms.DeliveryPlanTitle(plan.Kind)} **retomado** por {actor.Name}"); break;
                case ExecutionStatus.Cancelled: lines.Add($"⛔ {PlanTerms.DeliveryPlanTitle(plan.Kind)} **cancelado** por {actor.Name}{(plan.StatusReason is null ? "" : $" — {plan.StatusReason}")}"); break;
                case ExecutionStatus.Failed: lines.Add($"❌ {PlanTerms.DeliveryPlanTitle(plan.Kind)} **falhou**{(plan.StatusReason is null ? "" : $" — {plan.StatusReason}")}"); break;
            }
        }

        if (lines.Count == 0)
            return;
        if (lines.Count == 1 && headline is not null)
        {
            await WriteTimelineAsync(plan, lines[0], actor, cancellationToken);
            return;
        }
        lines.Add("");
        lines.Add(RemainingText(plan));
        await WriteTimelineAsync(plan, string.Join("\n", lines), actor, cancellationToken);
    }

    /// <summary>Etapas que entraram em "aguardando o usuário" nesta alteração (0037).</summary>
    private static IEnumerable<string> UserWaitLines(PlanSnapshot before, ExecutionPlan plan) =>
        plan.Steps.OrderBy(s => s.Order)
            .Where(s => s.Status == ExecutionStatus.Waiting && s.WaitingOn == ExecutionWaitingOn.User
                        && !(before.Steps.TryGetValue(s.Key, out var old) && old.Status == s.Status && old.WaitingOn == s.WaitingOn && old.Reason == s.StatusReason))
            .Select(UserWaitLine);

    private static string UserWaitLine(ExecutionStep step) =>
        $"⚠️ **Aguardando você** em *{step.Title}*: {step.StatusReason}";

    private static string CorrectionPlanCreatedText(ExecutionPlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"🛠️ **{PlanTerms.DeliveryPlanTitle(plan.Kind)} criado** — {plan.Title}");
        sb.AppendLine();
        foreach (var step in plan.Steps.OrderBy(s => s.Order))
            sb.AppendLine($"- {ExecutorLabel(step)} {step.Title}{(step.Repository is null ? "" : $" · {step.Repository}")}");
        return sb.ToString().TrimEnd();
    }

    private static string QuestionsAskedText(ExecutionPlan plan, IReadOnlyList<ExecutionQuestion> questions, IReadOnlyList<ExecutionQuestion> replaced)
    {
        var sb = new StringBuilder();
        sb.AppendLine(questions.Count == 1 ? "❓ **Pergunta para o usuário** (responda no PRMake ou no Claude)" : $"❓ **{questions.Count} perguntas para o usuário** (responda no PRMake ou no Claude)");
        sb.AppendLine();
        foreach (var q in questions)
        {
            // Número real da pergunta no plano (é o que a tela e o Claude usam para responder/substituir).
            sb.AppendLine($"{q.Order}. {q.Text}");
            var old = replaced.Where(r => r.ReplacedBy == q.Order).OrderBy(r => r.Order).ToList();
            if (old.Count > 0)
                sb.AppendLine($"   *(substitui {(old.Count == 1 ? "a pergunta" : "as perguntas")} " +
                              string.Join(", ", old.Select(r => $"{r.Order} — {(r.Status == ExecutionQuestionStatus.Cancelled ? "cancelada" : "a resposta anterior não vale mais")}")) + ")*");
            // 0032: rótulos genéricos ("Opção 1") não dizem nada sem a descrição — vai o texto de cada opção.
            foreach (var o in q.Options)
                sb.AppendLine($"   - **{o.Label}**{OptionDetail(o)}{(o.Recommended ? " *(recomendada)*" : "")}");
        }
        return sb.ToString().TrimEnd();
    }

    private static string QuestionsCancelledText(IReadOnlyList<ExecutionQuestion> questions, ExecutionActor actor)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"🚫 **{(questions.Count == 1 ? "Pergunta cancelada" : $"{questions.Count} perguntas canceladas")}** ({(actor.IsExecutor ? "pelo Claude" : $"por {actor.Name}")})");
        sb.AppendLine();
        foreach (var q in questions)
            sb.AppendLine($"- ~~{q.Order}. {FirstLine(q.Text)}~~{(q.CancelReason is null ? "" : $" — {q.CancelReason}")}");
        return sb.ToString().TrimEnd();
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n', 2)[0].Trim();
        return line.Length <= 160 ? line : line[..160] + "…";
    }

    private static string AnswerText(ExecutionQuestion q)
    {
        var chosen = q.Options.FirstOrDefault(o => string.Equals(o.Label, q.Answer, StringComparison.OrdinalIgnoreCase));
        var answer = chosen is null ? q.Answer : $"**{chosen.Label}**{OptionDetail(chosen)}";
        return $"💬 **Resposta** ({(q.AnsweredVia == "claude" ? "pelo Claude" : "pelo PRMake")}, {q.AnsweredBy})\n\n> {q.Text.Replace("\n", "\n> ")}\n\n{answer}";
    }

    private static string OptionDetail(ExecutionQuestionOption option) =>
        string.IsNullOrWhiteSpace(option.Description) ? "" : $" — {option.Description.Trim().Replace("\n", " ")}";

    private async Task<string> CorrectionCompletedTextAsync(ExecutionPlan plan, List<string> stepLines, CancellationToken cancellationToken)
    {
        var links = await _repository.GetLinksAsync(plan.Id, cancellationToken);
        var sb = new StringBuilder();
        sb.AppendLine($"🏁 **{PlanTerms.DeliveryPlanTitle(plan.Kind)} concluído** — {plan.Title}");
        foreach (var line in stepLines) sb.AppendLine(line);
        sb.AppendLine();
        sb.AppendLine("**Etapas**");
        foreach (var step in plan.Steps.OrderBy(s => s.Order))
            sb.AppendLine($"- {(step.Status == ExecutionStatus.Completed ? "✅" : "⛔")} {step.Title}{(step.StatusReason is null ? "" : $" — {step.StatusReason}")}");
        var prs = links.Where(l => l.Kind == ExecutionLinkKind.PullRequest).ToList();
        if (prs.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("**PRs**");
            foreach (var l in prs) sb.AppendLine($"- [{l.DisplayName}]({l.Url}) — {PullRequestStatusLabel(l.Status)}");
        }
        var tickets = links.Where(l => l.Kind == ExecutionLinkKind.Ticket).ToList();
        if (tickets.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("**Chamados**");
            foreach (var l in tickets) sb.AppendLine($"- [{l.DisplayName}]({l.Url}) — {TicketStatusLabel(l.Status)}");
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>"Falta: ..." — o que ainda não terminou (com quem executa e se está aguardando).</summary>
    private static string RemainingText(ExecutionPlan plan)
    {
        var pending = plan.Steps.Where(s => !ExecutionStatus.IsStepFinished(s.Status)).OrderBy(s => s.Order).ToList();
        if (pending.Count == 0)
            return "**Falta:** nada — todas as etapas terminaram.";
        return "**Falta:** " + string.Join(" · ", pending.Select(s =>
            $"{ExecutorLabel(s)} {s.Title}{(s.Status == ExecutionStatus.Waiting ? " *(aguardando)*" : s.Status == ExecutionStatus.Running ? " *(em andamento)*" : "")}"));
    }

    private static string ExecutorLabel(ExecutionStep step) => step.Executor == ExecutionExecutor.User ? "👤" : "🤖";


    private static string PullRequestStatusLabel(string? status) => status switch
    {
        ExecutionLinkStatus.Merged => "mesclado",
        ExecutionLinkStatus.Closed => "fechado",
        _ => "aberto"
    };

    private static string TicketStatusLabel(string? status) => status switch
    {
        ExecutionLinkStatus.Resolved => "resolvido",
        ExecutionLinkStatus.Closed => "fechado",
        _ => "aberto"
    };

    /// <summary>Best-effort: a Timeline fora nunca quebra a operação do plano.</summary>
    private async Task WriteTimelineAsync(ExecutionPlan plan, string markdown, ExecutionActor actor, CancellationToken cancellationToken)
    {
        try
        {
            await _timeline.WriteAsync(plan.CardNumber, markdown, actor.UserId, actor.Name, cancellationToken);
        }
        catch
        {
            // ignora
        }
    }
}
