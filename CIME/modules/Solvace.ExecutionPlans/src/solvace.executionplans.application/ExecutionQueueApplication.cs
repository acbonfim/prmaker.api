using System.Collections.Concurrent;
using System.Text.Json;
using Cime.BuildingBlocks.RealTime;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;
using solvace.executionplans.domain.Requests;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.application;

/// <summary>
/// Fila de execução (0039): a tela (ou uma resposta, ou a regra automática) pede, o executor da máquina do dono pega
/// com trava e roda o Claude Code sem terminal. Manutenção preguiçosa — tudo o que "vence" (trava, fila de 24 h, regra
/// automática) é avaliado quando o executor do dono pergunta ou alguém olha o card: no Cloud Run só há CPU durante o
/// request, então nada depende de serviço em segundo plano.
/// </summary>
public partial class ExecutionQueueApplication : IExecutionQueueApplication, IExecutionResumeTrigger
{
    /// <summary>Sinal da skill mais novo que isso (e depois do último pedido) = tem uma sessão viva no card.</summary>
    public static readonly TimeSpan AliveWindow = TimeSpan.FromSeconds(150);

    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RuleInterval = TimeSpan.FromMinutes(5);
    /// <summary>Card que já teve pedido nesse período não é pedido de novo pela regra automática.</summary>
    private static readonly TimeSpan RuleCooldown = TimeSpan.FromDays(30);

    private static readonly ConcurrentDictionary<Guid, DateTimeOffset> LastMaintenance = new();

    private static readonly JsonSerializerOptions CamelCase = new(JsonSerializerDefaults.Web);

    private readonly IExecutionQueueRepository _queue;
    private readonly IExecutionPlanRepository _plans;
    private readonly IRealTimeNotifier _realTime;
    private readonly IExecutionWorkItemSource? _workItems;
    private readonly IExecutionAgentInfo? _agentInfo;
    private readonly IExecutionQueueSettings? _settings;
    private readonly ICaseChatRepository? _cases;
    /// <summary>0085: para resolver sob demanda o que depende desta fila (itens de trabalho) sem ciclo na DI.</summary>
    private readonly IServiceProvider? _services;
    private ExecutionQueueOptions? _options;

    /// <summary>0080: respostas do especialista rodando ao mesmo tempo por máquina (além do limite da pista principal).</summary>
    public const int SpecialistSlots = 2;
    /// <summary>0080: versão do executor que conhece a pista do especialista (token restrito, MCP só do caso).</summary>
    public const string SpecialistAgentVersion = "1.2.0";

    public ExecutionQueueApplication(IExecutionQueueRepository queue, IExecutionPlanRepository plans, IRealTimeNotifier realTime,
        IExecutionWorkItemSource? workItems = null, IExecutionAgentInfo? agentInfo = null, IExecutionQueueSettings? settings = null,
        ICaseChatRepository? cases = null, IServiceProvider? services = null)
    {
        _cases = cases;
        _services = services;
        _queue = queue;
        _plans = plans;
        _realTime = realTime;
        _workItems = workItems;
        _agentInfo = agentInfo;
        _settings = settings;
    }

