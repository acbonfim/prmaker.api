using System.Collections.Concurrent;
using System.Globalization;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.application;

/// <summary>
/// 0117 (card 79155): o tratamento do card não depende da análise do botão. A pessoa que trouxe a análise pronta e seguiu por
/// itens de trabalho (paliativo no banco + correção pontual, por exemplo) tem o mesmo acompanhamento do plano: estimativa
/// inicial, publicar os resumos de espera, lançar horas a cada item concluído, situação atual a partir dos itens e, com
/// tudo feito, o fechamento (texto do PRMake, root cause, classificação, resumo PT/EN, Remaining) gerado a partir de TODOS
/// os itens. Card com plano continua com o plano.
/// </summary>
public partial class ExecutionPlanApplication
{
    /// <summary>Leitura preguiçosa (sugestões/situação de um card antigo) no máximo a cada 10 min por card.</summary>
    private static readonly TimeSpan HandlingCheckInterval = TimeSpan.FromMinutes(10);
    private static readonly ConcurrentDictionary<string, DateTimeOffset> LastHandlingCheck = new();
    /// <summary>Último erro ao publicar a situação do card sem plano (o aviso sai uma vez por erro).</summary>
    private static readonly ConcurrentDictionary<string, string> LastItemsDiscussionError = new();

