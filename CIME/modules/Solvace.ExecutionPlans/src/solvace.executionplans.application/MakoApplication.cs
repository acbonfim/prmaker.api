using System.Text;
using System.Text.Json;
using Cime.BuildingBlocks.RealTime;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.application;

/// <summary>0123: quem usa o Mako (sempre a dona da conversa) e os papéis do token.</summary>
public sealed record MakoActor(Guid UserId, string Name, IReadOnlyList<string> Roles)
{
    public string Key => MakoKey.Of(UserId);
    public string Profile => MakoCatalog.ProfileOf(Roles);
}

/// <summary>
/// 0123: Mako, o assistente pessoal. A conversa é a do especialista (chave <c>MAKO-&lt;id&gt;</c>, sempre sessão nova); aqui ficam
/// o feed, as tarefas (agenda/recorrência/monitores), a memória, os conectores, as permissões e o pacote de contexto. Tudo é
/// da própria pessoa: nenhum método lê ou grava o de outra.
/// </summary>
public class MakoApplication(
    IMakoRepository repo,
    ICaseChatRepository cases,
    IExecutionQueueApplication queue,
    IRealTimeNotifier realTime,
    IMakoHostContext? host = null) : IMakoRunSink
{
    /// <summary>Evento de tempo real no grupo da conversa (<c>execplan:MAKO-…</c>): <c>{ key, what }</c>, sem conteúdo.</summary>
    public const string Event = "makoUpdated";
    /// <summary>Tarefas do executor liberadas por tique (todas as pessoas).</summary>
    public const int TickBatch = 10;
    /// <summary>Mensagens recentes no pacote de contexto (cortadas) — o resto, só sob demanda.</summary>
    public const int ContextMessages = 6;
    public const int ContextMessageChars = 400;
    public const int ContextPinnedMemories = 12;
    public const int ContextMatchedMemories = 8;

    // ── Perfil e apresentação ────────────────────────────────────────────────────────────────────

    /// <summary>Garante o perfil e, na primeira vez, a apresentação do Mako (mensagem nº 1, sem IA).</summary>
    public async Task<MakoProfile> EnsureAsync(MakoActor actor, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var profile = await repo.GetProfileAsync(actor.UserId, ct);
        if (profile is null)
        {
            profile = new MakoProfile(actor.UserId, actor.Name, now);
            profile.SetRoles(actor.Roles, now);
            repo.AddProfile(profile);
            try { await repo.SaveChangesAsync(ct); }
            catch (ExecutionPlanConcurrencyException) { repo.ClearTracking(); profile = await repo.GetProfileAsync(actor.UserId, ct) ?? profile; }
            catch (Exception e) when (e is not OperationCanceledException && e.GetType().Name == "DbUpdateException")
            {
                repo.ClearTracking();
                profile = await repo.GetProfileAsync(actor.UserId, ct) ?? throw new DomainException("Não consegui preparar o Mako — tente de novo.");
            }
        }
        else
        {
            var renamed = !string.IsNullOrWhiteSpace(actor.Name) && profile.Name != actor.Name;
            if (renamed) profile.Rename(actor.Name, now);
            // 0133: os papéis ficam guardados para a varredura do servidor rodar os monitores com a identidade da pessoa.
            var changed = renamed;
            if (actor.Roles.Count > 0) changed |= profile.SetRoles(actor.Roles, now);
            if (changed) await repo.SaveChangesAsync(ct);
        }
        if (profile.IntroducedAt is null)
        {
            await IntroduceAsync(actor, profile, ct);
            await ActivateDefaultsAsync(actor, ct);
            profile = await repo.GetProfileAsync(actor.UserId, ct) ?? profile;
        }
        return profile;
    }

    /// <summary>Primeiro acesso: liga as tarefas prontas do perfil (o Mako começa adaptado; a pessoa desliga o que não quiser).</summary>
    private async Task ActivateDefaultsAsync(MakoActor actor, CancellationToken ct)
    {
        if ((await repo.GetTasksAsync(actor.UserId, ct)).Count > 0) return;
        foreach (var key in MakoCatalog.DefaultTemplates(actor.Roles))
        {
            try { await ActivateTemplateAsync(actor, key, ct); }
            catch (Exception e) when (e is DomainException or ExecutionForbiddenException) { repo.ClearTracking(); }
        }
    }

    private async Task IntroduceAsync(MakoActor actor, MakoProfile profile, CancellationToken ct)
    {
        var key = actor.Key;
        try
        {
            cases.ClearTracking();
            if (await cases.GetMaxMessageNumberAsync(key, ct) == 0)
            {
                var now = DateTimeOffset.UtcNow;
                cases.AddMessage(new CaseMessage(key, 1, CaseAuthorKind.Specialist, null, MakoValues.Name, CaseMessageKind.Text, WelcomeText(actor), false, now));
                if (await cases.GetChatAsync(key, ct) is null) cases.AddChat(new CaseChat(key, now));
                await cases.SaveChangesAsync(ct);
                await NotifyCaseAsync(key, ct);
            }
            // O repositório da conversa é o mesmo contexto: o ClearTracking acima soltou o perfil — relê para marcar.
            repo.ClearTracking();
            if (await repo.GetProfileAsync(actor.UserId, ct) is { } tracked)
            {
                tracked.MarkIntroduced(DateTimeOffset.UtcNow);
                await repo.SaveChangesAsync(ct);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Outra aba apresentou ao mesmo tempo — fica a dela.
            cases.ClearTracking();
        }
    }

    /// <summary>Apresentação do Mako: quem é e o que faz, pelo perfil da pessoa — curta, sem IA.</summary>
    public static string WelcomeText(MakoActor actor)
    {
        var first = (actor.Name ?? string.Empty).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "tudo bem";
        var sb = new StringBuilder();
        sb.AppendLine($"Oi, {first}! Eu sou o **Mako**, seu parceiro aqui no PRMake. 🦈");
        sb.AppendLine();
        sb.AppendLine("Fico do seu lado o dia todo: tiro dúvidas sobre o PRMake e a Solvace (Base Solvace e engenharia reversa), faço por você o que você " +
                      "faria no PRMake e fico de olho no que importa.");
        sb.AppendLine();
        sb.AppendLine(actor.Profile == MakoCatalog.Management
            ? "Para começar, posso **monitorar cards novos sem dono**, resumir a **semana dos seus épicos** e criar itens de trabalho nos épicos da Mesa."
            : "Para começar, posso **avisar quando responderem um card seu em Waiting for more information**, mostrar **cards parados** e **SLA em risco**, e lembrar de lançar as horas.");
        if (actor.Roles.Any(r => r is "admin" or "support"))
            sb.AppendLine("Também posso te avisar dos **PRs abertos no PRMake para revisar**, com diff, revisão com IA e aprovação sem sair daqui.");
        sb.AppendLine();
        sb.AppendLine("Dá para me pedir coisas para depois também — por exemplo: cole a mensagem do release manager e diga \"abre esses PRs amanhã às 8h\". " +
                      "Veja as sugestões na aba **Sugestões** e o que estou fazendo no **Feed**.");
        return sb.ToString().TrimEnd();
    }

    // ── Estado do botão ──────────────────────────────────────────────────────────────────────────

    public async Task<MakoStateResponse> StateAsync(MakoActor actor, CancellationToken ct)
    {
        var profile = await EnsureAsync(actor, ct);
        var key = actor.Key;
        var readers = await cases.GetReadersAsync(key, ct);
        var seen = readers.FirstOrDefault(r => r.UserId == actor.UserId)?.LastSeenNumber ?? 0;
        var recent = await cases.GetMessagesAsync(key, seen, 50, ct);
        var tasks = await repo.GetTasksAsync(actor.UserId, ct);
        var run = await queue.GetSpecialistRunAsync(key, ct);
        return new MakoStateResponse
        {
            Key = key,
            Unread = recent.Count(m => !m.FromPerson && m.DeletedAt is null),
            FeedUnread = await repo.CountFeedAfterAsync(actor.UserId, profile.FeedSeenAt, ct),
            SuggestionsOpen = (await repo.GetOpenSuggestionsAsync(actor.UserId, ct)).Count,
            Working = run is not null && run.Status is ExecutionRequestStatus.Queued or ExecutionRequestStatus.Claimed or ExecutionRequestStatus.Running,
            // Na fila (nenhuma máquina pegou ainda) é diferente de pensando: sem executor ligado o pedido espera.
            Activity = run is null ? null
                : run.Status is ExecutionRequestStatus.Claimed or ExecutionRequestStatus.Running ? run.CurrentActivity?.Label ?? "Pensando"
                : run.Status == ExecutionRequestStatus.Queued ? "Na fila do seu executor" : null,
            LastMessageAt = recent.LastOrDefault()?.CreatedAt,
            Profile = actor.Profile,
            Roles = actor.Roles.ToList(),
            ActiveTasks = tasks.Count(t => t.Enabled),
            NextRunAt = tasks.Where(t => t.Enabled && t.NextRunAt is not null).Min(t => t.NextRunAt)
        };
    }

    // ── Feed ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// O feed vivo: "Em destaque" (alta/urgente sem resolver, que entrou ou voltou há pouco — da mais importante para a menos) e
    /// o resto pela ordem de entrada/volta (o que voltou para a frente aparece de novo no topo).
    /// </summary>
    /// <param name="markSeen">false = só atualizar (tempo real em segundo plano): não zera as novidades do botão.</param>
    public async Task<MakoFeedResponse> FeedAsync(MakoActor actor, int take, DateTimeOffset? before, CancellationToken ct, bool markSeen = true)
    {
        var profile = await EnsureAsync(actor, ct);
        var now = DateTimeOffset.UtcNow;
        var items = await repo.GetFeedAsync(actor.UserId, Math.Clamp(take, 1, 100), before, ct);
        var response = new MakoFeedResponse();
        if (before is null)
        {
            var highlights = (await repo.GetHighlightCandidatesAsync(actor.UserId, ct)).Where(f => f.IsHighlight(now))
                .OrderByDescending(f => f.Priority).ThenByDescending(f => f.BumpedAt).Take(8).ToList();
            response.Highlights = highlights.Select(f => MakoFeedItemResponse.From(f, now)).ToList();
            var shown = highlights.Select(h => h.Id).ToHashSet();
            items = items.Where(f => !shown.Contains(f.Id)).ToList();
            if (markSeen)
            {
                profile.SeeFeed(now);
                await repo.SaveChangesAsync(ct);
            }
        }
        response.Items = items.Select(f => MakoFeedItemResponse.From(f, now)).ToList();
        return response;
    }

    /// <summary>
    /// Publica no feed (Mako pelo MCP, servidor). Com assinatura que já existe, o item é atualizado e volta para a frente — o
    /// que ainda é relevante não vira outro item.
    /// </summary>
    public async Task<MakoFeedItemResponse> PostFeedAsync(Guid userId, string kind, string title, string? body, string? icon, string? card,
        string? link, JsonElement? widget, string? action, Guid? taskId, long? runId, string? signature, CancellationToken ct, int priority = MakoPriority.Normal)
    {
        var now = DateTimeOffset.UtcNow;
        MakoFeedItem item;
        if (signature is { Length: > 0 } sig && await repo.GetFeedBySignatureAsync(userId, sig.Trim(), ct) is { } existing)
        {
            // A pessoa tirou do feed ou dispensou a ideia: o Mako não insiste no mesmo assunto.
            if (existing.DismissedAt is not null || existing.Status == MakoValues.SuggestionStatus.Dismissed)
                throw new DomainException("A pessoa dispensou este assunto — não traga de volta (aprenda com isso).");
            item = existing;
            item.Refresh(title, body, icon, card, link, widget, action, priority);
            item.Bump(now);
        }
        else
        {
            item = new MakoFeedItem(userId, kind, title, body, now, icon, card, link, widget, action, taskId, runId, signature, priority);
            repo.AddFeedItem(item);
        }
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(userId, "feed", ct);
        return MakoFeedItemResponse.From(item, now);
    }

    /// <summary>Marca como resolvido (deixou de valer) — o item desce no feed.</summary>
    public async Task<MakoFeedItemResponse> ResolveFeedAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var item = await repo.GetFeedItemAsync(userId, id, ct) ?? throw new ExecutionPlanNotFoundException("Aviso não encontrado.");
        item.Resolve(DateTimeOffset.UtcNow);
        item.MarkRead(DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(userId, "feed", ct);
        return MakoFeedItemResponse.From(item);
    }

    /// <summary>Traz de volta para a frente (o Mako achou que ainda importa).</summary>
    public async Task<MakoFeedItemResponse> BumpFeedAsync(Guid userId, Guid id, int? priority, CancellationToken ct)
    {
        var item = await repo.GetFeedItemAsync(userId, id, ct) ?? throw new ExecutionPlanNotFoundException("Aviso não encontrado.");
        if (priority is { } p)
            item.Refresh(item.Title, item.Body, item.Icon, item.Card, item.Link, null, item.Action, p);
        item.Bump(DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(userId, "feed", ct);
        return MakoFeedItemResponse.From(item);
    }

    public async Task<MakoFeedItemResponse> LikeAsync(MakoActor actor, Guid id, bool liked, CancellationToken ct)
    {
        var item = await repo.GetFeedItemAsync(actor.UserId, id, ct) ?? throw new ExecutionPlanNotFoundException("Aviso não encontrado.");
        item.Like(liked);
        item.MarkRead(DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        return MakoFeedItemResponse.From(item);
    }

    public async Task<int> ReadAsync(MakoActor actor, IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        var n = await repo.MarkFeedReadAsync(actor.UserId, ids, DateTimeOffset.UtcNow, ct);
        if (n > 0) await NotifyAsync(actor.UserId, "feed", ct);
        return n;
    }

    /// <summary>Tira do feed: item de monitor (com assinatura) fica como dispensado (não volta); o resto é apagado.</summary>
    public async Task DeleteFeedAsync(MakoActor actor, Guid id, CancellationToken ct)
    {
        var item = await repo.GetFeedItemAsync(actor.UserId, id, ct) ?? throw new ExecutionPlanNotFoundException("Aviso não encontrado.");
        if (item.Signature is null) repo.RemoveFeedItem(item);
        else item.Dismiss(DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(actor.UserId, "feed", ct);
    }

    /// <summary>
    /// Itens do feed para o Mako (id, assinatura, card, monitor) — para ele limpar o que pediram ("tira os cards sem dono de
    /// outras lanes") sem precisar que a pessoa dispense um por um. Só os que ainda estão no feed.
    /// </summary>
    public async Task<List<MakoFeedItemResponse>> ListFeedForMakoAsync(Guid userId, int take, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var items = await repo.GetFeedAsync(userId, Math.Clamp(take, 1, 100), null, ct);
        return items.Select(f => MakoFeedItemResponse.From(f, now)).ToList();
    }

    /// <summary>
    /// Tira do feed por filtro (o mesmo que a pessoa faria no "x"): ids, card, prefixo da assinatura ("unassigned:") ou tarefa.
    /// Exige ao menos um filtro. Devolve quantos saíram.
    /// </summary>
    public async Task<int> DismissFeedWhereAsync(Guid userId, IReadOnlyCollection<Guid>? ids, string? card, string? signaturePrefix, Guid? taskId,
        CancellationToken ct)
    {
        if ((ids is null || ids.Count == 0) && string.IsNullOrWhiteSpace(card) && string.IsNullOrWhiteSpace(signaturePrefix) && taskId is null)
            throw new DomainException("Informe o que tirar: ids, card, signaturePrefix ou taskId.");
        var now = DateTimeOffset.UtcNow;
        var cardKey = card?.Trim().TrimStart('#');
        var items = await repo.GetFeedForUpdateAsync(userId, 200, ct);
        var hit = items.Where(f =>
            (ids is { Count: > 0 } && ids.Contains(f.Id))
            || (!string.IsNullOrEmpty(cardKey) && string.Equals(f.Card, cardKey, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(signaturePrefix) && f.Signature is { } sig && sig.StartsWith(signaturePrefix.Trim(), StringComparison.Ordinal))
            || (taskId is { } t && f.TaskId == t)).ToList();
        foreach (var f in hit)
        {
            if (f.Signature is null) repo.RemoveFeedItem(f);
            else f.Dismiss(now);
        }
        if (hit.Count > 0)
        {
            await repo.SaveChangesAsync(ct);
            await NotifyAsync(userId, "feed", ct);
        }
        return hit.Count;
    }

    /// <summary>A pessoa agiu pelo item (aprovou/mesclou o PR): dispensa o item da assinatura.</summary>
    public async Task DismissSignatureAsync(Guid userId, string signature, CancellationToken ct)
    {
        if (await repo.GetFeedBySignatureAsync(userId, signature, ct) is not { } item) return;
        item.Dismiss(DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(userId, "feed", ct);
    }

    /// <summary>Aceita ou dispensa a sugestão; aceitar devolve o texto que vai para a conversa (a tela manda como mensagem).</summary>
    public async Task<MakoFeedItemResponse> DecideAsync(MakoActor actor, Guid id, bool accept, CancellationToken ct)
    {
        var item = await repo.GetFeedItemAsync(actor.UserId, id, ct) ?? throw new ExecutionPlanNotFoundException("Sugestão não encontrada.");
        item.Decide(accept, DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(actor.UserId, "feed", ct);
        return MakoFeedItemResponse.From(item);
    }

    // ── Tarefas ──────────────────────────────────────────────────────────────────────────────────

    public async Task<List<MakoTaskResponse>> TasksAsync(MakoActor actor, CancellationToken ct) =>
        (await repo.GetTasksAsync(actor.UserId, ct)).Select(MakoTaskResponse.From).ToList();

    public async Task<MakoTaskResponse> SaveTaskAsync(MakoActor actor, Guid? id, MakoTaskInput input, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        MakoTask task;
        if (id is { } existing)
            task = await repo.GetTaskAsync(actor.UserId, existing, ct) ?? throw new ExecutionPlanNotFoundException("Tarefa não encontrada.");
        else
        {
            if ((await repo.GetTasksAsync(actor.UserId, ct)).Count >= MakoTask.MaxPerUser)
                throw new DomainException($"Você já tem {MakoTask.MaxPerUser} tarefas — apague as que não usa antes de criar outra.");
            task = new MakoTask(actor.UserId, actor.Name, input.TemplateKey, now);
            repo.AddTask(task);
        }
        var kind = input.Kind ?? task.Kind;
        // Monitor só do catálogo (o radar do servidor sabe o que consultar) ou lembrete (sem IA).
        if (kind == MakoValues.TaskKind.Monitor && !MakoCatalog.IsServerMonitor(task.TemplateKey ?? input.TemplateKey))
        {
            if (id is null && string.IsNullOrEmpty(input.TemplateKey)) task = Reminder(task);
            else if (!MakoCatalog.IsServerMonitor(task.TemplateKey))
                throw new DomainException("Monitor só das tarefas prontas ou lembrete — para algo novo, use uma tarefa recorrente.");
        }
        task.Define(input.Title ?? task.Title, input.Instruction ?? task.Instruction, kind, input.Schedule ?? task.Schedule, input.Level ?? task.Level,
            input.Enabled ?? (id is null || task.Enabled), now);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(actor.UserId, "tasks", ct);
        return MakoTaskResponse.From(task);
    }

    private static MakoTask Reminder(MakoTask task)
    {
        task.MarkReminder();
        return task;
    }

    public async Task DeleteTaskAsync(MakoActor actor, Guid id, CancellationToken ct)
    {
        var task = await repo.GetTaskAsync(actor.UserId, id, ct) ?? throw new ExecutionPlanNotFoundException("Tarefa não encontrada.");
        repo.RemoveTask(task);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(actor.UserId, "tasks", ct);
    }

    public async Task<MakoTaskResponse> SkipTaskAsync(MakoActor actor, Guid id, CancellationToken ct)
    {
        var task = await repo.GetTaskAsync(actor.UserId, id, ct) ?? throw new ExecutionPlanNotFoundException("Tarefa não encontrada.");
        task.Skip(DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(actor.UserId, "tasks", ct);
        return MakoTaskResponse.From(task);
    }

    public async Task<MakoTaskResponse> ToggleTaskAsync(MakoActor actor, Guid id, bool enabled, CancellationToken ct)
    {
        var task = await repo.GetTaskAsync(actor.UserId, id, ct) ?? throw new ExecutionPlanNotFoundException("Tarefa não encontrada.");
        task.SetEnabled(enabled, DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(actor.UserId, "tasks", ct);
        return MakoTaskResponse.From(task);
    }

    public async Task<List<MakoTaskRunResponse>> RunsAsync(MakoActor actor, Guid? taskId, int take, CancellationToken ct) =>
        (await repo.GetRunsAsync(actor.UserId, taskId, Math.Clamp(take, 1, 200), ct)).Select(MakoTaskRunResponse.From).ToList();

    /// <summary>0124: opções da tarefa (ex.: de quem receber os PRs para revisar).</summary>
    public async Task<MakoTaskResponse> SetTaskOptionsAsync(MakoActor actor, Guid id, MakoTaskOptions options, CancellationToken ct)
    {
        var task = await repo.GetTaskAsync(actor.UserId, id, ct) ?? throw new ExecutionPlanNotFoundException("Tarefa não encontrada.");
        task.SetOptions(options, DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(actor.UserId, "tasks", ct);
        return MakoTaskResponse.From(task);
    }

    // ── Sugestões (tarefas prontas) ──────────────────────────────────────────────────────────────

    public async Task<MakoSuggestionsResponse> SuggestionsAsync(MakoActor actor, CancellationToken ct)
    {
        var tasks = await repo.GetTasksAsync(actor.UserId, ct);
        var profile = actor.Profile;
        var reviewer = CanReviewPullRequests(actor.Roles);
        return new MakoSuggestionsResponse
        {
            Templates = MakoCatalog.Templates
                .Where(t => t.Key != MakoCatalog.PrReviewTemplate || reviewer)
                .Select(t =>
                {
                    var task = tasks.FirstOrDefault(x => x.TemplateKey == t.Key);
                    return new MakoTemplateResponse(t.Key, t.Icon, t.Title, t.Description, t.Kind, t.Every, t.Time, t.Hours, t.Level, t.Roles,
                        t.Roles.Contains(profile), task?.Id, task?.Enabled == true,
                        MakoCatalog.IsRealtimeMonitor(t.Key) ? "Em tempo real" : MakoScheduleText.Of(t.Every, t.Time, null, t.Hours));
                })
                .OrderByDescending(t => t.Recommended).ToList(),
            Suggestions = (await repo.GetOpenSuggestionsAsync(actor.UserId, ct)).Select(MakoFeedItemResponse.From).ToList()
        };
    }

    /// <summary>PRs para revisar: quem desenvolve e revisa (0133: user também — a barra do topo mostra os PRs aos devs; ligado por padrão só para support e admin).</summary>
    public static bool CanReviewPullRequests(IEnumerable<string> roles) => roles.Any(r => r is "admin" or "support" or "user");

    /// <summary>Ativa uma tarefa pronta (ou religa a que já existe).</summary>
    public async Task<MakoTaskResponse> ActivateTemplateAsync(MakoActor actor, string key, CancellationToken ct)
    {
        var t = MakoCatalog.Template(key) ?? throw new ExecutionPlanNotFoundException($"Tarefa pronta '{key}' não existe.");
        if (t.Key == MakoCatalog.PrReviewTemplate && !CanReviewPullRequests(actor.Roles))
            throw new ExecutionForbiddenException("PRs para revisar é para quem desenvolve e revisa (user, support e admin).");
        var existing = (await repo.GetTasksAsync(actor.UserId, ct)).FirstOrDefault(x => x.TemplateKey == t.Key);
        if (existing is not null)
            return await ToggleTaskAsync(actor, existing.Id, true, ct);
        return await SaveTaskAsync(actor, null, new MakoTaskInput
        {
            Title = t.Title,
            Instruction = t.Instruction,
            Kind = t.Kind,
            Level = t.Level,
            TemplateKey = t.Key,
            Schedule = new MakoSchedule { Every = t.Every, Time = t.Time, Hours = t.Hours, Weekdays = t.Every == MakoValues.Every.Weekly ? "1" : null },
            Enabled = true
        }, ct);
    }

    // ── Conectores ───────────────────────────────────────────────────────────────────────────────

    public async Task<List<MakoConnectorResponse>> ConnectorsAsync(MakoActor actor, CancellationToken ct)
    {
        var mine = await repo.GetConnectorsAsync(actor.UserId, ct);
        var granted = await GrantedMachinePermissionsAsync(actor.UserId, ct);
        return MakoCatalog.Connectors.Select(c =>
        {
            var row = mine.FirstOrDefault(x => x.Key == c.Key);
            var enabled = row?.Enabled == true;
            var status = !enabled ? "off" : c.Needs.All(n => granted.Contains(n)) ? "on" : "needs-permission";
            // 0126: Calendário com a agenda ao vivo — o vigia do executor manda a foto; o cartão mostra se está em dia.
            string? detail = null;
            DateTimeOffset? synced = null;
            if (enabled && c.Key == "calendar" && row is not null)
            {
                var a = row.Agenda();
                synced = a.SyncedAt;
                if (a.Error is { Length: > 0 }) { detail = a.ErrorMessage ?? "Não consegui ler a agenda nesta máquina."; status = "needs-permission"; }
                else if (a.SyncedAt is { } at)
                {
                    detail = $"Agenda ao vivo: {a.Events.Count} {(a.Events.Count == 1 ? "compromisso" : "compromissos")} nos próximos 7 dias{(a.Host is { Length: > 0 } h ? " · " + h : string.Empty)}";
                    status = "on";
                }
                else detail = "Esperando o executor da sua máquina mandar a agenda (em até 5 min, com ele ligado).";
            }
            return new MakoConnectorResponse(c.Key, c.Name, c.Icon, c.Description, enabled, status, c.Needs, row?.LastUsedAt, detail, synced);
        }).ToList();
    }

    public async Task<List<MakoConnectorResponse>> SetConnectorAsync(MakoActor actor, string key, bool enabled, CancellationToken ct)
    {
        var def = MakoCatalog.Connector(key) ?? throw new ExecutionPlanNotFoundException($"Conector '{key}' não existe.");
        var row = (await repo.GetConnectorsAsync(actor.UserId, ct)).FirstOrDefault(x => x.Key == def.Key);
        if (row is null)
        {
            row = new MakoConnector(actor.UserId, def.Key, DateTimeOffset.UtcNow);
            repo.AddConnector(row);
        }
        var turnedOn = enabled && !row.Enabled;
        row.SetEnabled(enabled, DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(actor.UserId, "connectors", ct);
        if (turnedOn) await ConnectorTurnedOnAsync(actor, def, ct);
        return await ConnectorsAsync(actor, ct);
    }

    /// <summary>
    /// 0124: ligou um conector — o Mako já usa (a pessoa não fica esperando a próxima manhã): o Calendário liga e roda agora o
    /// "Preparar minhas reuniões" (o Mako confere a permissão da máquina na mesma vez); o feed conta o que vai acontecer.
    /// </summary>
    private async Task ConnectorTurnedOnAsync(MakoActor actor, MakoConnectorDef def, CancellationToken ct)
    {
        try
        {
            var calendar = def.Key == "calendar";
            await PostFeedAsync(actor.UserId, MakoValues.FeedKind.Notice, $"{def.Name} ligado",
                calendar ? "Vou ler a sua agenda agora e avisar antes de cada reunião — a daily com o resumo do seu dia."
                    : def.Key == "outlook"
                        ? "No Mac eu leio pelo app Mail com a conta da empresa (Ajustes do Sistema → Contas de Internet → Microsoft Exchange, com Mail ligado); no Windows, pelo Outlook. O Outlook na Web eu não consigo ler."
                        : "Já posso usar quando você pedir na conversa. Na primeira vez a sua máquina pode pedir permissão: é só permitir.",
                def.Icon, null, null, null, null, null, null, $"conector:{def.Key}:{DateTimeOffset.UtcNow:yyyyMMddHHmm}", ct, MakoPriority.Normal);
            if (!calendar) return;
            var agenda = await ActivateTemplateAsync(actor, MakoCatalog.AgendaTemplate, ct);
            repo.ClearTracking();
            if (!agenda.Running) await RunNowAsync(actor, agenda.Id, null, ct);
        }
        catch (Exception e) when (e is DomainException or ExecutionForbiddenException or ExecutionPlanNotFoundException)
        {
            repo.ClearTracking();
        }
    }

    private async Task<HashSet<string>> GrantedMachinePermissionsAsync(Guid userId, CancellationToken ct) =>
        (await repo.GetDevicesAsync(userId, ct))
            .Where(d => d.Scope == MakoValues.PermissionScope.Machine)
            .SelectMany(d => d.Permissions().Where(p => p.Value.State == MakoValues.PermissionState.Granted).Select(p => p.Key))
            .ToHashSet();

    // ── Memória ──────────────────────────────────────────────────────────────────────────────────

    public async Task<List<MakoMemoryResponse>> MemoriesAsync(MakoActor actor, CancellationToken ct) =>
        (await repo.GetMemoriesAsync(actor.UserId, ct)).Select(MakoMemoryResponse.From).ToList();

    // ── Importar memória (0129) ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Botão "Importar memória": põe na conversa o pedido da pessoa (cartão + "Vamos lá!") e a resposta do Mako com o comando
    /// para colar na outra IA — sem IA, na hora. Devolve o número da resposta (a tela rola até ela).
    /// </summary>
    public async Task<int> StartMemoryImportAsync(MakoActor actor, CancellationToken ct)
    {
        await EnsureAsync(actor, ct);
        var key = actor.Key;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                cases.ClearTracking();
                var now = DateTimeOffset.UtcNow;
                var n = await cases.GetMaxMessageNumberAsync(key, ct);
                var asked = new CaseMessage(key, n + 1, CaseAuthorKind.Person, actor.UserId, actor.Name, CaseMessageKind.Text, MakoMemoryImport.Said, false, now);
                asked.SetIntent(MakoMemoryImport.Intent());
                var reply = new CaseMessage(key, n + 2, CaseAuthorKind.Specialist, null, MakoValues.Name, CaseMessageKind.Text, MakoMemoryImport.Reply(), false,
                    now.AddMilliseconds(1));
                cases.AddMessage(asked);
                cases.AddMessage(reply);
                if (await cases.GetChatAsync(key, ct) is null) cases.AddChat(new CaseChat(key, now));
                await cases.SaveChangesAsync(ct);
                await NotifyCaseAsync(key, ct);
                return n + 2;
            }
            catch (Exception e) when (e is not OperationCanceledException && e is not DomainException && attempt < 2)
            {
                // Outra mensagem pegou o mesmo número ao mesmo tempo — tenta com o próximo.
            }
        }
    }

    /// <summary>
    /// A importação grava tudo de uma vez (o que a pessoa deixou na lista): sem repetidos, origem "import", no máximo
    /// <see cref="MakoMemoryImport.MaxItems"/>. Abre espaço tirando as mais antigas não fixadas que o Mako gravou sozinho.
    /// </summary>
    public async Task<MakoMemoryImportResult> ImportMemoriesAsync(Guid userId, IEnumerable<(string? Text, string? Kind, bool Pinned)> items, CancellationToken ct)
    {
        var all = await repo.GetMemoriesAsync(userId, ct);
        var list = MakoMemoryImport.Clean(items, all.Select(m => m.Text));
        var asked = items.Count();
        if (list.Count == 0) return new MakoMemoryImportResult(0, asked, all.Count);
        var room = MakoMemory.MaxPerUser - all.Count;
        if (room < list.Count)
        {
            var drop = all.Where(m => !m.Pinned && m.Source is MakoValues.MemorySource.Mako or MakoValues.MemorySource.Daily)
                .OrderBy(m => m.UpdatedAt).Take(list.Count - room).ToList();
            foreach (var d in drop) repo.RemoveMemory(d);
            room += drop.Count;
            if (room <= 0) throw new DomainException($"A memória do Mako está cheia ({MakoMemory.MaxPerUser}) — apague algumas em Mako → Memória.");
            list = list.Take(room).ToList();
        }
        var now = DateTimeOffset.UtcNow;
        // Fixadas: no máximo 6 da importação (o pacote de contexto leva até 12 fixadas).
        var pins = 0;
        foreach (var (text, kind, pinned) in list)
        {
            var pin = pinned && pins < 6;
            if (pin) pins++;
            repo.AddMemory(new MakoMemory(userId, text, kind, pin, MakoValues.MemorySource.Import, now));
        }
        await repo.SaveChangesAsync(ct);
        return new MakoMemoryImportResult(list.Count, asked - list.Count, all.Count + list.Count);
    }

    /// <summary>A importação esperando a resposta da outra IA (o pedido dos últimos 2 dias, sem memória importada depois dele).</summary>
    private async Task<DateTimeOffset?> OpenImportAsync(string key, IReadOnlyList<MakoMemory> memories, CancellationToken ct)
    {
        var since = DateTimeOffset.UtcNow - MakoMemoryImport.OpenFor;
        var recent = await cases.GetMessagesAsync(key, null, 12, ct);
        var asked = recent.Where(m => m.FromPerson && m.CreatedAt >= since && m.Intent?.Key == MakoMemoryImport.IntentKey).MaxBy(m => m.CreatedAt);
        if (asked is null) return null;
        return memories.Any(m => m.Source == MakoValues.MemorySource.Import && m.CreatedAt >= asked.CreatedAt) ? null : asked.CreatedAt;
    }

    public async Task<MakoMemoryResponse> SaveMemoryAsync(Guid userId, Guid? id, string? text, string? kind, bool? pinned, string source, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        MakoMemory memory;
        if (id is { } existing)
        {
            memory = await repo.GetMemoryAsync(userId, existing, ct) ?? throw new ExecutionPlanNotFoundException("Memória não encontrada.");
            memory.Update(text, kind, pinned, now);
        }
        else
        {
            var all = await repo.GetMemoriesAsync(userId, ct);
            var t = (text ?? string.Empty).Trim();
            if (all.FirstOrDefault(m => string.Equals(m.Text, t, StringComparison.OrdinalIgnoreCase)) is { } same)
                return MakoMemoryResponse.From(same);
            if (all.Count >= MakoMemory.MaxPerUser)
            {
                // Cheio: sai a mais antiga não fixada que o Mako gravou sozinho.
                var drop = all.Where(m => !m.Pinned && m.Source != MakoValues.MemorySource.Person).MinBy(m => m.UpdatedAt)
                           ?? throw new DomainException($"A memória do Mako está cheia ({MakoMemory.MaxPerUser}) — apague algumas.");
                repo.RemoveMemory(drop);
            }
            memory = new MakoMemory(userId, t, kind, pinned ?? false, source, now);
            repo.AddMemory(memory);
        }
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(userId, "memory", ct);
        return MakoMemoryResponse.From(memory);
    }

    public async Task DeleteMemoryAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var memory = await repo.GetMemoryAsync(userId, id, ct) ?? throw new ExecutionPlanNotFoundException("Memória não encontrada.");
        repo.RemoveMemory(memory);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(userId, "memory", ct);
    }

    // ── Permissões ───────────────────────────────────────────────────────────────────────────────

    public async Task<MakoPermissionsResponse> PermissionsAsync(Guid userId, CancellationToken ct) => new()
    {
        Catalog = MakoCatalog.Permissions.Select(p => new MakoPermissionDefResponse(p.Key, p.Name, p.Icon, p.Scope, p.Description)).ToList(),
        Devices = (await repo.GetDevicesAsync(userId, ct)).Select(d => new MakoDeviceResponse(d.Device, d.Scope, d.Label,
            d.Permissions().Select(p => new MakoPermissionValue(p.Key, p.Value.State, p.Value.ChangedAt)).OrderBy(p => p.Key).ToList(), d.SeenAt)).ToList()
    };

    public async Task<MakoPermissionsResponse> ReportPermissionsAsync(Guid userId, string device, string scope, string? label,
        IReadOnlyList<(string Key, string State)> states, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var d = (device ?? string.Empty).Trim();
        var row = (await repo.GetDevicesAsync(userId, ct)).FirstOrDefault(x => x.Device == d);
        if (row is null)
        {
            row = new MakoDevicePermission(userId, d, scope, now);
            repo.AddDevice(row);
        }
        else if (row.Scope != MakoValues.Normalize(scope, MakoValues.PermissionScope.All, "Tipo de dispositivo"))
            throw new DomainException("Este dispositivo já foi registrado com outro tipo.");
        row.Report(label, states, now);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(userId, "permissions", ct);
        return await PermissionsAsync(userId, ct);
    }

    // ── Tique: tarefas do executor (todas as pessoas) e monitores do servidor (a pessoa que chamou) ────

    /// <summary>
    /// Tarefas recorrentes/uma vez cujo horário chegou: cada uma vira uma execução e um pedido na conversa do Mako da
    /// pessoa (máquina dela; nível da tarefa). Chamado no tique da 0103 (sinais de vida dos executores).
    /// </summary>
    public async Task<int> ReleaseDueAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var due = await repo.GetDueTasksAsync(now, TickBatch, null, serverMonitors: false, ct);
        var released = 0;
        // 0126: "1 h antes" de cada reunião de quem tem a agenda ao vivo (sem IA).
        try { released += await ReleaseAgendaRemindersAsync(ct); }
        catch (Exception e) when (e is not OperationCanceledException) { repo.ClearTracking(); }
        foreach (var task in due)
        {
            try
            {
                await StartAgentRunAsync(task, "schedule", ct);
                released++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                repo.ClearTracking();
            }
        }
        return released;
    }

    /// <summary>"Executar agora": tarefa do executor vira pedido; monitor roda na hora (com o radar do host).</summary>
    public async Task<MakoTaskRunResponse?> RunNowAsync(MakoActor actor, Guid id, IMakoRadar? radar, CancellationToken ct)
    {
        var task = await repo.GetTaskAsync(actor.UserId, id, ct) ?? throw new ExecutionPlanNotFoundException("Tarefa não encontrada.");
        if (task.ActiveRequestId is not null) throw new DomainException("Esta tarefa já está rodando.");
        if (task.Kind == MakoValues.TaskKind.Monitor)
        {
            if (radar is null) throw new DomainException("O radar não está disponível agora — tente de novo.");
            return await RunMonitorAsync(task, radar, "manual", ct);
        }
        return await StartAgentRunAsync(task, "manual", ct);
    }

    private async Task<MakoTaskRunResponse> StartAgentRunAsync(MakoTask task, string trigger, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var run = new MakoTaskRun(task, trigger, null, now);
        repo.AddRun(run);
        task.Started(null, now);
        await repo.SaveChangesAsync(ct);
        var key = MakoKey.Of(task.UserId);
        ExecutionRequest? request = null;
        try
        {
            request = await queue.EnqueueSpecialistAsync(key, new ExecutionActor(task.UserId, task.UserName, false), [(task.UserId, task.UserName)],
                task.Level == MakoRouter.Deep, ct, deepModel: task.Level == MakoRouter.Deep, route: task.Level);
        }
        catch (DomainException e)
        {
            run.Finish(MakoValues.RunStatus.Failed, e.Message, 0, DateTimeOffset.UtcNow);
            task.Finished(MakoValues.RunStatus.Failed, DateTimeOffset.UtcNow);
            await repo.SaveChangesAsync(ct);
            await NotifyAsync(task.UserId, "tasks", ct);
            return MakoTaskRunResponse.From(run);
        }
        if (request is not null)
        {
            // A fila limpa o rastreamento do contexto (é o mesmo da conversa): relê a execução e a tarefa para ligar o pedido.
            repo.ClearTracking();
            if ((await repo.GetOpenRunsAsync(task.UserId, ct)).FirstOrDefault(r => r.Id == run.Id) is { } tracked)
            {
                tracked.AttachRequest(request.Id);
                run = tracked;
            }
            if (await repo.GetTaskAsync(task.UserId, task.Id, ct) is { } current)
                current.Attach(request.Id);
            await repo.SaveChangesAsync(ct);
        }
        await NotifyAsync(task.UserId, "tasks", ct);
        return MakoTaskRunResponse.From(run);
    }

    /// <summary>
    /// Monitores devidos da pessoa (tela aberta, ou a varredura do servidor com a identidade dela): roda o radar e só avisa no
    /// feed o que é novo. Pela agenda de cada um e, com <paramref name="wake"/> (o vigia do relay viu mudança), na hora: PRs quando
    /// os repositórios mudaram, os monitores de card quando cards mudaram. Sem <paramref name="wake"/> (tique da tela), os
    /// monitores "em tempo real" seguem o intervalo deles.
    /// </summary>
    public async Task<int> RunDueMonitorsAsync(MakoActor actor, IMakoRadar radar, CancellationToken ct, MakoWake? wake = null)
    {
        var now = DateTimeOffset.UtcNow;
        var tasks = await repo.GetTasksAsync(actor.UserId, ct);
        var due = tasks.Where(t => t.Kind == MakoValues.TaskKind.Monitor && t.Enabled && t.ActiveRequestId is null && ShouldRun(t, now, wake))
            .OrderBy(t => t.NextRunAt).Take(6).ToList();
        var found = 0;
        foreach (var task in due)
        {
            try
            {
                found += (await RunMonitorAsync(task, radar, wake is null ? "schedule" : "watch", ct)).Findings;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                repo.ClearTracking();
            }
        }
        return found;
    }

    /// <summary>O monitor roda agora? Pela agenda sempre; pelo vigia (PRs/cards mudaram) ou pelo intervalo do tempo real.</summary>
    public static bool ShouldRun(MakoTask t, DateTimeOffset now, MakoWake? wake)
    {
        if (t.IsDue(now)) return true;
        var since = t.LastRunAt is { } last ? now - last : TimeSpan.MaxValue;
        if (MakoCatalog.IsRealtimeMonitor(t.TemplateKey))
            return wake is null ? since >= MakoCatalog.RealtimeInterval : wake.Prs && since >= MakoCatalog.WatchMinInterval;
        return wake is { Cards: true } && MakoCatalog.IsCardEventMonitor(t.TemplateKey) && since >= MakoCatalog.CardWatchInterval;
    }

    /// <summary>
    /// 0133: lembrete com hora (reunião) que já passou deixa de valer — sai do destaque e desce no feed (resolvido). Vale a hora
    /// do fim, ou 1 h depois do início.
    /// </summary>
    public async Task<int> ResolvePastRemindersAsync(Guid userId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var resolved = 0;
        foreach (var item in await repo.GetOpenRemindersAsync(userId, ct))
        {
            if (CountdownEnd(item.WidgetJson) is not { } end || end > now) continue;
            item.Resolve(now);
            resolved++;
        }
        if (resolved > 0)
        {
            await repo.SaveChangesAsync(ct);
            await NotifyAsync(userId, "feed", ct);
        }
        return resolved;
    }

    /// <summary>Fim do compromisso do cartão (<c>end</c>, ou <c>at</c> + 1 h); null = não é cartão com hora.</summary>
    public static DateTimeOffset? CountdownEnd(string? widgetJson)
    {
        if (string.IsNullOrEmpty(widgetJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(widgetJson);
            var w = doc.RootElement;
            if (w.ValueKind != JsonValueKind.Object || !w.TryGetProperty("type", out var type) || type.GetString() != "countdown") return null;
            static DateTimeOffset? Read(JsonElement w, string name) =>
                w.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(v.GetString(),
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
            var at = Read(w, "at");
            var end = Read(w, "end");
            return end is { } e && at is { } a && e > a ? e : at?.AddHours(1);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>0133: filtros do monitor "PRs para revisar" da pessoa (autores, repositórios) — a caixa de PRs da barra segue os mesmos.</summary>
    public async Task<MakoTaskOptions> PrOptionsAsync(Guid userId, CancellationToken ct) =>
        (await repo.GetTasksAsync(userId, ct)).Where(t => t.TemplateKey == MakoCatalog.PrReviewTemplate)
        .OrderByDescending(t => t.Enabled).Select(t => t.Options()).FirstOrDefault() ?? new MakoTaskOptions();

    /// <summary>0133: a caixa de PRs mudou (aprovou, mesclou, auto-merge) — a barra do topo relê.</summary>
    public Task NotifyPrsAsync(Guid userId, CancellationToken ct) => NotifyAsync(userId, "prs", ct);

    /// <summary>0133: login do GitHub da pessoa (aprendido pela varredura com o token dela).</summary>
    public async Task SetGitHubLoginAsync(Guid userId, string? login, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(login) || await repo.GetProfileAsync(userId, ct) is not { } profile) return;
        if (profile.SetGitHubLogin(login, DateTimeOffset.UtcNow)) await repo.SaveChangesAsync(ct);
    }

    private async Task<MakoTaskRunResponse> RunMonitorAsync(MakoTask task, IMakoRadar radar, string trigger, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var run = new MakoTaskRun(task, trigger, null, now);
        repo.AddRun(run);
        task.Started(null, now);
        await repo.SaveChangesAsync(ct);

        string status;
        string summary;
        var fresh = new List<MakoFinding>();
        try
        {
            if (task.TemplateKey is MakoCatalog.ReminderTemplate or MakoCatalog.HoursTemplate)
            {
                var item = new MakoFeedItem(task.UserId, MakoValues.FeedKind.Reminder, task.Title, task.Instruction, DateTimeOffset.UtcNow,
                    task.TemplateKey == MakoCatalog.HoursTemplate ? "schedule" : "notifications_active", taskId: task.Id, runId: run.Id);
                repo.AddFeedItem(item);
                status = MakoValues.RunStatus.Done;
                summary = "Lembrete no feed.";
            }
            else
            {
                var findings = await radar.ScanAsync(task, ct);
                var (n, back, resolved) = await ApplyFindingsAsync(task, run, findings, ct);
                fresh = findings.Take(n).ToList();
                status = n + back > 0 ? MakoValues.RunStatus.Done : MakoValues.RunStatus.Quiet;
                summary = n + back + resolved == 0
                    ? $"Nada novo ({findings.Count} já no feed)."
                    : string.Join(", ", new[]
                    {
                        n > 0 ? $"{n} novo(s)" : null,
                        back > 0 ? $"{back} de volta para a frente" : null,
                        resolved > 0 ? $"{resolved} resolvido(s)" : null
                    }.Where(x => x is not null)) + ".";
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            status = MakoValues.RunStatus.Failed;
            summary = e.Message.Length <= 500 ? e.Message : e.Message[..500];
        }
        run.Finish(status, summary, fresh.Count, DateTimeOffset.UtcNow);
        task.Finished(status, DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(task.UserId, fresh.Count > 0 || status == MakoValues.RunStatus.Done ? "feed" : "tasks", ct);
        return MakoTaskRunResponse.From(run);
    }

    /// <summary>
    /// Um item por achado (assinatura): novo entra; o que já está no feed e continua aparecendo volta para a frente quando passa
    /// o tempo da prioridade (resolvido volta na hora); o que sumiu da consulta é resolvido (nos monitores em que sumir = deixou
    /// de valer). Muitos achados novos de uma vez: os 10 primeiros viram itens e o resto vai num item só.
    /// </summary>
    private async Task<(int New, int Back, int Resolved)> ApplyFindingsAsync(MakoTask task, MakoTaskRun run, IReadOnlyList<MakoFinding> findings,
        CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var existing = (await repo.GetFeedOfTaskAsync(task.UserId, task.Id, ct)).ToDictionary(f => f.Signature!, StringComparer.Ordinal);
        // Avisos de card/PR: o Mako lê e resume no executor da pessoa (tarefa "Ler e resumir os avisos", se ligada).
        var reader = MakoCatalog.Digestible(task.TemplateKey) ? await DigestTaskAsync(task.UserId, task.UserName, ct) : null;
        var digest = reader is { Enabled: true };
        var asked = 0;
        int created = 0, back = 0, resolved = 0;
        var overflow = new List<MakoFinding>();
        foreach (var f in findings)
        {
            var (title, icon) = FindingTitle(task, f);
            var widget = f.Widget is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(f.Widget, WidgetJson);
            // Versão nova do achado (ex.: outra menção a você no mesmo card) = novidade — volta para a frente, não lida.
            var revised = f.Revision is { Length: > 0 } rev && task.MarkSeen($"{f.Signature}@{rev}");
            if (existing.TryGetValue(f.Signature, out var item))
            {
                if (item.DismissedAt is not null) continue;
                var wasResolved = item.ResolvedAt is not null;
                var news = revised && (f.At is not { } at || at > item.BumpedAt);
                item.Refresh(title, f.Detail, icon, f.Card, f.Link, widget, f.Action ?? item.Action, f.Priority);
                if (ShouldBump(item, f, revised, now))
                {
                    item.Bump(now);
                    back++;
                }
                else if (wasResolved) item.Reopen();
                // Novidade (outra menção, outra resposta) = ler de novo; aviso de antes da leitura existir = ler uma vez.
                if (digest && (news || (item.NeverDigested && item.ResolvedAt is null)))
                {
                    item.AskDigest(now);
                    asked++;
                }
                continue;
            }
            task.MarkSeen(f.Signature);
            if (created >= 10)
            {
                overflow.Add(f);
                continue;
            }
            var added = new MakoFeedItem(task.UserId, MakoValues.FeedKind.Notice, title, f.Detail, now, icon, f.Card, f.Link, widget,
                f.Action, task.Id, run.Id, f.Signature, f.Priority);
            if (digest)
            {
                added.AskDigest(now);
                asked++;
            }
            repo.AddFeedItem(added);
            created++;
        }
        if (overflow.Count > 0)
        {
            var (title, body, icon) = MonitorMessage(task, overflow);
            repo.AddFeedItem(new MakoFeedItem(task.UserId, MakoValues.FeedKind.Notice, "E mais: " + title, body, now, icon, taskId: task.Id, runId: run.Id));
            created += overflow.Count;
        }
        if (MakoCatalog.ResolvesWhenGone(task.TemplateKey))
        {
            var current = findings.Select(f => f.Signature).ToHashSet(StringComparer.Ordinal);
            foreach (var item in existing.Values.Where(i => i.ResolvedAt is null && i.DismissedAt is null && !current.Contains(i.Signature!)))
            {
                item.Resolve(now);
                resolved++;
            }
        }
        if (digest && (asked > 0 || existing.Values.Any(i => i.DigestPending(now)))) reader!.Wake(now);
        return (created, back, resolved);
    }

    private static readonly JsonSerializerOptions WidgetJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// O item que já está no feed volta para a frente? Revisão nova (e mais nova que a última volta) sempre; situação (SLA, parado,
    /// PR) também quando foi resolvida ou passou o tempo da prioridade; acontecimento (menção, resposta, retorno) só pela revisão.
    /// </summary>
    public static bool ShouldBump(MakoFeedItem item, MakoFinding f, bool revised, DateTimeOffset now)
    {
        if (revised && (f.At is not { } at || at > item.BumpedAt)) return true;
        return !f.Event && (item.ResolvedAt is not null || item.DueForBump(now));
    }

    // ── Ler e resumir os avisos (executor da pessoa, modelo leve) ────────────────────────────────

    /// <summary>
    /// A tarefa "Ler e resumir os avisos" da pessoa — criada ligada na primeira vez que chega um aviso de card/PR (quem já usava o
    /// Mako também ganha). Desligada pela pessoa = fica desligada (os avisos seguem sem resumo).
    /// </summary>
    private async Task<MakoTask> DigestTaskAsync(Guid userId, string userName, CancellationToken ct)
    {
        if ((await repo.GetTasksAsync(userId, ct)).FirstOrDefault(t => t.IsDigest) is { } found) return found;
        var t = MakoCatalog.Template(MakoCatalog.DigestTemplate)!;
        var now = DateTimeOffset.UtcNow;
        var task = new MakoTask(userId, string.IsNullOrWhiteSpace(userName) ? "?" : userName, t.Key, now);
        task.Define(t.Title, t.Instruction, t.Kind, new MakoSchedule { Every = t.Every, Hours = t.Hours }, t.Level, true, now);
        repo.AddTask(task);
        return task;
    }

    /// <summary>O Mako gravou o resumo de um aviso (vazio = não deu para ler; a leitura é encerrada).</summary>
    public async Task<MakoFeedItemResponse> SetDigestAsync(Guid userId, Guid id, string? text, CancellationToken ct)
    {
        var item = await repo.GetFeedItemAsync(userId, id, ct) ?? throw new ExecutionPlanNotFoundException("Aviso não encontrado.");
        item.SetDigest(text, DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(userId, "feed", ct);
        return MakoFeedItemResponse.From(item);
    }

    /// <summary>Bloco do pacote de contexto com os avisos que esta execução deve ler.</summary>
    public static void AppendDigestQueue(StringBuilder sb, IReadOnlyList<MakoFeedItem> items)
    {
        sb.AppendLine().AppendLine("## Avisos para ler (resuma cada um com prmake_mako_feed action=digest id=<id> body=<resumo>)");
        if (items.Count == 0)
        {
            sb.AppendLine("Nenhum aviso esperando leitura agora — registre o resultado e encerre.");
            return;
        }
        foreach (var f in items)
        {
            var pr = f.WidgetJson is { } w && w.Contains("\"type\":\"pr\"", StringComparison.Ordinal) ? " · PR: " + (f.Link ?? "?") : string.Empty;
            sb.AppendLine($"- id {f.Id} · {Cut(f.Title, 160)}{(f.Card is { Length: > 0 } c ? " · card #" + c : string.Empty)}{pr}" +
                          $"{(f.Body is { Length: > 0 } b ? " · " + Cut(b, 240) : string.Empty)}{(f.Digest is { Length: > 0 } ? " · (já tinha resumo: reescreva com a novidade)" : string.Empty)}");
        }
    }

    /// <summary>Título e ícone de um achado pelo monitor.</summary>
    public static (string Title, string Icon) FindingTitle(MakoTask task, MakoFinding f) => task.TemplateKey switch
    {
        MakoCatalog.UnassignedTemplate => ($"Card sem dono: #{f.Card} {f.Title}", "person_search"),
        MakoCatalog.WaitingTemplate when f.Signature.StartsWith("waiting-reply:", StringComparison.Ordinal) => ($"Responderam o #{f.Card}: {f.Title}", "mark_chat_unread"),
        MakoCatalog.WaitingTemplate => ($"Aguardando o cliente: #{f.Card} {f.Title}", "hourglass_top"),
        MakoCatalog.WaitsTemplate => ($"Você está travado {f.Title} — {(EpicKey.IsEpic(f.Card) ? "épico " + f.Card : "card " + f.Card)}", "pending_actions"),
        MakoCatalog.StaleTemplate => ($"Parado: #{f.Card} {f.Title}", "hourglass_bottom"),
        MakoCatalog.MentionsTemplate => ($"Te mencionaram no #{f.Card}: {f.Title}", "alternate_email"),
        MakoCatalog.SlaTemplate when f.Signature.StartsWith("return:", StringComparison.Ordinal) => ($"Card de retorno: #{f.Card} {f.Title}", "assignment_return"),
        MakoCatalog.SlaTemplate => ($"SLA em risco: #{f.Card} {f.Title}", "timer"),
        MakoCatalog.PrReviewTemplate => ($"PR para revisar: {f.Title}", "rate_review"),
        _ => ($"#{f.Card} {f.Title}", "notifications")
    };

    public static (string Title, string Body, string Icon) MonitorMessage(MakoTask task, IReadOnlyList<MakoFinding> fresh)
    {
        var n = fresh.Count;
        var list = string.Join("\n", fresh.Take(8).Select(f => $"- #{f.Card} {f.Title}{(f.Detail is { Length: > 0 } d ? " — " + d : string.Empty)}"));
        if (n > 8) list += $"\n- … e mais {n - 8}";
        return task.TemplateKey switch
        {
            MakoCatalog.UnassignedTemplate => (n == 1 ? "Chegou um card sem dono" : $"Chegaram {n} cards sem dono", list, "person_search"),
            MakoCatalog.WaitingTemplate => (n == 1 ? "Responderam um card seu que estava esperando informação" : $"Responderam {n} cards seus que estavam esperando informação", list, "mark_chat_unread"),
            MakoCatalog.StaleTemplate => (n == 1 ? "Um card seu está parado" : $"{n} cards seus estão parados", list, "hourglass_bottom"),
            MakoCatalog.MentionsTemplate => (n == 1 ? "Te mencionaram num card" : $"Te mencionaram em {n} cards", list, "alternate_email"),
            MakoCatalog.SlaTemplate => (n == 1 ? "SLA em risco num card seu" : $"SLA em risco em {n} cards seus", list, "timer"),
            MakoCatalog.PrReviewTemplate => (n == 1 ? "Um PR novo para revisar" : $"{n} PRs novos para revisar", list, "rate_review"),
            _ => (task.Title, list, "notifications")
        };
    }

    // ── Fim de um pedido (execuções das tarefas) ─────────────────────────────────────────────────

    public async Task RequestFinishedAsync(ExecutionRequest request, DateTimeOffset now, CancellationToken ct)
    {
        if (!MakoKey.TryParse(request.CardNumber, out var userId)) return;
        repo.ClearTracking();
        var runs = await repo.GetOpenRunsByRequestAsync(request.Id, ct);
        if (runs.Count == 0) return;
        var ok = request.Status == ExecutionRequestStatus.Done;
        var reply = ok ? await repo.GetReplyTextAsync(request.CardNumber, request.Id, ct) : null;
        var tasks = await repo.GetTasksAsync(userId, ct);
        foreach (var run in runs)
        {
            var summary = ok ? Cut(reply ?? "Concluída.", 600) : request.LastError ?? request.FinishedReason ?? "O executor não terminou a tarefa.";
            run.Finish(ok ? MakoValues.RunStatus.Done : MakoValues.RunStatus.Failed, summary, 0, now, request.Model, runs.Count == 1 ? request.CostUsd : null);
            if (tasks.FirstOrDefault(t => t.Id == run.TaskId) is { } task)
            {
                task.Finished(run.Status, now);
                if (task.IsDigest)
                {
                    // A leitura aparece no próprio aviso (sem item de "tarefa feita"); sobrou aviso para ler → próxima leva no próximo tique.
                    if (ok && (await repo.GetPendingDigestsAsync(userId, now - MakoFeedItem.DigestGiveUpAfter, 1, ct)).Count > 0) task.Wake(now);
                    continue;
                }
                // Tarefa que não publicou nada no feed ganha um item com o resultado (o feed mostra tudo o que o Mako fez).
                repo.AddFeedItem(new MakoFeedItem(userId, MakoValues.FeedKind.TaskRun, task.Title, summary, now,
                    ok ? "task_alt" : "error", taskId: task.Id, runId: run.Id,
                    widget: JsonSerializer.SerializeToElement(new { type = "run", status = run.Status, model = request.Model, costUsd = request.CostUsd })));
            }
        }
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(userId, "feed", ct);
    }

    // ── Pacote de contexto (prmake_case_context com MAKO-…) ──────────────────────────────────────

    public async Task<string> ContextMarkdownAsync(string chatKey, CancellationToken ct)
    {
        if (!MakoKey.TryParse(chatKey, out var userId)) throw new DomainException("Conversa do Mako inválida.");
        var key = MakoKey.Of(userId);
        var profile = await repo.GetProfileAsync(userId, ct);
        var sb = new StringBuilder();
        sb.AppendLine($"# Mako — conversa pessoal de {profile?.Name ?? "?"} ({key})");
        sb.AppendLine("Esta conversa é a do Mako (assistente pessoal), não um card do DevOps: sem plano, branch nem estado de card. " +
                      $"Use card \"{key}\" em prmake_case_context, prmake_case_messages, prmake_case_reply e prmake_mako_*.");
        var now = DateTimeOffset.UtcNow;
        var local = TimeZoneInfo.ConvertTime(now, CardSituation.Brasilia);
        sb.AppendLine($"Agora: {local:dddd, dd/MM/yyyy HH:mm} (Brasília).");

        IReadOnlyList<string>? roles = null;
        if (host is not null)
        {
            try { roles = await host.RolesAsync(userId, ct); } catch (Exception e) when (e is not OperationCanceledException) { }
        }
        if (roles is { Count: > 0 })
            sb.AppendLine($"Papéis: {string.Join(", ", roles)} · perfil {(MakoCatalog.ProfileOf(roles) == MakoCatalog.Management ? "gestão" : "desenvolvimento")}" +
                          (CanReviewPullRequests(roles) ? " · revisa PRs" : string.Empty));

        IReadOnlyList<MakoIntegrationState>? integrations = null;
        if (host is not null)
        {
            try { integrations = await host.IntegrationsAsync(userId, ct); } catch (Exception e) when (e is not OperationCanceledException) { }
        }
        sb.AppendLine().Append(MakoAccess.Markdown(roles, integrations));

        var memories = await repo.GetMemoriesAsync(userId, ct);
        var messages = await cases.GetMessagesAsync(key, null, ContextMessages + 6, ct);
        var lastAsk = string.Join(" ", messages.Where(m => m.FromPerson).TakeLast(2).Select(m => m.Kind == CaseMessageKind.Voice ? m.Transcript : m.Text));
        // 0129: importação de memória esperando a resposta da outra IA (ou a escolha do que guardar).
        if (await OpenImportAsync(MakoKey.Of(userId), memories, ct) is not null)
        {
            sb.AppendLine().AppendLine("## Importação de memória em andamento");
            sb.AppendLine("A pessoa pediu \"Importar memória\" e recebeu o comando para a outra IA. Se a mensagem dela é a resposta colada " +
                          "(títulos \"## \") ou a escolha do que guardar: siga references/importar-memoria.md da skill — resuma e pergunte antes; " +
                          "grave tudo de uma vez com prmake_mako_memory action=import.");
        }

        var chosen = PickMemories(memories, lastAsk);
        sb.AppendLine().AppendLine("## O que você sabe da pessoa (memória)");
        if (chosen.Count == 0) sb.AppendLine("Nada ainda — aprenda e grave com prmake_mako_memory (uma frase cada).");
        foreach (var m in chosen)
            sb.AppendLine($"- {(m.Pinned ? "📌 " : string.Empty)}[{m.Kind}] {m.Text}");
        if (memories.Count > chosen.Count)
            sb.AppendLine($"({memories.Count - chosen.Count} outras memórias — prmake_mako_memory list se precisar.)");

        var tasks = await repo.GetTasksAsync(userId, ct);
        sb.AppendLine().AppendLine("## Tarefas do Mako");
        sb.AppendLine("A pessoa vê todas em Mako → Sugestões (as suas tarefas e as prontas). Monitor do servidor (sem IA): para estreitar, " +
                      "prmake_mako_tasks update id options={...} (área/lane/coluna/tags) — não desligue nem crie tarefa de IA no lugar.");
        if (tasks.Count == 0) sb.AppendLine("Nenhuma tarefa ainda (as prontas estão em prmake_mako_tasks templates).");
        foreach (var t in tasks.Take(25))
        {
            var kind = t.Kind == MakoValues.TaskKind.Monitor ? $"monitor do servidor{(t.TemplateKey is { } k ? " '" + k + "'" : string.Empty)}" : $"tarefa de IA ({t.Kind})";
            var filters = t.Options().Describe() is { } f ? $" · filtros: {f}" : string.Empty;
            sb.AppendLine($"- {(t.Enabled ? "▶" : "⏸")} {t.Title} — {kind} · {MakoScheduleText.Of(t)}{filters}" +
                          $"{(t.NextRunAt is { } n && t.Enabled ? ", próxima " + ScheduleTime.Format(n) : string.Empty)} (id {t.Id})");
        }

        var open = (await repo.GetOpenRunsAsync(userId, ct)).Where(r => r.RequestId is not null).ToList();
        if (open.Count > 0)
        {
            sb.AppendLine().AppendLine("## Tarefa agendada para fazer AGORA (a razão deste pedido)");
            foreach (var r in open)
                if (tasks.FirstOrDefault(t => t.Id == r.TaskId) is { } t)
                    sb.AppendLine($"- {t.Title} (execução {r.Id}): {t.Instruction}");
            sb.AppendLine("Faça a tarefa e registre o resultado com prmake_mako_task_result (run, summary). Publique no feed só o que a pessoa precisa ver.");
            if (open.Any(r => tasks.FirstOrDefault(t => t.Id == r.TaskId)?.IsDigest == true))
                AppendDigestQueue(sb, await repo.GetPendingDigestsAsync(userId, now - MakoFeedItem.DigestGiveUpAfter, MakoCatalog.DigestBatch, ct));
        }

        // Reações (o Mako aprende com elas): sugestões aceitas/dispensadas e itens curtidos recentes.
        var reactions = await repo.GetRecentReactionsAsync(userId, 12, ct);
        if (reactions.Count > 0)
        {
            sb.AppendLine().AppendLine("## Reações da pessoa (adapte as próximas sugestões a isto)");
            foreach (var r in reactions)
                sb.AppendLine($"- {(r.Status == MakoValues.SuggestionStatus.Dismissed ? "dispensou" : r.Status == MakoValues.SuggestionStatus.Accepted ? "aceitou" : "curtiu")}: {Cut(r.Title, 140)}");
        }

        var connectors = (await repo.GetConnectorsAsync(userId, ct)).Where(c => c.Enabled).Select(c => c.Key).ToList();
        var devices = await repo.GetDevicesAsync(userId, ct);
        var machine = devices.Where(d => d.Scope == MakoValues.PermissionScope.Machine)
            .SelectMany(d => d.Permissions().Select(p => $"{p.Key}={p.Value.State}")).Distinct().ToList();
        sb.AppendLine().AppendLine("## Conectores e permissões");
        sb.AppendLine(connectors.Count == 0 ? "Nenhum conector ligado (Outlook, Calendário, Contatos, Navegador ficam desligados até a pessoa ligar)." : $"Ligados: {string.Join(", ", connectors)}.");
        sb.AppendLine(machine.Count == 0 ? "Permissões da máquina ainda não conferidas (prmake_mako_permissions)." : $"Máquina: {string.Join(", ", machine)}.");

        if (host is not null && open.Any(r => tasks.FirstOrDefault(t => t.Id == r.TaskId)?.TemplateKey is MakoCatalog.LearnTemplate or MakoCatalog.IdeasTemplate))
        {
            try
            {
                if (await host.UsageMarkdownAsync(userId, DateOnly.FromDateTime(local.Date), ct) is { Length: > 0 } usage)
                    sb.AppendLine().AppendLine("## Uso de hoje").AppendLine(usage.TrimEnd());
            }
            catch (Exception e) when (e is not OperationCanceledException) { }
        }

        var chat = await cases.GetChatAsync(key, ct);
        var shown = messages.Where(m => chat is null || chat.Shows(m.CreatedAt)).TakeLast(ContextMessages).ToList();
        if (shown.Count > 0)
        {
            sb.AppendLine().AppendLine($"## Últimas mensagens (cortadas — as novas, inteiras, vêm em prmake_case_messages; mais antigas: prmake_mako_history)");
            foreach (var m in shown)
            {
                var who = m.AuthorKind == CaseAuthorKind.Specialist ? "Mako" : m.AuthorKind == CaseAuthorKind.System ? "PRMake" : m.AuthorName;
                var content = m.Kind == CaseMessageKind.Voice ? "[voz] " + (m.Transcript ?? string.Empty) : m.Text;
                sb.AppendLine($"- ({m.Number}) {who} {TimeZoneInfo.ConvertTime(m.CreatedAt, CardSituation.Brasilia):dd/MM HH:mm}: {Cut(content, ContextMessageChars)}");
            }
        }
        sb.AppendLine().AppendLine("Arquivos da conversa: prmake-case.sh file <card> <n>. `#123` é item de trabalho do PRMake (prmake_work_item).");
        return sb.ToString();
    }

    /// <summary>Memórias do pacote: as fixadas e as que têm palavras do pedido (o resto fica fora — custo).</summary>
    public static List<MakoMemory> PickMemories(IReadOnlyList<MakoMemory> all, string? ask)
    {
        var pinned = all.Where(m => m.Pinned).OrderByDescending(m => m.UpdatedAt).Take(ContextPinnedMemories).ToList();
        var words = Words(ask);
        var matched = words.Count == 0
            ? all.Where(m => !m.Pinned).OrderByDescending(m => m.UpdatedAt).Take(4).ToList()
            : all.Where(m => !m.Pinned)
                .Select(m => (m, score: Words(m.Text).Count(words.Contains)))
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score).ThenByDescending(x => x.m.UpdatedAt)
                .Take(ContextMatchedMemories).Select(x => x.m).ToList();
        return pinned.Concat(matched).ToList();
    }

    private static HashSet<string> Words(string? text) =>
        (text ?? string.Empty).ToLowerInvariant()
            .Split([' ', ',', '.', ';', ':', '!', '?', '\n', '\t', '(', ')', '"', '\''], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 4)
            .ToHashSet();

    /// <summary>Histórico antigo sob demanda (a ferramenta prmake_mako_history): mensagens antes de <paramref name="beforeNumber"/>.</summary>
    public async Task<string> HistoryMarkdownAsync(Guid userId, int? beforeNumber, int take, CancellationToken ct)
    {
        var key = MakoKey.Of(userId);
        var max = await cases.GetMaxMessageNumberAsync(key, ct);
        var before = Math.Min(beforeNumber ?? max + 1, max + 1);
        var n = Math.Clamp(take, 1, 40);
        var page = await cases.GetMessagesAsync(key, Math.Max(0, before - 1 - n), n, ct);
        var sb = new StringBuilder();
        foreach (var m in page.Where(m => m.Number < before))
        {
            var who = m.AuthorKind == CaseAuthorKind.Specialist ? "Mako" : m.AuthorKind == CaseAuthorKind.System ? "PRMake" : m.AuthorName;
            sb.AppendLine($"- ({m.Number}) {who} {m.CreatedAt:dd/MM HH:mm}: {Cut(m.Kind == CaseMessageKind.Voice ? m.Transcript : m.Text, 1200)}");
        }
        return sb.Length == 0 ? "Nada antes disso." : sb.ToString();
    }

    /// <summary>Resultado de uma execução de tarefa (o Mako registra ao terminar).</summary>
    public async Task<MakoTaskRunResponse> TaskResultAsync(Guid userId, long runId, string summary, CancellationToken ct)
    {
        var run = (await repo.GetOpenRunsAsync(userId, ct)).FirstOrDefault(r => r.Id == runId)
                  ?? throw new ExecutionPlanNotFoundException($"Execução {runId} não está aberta.");
        run.Finish(MakoValues.RunStatus.Done, summary, 0, DateTimeOffset.UtcNow);
        if ((await repo.GetTasksAsync(userId, ct)).FirstOrDefault(t => t.Id == run.TaskId) is { } task)
            task.Finished(MakoValues.RunStatus.Done, DateTimeOffset.UtcNow);
        await repo.SaveChangesAsync(ct);
        await NotifyAsync(userId, "tasks", ct);
        return MakoTaskRunResponse.From(run);
    }

    // ── Agenda ao vivo (0126) — sem IA ───────────────────────────────────────────────────────────

    /// <summary>O que o vigia da agenda do executor deve fazer (dono do executor com o Calendário ligado?).</summary>
    public async Task<MakoMachineConfig> MachineConfigAsync(Guid workerId, CancellationToken ct)
    {
        if (await repo.GetWorkerOwnerAsync(workerId, ct) is not { } owner) return new MakoMachineConfig(false, MakoAgenda.SyncSeconds);
        var calendar = (await repo.GetConnectorsAsync(owner.UserId, ct)).Any(c => c.Key == "calendar" && c.Enabled);
        return new MakoMachineConfig(calendar, MakoAgenda.SyncSeconds);
    }

    /// <summary>
    /// A agenda da máquina mudou (ou o vigia não conseguiu ler): guarda a foto nova, publica no feed o que mudou (nova, saiu,
    /// cancelada, mudou de horário, renomeada) e os avisos de "1 h antes" que venceram. A primeira foto é a base (sem avisos).
    /// </summary>
    public async Task<MakoAgendaSyncResult> SyncAgendaAsync(Guid workerId, string? host, IReadOnlyList<MakoAgendaEvent>? events, string? error,
        string? errorMessage, CancellationToken ct)
    {
        if (await repo.GetWorkerOwnerAsync(workerId, ct) is not { } owner) throw new ExecutionForbiddenException("Executor desconhecido.");
        var now = DateTimeOffset.UtcNow;
        var row = (await repo.GetConnectorsAsync(owner.UserId, ct)).FirstOrDefault(c => c.Key == "calendar");
        if (row is null || !row.Enabled) return new MakoAgendaSyncResult(0, 0, false);
        var state = row.Agenda();
        if (error is { Length: > 0 })
        {
            // Sem acesso: avisa uma vez (o mesmo erro não repete) para a pessoa liberar.
            var fresh = state.Error != error;
            state.Error = error;
            state.ErrorMessage = errorMessage;
            state.ErrorAt = now;
            row.SetAgenda(state, now);
            await repo.SaveChangesAsync(ct);
            if (fresh && error.StartsWith("permission", StringComparison.Ordinal))
                await PostFeedQuietAsync(owner.UserId, MakoValues.FeedKind.Notice, "Libere o acesso à sua agenda",
                    errorMessage ?? "O executor desta máquina não consegue ler os Calendários.", "event_busy", MakoPriority.High,
                    $"agenda:erro:{error}:{Local(now):yyyyMMdd}", ct);
            return new MakoAgendaSyncResult(0, 0, true);
        }
        var next = MakoAgenda.Normalize(events);
        var baseline = state.SyncedAt is null;
        var changes = MakoAgenda.Diff(baseline ? null : state.Events, next, now);
        state.Events = next;
        state.SyncedAt = now;
        state.Host = string.IsNullOrWhiteSpace(host) ? state.Host : host.Trim();
        state.Error = null;
        state.ErrorMessage = null;
        // Ids que saíram da foto não precisam mais do registro de "avisado".
        state.Reminded = state.Reminded.Where(id => next.Any(e => e.Id == id)).ToList();
        if (baseline)
            // Na primeira foto, o que já está em menos de 1 h não ganha aviso atrasado.
            state.Reminded.AddRange(next.Where(e => e.Start > now && e.Start - now <= MakoAgenda.RemindBefore).Select(e => e.Id));
        row.SetAgenda(state, now);
        await repo.SaveChangesAsync(ct);
        foreach (var c in changes.Take(15))
        {
            var (title, body, icon, prio) = MakoAgenda.Describe(c, now);
            await PostFeedQuietAsync(owner.UserId, MakoValues.FeedKind.Reminder, title, body, icon, prio,
                $"agenda:{c.Kind}:{c.Event.Id}:{c.Event.Start.ToUnixTimeSeconds()}", ct, CountdownWidget(c.Event));
        }
        var reminded = await RemindAsync(owner.UserId, row, now, ct);
        if (baseline)
            await PostFeedQuietAsync(owner.UserId, MakoValues.FeedKind.Notice, "Agenda ao vivo ligada",
                $"Estou acompanhando a sua agenda dos próximos 7 dias ({next.Count} {(next.Count == 1 ? "compromisso" : "compromissos")}): aviso quando algo mudar e 1 h antes de cada reunião.",
                "event_available", MakoPriority.Normal, $"agenda:ligada:{owner.UserId:N}", ct);
        return new MakoAgendaSyncResult(changes.Count, reminded, false);
    }

    /// <summary>Tique (sinais de vida dos executores): avisos de "1 h antes" de quem tem a agenda ao vivo.</summary>
    public async Task<int> ReleaseAgendaRemindersAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var total = 0;
        foreach (var row in await repo.GetEnabledConnectorsAsync("calendar", 500, ct))
        {
            try { total += await RemindAsync(row.UserId, row, now, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { repo.ClearTracking(); }
        }
        return total;
    }

    private async Task<int> RemindAsync(Guid userId, MakoConnector row, DateTimeOffset now, CancellationToken ct)
    {
        var state = row.Agenda();
        var due = MakoAgenda.DueReminders(state, now);
        if (due.Count == 0) return 0;
        state.Reminded.AddRange(due.Select(e => e.Id));
        row.SetAgenda(state, now);
        await repo.SaveChangesAsync(ct);
        foreach (var e in due)
        {
            var mins = Math.Max(1, (int)Math.Round((e.Start - now).TotalMinutes));
            var daily = e.Title.Contains("daily", StringComparison.OrdinalIgnoreCase) || e.Title.Contains("stand", StringComparison.OrdinalIgnoreCase);
            // 0133: o título é o compromisso — a tela mostra "em N min / começou há…" ao vivo (o texto fixo envelhecia).
            await PostFeedQuietAsync(userId, MakoValues.FeedKind.Reminder, e.Title,
                $"{MakoAgenda.When(e, now)}{(string.IsNullOrWhiteSpace(e.Location) ? string.Empty : " · " + e.Location)}.", daily ? "groups" : "alarm",
                MakoPriority.High, $"agenda:lembrete:{e.Id}", ct, CountdownWidget(e),
                daily ? "Monte a minha fala da daily: o que fiz ontem, o que faço hoje e onde estou travado, em 3 tópicos." : null);
        }
        return due.Count;
    }

    private static JsonElement CountdownWidget(MakoAgendaEvent e) =>
        JsonSerializer.SerializeToElement(new { type = "countdown", at = e.Start, end = e.End > e.Start ? e.End : (DateTimeOffset?)null, title = e.Title,
            subtitle = e.Location ?? e.Calendar });

    /// <summary>Publica no feed sem derrubar quem chamou (assinatura repetida/dispensada = ignora).</summary>
    private async Task PostFeedQuietAsync(Guid userId, string kind, string title, string? body, string icon, int priority, string signature,
        CancellationToken ct, JsonElement? widget = null, string? action = null)
    {
        try
        {
            if (await repo.GetFeedBySignatureAsync(userId, signature, ct) is not null) return;
            await PostFeedAsync(userId, kind, title, body, icon, null, null, widget, action, null, null, signature, ct, priority);
        }
        catch (DomainException) { repo.ClearTracking(); }
    }

    private static DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, CardSituation.Brasilia);

    // ── Consumo (0124) ───────────────────────────────────────────────────────────────────────────

    /// <summary>Consumo do Mako: da pessoa (aba Consumo) ou de todos (Governança, por pessoa). Dia em Brasília.</summary>
    public async Task<MakoUsageResponse> UsageAsync(Guid? userId, int days, CancellationToken ct)
    {
        var d = Math.Clamp(days, 1, 180);
        var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, CardSituation.Brasilia).Date;
        var since = new DateTimeOffset(today.AddDays(-(d - 1)), CardSituation.Brasilia.GetUtcOffset(today)).ToUniversalTime();
        var rows = await repo.GetUsageAsync(userId, since, ct);
        static MakoUsageBucket Bucket(string key, IEnumerable<MakoUsageRow> g)
        {
            var list = g.ToList();
            return new MakoUsageBucket(key, list.Sum(r => r.CostUsd ?? 0), list.Count, list.Sum(r => r.InputTokens ?? 0), list.Sum(r => r.OutputTokens ?? 0));
        }
        return new MakoUsageResponse
        {
            Days = d,
            TotalUsd = rows.Sum(r => r.CostUsd ?? 0),
            Requests = rows.Count,
            InputTokens = rows.Sum(r => r.InputTokens ?? 0),
            OutputTokens = rows.Sum(r => r.OutputTokens ?? 0),
            ByDay = rows.GroupBy(r => TimeZoneInfo.ConvertTime(r.CreatedAt, CardSituation.Brasilia).ToString("yyyy-MM-dd"))
                .OrderBy(g => g.Key).Select(g => Bucket(g.Key, g)).ToList(),
            ByLevel = rows.GroupBy(r => r.Route ?? MakoRouter.Standard).OrderByDescending(g => g.Sum(r => r.CostUsd ?? 0)).Select(g => Bucket(g.Key, g)).ToList(),
            ByModel = rows.GroupBy(r => string.IsNullOrWhiteSpace(r.Model) ? "?" : r.Model!).OrderByDescending(g => g.Sum(r => r.CostUsd ?? 0))
                .Select(g => Bucket(g.Key, g)).ToList(),
            People = userId is not null ? [] : rows.GroupBy(r => r.OwnerUserId)
                .Select(g => new MakoUsagePerson(g.Key, g.Last().OwnerName, g.Sum(r => r.CostUsd ?? 0), g.Count(), g.Sum(r => r.InputTokens ?? 0),
                    g.Sum(r => r.OutputTokens ?? 0), g.Max(r => r.CreatedAt)))
                .OrderByDescending(p => p.Usd).ToList()
        };
    }

    // ── Internos ─────────────────────────────────────────────────────────────────────────────────

    private async Task NotifyAsync(Guid userId, string what, CancellationToken ct)
    {
        var key = MakoKey.Of(userId);
        try
        {
            await realTime.NotifyGroupAsync(ExecutionPlanRealTimeEvents.Group(key), Event, new { key, what }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { /* tempo real é best-effort */ }
    }

    private async Task NotifyCaseAsync(string key, CancellationToken ct)
    {
        try
        {
            await realTime.NotifyGroupAsync(ExecutionPlanRealTimeEvents.Group(key), ExecutionPlanRealTimeEvents.EventCaseUpdated,
                new { cardNumber = key, action = ExecutionPlanRealTimeEvents.CaseActions.Message, number = 1 }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { }
    }

    private static string Cut(string? text, int max)
    {
        var t = (text ?? string.Empty).Replace("\r", string.Empty).Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }
}

/// <summary>0123: entrada para criar/alterar tarefa do Mako.</summary>
public sealed class MakoTaskInput
{
    public string? Title { get; set; }
    public string? Instruction { get; set; }
    public string? Kind { get; set; }
    public MakoSchedule? Schedule { get; set; }
    public string? Level { get; set; }
    public bool? Enabled { get; set; }
    public string? TemplateKey { get; set; }
}

/// <summary>0123: radar dos monitores (servidor, sem IA) — no host, com as integrações da pessoa.</summary>
/// <summary>0133: o que o vigia do relay viu mudar (PRs abertos nos repositórios do time; cards do DevOps).</summary>
public sealed record MakoWake(bool Prs, bool Cards);

public interface IMakoRadar
{
    Task<IReadOnlyList<MakoFinding>> ScanAsync(MakoTask task, CancellationToken cancellationToken);
}

/// <summary>0126: o que o executor faz pelo Mako na máquina (o vigia da agenda).</summary>
public sealed record MakoMachineConfig(bool Calendar, int IntervalSeconds);

public sealed record MakoAgendaSyncResult(int Changes, int Reminders, bool Error);

/// <summary>0129: resultado da importação (gravadas, ignoradas por repetidas/vazias, total na memória).</summary>
public sealed record MakoMemoryImportResult(int Saved, int Skipped, int Total);