    /// <summary>0049: configurações da fila (uma leitura por request; falha → padrão).</summary>
    private async Task<ExecutionQueueOptions> OptionsAsync(CancellationToken cancellationToken)
    {
        if (_options is not null) return _options;
        try
        {
            _options = _settings is null ? ExecutionQueueOptions.Default : await _settings.GetAsync(cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _options = ExecutionQueueOptions.Default;
        }
        return _options;
    }

    // ── Tela ─────────────────────────────────────────────────────────────────────────────────────

    public async Task<ExecutionRequestResponse> CreateAsync(CreateExecutionRequestRequest request, ExecutionActor actor, string source, CancellationToken cancellationToken)
    {
        var owner = actor.UserId ?? throw new DomainException("Seu usuário não tem identificação no PRMake — entre de novo.");
        var card = (request.CardNumber ?? string.Empty).Trim();
        if (card.Length == 0)
            throw new DomainException("Informe o número do card.");
        var now = DateTimeOffset.UtcNow;
        if (string.Equals(request.Kind?.Trim(), ExecutionRequestKind.Specialist, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("O Especialista do caso responde pela conversa do caso, não por pedido direto.");
        if (ExecutionRequestKind.IsWorkItem(request.Kind?.Trim().ToLowerInvariant()))
            throw new DomainException("Item de trabalho roda pelo próprio item (WorkItems/{número}/execute ou undo), não por pedido direto.");

        if (await _queue.GetActiveRequestForCardAsync(card, cancellationToken) is { } existing)
        {
            var changed = false;
            if (request.Force && existing.Status == ExecutionRequestStatus.Queued && existing.OwnerUserId == owner && !existing.Force)
            {
                existing.AllowOverBudget(now);
                changed = true;
            }
            // 0049: "Continuar com Claude" com o pedido esperando mais comentários → começa já.
            if (existing.OwnerUserId == owner && existing.Source == ExecutionRequestSource.Note && existing.RunNow(now))
                changed = true;
            if (changed)
            {
                await _queue.SaveChangesAsync(cancellationToken);
                await NotifyAsync(existing, cancellationToken);
                await WakeWorkersAsync(owner, cancellationToken);
            }
            return await RespondAsync(existing, cancellationToken);
        }

        if (request.TargetWorkerId is { } target)
        {
            var worker = await _queue.GetWorkerAsync(target, cancellationToken) ?? throw new DomainException("Máquina não encontrada.");
            if (worker.OwnerUserId != owner)
                throw new ExecutionForbiddenException("Essa máquina é de outra pessoa.");
            if (worker.IsRevoked)
                throw new DomainException("Essa máquina foi revogada — escolha outra.");
        }

        ExecutionPlan? plan = null;
        if (await _plans.GetCurrentPlanIdAsync(card, cancellationToken) is { } planId)
            plan = await _plans.GetPlanWithStepsAsync(planId, cancellationToken);
        var kind = (request.Kind ?? string.Empty).Trim().ToLowerInvariant();
        if (kind.Length == 0)
            kind = plan is { IsFinished: false } ? ExecutionRequestKind.Resume : ExecutionRequestKind.Analyze;
        var session = kind == ExecutionRequestKind.Resume ? plan?.CurrentSession : null;

        var created = new ExecutionRequest(card, kind, source, owner, actor.Name, actor.UserId, actor.Name,
            plan is { IsFinished: false } ? plan.Id : null, session, request.TargetWorkerId, request.Note, request.Force, now);
        var saved = await AddRequestAsync(created, cancellationToken) ?? created;
        await UpdateWaitReasonsAsync(owner, now, cancellationToken);
        return await RespondAsync(saved, cancellationToken);
    }

    public async Task<ExecutionCardQueueResponse> GetCardAsync(string cardNumber, Guid? viewerUserId, CancellationToken cancellationToken)
    {
        var card = cardNumber.Trim();
        var now = DateTimeOffset.UtcNow;
        var active = await _queue.GetActiveRequestForCardAsync(card, cancellationToken);
        if (active is not null && await MaintainAsync(active.OwnerUserId, now, cancellationToken, force: false))
            active = await _queue.GetActiveRequestForCardAsync(card, cancellationToken);

        var response = new ExecutionCardQueueResponse
        {
            Active = active is null ? null : await RespondAsync(active, cancellationToken),
            Recent = (await _queue.GetRecentRequestsForCardAsync(card, 6, cancellationToken))
                .Where(r => r.Id != active?.Id).Take(5).Select(r => r.ToResponse()).ToList()
        };
        if (viewerUserId is { } viewer)
            response.MyWorkers = await GetWorkersAsync(viewer, cancellationToken);
        if (active is not null && active.OwnerUserId != viewerUserId)
            response.OwnerWorkers = await GetWorkersAsync(active.OwnerUserId, cancellationToken);
        return response;
    }

    public async Task<ExecutionRequestResponse> CancelAsync(Guid requestId, string? reason, ExecutionActor actor, CancellationToken cancellationToken)
    {
        var request = await RequireRequestAsync(requestId, cancellationToken);
        request.Cancel(actor.Name, string.IsNullOrWhiteSpace(reason) ? null : $"{reason.Trim()} — {actor.Name}", DateTimeOffset.UtcNow);
        await _queue.SaveChangesAsync(cancellationToken);
        await NotifyAsync(request, cancellationToken);
        await AttachWorkItemAsync(request, cancellationToken);
        if (request.Kind == ExecutionRequestKind.AiGenerate)
            await AfterAiGenerateAsync(request, null, cancellationToken);
        return request.ToResponse();
    }

    public async Task<ExecutionRequestResponse> RetryAsync(Guid requestId, ExecutionActor actor, CancellationToken cancellationToken)
    {
        var previous = await RequireRequestAsync(requestId, cancellationToken);
        if (previous.IsActive)
            return await RespondAsync(previous, cancellationToken);
        if (previous.Kind is ExecutionRequestKind.AiGenerate or ExecutionRequestKind.BaseAsk)
            throw new DomainException("Este pedido vem de uma ação da tela — refaça a ação (o texto/pergunta não fica guardado).");
        return await CreateAsync(new CreateExecutionRequestRequest
        {
            CardNumber = previous.CardNumber,
            Kind = previous.Kind,
            TargetWorkerId = previous.TargetWorkerId,
            Note = previous.Note,
            Force = previous.Force
        }, actor, ExecutionRequestSource.Button, cancellationToken);
    }

    public async Task<ExecutionRequestResponse> AllowOverBudgetAsync(Guid requestId, ExecutionActor actor, CancellationToken cancellationToken)
    {
        var request = await RequireRequestAsync(requestId, cancellationToken);
        if (request.OwnerUserId != actor.UserId)
            throw new ExecutionForbiddenException("Só o dono do pedido libera o orçamento.");
        request.AllowOverBudget(DateTimeOffset.UtcNow);
        await _queue.SaveChangesAsync(cancellationToken);
        await NotifyAsync(request, cancellationToken);
        await WakeWorkersAsync(request.OwnerUserId, cancellationToken);
        return request.ToResponse();
    }

    public async Task<List<ExecutionRequestResponse>> GetHistoryAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        (await _queue.GetHistoryForOwnerAsync(ownerUserId, 50, cancellationToken)).Select(r => r.ToResponse()).ToList();

    // ── Executor ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 0068: responde na hora — requisição aberta no Cloud Run mantém a instância cobrada. O executor conectado ao relay
    /// só pergunta quando recebe <see cref="ExecutionPlanRealTimeEvents.EventQueueReady"/> ou o <c>queueReady</c> do
    /// sinal de vida.
    /// </summary>
    public async Task<ExecutionClaimResponse?> NextAsync(Guid workerId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var worker = await MutateWorkerAsync(workerId, (w, at) => w.Seen(at), cancellationToken);

        await MaintainAsync(worker.OwnerUserId, now, cancellationToken, force: true);
        await EvaluateRuleAsync(worker.OwnerUserId, now, cancellationToken);

        _queue.ClearTracking();
        worker = await RequireWorkerAsync(workerId, cancellationToken);
        return await TryClaimAsync(worker, DateTimeOffset.UtcNow, cancellationToken);
    }

    public async Task<bool> IsQueueReadyAsync(Guid workerId, CancellationToken cancellationToken)
    {
        var worker = await RequireWorkerAsync(workerId, cancellationToken);
        return worker.Status == ExecutionWorkerStatus.Active
               && await _queue.HasQueuedReadyAsync(worker.OwnerUserId, DateTimeOffset.UtcNow, cancellationToken);
    }

    public async Task<ExecutionRequestResponse> StartAsync(Guid requestId, Guid workerId, StartExecutionRequestRequest request, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var r = await MutateRequestAsync(requestId, x => x.Start(workerId, request.Pid, request.SessionId, now), cancellationToken);
        await TouchWorkerAsync(workerId, now, cancellationToken);
        if (r.Kind == ExecutionRequestKind.Specialist)
            await RegisterCaseSessionAsync(r, workerId, now, cancellationToken);
        await NotifyAsync(r, cancellationToken);
        await AttachWorkItemAsync(r, cancellationToken);
        return r.ToResponse();
    }

    public async Task<ExecutionHeartbeatResponse> HeartbeatAsync(Guid requestId, Guid workerId, ExecutionRequestHeartbeatRequest request, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var r = await RequireRequestAsync(requestId, cancellationToken);
        if (r.WorkerId != workerId)
            return new ExecutionHeartbeatResponse { Action = "cancel", RequestStatus = r.Status, Reason = "O pedido passou para outro executor." };
        if (!r.IsActive)
            return new ExecutionHeartbeatResponse { Action = "cancel", RequestStatus = r.Status, Reason = r.FinishedReason };
        if (r.Status == ExecutionRequestStatus.Queued)
            return new ExecutionHeartbeatResponse { Action = "cancel", RequestStatus = r.Status, Reason = "A trava venceu e o pedido voltou para a fila." };

        var activityChanged = false;
        r = await MutateRequestAsync(requestId, x =>
        {
            x.Heartbeat(workerId, request.Pid, request.StderrTail, now);
            activityChanged = x.RecordActivity(workerId, ToActivity(request.Activity, now), request.Recent?.Select(a => ToActivity(a, now)).OfType<ExecutionActivity>());
        }, cancellationToken);
        await TouchWorkerAsync(workerId, now, cancellationToken);
        if (activityChanged) await NotifyActivityAsync(r, cancellationToken);
        if (r.Kind is ExecutionRequestKind.Specialist or ExecutionRequestKind.BaseAsk or ExecutionRequestKind.AiGenerate
            || (ExecutionRequestKind.IsWorkItem(r.Kind) && r.PlanId is null))
            return new ExecutionHeartbeatResponse { Action = "continue", RequestStatus = r.Status };

        var plan = await FindPlanAsync(r, cancellationToken);
        if (plan is not null && plan.Status == ExecutionStatus.Cancelled && plan.UpdatedAt >= (r.StartedAt ?? r.CreatedAt)
            // 0096: versão substituída pela nova (que o próprio tratamento acabou de criar) — o Claude segue.
            && !PlanTerms.IsSuperseded(plan.StatusReason))
        {
            r = await MutateRequestAsync(requestId, x => x.Cancel(plan.StatusChangedBy ?? "PRMake", "Plano cancelado pela tela", now), cancellationToken);
            await NotifyAsync(r, cancellationToken);
            return new ExecutionHeartbeatResponse { Action = "cancel", RequestStatus = r.Status, PlanStatus = plan.Status, Reason = "Plano cancelado pela tela." };
        }
        return new ExecutionHeartbeatResponse { Action = "continue", RequestStatus = r.Status, PlanStatus = plan?.Status, Reason = plan?.StatusReason };
    }

    public async Task<ExecutionRequestResponse> FinishAsync(Guid requestId, Guid workerId, FinishExecutionRequestRequest request, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? throttledUntil = null;
        var outcome = (request.Outcome ?? string.Empty).Trim().ToLowerInvariant();
        if (outcome is not ("done" or "failed"))
            throw new DomainException("outcome deve ser done ou failed.");

        // 0044: o Claude Code informa o custo ACUMULADO da sessão retomada — a base é o acumulado do pedido anterior dela.
        var current = await RequireRequestAsync(requestId, cancellationToken);
        // 0111: ação de IA da tela — alguém espera na tela: falha não volta para a fila (nem espera o limite da conta).
        var aiGenerate = current.Kind == ExecutionRequestKind.AiGenerate;
        if (aiGenerate) request.Retryable = false;
        var sessionId = current.SessionId ?? request.SessionId;
        var previousCost = request.CostUsd is not null && !string.IsNullOrEmpty(sessionId)
            ? await _queue.GetLastSessionCostAsync(sessionId, requestId, cancellationToken)
            : null;
        _queue.ClearTracking();

        var r = await MutateRequestAsync(requestId, x =>
        {
            if (!x.IsActive || x.WorkerId != workerId) return;
            x.RecordUsage(request.CostUsd, previousCost, request.InputTokens, request.OutputTokens, request.Turns,
                request.FreshInputTokens, request.CacheReadTokens, request.CacheWriteTokens, request.Model);
            if (outcome == "failed" && request.RetryAt is { } limited && aiGenerate)
            {
                // 0111: a máquina espera o limite; a geração falha já, com o motivo (a tela não espera horas).
                var until = limited < now ? now.AddMinutes(5) : limited > now.AddHours(24) ? now.AddHours(24) : limited;
                x.Fail(workerId, request.Error ?? $"Limite de uso da conta do Claude atingido — volta às {LocalTime(until)}", request.ExitCode, request.StderrTail, false, now);
                throttledUntil = until;
            }
            else if (outcome == "failed" && request.RetryAt is { } retryAt)
            {
                // 0041: limite da conta do Claude — espera o reset (no máximo 24 h) sem gastar tentativa.
                var until = retryAt < now ? now.AddMinutes(5) : retryAt > now.AddHours(24) ? now.AddHours(24) : retryAt;
                x.Throttle(workerId, until, $"Limite de uso da conta do Claude atingido — continua às {LocalTime(until)}", request.StderrTail, now);
                throttledUntil = until;
            }
            else if (outcome == "done")
                x.Complete(workerId, request.ExitCode, request.Reason, now);
            else
                x.Fail(workerId, request.Error ?? request.Reason ?? "O processo do Claude terminou com erro", request.ExitCode, request.StderrTail, request.Retryable, now);
        }, cancellationToken);
        if (throttledUntil is { } t)
            await MutateWorkerAsync(workerId, (w, at) => { w.Seen(at); w.Throttle(t, at); }, cancellationToken);
        else
            await TouchWorkerAsync(workerId, now, cancellationToken);
        await NotifyAsync(r, cancellationToken);
        if (r.Status == ExecutionRequestStatus.Queued) await WakeWorkersAsync(r.OwnerUserId, cancellationToken);
        if (r.Kind == ExecutionRequestKind.Specialist && r.IsFinished)
            await AfterSpecialistAsync(r, request, now, cancellationToken);
        if (r.Kind == ExecutionRequestKind.BaseAsk && r.IsFinished)
            await AfterBaseAskAsync(r, cancellationToken);
        // 0111: só o texto do executor que pegou o pedido (o Mutate acima ignora outro executor).
        if (aiGenerate && r.IsFinished)
            await AfterAiGenerateAsync(r, r.WorkerId == workerId ? request.ResultText : null, cancellationToken);
        await AttachWorkItemAsync(r, cancellationToken);
        return r.ToResponse();
    }

    public async Task<Guid?> ResolvePlanIdAsync(Guid requestId, string sessionId, CancellationToken cancellationToken)
    {
        var r = await RequireRequestAsync(requestId, cancellationToken);
        if (await _plans.GetCurrentPlanIdAsync(r.CardNumber, cancellationToken) is { } currentId && currentId != r.PlanId
            && (await _plans.GetSessionsAsync([currentId], cancellationToken)).TryGetValue(currentId, out var sessions)
            && sessions.Any(s => s.SessionId == sessionId))
            return currentId;
        return (await FindPlanAsync(r, cancellationToken))?.Id;
    }

    // ── Executores ───────────────────────────────────────────────────────────────────────────────

    public async Task<(ExecutionWorker Worker, ExecutionWorkerResponse Response)> RegisterWorkerAsync(RegisterExecutionWorkerRequest request,
        ExecutionActor actor, CancellationToken cancellationToken)
    {
        var owner = actor.UserId ?? throw new DomainException("Seu usuário não tem identificação no PRMake — gere a api-key de novo.");
        var host = request.Host?.Trim();
        if (string.IsNullOrEmpty(host))
            throw new DomainException("Informe o nome da máquina.");
        var now = DateTimeOffset.UtcNow;

        var worker = await _queue.FindWorkerByHostAsync(owner, host, cancellationToken);
        if (worker is null)
        {
            worker = new ExecutionWorker(owner, actor.Name, request.Name, host, request.Os, now);
            _queue.AddWorker(worker);
        }
        else
        {
            worker.Reactivate(request.Os, now);
            if (!string.IsNullOrWhiteSpace(request.Name)) worker.Configure(request.Name, null, now);
        }
        worker.Report(request.AgentVersion, null, null, null, null, now);
        await _queue.SaveChangesAsync(cancellationToken);
        await NotifyWorkersAsync(owner, cancellationToken);
        return (worker, worker.ToResponse(now, 0, _agentInfo?.LatestVersion));
    }

    public async Task<ExecutionWorkerStateResponse> ReportWorkerAsync(Guid workerId, ExecutionWorkerReportRequest request, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var wasOnline = false;
        var capabilities = request.Capabilities is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } c ? c.GetRawText() : null;
        var worker = await MutateWorkerAsync(workerId, (w, at) =>
        {
            wasOnline = w.IsOnline(at);
            w.Report(request.AgentVersion, request.ClaudeVersion, request.SkillsVersion, request.Workspace, capabilities, at);
        }, cancellationToken);
        if (!wasOnline) await NotifyWorkersAsync(worker.OwnerUserId, cancellationToken);

        // 0068: o next só é chamado quando há o que pegar — a manutenção e a regra automática rodam aqui (a cada minuto).
        await MaintainAsync(worker.OwnerUserId, now, cancellationToken, force: false);
        await EvaluateRuleAsync(worker.OwnerUserId, now, cancellationToken);
        _queue.ClearTracking();
        worker = await RequireWorkerAsync(workerId, cancellationToken);

        var active = await _queue.GetActiveForWorkerAsync(workerId, cancellationToken);
        return new ExecutionWorkerStateResponse
        {
            Status = worker.Status,
            MaxConcurrency = worker.MaxConcurrency,
            DoctorRequested = worker.DoctorPending,
            LatestAgentVersion = _agentInfo?.LatestVersion,
            ActiveRequestIds = active.Select(r => r.Id).ToList(),
            // 0100: a coleta da AWS tem laço próprio no executor; o queueReady também o acorda (o aviso do relay pode se perder)
            QueueReady = (await ClaimableAsync(worker, DateTimeOffset.UtcNow, cancellationToken)).Requests.Count > 0
                         || await _queue.HasReadyAwsRefreshAsync(worker.OwnerUserId, DateTimeOffset.UtcNow, cancellationToken),
            WorkItemSlots = (await OptionsAsync(cancellationToken)).WorkItemSlots
        };
    }

    public async Task<ExecutionWorkerResponse> ReportDoctorAsync(Guid workerId, ExecutionWorkerDoctorRequest request, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var checks = request.Checks.Take(50).Select(c => new ExecutionDoctorCheck
        {
            Name = Trim(c.Name, 100) ?? "?",
            Ok = c.Ok,
            Message = Trim(c.Message, 500),
            Severity = c.Severity is "warning" ? "warning" : "error"
        }).ToList();
        var json = JsonSerializer.Serialize(checks, CamelCase);
        var worker = await MutateWorkerAsync(workerId, (w, at) => w.SetDoctor(json, at), cancellationToken);
        await NotifyWorkersAsync(worker.OwnerUserId, cancellationToken);
        return await WorkerResponseAsync(worker, now, cancellationToken);
    }

    public async Task<ExecutionWorkerResponse> GetWorkerAsync(Guid workerId, CancellationToken cancellationToken)
    {
        var worker = await RequireWorkerAsync(workerId, cancellationToken);
        return await WorkerResponseAsync(worker, DateTimeOffset.UtcNow, cancellationToken);
    }

    public async Task<List<ExecutionWorkerResponse>> GetWorkersAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var workers = await _queue.GetWorkersByOwnerAsync(ownerUserId, cancellationToken);
        var counts = await _queue.CountActiveByWorkerAsync(ownerUserId, cancellationToken);
        return workers.Where(w => !w.IsRevoked)
            .Select(w => w.ToResponse(now, counts.GetValueOrDefault(w.Id), _agentInfo?.LatestVersion))
            .ToList();
    }

    public Task<ExecutionWorkerResponse> ConfigureWorkerAsync(Guid workerId, ConfigureExecutionWorkerRequest request, ExecutionActor actor, CancellationToken cancellationToken) =>
        MutateOwnWorkerAsync(workerId, actor, (w, now) => w.Configure(request.Name, request.MaxConcurrency, now), cancellationToken);

    /// <summary>"Rodar diagnóstico agora": o executor vê no próximo sinal de vida (até 1 min) e roda o doctor.</summary>
    public Task<ExecutionWorkerResponse> RequestDoctorAsync(Guid workerId, ExecutionActor actor, CancellationToken cancellationToken) =>
        MutateOwnWorkerAsync(workerId, actor, (w, now) => w.RequestDoctor(now), cancellationToken);

    public Task<ExecutionWorkerResponse> PauseWorkerAsync(Guid workerId, ExecutionActor actor, CancellationToken cancellationToken) =>
        MutateOwnWorkerAsync(workerId, actor, (w, now) => w.Pause(now), cancellationToken);

    public Task<ExecutionWorkerResponse> ResumeWorkerAsync(Guid workerId, ExecutionActor actor, CancellationToken cancellationToken) =>
        MutateOwnWorkerAsync(workerId, actor, (w, now) => w.Resume(now), cancellationToken);

    public async Task<ExecutionWorkerResponse> RevokeWorkerAsync(Guid workerId, ExecutionActor actor, CancellationToken cancellationToken)
    {
        var response = await MutateOwnWorkerAsync(workerId, actor, (w, now) => w.Revoke(actor.Name, now), cancellationToken);
        // O que estava com ele volta para a fila (outra máquina do dono pode pegar).
        var now = DateTimeOffset.UtcNow;
        foreach (var r in await _queue.GetActiveForWorkerAsync(workerId, cancellationToken))
        {
            r.Fail(null, $"A máquina {response.Name} foi revogada por {actor.Name}", null, null, retryable: true, now);
            await _queue.SaveChangesAsync(cancellationToken);
            await NotifyAsync(r, cancellationToken);
            await AttachWorkItemAsync(r, cancellationToken);
        }
        return response;
    }

    public async Task<bool> IsCredentialValidAsync(Guid workerId, Guid credentialId, CancellationToken cancellationToken) =>
        await _queue.GetWorkerCredentialAsync(workerId, cancellationToken) is { } c
        && ExecutionWorker.CredentialMatches(c.Status, c.CredentialId, c.PreviousCredentialId, c.PreviousCredentialUntil,
            credentialId, DateTimeOffset.UtcNow);

    /// <summary>
    /// 0130: troca a credencial do executor (renovação ou chave antiga → nova). Só com a credencial em uso (a atual); a
    /// anterior continua valendo pela carência. Devolve o executor com o <c>CredentialId</c> novo para a chave ser emitida.
    /// </summary>
    public async Task<ExecutionWorker> RotateWorkerCredentialAsync(Guid workerId, Guid presentedCredential, CancellationToken cancellationToken)
    {
        var worker = await _queue.GetWorkerAsync(workerId, cancellationToken)
            ?? throw new ExecutionPlanNotFoundException("Executor não encontrado.");
        if (worker.IsRevoked)
            throw new ExecutionForbiddenException("Este executor foi revogado — registre a máquina de novo.");
        var now = DateTimeOffset.UtcNow;
        // Duas renovações seguidas (resposta perdida): a credencial apresentada é a anterior ainda na carência — gira de novo
        // a partir da atual, sem aceitar credencial desconhecida.
        if (!ExecutionWorker.CredentialMatches(worker.Status, worker.CredentialId, worker.PreviousCredentialId,
                worker.PreviousCredentialUntil, presentedCredential, now))
            throw new ExecutionForbiddenException("Credencial do executor substituída — registre a máquina de novo.");
        worker.RotateCredential(now);
        await _queue.SaveChangesAsync(cancellationToken);
        return worker;
    }

    // ── Configurações ────────────────────────────────────────────────────────────────────────────

    public async Task<ExecutionUserSettingsResponse> GetSettingsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var settings = await _queue.GetSettingsAsync(userId, cancellationToken) ?? new ExecutionUserSettings(userId, DateTimeOffset.UtcNow);
        return await SettingsResponseAsync(settings, cancellationToken);
    }