    public async Task<CardHandlingResponse> GetHandlingAsync(string cardNumber, bool withDevOps, CancellationToken cancellationToken)
    {
        var card = cardNumber.Trim();
        var plans = await GetByCardAsync(card, cancellationToken);
        var items = await ItemsAsync(card, cancellationToken);
        var handling = await _repository.FindCardHandlingAsync(card, cancellationToken);
        var own = items.Where(i => CardHandlingRules.IsHandlingItem(i.Type, i.Status, i.PlanId)).ToList();
        var r = new CardHandlingResponse
        {
            CardNumber = card,
            Started = handling is not null,
            StartedAt = handling?.StartedAt,
            StartedBy = handling?.StartedBy,
            Origin = handling?.Origin,
            Note = handling?.Note,
            HasPlan = plans.Count > 0,
            Plans = plans.OrderBy(p => p.CreatedAt).Select(p => new CardHandlingPlan
            {
                Id = p.Id, Phase = p.Phase, Status = p.Status, Title = p.Title, StepsCompleted = p.StepsCompleted, StepsTotal = p.StepsTotal,
            }).ToList(),
            HandlingItems = own.Count,
            HandlingItemsDone = own.Count(i => CardHandlingRules.IsDone(i.Status)),
            HasClosingItem = HasClosingItem(items),
            Items = items.OrderBy(i => i.Number).ToList(),
            Situation = await GetSituationAsync(card, false, cancellationToken),
        };
        r.Handled = r.HasPlan || own.Count > 0;
        r.AllDone = own.Count > 0 && r.HandlingItemsDone == own.Count;
        if (withDevOps && _devOps is not null && CardHandlingRules.IsDevOpsCard(card))
        {
            try
            {
                if (await _devOps.GetClosingPendenciesAsync(card, cancellationToken) is { } p)
                {
                    r.CardType = p.Type;
                    r.CardState = p.State;
                    r.ClosingMissing = p.Missing.ToList();
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // O DevOps é complemento do contexto.
            }
        }
        r.Markdown = CardHandlingText.Build(r);
        return r;
    }

    public async Task<CardHandlingResponse> StartHandlingAsync(string cardNumber, string? note, ExecutionActor actor, CancellationToken cancellationToken)
    {
        var card = cardNumber.Trim();
        if (!CardHandlingRules.IsDevOpsCard(card))
            throw new DomainException("O tratamento é de um card do DevOps (número) — épico e a conversa do PRMake não têm tratamento.");
        if (await _repository.GetCurrentPlanIdAsync(card, cancellationToken) is not null)
            throw new DomainException($"O card {card} já tem plano: o tratamento segue por ele (sugestões, situação e fechamento do plano).");
        var now = DateTimeOffset.UtcNow;
        var handling = await _repository.FindCardHandlingAsync(card, cancellationToken);
        var created = handling is null;
        if (handling is null)
        {
            handling = new CardHandling(card, CardHandlingOrigin.Manual, actor.UserId, actor.Name, note, now);
            _repository.AddCardHandling(handling);
        }
        else
            handling.AddNote(note, now);
        await _repository.SaveChangesAsync(cancellationToken);
        if (created)
            await TryTimelineAsync(card, "▶️ **Tratamento começado no PRMake sem a análise do botão**" +
                                         (string.IsNullOrWhiteSpace(note) ? "" : $" — {note.Trim()}"), actor, cancellationToken);
        await SuggestHandlingStartAsync(handling, cancellationToken);
        await NotifyHandlingAsync(card, ExecutionPlanRealTimeEvents.Actions.Situation, cancellationToken);
        return await GetHandlingAsync(card, false, cancellationToken);
    }

    public async Task OnWorkItemChangedAsync(string cardNumber, long number, string action, CancellationToken cancellationToken)
    {
        var card = cardNumber.Trim();
        if (_workItems is null || !CardHandlingRules.IsDevOpsCard(card)) return;
        try
        {
            if (await _repository.GetCurrentPlanIdAsync(card, cancellationToken) is not null) return;
            var items = await ItemsAsync(card, cancellationToken);
            var handling = await EnsureHandlingAsync(card, items, CardHandlingOrigin.Item, cancellationToken);
            if (handling is null) return;
            LastHandlingCheck[card] = DateTimeOffset.UtcNow;
            await SuggestHandlingStartAsync(handling, cancellationToken);
            if (items.FirstOrDefault(i => i.Number == number) is { } item && CardHandlingRules.IsHandlingItem(item.Type, item.Status, item.PlanId)
                                                                       && CardHandlingRules.IsDone(item.Status))
                await SuggestAfterItemAsync(item, cancellationToken);
            await SuggestClosingAsync(card, items, cancellationToken);
            await PostItemsSituationAsync(card, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // O acompanhamento nunca atrapalha o item.
        }
    }

    /// <summary>
    /// Card tratado pelos itens antes da 0117 (79155) ou cujo item mudou fora deste servidor: na leitura das sugestões, registra
    /// o tratamento e avalia as sugestões — no máximo a cada 10 min por card.
    /// </summary>
    private async Task CheckHandlingAsync(string card, CancellationToken cancellationToken)
    {
        if (_workItems is null || !CardHandlingRules.IsDevOpsCard(card)) return;
        var now = DateTimeOffset.UtcNow;
        if (LastHandlingCheck.TryGetValue(card, out var last) && now - last < HandlingCheckInterval) return;
        LastHandlingCheck[card] = now;
        try
        {
            if (await _repository.GetCurrentPlanIdAsync(card, cancellationToken) is not null) return;
            var items = await ItemsAsync(card, cancellationToken);
            if (await EnsureHandlingAsync(card, items, CardHandlingOrigin.Legacy, cancellationToken) is not { } handling) return;
            await SuggestHandlingStartAsync(handling, cancellationToken);
            await SuggestClosingAsync(card, items, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Leitura das sugestões nunca falha por causa disso.
        }
    }

    /// <summary>Registro do tratamento sem plano — nasce com o 1º item de tratamento (null = o card não tem nenhum).</summary>
    private async Task<CardHandling?> EnsureHandlingAsync(string card, IReadOnlyList<WorkItemResponse> items, string origin, CancellationToken cancellationToken)
    {
        var existing = await _repository.FindCardHandlingAsync(card, cancellationToken);
        if (existing is not null) return existing;
        var first = items.Where(i => CardHandlingRules.IsHandlingItem(i.Type, i.Status, i.PlanId)).OrderBy(i => i.CreatedAt).FirstOrDefault();
        if (first is null) return null;
        var handling = new CardHandling(card, origin, first.CreatedBy, first.CreatedByName, null,
            origin == CardHandlingOrigin.Legacy ? first.CreatedAt : DateTimeOffset.UtcNow);
        _repository.AddCardHandling(handling);
        try
        {
            await _repository.SaveChangesAsync(cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Outra requisição registrou no mesmo instante (chave = card).
            _repository.ClearTracking();
            return await _repository.FindCardHandlingAsync(card, cancellationToken);
        }
        return handling;
    }

    // ================================================================ sugestões sem plano

    /// <summary>Começo do tratamento: as mesmas sugestões do plano de análise (estimativa inicial, publicar os resumos de espera).</summary>
    private async Task SuggestHandlingStartAsync(CardHandling handling, CancellationToken cancellationToken)
    {
        if (_devOps is null || handling.SuggestedAt is not null) return;
        try
        {
            var settings = await _devOps.GetAssistantSettingsAsync(cancellationToken);
            handling.MarkSuggested(DateTimeOffset.UtcNow);
            await _repository.SaveChangesAsync(cancellationToken);
            if (!settings.Enabled) return;
            if (await AddStartSuggestionsAsync(null, handling.CardNumber, handling.StartedByUserId, settings, cancellationToken))
                await NotifySuggestionAsync(handling.CardNumber, null, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // O assistente nunca atrapalha o tratamento.
        }
    }

    /// <summary>Item de tratamento concluído: lançar horas (uma vez por item).</summary>
    private async Task SuggestAfterItemAsync(WorkItemResponse item, CancellationToken cancellationToken)
    {
        if (_devOps is null) return;
        var key = $"log-hours:item-{item.Number}";
        if (await _repository.SuggestionExistsAsync(item.CardNumber, key, cancellationToken)) return;
        var settings = await _devOps.GetAssistantSettingsAsync(cancellationToken);
        if (!settings.Enabled) return;
        if (await AddSuggestionAsync(LogHoursSuggestion(null, item.CardNumber, key, $"#{item.Number} {item.Title}", settings,
                await _devOps.GetEffortAsync(item.CardNumber, cancellationToken)), cancellationToken))
            await NotifySuggestionAsync(item.CardNumber, null, cancellationToken);
    }

    /// <summary>
    /// Todos os itens de tratamento feitos, o Bug com pendência de fechamento no DevOps e nenhum item de fechamento: "Fechar o
    /// card pelo PRMake?" (uma vez por card).
    /// </summary>
    private async Task SuggestClosingAsync(string card, IReadOnlyList<WorkItemResponse> items, CancellationToken cancellationToken)
    {
        if (_devOps is null || _closing is null) return;
        var own = items.Where(i => CardHandlingRules.IsHandlingItem(i.Type, i.Status, i.PlanId)).ToList();
        if (own.Count == 0 || !own.All(i => CardHandlingRules.IsDone(i.Status)) || HasClosingItem(items)) return;
        if (await _repository.SuggestionExistsAsync(card, ExecutionSuggestionKind.Closing, cancellationToken)) return;
        var settings = await _devOps.GetAssistantSettingsAsync(cancellationToken);
        if (!settings.Enabled) return;
        if (await _devOps.GetClosingPendenciesAsync(card, cancellationToken) is not { IsBug: true, Missing.Count: > 0 } pending) return;
        var done = string.Join(", ", own.OrderBy(i => i.Number).Select(i => $"#{i.Number}"));
        if (await AddSuggestionAsync(new ExecutionSuggestion(null, card, ExecutionSuggestionKind.Closing, ExecutionSuggestionKind.Closing,
                "Fechar o card pelo PRMake?",
                $"Os itens da solução ({done}) terminaram e o card ainda está sem {Join(pending.Missing)} no DevOps. Monto o fechamento a " +
                "partir de tudo o que foi feito (todos os itens, chamados, PRs e a situação): texto do PRMake com o RCA, root cause, " +
                "classificação + Bug Type, resumo PT/EN na discussion e Remaining zerado. O card não muda de estado.",
                [new() { Key = "run", Label = "Fechar agora", Primary = true }, new() { Key = "create", Label = "Só montar o item" },
                 new() { Key = "skip", Label = "Agora não" }], DateTimeOffset.UtcNow), cancellationToken))
            await NotifySuggestionAsync(card, null, cancellationToken);
    }

    private async Task<(bool Ok, string? Result)> RunClosingSuggestionAsync(ExecutionSuggestion s, string action, ExecutionActor actor, CancellationToken cancellationToken)
    {
        if (_closing is null)
            return (false, "O fechamento pelos itens não está disponível neste servidor.");
        var (ok, message, _) = await _closing.CreateAsync(s.CardNumber, action == "run", actor, cancellationToken);
        return (ok, message);
    }

    /// <summary>Estimativa inicial e publicar os resumos de espera — no plano de análise e no começo do tratamento sem plano.</summary>
    private async Task<bool> AddStartSuggestionsAsync(Guid? planId, string card, Guid? owner, ExecutionAssistantSettings settings, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var added = false;
        var effort = await _devOps!.GetEffortAsync(card, cancellationToken);
        if (effort is { OriginalEstimate: null or 0m })
            added |= await AddSuggestionAsync(new ExecutionSuggestion(planId, card, ExecutionSuggestionKind.InitialEstimate, "initial-estimate",
                "Registrar a estimativa inicial?",
                "O card ainda não tem estimativa no DevOps. Registro a estimativa inicial configurada (Original Estimate e Remaining Work)" +
                $" — a média do time é {Hours(settings.AverageHours)} por card.",
                [new() { Key = "apply", Label = "Registrar estimativa", Primary = true }, new() { Key = "skip", Label = "Agora não" }], now), cancellationToken);

        var own = owner is { } o ? await _repository.GetSituationAutoPostAsync(o, cancellationToken) : null;
        if (own is null)
            added |= await AddSuggestionAsync(new ExecutionSuggestion(planId, card, ExecutionSuggestionKind.SituationAutoPost, "situation-auto-post",
                "Publicar os resumos de espera na discussion?",
                "Quando o card ficar esperando algo — chamado, replicar no ambiente, aprovação do PR, validação em QA — posso publicar " +
                "um resumo na discussion do DevOps e mantê-lo atualizado (sempre o mesmo comentário).",
                [new() { Key = "card", Label = "Sim, neste card", Primary = true }, new() { Key = "always", Label = "Sim, sempre" },
                 new() { Key = "no", Label = "Não, eu publico" }], now), cancellationToken);
        return added;
    }

    private static ExecutionSuggestion LogHoursSuggestion(Guid? planId, string card, string dedupKey, string what, ExecutionAssistantSettings settings, CardEffort? effort)
    {
        var h = settings.HoursPerStep;
        var text = $"*{what}* concluída.";
        if (effort is not null)
        {
            var completed = effort.CompletedWork ?? 0m;
            var remaining = effort.RemainingWork ?? 0m;
            text += $" Hoje o card tem {Hours(completed)} em Completed e {Hours(remaining)} em Remaining; lançando {Hours(h)} fica " +
                    $"{Hours(completed + h)} e {Hours(Math.Max(0m, remaining - h))}.";
            if (completed + h > settings.AverageHours)
                text += $" Passa da média do time ({Hours(settings.AverageHours)} por card) — vale conferir se a complexidade justifica.";
        }
        return new ExecutionSuggestion(planId, card, ExecutionSuggestionKind.LogHours, dedupKey, $"Lançar {Hours(h)} em Completed — {what}", text,
            [new() { Key = $"{h.ToString(CultureInfo.InvariantCulture)}h", Label = $"Lançar {Hours(h)}", Primary = true },
             new() { Key = $"{(h * 2).ToString(CultureInfo.InvariantCulture)}h", Label = $"Lançar {Hours(h * 2)}" },
             new() { Key = "skip", Label = "Agora não" }], DateTimeOffset.UtcNow);
    }

    // ================================================================ situação sem plano

    /// <summary>Situação do card sem plano, a partir dos itens (com o modo de publicação e o último publicado).</summary>
    private async Task<CardSituationResponse> BuildItemsSituationAsync(string card, CancellationToken cancellationToken)
    {
        var items = await ItemsAsync(card, cancellationToken);
        var situation = CardSituation.BuildFromItems(card, items);
        if (!items.Any(i => CardHandlingRules.IsHandlingItem(i.Type, i.Status, i.PlanId)))
            return situation;
        var handling = await _repository.FindCardHandlingAsync(card, cancellationToken);
        var settings = await QaSettingsAsync(cancellationToken);
        var chosen = handling?.SituationAutoPost;
        var own = chosen is null && handling?.StartedByUserId is { } owner ? await _repository.GetSituationAutoPostAsync(owner, cancellationToken) : null;
        situation.AutoPost = chosen ?? own ?? settings.PostSituationToDevOps;
        situation.AutoPostSource = chosen is not null ? "card" : own is not null ? "user" : "global";
        situation.PublishedAt = handling?.SituationPostedAt;
        situation.PublishedBy = handling?.SituationPostedBy;
        situation.PublishedMarkdown = handling?.SituationPostedText;
        situation.PublishPending = situation.Markdown != situation.PublishedMarkdown
                                   && CardSituationKind.PostToDevOps(situation, handling?.SituationCommentId is not null);
        return situation;
    }

    private async Task<CardSituationResponse> SetItemsSituationAutoPostAsync(string card, bool? autoPost, ExecutionActor actor, CancellationToken cancellationToken)
    {
        var handling = await EnsureHandlingAsync(card, await ItemsAsync(card, cancellationToken), CardHandlingOrigin.Item, cancellationToken)
                       ?? throw new ExecutionPlanNotFoundException("O card não tem plano nem itens de tratamento.");
        handling.SetSituationAutoPost(autoPost, DateTimeOffset.UtcNow);
        await _repository.SaveChangesAsync(cancellationToken);
        await NotifyHandlingAsync(card, ExecutionPlanRealTimeEvents.Actions.Situation, cancellationToken);
        if (autoPost == true)
            await PostItemsSituationAsync(card, cancellationToken);
        return await GetSituationAsync(card, false, cancellationToken);
    }

    private async Task<int> PublishItemsSituationAsync(string card, string? html, string? markdown, ExecutionActor actor, CancellationToken cancellationToken)
    {
        var handling = await EnsureHandlingAsync(card, await ItemsAsync(card, cancellationToken), CardHandlingOrigin.Item, cancellationToken)
                       ?? throw new ExecutionPlanNotFoundException("O card não tem plano nem itens de tratamento.");
        var situation = await GetSituationAsync(card, true, cancellationToken);
        var text = string.IsNullOrWhiteSpace(markdown) ? situation.Markdown : markdown.Trim();
        var body = string.IsNullOrWhiteSpace(html) ? SituationHtml.Build(text, DateTimeOffset.UtcNow, CardSituation.Brasilia) : html;
        int commentId;
        try
        {
            commentId = await _devOps!.UpsertCommentAsync(card, body, handling.SituationCommentId, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException and not DomainException)
        {
            throw new DomainException($"Não deu para publicar na discussion do DevOps: {e.Message}");
        }
        handling.SetSituationPosted(commentId, text, actor.Name, DateTimeOffset.UtcNow);
        await _repository.SaveChangesAsync(cancellationToken);
        await TryTimelineAsync(card, $"📣 **Situação publicada na discussion do DevOps** por {actor.Name}", actor, cancellationToken);
        await NotifyHandlingAsync(card, ExecutionPlanRealTimeEvents.Actions.Situation, cancellationToken);
        return commentId;
    }

    /// <summary>Publica sozinho a situação do card sem plano (mesma regra do plano: chamado/PR/QA, ou atualizar o comentário que existe).</summary>
    private async Task PostItemsSituationAsync(string card, CancellationToken cancellationToken)
    {
        if (_devOps is null) return;
        try
        {
            var handling = await _repository.FindCardHandlingAsync(card, cancellationToken);
            if (handling is null) return;
            var situation = await BuildItemsSituationAsync(card, cancellationToken);
            if (!situation.AutoPost || !CardSituationKind.PostToDevOps(situation, handling.SituationCommentId is not null)) return;
            if (situation.Markdown == handling.SituationPostedText) return;
            try
            {
                (situation.DevOpsState, situation.DevOpsColumn) = await _devOps.GetStateAsync(card, cancellationToken);
                CardSituation.Finish(situation);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Estado do DevOps é enfeite do resumo.
            }
            var html = SituationHtml.Build(situation, DateTimeOffset.UtcNow, CardSituation.Brasilia);
            var previous = handling.SituationCommentId;
            var id = await _devOps.UpsertCommentAsync(card, html, previous, cancellationToken);
            handling.SetSituationPosted(id, situation.Markdown, "PRMake (automático)", DateTimeOffset.UtcNow);
            await _repository.SaveChangesAsync(cancellationToken);
            if (id != previous)
                await TryTimelineAsync(card, $"📣 **Situação publicada na discussion do DevOps** ({situation.Title}) — o PRMake atualiza o mesmo comentário a cada mudança.",
                    SystemActor, cancellationToken);
            LastItemsDiscussionError.TryRemove(card, out _);
            await NotifyHandlingAsync(card, ExecutionPlanRealTimeEvents.Actions.Situation, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Sem plano não há log do plano para o aviso: fica no cartão da situação (Publicar), uma vez por erro.
            var error = e.Message.Length <= 300 ? e.Message : e.Message[..300];
            if (LastItemsDiscussionError.TryGetValue(card, out var last) && last == error) return;
            LastItemsDiscussionError[card] = error;
        }
    }

    // ================================================================ apoio

    private async Task<IReadOnlyList<WorkItemResponse>> ItemsAsync(string card, CancellationToken cancellationToken) =>
        _workItems is null ? [] : await _workItems.ListAsync(card, cancellationToken);

    private static bool HasClosingItem(IEnumerable<WorkItemResponse> items) =>
        items.Any(i => i.Type == WorkItemType.Closing && CardHandlingRules.IsHandlingItem(i.Type, i.Status, i.PlanId));

    private async Task TryTimelineAsync(string card, string markdown, ExecutionActor actor, CancellationToken cancellationToken)
    {
        try { await _timeline.WriteAsync(card, markdown, actor.UserId, actor.Name, cancellationToken); }
        catch (Exception e) when (e is not OperationCanceledException) { }
    }

    private async Task NotifyHandlingAsync(string card, string action, CancellationToken cancellationToken)
    {
        try
        {
            await _realTimeNotifier.NotifyGroupAsync(ExecutionPlanRealTimeEvents.Group(card), ExecutionPlanRealTimeEvents.EventPlanUpdated,
                new { cardNumber = card, planId = (Guid?)null, action, stepKey = (string?)null }, cancellationToken);
        }
        catch
        {
            // Tempo real é best-effort.
        }
    }

    private static string Join(IReadOnlyList<string> items) =>
        items.Count <= 1 ? string.Concat(items) : string.Join(", ", items.Take(items.Count - 1)) + " e " + items[^1];
}