    public async Task<ExecutionUserSettingsResponse> UpdateSettingsAsync(Guid userId, UpdateExecutionUserSettingsRequest request, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var settings = await _queue.GetSettingsAsync(userId, cancellationToken);
        if (settings is null)
        {
            settings = new ExecutionUserSettings(userId, now);
            _queue.AddSettings(settings);
        }
        settings.SetBudget(request.DailyBudgetUsd, now);
        settings.SetAutoRule(request.AutoAnalyzeEnabled, request.AutoWorkItemTypes, request.AutoStates, request.AutoAreaPaths,
            request.AutoAssignedTo, request.AutoMaxPerDay, now);
        await _queue.SaveChangesAsync(cancellationToken);
        await WakeWorkersAsync(userId, cancellationToken);
        return await SettingsResponseAsync(settings, cancellationToken);
    }

    // ── Gatilho de retomada (chamado pelo plano) ─────────────────────────────────────────────────

    public async Task<ExecutionRequest?> PlanChangedAsync(ExecutionPlan plan, string source, ExecutionActor actor, bool explicitRequest, CancellationToken cancellationToken)
    {
        if (actor.IsExecutor || plan.IsFinished || plan.Status == ExecutionStatus.Paused)
            return null;
        if (plan.Status == ExecutionStatus.Failed && !explicitRequest)
            return null;
        // Card 78723 (segurança): a retomada roda na máquina de QUEM AGIU na tela — o executor usa o token, o gh e as
        // integrações do dono da máquina. Nunca na máquina de quem criou o plano: a ação sairia com o nome de outra pessoa.
        // Automação do PRMake (PR mesclado, CI falhou: sem pessoa) → quem está tratando o card.
        (Guid UserId, string Name)? handler = actor.UserId is { } person && person != Guid.Empty
            ? (person, actor.Name)
            : await HandlerOfAsync(plan, cancellationToken);
        if (handler is not { } who)
            return null;
        var (owner, ownerName) = who;

        var workers = (await _queue.GetWorkersByOwnerAsync(owner, cancellationToken)).Where(w => !w.IsRevoked).ToList();
        if (workers.Count == 0)
            return null;
        var now = DateTimeOffset.UtcNow;
        if (await _queue.GetActiveRequestForCardAsync(plan.CardNumber, cancellationToken) is { } active)
            return await GatherIntoAsync(active, source, explicitRequest, now, cancellationToken);
        if (!explicitRequest && !HasWorkForClaude(plan, source))
            return null;

        var lastFinished = await _queue.GetLastFinishedAtAsync(plan.CardNumber, cancellationToken);
        var alive = plan.LastActivityAt is { } last && now - last < AliveWindow && (lastFinished is null || lastFinished < last);
        if (alive)
            return null;

        // A sessão só é retomada na máquina dela se a máquina for de quem agiu; noutra máquina o executor abre uma sessão
        // nova que retoma pelo plano.
        var session = plan.CurrentSession;
        var target = session?.Host is { } host
            ? workers.FirstOrDefault(w => string.Equals(w.Host, host, StringComparison.OrdinalIgnoreCase))?.Id
            : null;
        // 0080: sem espera depois de comentário — a conversa é do Especialista do caso; o que chega ao plano é decisão
        // explícita (proposta aceita, "Levar para o plano") e começa na hora.
        var request = new ExecutionRequest(plan.CardNumber, ExecutionRequestKind.Resume, source, owner, ownerName,
            actor.UserId, actor.Name, plan.Id, session, target, null, false, now);
        var saved = await AddRequestAsync(request, cancellationToken);
        if (saved is not null && saved.Id == request.Id)
            await UpdateWaitReasonsAsync(owner, now, cancellationToken);
        return saved;
    }

    /// <summary>
    /// Card 78723: quem está tratando o card = a última pessoa que pediu execução nele (pedidos do PRMake não contam);
    /// sem histórico, quem criou o plano (rodou na máquina dele).
    /// </summary>
    private async Task<(Guid UserId, string Name)?> HandlerOfAsync(ExecutionPlan plan, CancellationToken cancellationToken)
    {
        var recent = await _queue.GetRecentRequestsForCardAsync(plan.CardNumber, 20, cancellationToken);
        if (recent.FirstOrDefault(r => r.RequestedByUserId is { } id && id != Guid.Empty) is { } last)
            return (last.RequestedByUserId!.Value, last.RequestedBy);
        return plan.CreatedByUserId is { } creator && creator != Guid.Empty ? (creator, plan.CreatedBy) : null;
    }

    public Task<HashSet<Guid>> OwnersWithWorkersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        userIds.Count == 0 ? Task.FromResult(new HashSet<Guid>()) : _queue.GetOwnersWithWorkersAsync(userIds, cancellationToken);

    /// <summary>
    /// Já há pedido no card: na fila, ele começa já (0080: sem a espera da 0049 que juntava comentários). Retorna o
    /// pedido só no pedido explícito com ele ainda na fila (rodando → null: "o Claude já está trabalhando").
    /// </summary>
    private async Task<ExecutionRequest?> GatherIntoAsync(ExecutionRequest active, string source, bool explicitRequest, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (active.Status != ExecutionRequestStatus.Queued)
            return null;
        // 0080: nada espera mais comentários — um pedido antigo ainda "juntando comentários" começa já.
        var changed = active.RunNow(now);
        if (changed)
        {
            try
            {
                await _queue.SaveChangesAsync(cancellationToken);
                await NotifyAsync(active, cancellationToken);
                await WakeWorkersAsync(active.OwnerUserId, cancellationToken);
            }
            catch (ExecutionPlanConcurrencyException)
            {
                // O executor pegou o pedido ao mesmo tempo — segue com o que ele já tem.
                _queue.ClearTracking();
            }
        }
        return explicitRequest ? active : null;
    }

    private static string GatheringText(DateTimeOffset until) =>
        $"Esperando mais comentários para retomar uma vez só — o Claude começa às {LocalTime(until)} (\"Continuar\" começa já)";

    public async Task<Guid?> ActivePlanIdAsync(string cardNumber, CancellationToken cancellationToken) =>
        (await _queue.GetActiveRequestForCardAsync(cardNumber.Trim(), cancellationToken))?.PlanId;

    public async Task<ExecutionSession?> RunningSessionAsync(string cardNumber, CancellationToken cancellationToken)
    {
        if (await _queue.GetActiveRequestForCardAsync(cardNumber.Trim(), cancellationToken) is not { Status: ExecutionRequestStatus.Running } r
            || string.IsNullOrEmpty(r.SessionId))
            return null;
        var host = r.WorkerId is { } workerId ? (await _queue.GetWorkerAsync(workerId, cancellationToken))?.Host : null;
        return new ExecutionSession { SessionId = r.SessionId, Host = host };
    }

    /// <summary>Tem algo para o Claude fazer agora: etapa dele em andamento ou pronta (ou um comentário novo do usuário).</summary>
    private static bool HasWorkForClaude(ExecutionPlan plan, string source)
    {
        if (source is ExecutionRequestSource.Note or ExecutionRequestSource.Checks)
            return true;
        if (plan.Steps.Count == 0)
            return plan.Status is ExecutionStatus.Pending or ExecutionStatus.Running;
        var ready = plan.ReadySteps().Select(s => s.Key).ToHashSet();
        // 0122/card 80291: mensagem no Teams e espera do merge são do servidor — não pedem o executor.
        return plan.Steps.Any(s => s.Executor == ExecutionExecutor.Claude && !WorkTaskKind.IsServerHandled(s.TaskKind)
                                   && (s.Status == ExecutionStatus.Running || ready.Contains(s.Key)));
    }

    // ── Internos ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Pedidos que o executor pode pegar agora (status, limite da conta, concorrência, espera, orçamento), na ordem da fila.</summary>
    private async Task<(List<ExecutionRequest> Requests, decimal? Budget, decimal Spent)> ClaimableAsync(ExecutionWorker worker, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (worker.Status != ExecutionWorkerStatus.Active || worker.IsThrottled(now))
            return ([], null, 0);
        // 0080: duas pistas — a principal (limite da máquina) e a do especialista (só executor que a conhece).
        var counts = await _queue.CountActiveByWorkerAsync(worker.OwnerUserId, cancellationToken);
        var mainFree = counts.GetValueOrDefault(worker.Id) < worker.MaxConcurrency;
        var specialistFree = SupportsSpecialist(worker)
                             && (await _queue.CountActiveSpecialistsByWorkerAsync(worker.OwnerUserId, cancellationToken)).GetValueOrDefault(worker.Id) < SpecialistSlots;
        // 0085: itens de trabalho — vagas próprias (WorkItemSlots), só executor que conhece a pista.
        var workItemFree = SupportsWorkItems(worker)
                           && (await _queue.CountActiveWorkItemsByWorkerAsync(worker.OwnerUserId, cancellationToken)).GetValueOrDefault(worker.Id)
                           < (await OptionsAsync(cancellationToken)).WorkItemSlots;
        // 0102: perguntas da Base Solvace — vagas próprias (BaseAskSlots), só executor que conhece a pista.
        var baseFree = SupportsBaseAsk(worker)
                       && (await _queue.CountActiveBaseAsksByWorkerAsync(worker.OwnerUserId, cancellationToken)).GetValueOrDefault(worker.Id) < BaseAskSlots;
        if (!mainFree && !specialistFree && !workItemFree && !baseFree)
            return ([], null, 0);

        var queued = await _queue.GetQueuedForOwnerAsync(worker.OwnerUserId, cancellationToken);
        queued = queued.Where(r => ExecutionLane.Of(r.Kind) switch
        {
            ExecutionLane.Specialist => specialistFree,
            ExecutionLane.WorkItem => workItemFree,
            // 0111: a ação de IA da tela só vai para o executor que a conhece.
            ExecutionLane.Base => baseFree && (r.Kind != ExecutionRequestKind.AiGenerate || SupportsAiGenerate(worker)),
            _ => mainFree
        }).ToList();
        if (queued.Count == 0)
            return ([], null, 0);
        var (budget, spent) = await BudgetAsync(worker.OwnerUserId, now, cancellationToken);
        var overBudget = budget is { } b && spent >= b;
        // Respostas do especialista e perguntas da Base primeiro: são curtas e alguém está esperando na tela.
        return (queued.Where(r => r.CanBeClaimedBy(worker, now) && (!overBudget || r.Force))
            .OrderBy(r => r.Kind is ExecutionRequestKind.Specialist or ExecutionRequestKind.BaseAsk or ExecutionRequestKind.AiGenerate ? 0 : 1).ToList(), budget, spent);
    }

    private async Task<ExecutionClaimResponse?> TryClaimAsync(ExecutionWorker worker, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var (claimable, budget, spent) = await ClaimableAsync(worker, now, cancellationToken);
        foreach (var request in claimable)
        {
            var (phase, newSession) = request.Kind switch
            {
                ExecutionRequestKind.Specialist => (SpecialistPhase, false),
                ExecutionRequestKind.BaseAsk => (request.Deep ? BaseAskDeepPhase : BaseAskPhase, false),
                ExecutionRequestKind.AiGenerate => (AiGeneratePhase, false),
                _ when ExecutionRequestKind.IsWorkItem(request.Kind) => (WorkItemPhase, false),
                _ => await PhaseOfAsync(request, cancellationToken)
            };
            request.Claim(worker, now, phase);
            if (newSession)
                request.StartInNewSession(now);
            try
            {
                await _queue.SaveChangesAsync(cancellationToken);
            }
            catch (ExecutionPlanConcurrencyException)
            {
                // Outro executor (ou um cancelamento) mexeu no pedido ao mesmo tempo: tenta na próxima volta.
                return null;
            }
            await NotifyAsync(request, cancellationToken);
            if (request.Kind == ExecutionRequestKind.AiGenerate)
            {
                // 0111: sessão nova sempre; o prompt da tela vai pela entrada padrão do Claude (sem ferramentas nem MCP).
                var text = await AiGeneratePromptAsync(request, cancellationToken);
                return new ExecutionClaimResponse
                {
                    Request = request.ToResponse(),
                    ResumePrompt = text,
                    FreshPrompt = text,
                    RemainingBudgetUsd = budget is { } aiLimit && !request.Force ? Math.Max(0, aiLimit - spent) : null,
                    Phase = phase
                };
            }
            if (request.Kind == ExecutionRequestKind.BaseAsk)
            {
                // 0102: sessão nova sempre, prompt da pergunta e os anexos dela.
                var (prompt, files) = await BaseAskPromptAsync(request, cancellationToken);
                return new ExecutionClaimResponse
                {
                    Request = request.ToResponse(),
                    ResumePrompt = prompt,
                    FreshPrompt = prompt,
                    RemainingBudgetUsd = budget is { } baseLimit && !request.Force ? Math.Max(0, baseLimit - spent) : null,
                    Phase = phase,
                    Files = files
                };
            }
            await AttachWorkItemAsync(request, cancellationToken);
            // 0085: item de trabalho com prompt próprio (sessão nova sempre); análise de User Story pela analisar-us.
            var skill = ExecutionRequestKind.IsWorkItem(request.Kind) || request.Kind == ExecutionRequestKind.Specialist
                ? BugSkill
                : await AnalysisSkillAsync(request, cancellationToken);
            // Card 80284: a skill vai no prompt de sistema (executor novo) — especialista, item de trabalho e correção. A análise
            // invoca /analisar-bug (o Claude Code carrega a skill sozinho).
            var systemSkill = !SupportsSystemSkill(worker) ? null
                : request.Kind == ExecutionRequestKind.Specialist ? SpecialistSkillOf(request.CardNumber)
                : ExecutionRequestKind.IsWorkItem(request.Kind) ? WorkItemSkill(request)
                : phase == ExecutionPhase.Correction ? skill
                : null;
            var inSystem = systemSkill is not null;
            var (fresh, itemNumber) = ExecutionRequestKind.IsWorkItem(request.Kind)
                ? await WorkItemPromptAsync(request, cancellationToken, inSystem)
                : (FreshPrompt(request, phase, skill, inSystem), null);
            return new ExecutionClaimResponse
            {
                Request = request.ToResponse(),
                ResumePrompt = ExecutionRequestKind.IsWorkItem(request.Kind) ? fresh : ResumePrompt(request, skill, inSystem),
                FreshPrompt = fresh,
                RemainingBudgetUsd = budget is { } limit && !request.Force ? Math.Max(0, limit - spent) : null,
                Phase = phase,
                WorkItemNumber = itemNumber,
                SystemSkill = systemSkill
            };
        }
        return null;
    }

    /// <summary>
    /// Trava vencida → volta para a fila (ou falha); fila de 24 h → expira; motivos de espera atualizados.
    /// No máximo a cada 15 s por dono (a não ser forçado). True quando mudou algo.
    /// </summary>
    private async Task<bool> MaintainAsync(Guid owner, DateTimeOffset now, CancellationToken cancellationToken, bool force)
    {
        if (!force && LastMaintenance.TryGetValue(owner, out var last) && now - last < MaintenanceInterval)
            return false;
        LastMaintenance[owner] = now;

        var changed = new List<ExecutionRequest>();
        foreach (var r in await _queue.GetStaleForOwnerAsync(owner, now, now - ExecutionRequest.QueueExpiration, cancellationToken))
        {
            if (r.ExpireLease(now) || r.ExpireQueued(now))
                changed.Add(r);
        }
        if (changed.Count > 0)
        {
            try
            {
                await _queue.SaveChangesAsync(cancellationToken);
            }
            catch (ExecutionPlanConcurrencyException)
            {
                _queue.ClearTracking();
                return false;
            }
            foreach (var r in changed)
            {
                await NotifyAsync(r, cancellationToken);
                await AttachWorkItemAsync(r, cancellationToken);
            }
            if (changed.Any(r => r.Status == ExecutionRequestStatus.Queued))
                await WakeWorkersAsync(owner, cancellationToken);
        }
        await UpdateWaitReasonsAsync(owner, now, cancellationToken);
        return changed.Count > 0;
    }

    /// <summary>Por que cada pedido na fila do dono ainda não começou — gravado no pedido e mostrado no card.</summary>
    private async Task UpdateWaitReasonsAsync(Guid owner, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var queued = await _queue.GetQueuedForOwnerAsync(owner, cancellationToken);
        if (queued.Count == 0) return;
        var context = await WaitContextAsync(owner, now, cancellationToken);
        var changed = new List<ExecutionRequest>();
        foreach (var r in queued)
        {
            var before = r.WaitReason;
            r.SetWaitReason(Diagnose(r, context, now).Text, now);
            if (r.WaitReason != before) changed.Add(r);
        }
        if (changed.Count == 0) return;
        try
        {
            await _queue.SaveChangesAsync(cancellationToken);
            foreach (var r in changed) await NotifyAsync(r, cancellationToken);
        }
        catch (ExecutionPlanConcurrencyException)
        {
            _queue.ClearTracking();
        }
    }

    private record WaitContext(List<ExecutionWorker> Workers, Dictionary<Guid, int> Busy, decimal? Budget, decimal Spent, string? LatestAgentVersion = null,
        Dictionary<Guid, int>? SpecialistBusy = null, Dictionary<Guid, int>? WorkItemBusy = null, int WorkItemSlots = ExecutionQueueOptions.DefaultWorkItemSlots,
        Dictionary<Guid, int>? BaseBusy = null);

    private async Task<WaitContext> WaitContextAsync(Guid owner, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var workers = (await _queue.GetWorkersByOwnerAsync(owner, cancellationToken)).ToList();
        var busy = await _queue.CountActiveByWorkerAsync(owner, cancellationToken);
        var specialistBusy = await _queue.CountActiveSpecialistsByWorkerAsync(owner, cancellationToken);
        var workItemBusy = await _queue.CountActiveWorkItemsByWorkerAsync(owner, cancellationToken);
        var (budget, spent) = await BudgetAsync(owner, now, cancellationToken);
        var baseBusy = await _queue.CountActiveBaseAsksByWorkerAsync(owner, cancellationToken);
        return new WaitContext(workers, busy, budget, spent, _agentInfo?.LatestVersion, specialistBusy, workItemBusy,
            (await OptionsAsync(cancellationToken)).WorkItemSlots, baseBusy);
    }

    /// <summary>(código, texto) do motivo de espera; (null, null) = vai começar assim que um executor perguntar.</summary>
    private static (string? Code, string? Text) Diagnose(ExecutionRequest r, WaitContext ctx, DateTimeOffset now)
    {
        if (r.Status != ExecutionRequestStatus.Queued)
            return (null, null);
        var live = ctx.Workers.Where(w => !w.IsRevoked).ToList();
        if (live.Count == 0)
            return ("no-worker", "Nenhuma máquina com o executor do PRMake — instale em \"Meus executores\"");
        var candidates = r.TargetWorkerId is { } target ? live.Where(w => w.Id == target).ToList() : live;
        if (candidates.Count == 0)
            return ("no-worker", "A máquina escolhida foi revogada — cancele e peça de novo");
        var throttled = candidates.Where(w => w.IsThrottled(now)).ToList();
        if (throttled.Count == candidates.Count)
            return ("throttled", $"Limite de uso da conta do Claude atingido — continua às {LocalTime(throttled.Min(w => w.ThrottledUntil!.Value))}");
        if (r.NotBefore is { } nb && nb > now)
            return r.Attempts == 0 && r.Source == ExecutionRequestSource.Note
                ? ("gathering", r.WaitReason ?? GatheringText(nb))
                : ("retry", r.WaitReason ?? "Aguardando a próxima tentativa");
        var online = candidates.Where(w => w.IsOnline(now)).ToList();
        if (online.Count == 0)
            return ("offline", candidates.Count == 1
                ? $"A máquina {candidates[0].Name} está offline — o pedido começa quando ela voltar"
                : "Nenhuma das suas máquinas está online — o pedido começa quando uma voltar");
        var active = online.Where(w => w.Status == ExecutionWorkerStatus.Active).ToList();
        if (active.Count == 0)
            return ("paused", online.Count == 1 ? $"O executor de {online[0].Name} está pausado" : "Seus executores estão pausados");
        if (ctx.Budget is { } budget && ctx.Spent >= budget && !r.Force)
            return ("budget", $"Orçamento do dia atingido (US$ {ctx.Spent:0.00} de US$ {budget:0.00}) — libere o pedido ou aumente o orçamento");
        if (r.Kind == ExecutionRequestKind.Specialist)
        {
            // 0080: pista própria — só executor que a conhece, até SpecialistSlots respostas por máquina.
            var able = active.Where(SupportsSpecialist).ToList();
            if (able.Count == 0)
                return ("updating", $"O Especialista do caso precisa do executor {SpecialistAgentVersion} ou mais novo — ele se atualiza sozinho em até 1 minuto");
            if (able.All(w => (ctx.SpecialistBusy?.GetValueOrDefault(w.Id) ?? 0) >= SpecialistSlots))
                return ("busy", "O especialista está respondendo em outros cards — esta resposta vem em seguida");
            return (null, null);
        }
        if (r.Kind == ExecutionRequestKind.AiGenerate)
        {
            // 0111: pista das perguntas (alguém espera na tela) — só executor que conhece a ação de IA.
            var able = active.Where(SupportsAiGenerate).ToList();
            if (able.Count == 0)
                return ("updating", $"A IA pelo executor precisa da versão {AiGenerateAgentVersion} ou mais nova — ele se atualiza sozinho em até 1 minuto");
            if (able.All(w => (ctx.BaseBusy?.GetValueOrDefault(w.Id) ?? 0) >= BaseAskSlots))
                return ("busy", "Sua máquina está gerando outros textos ou respondendo perguntas — este vem em seguida");
            return (null, null);
        }
        if (r.Kind == ExecutionRequestKind.BaseAsk)
        {
            // 0102: pista das perguntas — só executor que a conhece, até BaseAskSlots por máquina.
            var able = active.Where(SupportsBaseAsk).ToList();
            if (able.Count == 0)
                return ("updating", $"Perguntas pelo executor precisam da versão {BaseAskAgentVersion} ou mais nova — ele se atualiza sozinho em até 1 minuto");
            if (able.All(w => (ctx.BaseBusy?.GetValueOrDefault(w.Id) ?? 0) >= BaseAskSlots))
                return ("busy", "Sua máquina está respondendo outras perguntas — esta vem em seguida");
            return (null, null);
        }
        if (ExecutionRequestKind.IsWorkItem(r.Kind))
        {
            // 0085: pista dos itens — só executor que a conhece, até WorkItemSlots itens por máquina.
            var able = active.Where(SupportsWorkItems).ToList();
            if (able.Count == 0)
                return ("updating", $"Itens de trabalho precisam do executor {WorkItemAgentVersion} ou mais novo — ele se atualiza sozinho em até 1 minuto");
            if (able.All(w => (ctx.WorkItemBusy?.GetValueOrDefault(w.Id) ?? 0) >= ctx.WorkItemSlots))
                return ("busy", "Outros itens de trabalho estão rodando nas suas máquinas — este começa em seguida");
            return (null, null);
        }
        if (active.All(w => ctx.Busy.GetValueOrDefault(w.Id) >= w.MaxConcurrency))
            return ("busy", active.Count == 1 ? $"Aguardando {active[0].Name} terminar outro pedido" : "Suas máquinas estão ocupadas com outros pedidos");
        // 0050: executor livre e desatualizado se atualiza no próximo sinal de vida (até 1 min) antes de pegar pedidos.
        var free = active.Where(w => ctx.Busy.GetValueOrDefault(w.Id) < w.MaxConcurrency).ToList();
        if (ctx.LatestAgentVersion is { Length: > 0 } latest && free.Count > 0 && free.All(w => IsOlder(w.AgentVersion, latest)))
            return ("updating", free.Count == 1
                ? $"O executor de {free[0].Name} está se atualizando para a {latest} — o pedido começa logo em seguida"
                : $"Os executores estão se atualizando para a {latest} — o pedido começa logo em seguida");
        return (null, null);
    }

    private static bool IsOlder(string? version, string latest) =>
        Version.TryParse(version?.Split('-', '+')[0], out var v) && Version.TryParse(latest.Split('-', '+')[0], out var l) && v < l;

    private async Task EvaluateRuleAsync(Guid owner, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_workItems is null) return;
        var settings = await _queue.GetSettingsAsync(owner, cancellationToken);
        if (settings is null || !settings.AutoRuleDue(now, RuleInterval)) return;

        string? error = null;
        try
        {
            var since = StartOfDay(now);
            var remaining = settings.AutoMaxPerDay - await _queue.CountBySourceSinceAsync(owner, ExecutionRequestSource.Rule, since, cancellationToken);
            if (remaining > 0)
            {
                var cards = await _workItems.FindCardsAsync(settings, Math.Min(50, remaining * 4), cancellationToken);
                var ownerName = (await _queue.GetWorkersByOwnerAsync(owner, cancellationToken)).FirstOrDefault()?.OwnerName ?? "Usuário";
                foreach (var card in cards)
                {
                    if (remaining <= 0) break;
                    if (await _plans.GetCurrentPlanIdAsync(card, cancellationToken) is not null) continue;
                    if (await _queue.HasRequestForCardSinceAsync(card, now - RuleCooldown, cancellationToken)) continue;
                    var request = new ExecutionRequest(card, ExecutionRequestKind.Analyze, ExecutionRequestSource.Rule, owner, ownerName,
                        null, "Regra automática (Azure DevOps)", null, null, null, null, false, now);
                    if (await AddRequestAsync(request, cancellationToken) is { } saved && saved.Id == request.Id)
                        remaining--;
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            error = e.Message;
        }

        _queue.ClearTracking();
        settings = await _queue.GetSettingsAsync(owner, cancellationToken);
        if (settings is null) return;
        settings.MarkAutoChecked(error, now);
        try
        {
            await _queue.SaveChangesAsync(cancellationToken);
        }
        catch (ExecutionPlanConcurrencyException)
        {
            _queue.ClearTracking();
        }
    }

    /// <summary>Grava o pedido; se já havia um ativo no card (corrida), devolve o existente.</summary>
    private async Task<ExecutionRequest?> AddRequestAsync(ExecutionRequest request, CancellationToken cancellationToken)
    {
        _queue.AddRequest(request);
        try
        {
            await _queue.SaveChangesAsync(cancellationToken);
        }
        catch (ExecutionRequestDuplicateException)
        {
            if (ExecutionRequestKind.IsWorkItem(request.Kind))
            {
                // 0085: o item de trabalho é do mesmo contexto (e pode estar rastreado por quem chamou): solta só o pedido.
                _queue.Detach(request);
                return await _queue.GetActiveForWorkItemAsync(request.WorkItemId!.Value, cancellationToken);
            }
            _queue.ClearTracking();
            return request.Kind == ExecutionRequestKind.Specialist
                ? await _queue.GetActiveSpecialistForCardAsync(request.CardNumber, cancellationToken)
                : await _queue.GetActiveRequestForCardAsync(request.CardNumber, cancellationToken);
        }
        // O aviso ao executor não espera o da tela (cada um pode levar até o timeout do relay).
        await Task.WhenAll(NotifyAsync(request, cancellationToken), WakeWorkersAsync(request.OwnerUserId, cancellationToken));
        return request;
    }

    private async Task<(decimal? Budget, decimal Spent)> BudgetAsync(Guid owner, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var settings = await _queue.GetSettingsAsync(owner, cancellationToken);
        if (settings?.DailyBudgetUsd is not { } budget)
            return (null, 0);
        return (budget, await _queue.GetCostSinceAsync(owner, StartOfDay(now), cancellationToken));
    }

    private static readonly TimeZoneInfo Brazil = ResolveBrazil();

    private static TimeZoneInfo ResolveBrazil()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        }
        catch
        {
            return TimeZoneInfo.CreateCustomTimeZone("BRT", TimeSpan.FromHours(-3), "BRT", "BRT");
        }
    }

    /// <summary>Hora no horário de Brasília (HH:mm; com a data quando não é hoje).</summary>
    private static string LocalTime(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, Brazil);
        var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Brazil).Date;
        return local.Date == today ? local.ToString("HH:mm") : local.ToString("dd/MM HH:mm");
    }

    /// <summary>Meia-noite de hoje no horário de Brasília (o "dia" do orçamento e da regra automática).</summary>
    public static DateTimeOffset StartOfDay(DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, Brazil);
        // timestamptz no Npgsql só aceita offset 0.
        return new DateTimeOffset(local.Date, local.Offset).ToUniversalTime();
    }

    private async Task<ExecutionRequestResponse> RespondAsync(ExecutionRequest request, CancellationToken cancellationToken)
    {
        var response = request.ToResponse();
        if (request.Status == ExecutionRequestStatus.Queued)
        {
            var now = DateTimeOffset.UtcNow;
            var (code, text) = Diagnose(request, await WaitContextAsync(request.OwnerUserId, now, cancellationToken), now);
            response.WaitCode = code;
            response.WaitReason = text ?? response.WaitReason;
        }
        return response;
    }

    private async Task<ExecutionSettingsBundle> SettingsBundleAsync(ExecutionUserSettings settings, CancellationToken cancellationToken) =>
        new(settings, await _queue.GetCostSinceAsync(settings.UserId, StartOfDay(DateTimeOffset.UtcNow), cancellationToken));

    private record ExecutionSettingsBundle(ExecutionUserSettings Settings, decimal Spent);

    private async Task<ExecutionUserSettingsResponse> SettingsResponseAsync(ExecutionUserSettings settings, CancellationToken cancellationToken)
    {
        var bundle = await SettingsBundleAsync(settings, cancellationToken);
        return new ExecutionUserSettingsResponse
        {
            DailyBudgetUsd = settings.DailyBudgetUsd,
            SpentTodayUsd = bundle.Spent,
            AutoAnalyzeEnabled = settings.AutoAnalyzeEnabled,
            AutoWorkItemTypes = settings.AutoWorkItemTypes.ToList(),
            AutoStates = settings.AutoStates.ToList(),
            AutoAreaPaths = settings.AutoAreaPaths.ToList(),
            AutoAssignedTo = settings.AutoAssignedTo ?? "@Me",
            AutoMaxPerDay = settings.AutoMaxPerDay,
            AutoLastCheckAt = settings.AutoLastCheckAt,
            AutoLastError = settings.AutoLastError
        };
    }

    private async Task<ExecutionPlan?> FindPlanAsync(ExecutionRequest request, CancellationToken cancellationToken)
    {
        var planId = request.PlanId ?? await _plans.GetCurrentPlanIdAsync(request.CardNumber, cancellationToken);
        if (planId is null) return null;
        var plan = await _plans.GetPlanWithStepsAsync(planId.Value, cancellationToken);
        // Plano de antes do pedido e já terminado não é deste pedido (a análise ainda vai criar o dela).
        if (request.PlanId is null && plan is not null && plan.IsFinished && plan.UpdatedAt < request.CreatedAt)
            return null;
        return plan;
    }

    private async Task<ExecutionRequest> MutateRequestAsync(Guid requestId, Action<ExecutionRequest> mutate, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var request = await RequireRequestAsync(requestId, cancellationToken);
            mutate(request);
            try
            {
                await _queue.SaveChangesAsync(cancellationToken);
                return request;
            }
            catch (ExecutionPlanConcurrencyException) when (attempt < 5)
            {
                _queue.ClearTracking();
                await Task.Delay(Random.Shared.Next(10, 40) * attempt, cancellationToken);
            }
        }
    }

    private async Task<ExecutionWorkerResponse> MutateOwnWorkerAsync(Guid workerId, ExecutionActor actor, Action<ExecutionWorker, DateTimeOffset> mutate,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var now = DateTimeOffset.UtcNow;
            var worker = await _queue.GetWorkerAsync(workerId, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Máquina não encontrada.");
            if (worker.OwnerUserId != actor.UserId)
                throw new ExecutionForbiddenException("Só o dono mexe nesta máquina.");
            mutate(worker, now);
            try
            {
                await _queue.SaveChangesAsync(cancellationToken);
                await WakeWorkersAsync(worker.OwnerUserId, cancellationToken);
                await NotifyWorkersAsync(worker.OwnerUserId, cancellationToken);
                return await WorkerResponseAsync(worker, now, cancellationToken);
            }
            catch (ExecutionPlanConcurrencyException) when (attempt < 5)
            {
                // O long-poll do executor grava o "último sinal" o tempo todo: relê e reaplica.
                _queue.ClearTracking();
            }
        }
    }

    /// <summary>
    /// Grava algo do próprio executor (sinal de vida, report, doctor). O long-poll grava o "último sinal" o tempo todo:
    /// conflito de concorrência relê e reaplica, em vez de devolver 409 (que perdia o resultado do doctor).
    /// </summary>
    private async Task<ExecutionWorker> MutateWorkerAsync(Guid workerId, Action<ExecutionWorker, DateTimeOffset> mutate, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var now = DateTimeOffset.UtcNow;
            var worker = await RequireWorkerAsync(workerId, cancellationToken);
            mutate(worker, now);
            try
            {
                await _queue.SaveChangesAsync(cancellationToken);
                return worker;
            }
            catch (ExecutionPlanConcurrencyException) when (attempt < 5)
            {
                _queue.ClearTracking();
                await Task.Delay(Random.Shared.Next(10, 40) * attempt, cancellationToken);
            }
        }
    }

    private async Task TouchWorkerAsync(Guid workerId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            _queue.ClearTracking();
            if (await _queue.GetWorkerAsync(workerId, cancellationToken) is not { } worker) return;
            worker.Seen(now);
            await _queue.SaveChangesAsync(cancellationToken);
        }
        catch (ExecutionPlanConcurrencyException)
        {
            _queue.ClearTracking();
        }
    }

    private async Task<ExecutionWorkerResponse> WorkerResponseAsync(ExecutionWorker worker, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var counts = await _queue.CountActiveByWorkerAsync(worker.OwnerUserId, cancellationToken);
        return worker.ToResponse(now, counts.GetValueOrDefault(worker.Id), _agentInfo?.LatestVersion);
    }

    private async Task<ExecutionRequest> RequireRequestAsync(Guid requestId, CancellationToken cancellationToken) =>
        await _queue.GetRequestAsync(requestId, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Pedido não encontrado.");

    private async Task<ExecutionWorker> RequireWorkerAsync(Guid workerId, CancellationToken cancellationToken)
    {
        var worker = await _queue.GetWorkerAsync(workerId, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Executor não encontrado.");
        if (worker.IsRevoked)
            throw new ExecutionForbiddenException("Este executor foi revogado — registre a máquina de novo (prmake-agent register).");
        return worker;
    }

    /// <summary>
    /// 0047: fase do card para escolher o modelo — correção quando o plano aberto é o de correção ou quando as perguntas
    /// de <c>propor-solucoes</c> da análise já foram respondidas (a próxima execução já é a correção); senão, análise.
    /// </summary>
    private async Task<(string Phase, bool NewSession)> PhaseOfAsync(ExecutionRequest request, CancellationToken cancellationToken)
    {
        if (await _plans.GetCurrentPlanIdAsync(request.CardNumber, cancellationToken) is not { } planId
            || await _plans.GetPlanWithStepsAsync(planId, cancellationToken) is not { } plan)
            return (ExecutionPhase.Analysis, false);
        var correction = plan.Phase == ExecutionPhase.Correction
                         || AnalysisDelivery.ProposalCompleted(plan)
                         || AnalysisDelivery.IsAnswered(plan, await _plans.GetQuestionsAsync(plan.Id, cancellationToken));
        if (!correction)
            return (ExecutionPhase.Analysis, false);
        var analysisPlanId = plan.Phase == ExecutionPhase.Correction ? plan.ParentPlanId : plan.Id;
        return (ExecutionPhase.Correction, await IsAnalysisSessionAsync(request.SessionId, analysisPlanId, cancellationToken)
                                           && (await OptionsAsync(cancellationToken)).CorrectionInNewSession);
    }

    /// <summary>
    /// 0049: a sessão a retomar é a da análise? Quem a começou diz (pedido da fase de análise); sessão aberta fora do
    /// executor ou antes da 0049 → está entre as sessões do plano de análise.
    /// </summary>
    private async Task<bool> IsAnalysisSessionAsync(string? sessionId, Guid? analysisPlanId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(sessionId))
            return false;
        if (await _queue.GetSessionStarterAsync(sessionId, cancellationToken) is { Phase: { } startedIn })
            return startedIn == ExecutionPhase.Analysis;
        return analysisPlanId is { } id
               && (await _plans.GetSessionsAsync([id], cancellationToken)).TryGetValue(id, out var sessions)
               && sessions.Any(s => s.SessionId == sessionId);
    }

    private static string FreshPrompt(ExecutionRequest r, string phase, string skill = BugSkill, bool inSystem = false)
    {
        if (r.Kind == ExecutionRequestKind.Specialist)
            return SpecialistPrompt(r, fresh: true, inSystem);
        if (phase == ExecutionPhase.Correction)
            // 0049: a correção não carrega a conversa da análise — só o resumo que a análise deixou no plano. Sem invocar
            // a skill: o "model: opus" do cabeçalho dela valeria para a execução inteira do claude -p, por cima do --model
            // da correção (card 75067 rodou a correção toda no Opus).
            return $"Card {r.CardNumber} — skill {skill}, FASE DE CORRECAO numa sessao nova. Garanta as skills (instala as que faltam): " +
                   $"`{EnsureSkillsCommand(skill)}` (Bash). " + (inSystem
                       ? $"As instrucoes da skill {skill} JA ESTAO no seu prompt de sistema: NAO leia o SKILL.md (as referencias so quando ela mandar). "
                       : $"Leia as instrucoes da skill com `cat ~/.claude/skills/{skill}/SKILL.md` (Bash) e siga-as. ") +
                   $"NAO use a ferramenta Skill nem /{skill}: a skill " +
                   "fixa o Opus para a execucao inteira e a correcao roda no modelo configurado no PRMake. " +
                   "A analise deste card rodou em outra sessao e o contexto dela nao esta aqui de proposito (cada resposta relia a analise " +
                   "inteira). Em vez do passo 2, comece com " +
                   $"`bash ~/.claude/skills/analisar-bug/scripts/prmake-plan.sh contexto-correcao {r.CardNumber}`: ele retoma o plano e mostra " +
                   "o resumo para a correcao, as respostas, os comentarios e os arquivos. Nao refaca a investigacao — confie no resumo e " +
                   "na analise publicada; leia codigo/banco so no que a correcao precisar. Siga do passo 7 (sem plano de correcao) ou da " +
                   "primeira etapa pronta do plano de correcao." + ExecutorSuffix(r);
        // 0085: User Story → analisar-us (cria o plano com Kind analisar-us); o resto, analisar-bug.
        var prompt = $"/{skill} {r.CardNumber}";
        if (skill == UserStorySkill)
            prompt += "\n\nO card e uma User Story: siga a skill analisar-us (plano com Kind analisar-us, criterios de aceite, item da implementacao tipo implementation — nunca item user-story —, sem Root Cause; US de RCA fecha depois da validacao em QA pela ferramenta fechamento-rca-us).";
        if (r.Kind == ExecutionRequestKind.Resume)
            prompt += "\n\nEste card ja tem plano no PRMake: retome de onde parou (o contexto do plano mostra o que ja foi feito).";
        return prompt + ExecutorSuffix(r);
    }

    private static string ResumePrompt(ExecutionRequest r, string skill = BugSkill, bool inSystem = false) => r.Kind == ExecutionRequestKind.Specialist ? SpecialistPrompt(r, fresh: false, inSystem) :
        // 0045: MCP primeiro (menos tokens que o script); o script fica de reserva quando o MCP nao esta na sessao.
        $"Retomando o card {r.CardNumber} pelo PRMake ({SourceText(r)}). Antes de continuar, veja o que mudou na tela enquanto voce estava " +
        $"parado (respostas, comentarios, pausa, etapas) com as ferramentas MCP prmake_plan, prmake_notes e prmake_answers (card {r.CardNumber}) " +
        $"— sem o MCP na sessao: prmake-plan.sh resume-info/notes/answers {r.CardNumber} — e siga de onde parou, conforme a skill {skill}." +
        RevisitQuestionsText + RequestedStepsText +
        ExecutorSuffix(r);

    /// <summary>
    /// Comentário/anexo novo costuma mudar a análise: as perguntas antigas que perderam o sentido não podem ficar abertas
    /// esperando o usuário (card 75648 — ele teve que responder "essa pergunta foi cancelada" à mão).
    /// </summary>
    /// <summary>Card 78262: etapa acrescentada a pedido pelo Especialista do caso ("antes de continuar, verifique X").</summary>
    private const string RequestedStepsText =
        " Etapa pendente com chave pedido-* antes da etapa em que voce parou foi pedida por uma pessoa: faca-a primeiro (a descricao " +
        "diz o que fazer e para que), conclua com o resultado e volte a etapa; se o achado mudar a causa raiz ou as solucoes, " +
        "atualize a analise e as perguntas abertas. Nunca a remova ao refinar as etapas. A pessoa tambem pode ter mudado a ordem das " +
        "etapas, pausado (held) ou cancelado alguma: siga a ordem ATUAL do plano (a proxima e a primeira etapa pronta), nao comece etapa " +
        "pausada nem as que dependem dela e, ao refinar as etapas, nao as tire do lugar.";

    private const string RevisitQuestionsText =
        " Se o que mudou (comentario, anexo, resposta) muda a analise ou as solucoes, revise as perguntas ainda abertas: a revisada " +
        "vai como pergunta nova com replaces (prmake_ask) e a que perdeu o sentido e cancelada com o motivo (prmake_cancel_questions) " +
        "— so ficam abertas as que ainda decidem o plano.";

    private static string ExecutorSuffix(ExecutionRequest r)
    {
        var text = "\n\n(Executor do PRMake, sem terminal e sem ninguem olhando esta sessao: nao espere nada em segundo plano — " +
                   "quando depender de alguem, registre no plano e encerre a vez; o PRMake retoma esta sessao sozinho quando a pessoa agir.)";
        if (!string.IsNullOrWhiteSpace(r.Note))
            text += $"\n\nObservacao de {r.RequestedBy} ao pedir pelo PRMake: {r.Note}";
        return text;
    }

    private static string SourceText(ExecutionRequest r) => r.Source switch
    {
        ExecutionRequestSource.Answers => $"{r.RequestedBy} respondeu pela tela",
        ExecutionRequestSource.Resume => $"{r.RequestedBy} pediu para continuar",
        ExecutionRequestSource.UserAction => $"{r.RequestedBy} agiu no plano",
        ExecutionRequestSource.Note => $"{r.RequestedBy} comentou no plano",
        ExecutionRequestSource.PullRequest => "PR mesclado",
        ExecutionRequestSource.Checks => "o CI de um PR falhou",
        ExecutionRequestSource.Rule => "regra automatica",
        ExecutionRequestSource.CaseProposal => $"{r.RequestedBy} decidiu na conversa com o Especialista do caso",
        ExecutionRequestSource.Delivery => $"{r.RequestedBy} pediu os itens de trabalho da analise",
        _ => $"pedido de {r.RequestedBy}"
    };

    private async Task NotifyAsync(ExecutionRequest request, CancellationToken cancellationToken)
    {
        if (request.Kind == ExecutionRequestKind.AiGenerate)
        {
            // 0111: quem espera é a própria requisição (consulta o banco); aqui só a tela das máquinas.
            await NotifyWorkersAsync(request.OwnerUserId, cancellationToken);
            return;
        }
        if (request.Kind == ExecutionRequestKind.BaseAsk)
        {
            // 0102: a tela da pergunta ouve execplan:{chave da pergunta}; não há plano nem itens.
            await NotifyBaseRequestAsync(request, cancellationToken);
            return;
        }
        if (ExecutionRequestKind.IsWorkItem(request.Kind))
        {
            // 0085: a tela do item ouve o workItemsUpdated (o item avisa ao receber o pedido); aqui só a tela das máquinas.
            await NotifyWorkersAsync(request.OwnerUserId, cancellationToken);
            return;
        }
        if (request.Kind == ExecutionRequestKind.Specialist)
        {
            await NotifyCaseAsync(request.CardNumber, new
            {
                cardNumber = request.CardNumber, action = ExecutionPlanRealTimeEvents.CaseActions.Run, requestId = request.Id, status = request.Status
            }, cancellationToken);
            await NotifyWorkersAsync(request.OwnerUserId, cancellationToken);
            return;
        }
        try
        {
            await _realTime.NotifyGroupAsync(
                ExecutionPlanRealTimeEvents.Group(request.CardNumber),
                ExecutionPlanRealTimeEvents.EventPlanUpdated,
                new { cardNumber = request.CardNumber, planId = request.PlanId, action = ExecutionPlanRealTimeEvents.Actions.Request, requestId = request.Id, status = request.Status },
                cancellationToken);
            await NotifyWorkersAsync(request.OwnerUserId, cancellationToken);
        }
        catch
        {
            // Tempo real é best-effort; a tela também consulta enquanto há pedido ativo.
        }
        // Ajustes 0085: itens ligados ao plano mostram o pedido da pista principal na sessão ao vivo.
        await NotifyPlanItemsRequestAsync(request, cancellationToken);
    }

    /// <summary>0050: atividade nova — a tela atualiza a linha "agora" com o payload (sem refazer o GET).</summary>
    private async Task NotifyActivityAsync(ExecutionRequest request, CancellationToken cancellationToken)
    {
        if (request.Kind == ExecutionRequestKind.AiGenerate)
            return;
        if (request.Kind == ExecutionRequestKind.BaseAsk)
        {
            await NotifyBaseAsync(request, ExecutionPlanRealTimeEvents.Actions.Activity, cancellationToken);
            return;
        }
        if (ExecutionRequestKind.IsWorkItem(request.Kind))
        {
            await NotifyWorkItemActivityAsync(request, cancellationToken);
            return;
        }
        if (request.Kind == ExecutionRequestKind.Specialist)
        {
            var r = request.ToResponse();
            await NotifyCaseAsync(request.CardNumber, new
            {
                cardNumber = request.CardNumber, action = ExecutionPlanRealTimeEvents.CaseActions.Activity, requestId = request.Id,
                status = request.Status, activity = r.CurrentActivity, recent = r.RecentActivities
            }, cancellationToken);
            return;
        }
        try
        {
            var response = request.ToResponse();
            await _realTime.NotifyGroupAsync(
                ExecutionPlanRealTimeEvents.Group(request.CardNumber),
                ExecutionPlanRealTimeEvents.EventPlanUpdated,
                new
                {
                    cardNumber = request.CardNumber, planId = request.PlanId, action = ExecutionPlanRealTimeEvents.Actions.Activity,
                    requestId = request.Id, status = request.Status, activity = response.CurrentActivity, recent = response.RecentActivities
                },
                cancellationToken);
        }
        catch
        {
            // best-effort: a tela pega no próximo GET
        }
        // 0085: itens ligados ao plano mostram a atividade do pedido do plano (a análise ainda sem plano no pedido: o atual do card).
        if (WorkItemApp is { } items)
        {
            try
            {
                if ((request.PlanId ?? await _plans.GetCurrentPlanIdAsync(request.CardNumber, cancellationToken)) is { } planId)
                    await items.NotifyPlanActivityAsync(planId, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // best-effort
            }
        }
    }

    private static ExecutionActivity? ToActivity(ExecutionActivityRequest? a, DateTimeOffset now) =>
        a is null || string.IsNullOrWhiteSpace(a.Label)
            ? null
            // relógio da máquina adiantado não põe a atividade no futuro
            : new ExecutionActivity { Label = a.Label, Tool = a.Tool, Detail = a.Detail, At = a.At is { } at && at <= now ? at : now };

    private async Task NotifyWorkersAsync(Guid owner, CancellationToken cancellationToken)
    {
        try
        {
            await _realTime.NotifyGroupAsync(
                ExecutionPlanRealTimeEvents.PendingGroup,
                ExecutionPlanRealTimeEvents.EventWorkersChanged,
                new { userId = owner },
                cancellationToken);
        }
        catch
        {
            // best-effort
        }
    }

    /// <summary>
    /// 0068: acorda os executores do dono pelo relay (eles chamam o next). Best-effort: sem o relay, o executor descobre
    /// pelo <c>queueReady</c> do sinal de vida (até 1 min).
    /// </summary>
    private async Task WakeWorkersAsync(Guid owner, CancellationToken cancellationToken)
    {
        try
        {
            await _realTime.NotifyGroupAsync(ExecutionPlanRealTimeEvents.WorkerGroup(owner), ExecutionPlanRealTimeEvents.EventQueueReady, null,
                cancellationToken);
        }
        catch
        {
            // best-effort
        }
    }

    private static string? Trim(string? value, int max)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        return v.Length <= max ? v : v[..max];
    }
}
