namespace solvace.executionplans.domain.Entities;

/// <summary>Status do pedido de execução (0039). Compartilhados com o frontend e com o executor — mantenha em sincronia.</summary>
public static class ExecutionRequestStatus
{
    public const string Queued = "queued";
    public const string Claimed = "claimed";
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
    public const string Expired = "expired";

    /// <summary>Pedido que ainda vai rodar ou está rodando — no máximo um por card.</summary>
    public static readonly IReadOnlySet<string> Active = new HashSet<string> { Queued, Claimed, Running };

    public static bool IsActive(string status) => Active.Contains(status);
}

public static class ExecutionRequestKind
{
    /// <summary>Começar a análise do card (<c>/analisar-bug &lt;card&gt;</c>).</summary>
    public const string Analyze = "analyze";

    /// <summary>Continuar a sessão do card (<c>claude --resume</c>; sem a sessão na máquina, começa uma nova que retoma o plano).</summary>
    public const string Resume = "resume";

    /// <summary>
    /// 0080: o Especialista do caso responde às mensagens da conversa do card — pista própria no executor (não conta no
    /// "um pedido ativo por card" nem no limite de execuções da máquina); ajusta o plano atual só a pedido (0096).
    /// </summary>
    public const string Specialist = "specialist";

    /// <summary>0085: executar um item de trabalho (sub-tarefas em ordem) — pista própria por item, em paralelo aos outros.</summary>
    public const string WorkItem = "work-item";

    /// <summary>0085: desfazer um item de trabalho (sub-tarefas concluídas em ordem reversa).</summary>
    public const string WorkItemUndo = "work-item-undo";

    /// <summary>
    /// 0102: pergunta à Base Solvace respondida pelo Claude Code da máquina de quem perguntou (em vez do provedor de IA do
    /// servidor) — pista própria, card = chave da pergunta (<see cref="BaseQuestion.Key"/>).
    /// </summary>
    public const string BaseAsk = "base-ask";

    /// <summary>
    /// 0111: ação de IA da tela (descrição do PR, Root Cause, resumos, assistente…) gerada pelo Claude Code da máquina de quem
    /// pediu, sem chave de API — pista das perguntas da Base (alguém espera na tela), card = chave da geração
    /// (<see cref="AiGeneration.Key"/>). O texto volta no fim do pedido (<c>resultText</c>).
    /// </summary>
    public const string AiGenerate = "ai-generate";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Analyze, Resume, Specialist, WorkItem, WorkItemUndo, BaseAsk, AiGenerate };

    /// <summary>0085: pedido de item de trabalho (executar ou desfazer).</summary>
    public static bool IsWorkItem(string? kind) => kind is WorkItem or WorkItemUndo;
}

/// <summary>0080: pistas do executor — a principal (analisar/retomar), a do especialista e (0085) a dos itens de trabalho.</summary>
public static class ExecutionLane
{
    public const string Main = "main";
    public const string Specialist = "specialist";
    /// <summary>0085: itens de trabalho (executar/desfazer) — vagas próprias por máquina, um pedido ativo por item.</summary>
    public const string WorkItem = "work-item";
    /// <summary>0102: perguntas da Base Solvace — vagas próprias por máquina (alguém está esperando na tela). 0111: e as ações de IA da tela.</summary>
    public const string Base = "base";

    public static string Of(string kind) => kind switch
    {
        ExecutionRequestKind.Specialist => Specialist,
        ExecutionRequestKind.BaseAsk or ExecutionRequestKind.AiGenerate => Base,
        _ => ExecutionRequestKind.IsWorkItem(kind) ? WorkItem : Main
    };
}

/// <summary>De onde veio o pedido.</summary>
public static class ExecutionRequestSource
{
    public const string Button = "button";
    public const string Answers = "answers";
    public const string Resume = "resume";
    public const string UserAction = "user-action";
    public const string Note = "note";
    public const string PullRequest = "pr";
    /// <summary>0069: o CI de um PR do plano falhou.</summary>
    public const string Checks = "checks";
    public const string Rule = "rule";
    public const string Api = "api";
    /// <summary>0080: mensagem na conversa do caso (pista do especialista).</summary>
    public const string Case = "case";
    /// <summary>0080: proposta do especialista aceita (pista principal: monta a nova versão do plano).</summary>
    public const string CaseProposal = "case-proposal";
    /// <summary>Card 77988: "Criar itens da análise" — a fase de entrega monta o plano (o item de trabalho) da análise concluída.</summary>
    public const string Delivery = "delivery";
    /// <summary>0102: pergunta na Base Solvace (Pergunte) com o executor escolhido em "Minhas integrações".</summary>
    public const string Base = "base";
    /// <summary>0111: ação de IA da tela pelo executor (AI Configurations → "IA da tela" = executor, ou sem chave de provedor).</summary>
    public const string Ai = "ai";
}

/// <summary>
/// Pedido de execução (0039): "rode a skill para este card" — na fila até um executor do dono pegar. O executor
/// pega com trava (<see cref="LeaseUntil"/>) e renova com heartbeat; trava vencida devolve o pedido para a fila
/// (tentativa + 1) e, passado o máximo, o pedido falha com o motivo visível no card.
/// </summary>
public class ExecutionRequest
{
    public const int MaxNoteLength = 4_000;
    public const int MaxErrorLength = 4_000;
    public const int MaxStderrLength = 8_000;
    public const int DefaultMaxAttempts = 3;

    /// <summary>Sem heartbeat por esse tempo, o executor é dado como morto e o pedido volta para a fila.</summary>
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);

    /// <summary>Espera antes de cada nova tentativa (1ª, 2ª, 3ª...).</summary>
    public static readonly TimeSpan[] Backoff = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    /// <summary>Na fila sem nenhum executor pegar por esse tempo → expira (avisa no card).</summary>
    public static readonly TimeSpan QueueExpiration = TimeSpan.FromHours(24);

    public Guid Id { get; private set; }
    public string CardNumber { get; private set; } = string.Empty;
    public string Kind { get; private set; } = ExecutionRequestKind.Analyze;
    public string Source { get; private set; } = ExecutionRequestSource.Button;
    public string Status { get; private set; } = ExecutionRequestStatus.Queued;

    public Guid? PlanId { get; private set; }
    /// <summary>0085: item de trabalho do pedido (kinds work-item/work-item-undo) — no máximo um pedido ativo por item.</summary>
    public Guid? WorkItemId { get; private set; }
    public string? SessionId { get; private set; }
    /// <summary>Máquina onde a sessão a retomar vive (vem do plano).</summary>
    public string? SessionHost { get; private set; }
    public string? SessionCwd { get; private set; }

    /// <summary>Dono: só os executores dele pegam o pedido.</summary>
    public Guid OwnerUserId { get; private set; }
    public string OwnerName { get; private set; } = string.Empty;
    public Guid? RequestedByUserId { get; private set; }
    public string RequestedBy { get; private set; } = string.Empty;

    public Guid? TargetWorkerId { get; private set; }
    public Guid? WorkerId { get; private set; }
    public string? WorkerName { get; private set; }

    public string? Note { get; private set; }
    /// <summary>Roda mesmo com o orçamento do dia estourado (o dono liberou).</summary>
    public bool Force { get; private set; }

    public int Attempts { get; private set; }
    public int MaxAttempts { get; private set; } = DefaultMaxAttempts;
    public DateTimeOffset? NotBefore { get; private set; }
    public DateTimeOffset? LeaseUntil { get; private set; }
    public int? Pid { get; private set; }
    /// <summary>Por que ainda não começou (sem executor online, orçamento, executor pausado...). Atualizado pela fila.</summary>
    public string? WaitReason { get; private set; }

    public string? LastError { get; private set; }
    public string? StderrTail { get; private set; }
    public int? ExitCode { get; private set; }
    public string? FinishedReason { get; private set; }
    public string? FinishedBy { get; private set; }

    /// <summary>Custo DESTE pedido (0044: o Claude Code informa o acumulado da sessão — aqui fica a diferença).</summary>
    public decimal? CostUsd { get; private set; }
    /// <summary>0044: acumulado da sessão informado pelo Claude Code no fim deste pedido (base do próximo pedido).</summary>
    public decimal? SessionCostUsd { get; private set; }
    /// <summary>Entrada total (nova + cache lido + cache escrito).</summary>
    public long? InputTokens { get; private set; }
    public long? OutputTokens { get; private set; }
    /// <summary>0044: as partes da entrada (executor 1.0.3+).</summary>
    public long? FreshInputTokens { get; private set; }
    public long? CacheReadTokens { get; private set; }
    public long? CacheWriteTokens { get; private set; }
    public string? Model { get; private set; }
    public int? Turns { get; private set; }

    /// <summary>0049: fase do card quando o executor pegou o pedido (analysis/correction).</summary>
    public string? Phase { get; private set; }
    /// <summary>
    /// 0049: a correção começou numa sessão nova do Claude em vez de retomar a da análise — cada resposta relê o
    /// contexto inteiro, e o da análise não serve à correção (que lê só o resumo deixado no plano).
    /// </summary>
    public bool NewSession { get; private set; }
    /// <summary>0080: especialista em "investigar a fundo" (instruções e esforço de investigação).</summary>
    public bool Deep { get; private set; }
    /// <summary>
    /// "A fundo" pedido pela pessoa (botão/marcação): só então vai o modelo de investigação (Opus). O "a fundo" que o PRMake
    /// deduz do texto (<see cref="DiagnosisIntent"/>) investiga com o modelo rápido e esforço alto — card 80284: "é bug ou
    /// erro de uso?" subia para o Opus só por conter "bug".
    /// </summary>
    public bool DeepModel { get; private set; }

    /// <summary>
    /// 0123: nível do roteador do Mako (light | standard | heavy | deep) — modelo e effort do pedido na conversa do Mako. Pedido
    /// que junta mensagens/tarefas fica com o nível mais pesado.
    /// </summary>
    public string? Route { get; private set; }

    public void SetRoute(string? level, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(level)) return;
        var l = MakoRouter.NormalizeLevel(level);
        if (Route is { } current && MakoRouter.Rank(current) >= MakoRouter.Rank(l)) return;
        Route = l;
        UpdatedAt = now;
    }

    public void MarkDeep(DateTimeOffset now, bool model = true)
    {
        if (Status != ExecutionRequestStatus.Queued || (Deep && (DeepModel || !model))) return;
        Deep = true;
        DeepModel |= model;
        UpdatedAt = now;
    }

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? ClaimedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public DateTimeOffset? LastHeartbeatAt { get; private set; }

    /// <summary>0050: o que o Claude está fazendo agora (rótulo curto montado pelo executor, nunca o comando).</summary>
    public string? CurrentActivity { get; private set; }
    public string? CurrentActivityTool { get; private set; }
    public DateTimeOffset? CurrentActivityAt { get; private set; }
    /// <summary>0050: últimas atividades (JSON de <see cref="ExecutionActivity"/>, máx. <see cref="ExecutionActivity.MaxRecent"/>).</summary>
    public string? RecentActivities { get; private set; }

    /// <summary>xmin: claim, heartbeat e cancelamento simultâneos não se atropelam.</summary>
    public uint Version { get; private set; }

    protected ExecutionRequest() { }

    public ExecutionRequest(string cardNumber, string kind, string source, Guid ownerUserId, string ownerName,
        Guid? requestedByUserId, string requestedBy, Guid? planId, ExecutionSession? session, Guid? targetWorkerId,
        string? note, bool force, DateTimeOffset now, Guid? workItemId = null)
    {
        var card = (cardNumber ?? string.Empty).Trim();
        if (card.Length == 0 || card.Length > 100)
            throw new DomainException("Informe o número do card.");
        var k = (kind ?? string.Empty).Trim().ToLowerInvariant();
        if (!ExecutionRequestKind.All.Contains(k))
            throw new DomainException($"Tipo de pedido inválido: '{kind}'.");
        if (ExecutionRequestKind.IsWorkItem(k) && workItemId is null)
            throw new DomainException("Pedido de item de trabalho sem o item.");

        Id = Guid.NewGuid();
        CardNumber = card;
        Kind = k;
        Source = string.IsNullOrWhiteSpace(source) ? ExecutionRequestSource.Api : source.Trim();
        OwnerUserId = ownerUserId;
        OwnerName = Clean(ownerName, 200) ?? "Usuário";
        RequestedByUserId = requestedByUserId;
        RequestedBy = Clean(requestedBy, 200) ?? "Usuário";
        PlanId = planId;
        WorkItemId = ExecutionRequestKind.IsWorkItem(k) ? workItemId : null;
        SessionId = session?.SessionId;
        SessionHost = session?.Host;
        SessionCwd = session?.Cwd;
        TargetWorkerId = targetWorkerId;
        Note = Clean(note, MaxNoteLength);
        Force = force;
        CreatedAt = now;
        UpdatedAt = now;
    }

    /// <summary>
    /// 0085: pedido para executar (<see cref="ExecutionRequestKind.WorkItem"/>) ou desfazer
    /// (<see cref="ExecutionRequestKind.WorkItemUndo"/>) um item de trabalho — sessão nova sempre.
    /// </summary>
    public static ExecutionRequest ForWorkItem(WorkItem item, bool undo, string source, Guid ownerUserId, string ownerName,
        Guid? requestedByUserId, string requestedBy, Guid? targetWorkerId, string? note, DateTimeOffset now) =>
        new(item.CardNumber, undo ? ExecutionRequestKind.WorkItemUndo : ExecutionRequestKind.WorkItem, source, ownerUserId, ownerName,
            requestedByUserId, requestedBy, item.PlanId, null, targetWorkerId, note, false, now, item.Id);

    public bool IsActive => ExecutionRequestStatus.IsActive(Status);
    public bool IsFinished => !IsActive;

    public bool CanBeClaimedBy(ExecutionWorker worker, DateTimeOffset now) =>
        Status == ExecutionRequestStatus.Queued
        && worker.OwnerUserId == OwnerUserId
        && (TargetWorkerId is null || TargetWorkerId == worker.Id)
        && (NotBefore is null || NotBefore <= now);

    public void Claim(ExecutionWorker worker, DateTimeOffset now, string? phase = null)
    {
        if (!CanBeClaimedBy(worker, now))
            throw new DomainException("Este pedido não está disponível para este executor.");
        Status = ExecutionRequestStatus.Claimed;
        Phase = Clean(phase, MaxPhaseLength) ?? Phase;
        WorkerId = worker.Id;
        WorkerName = worker.Name;
        ClaimedAt = now;
        LeaseUntil = now + LeaseDuration;
        Attempts++;
        WaitReason = null;
        LastHeartbeatAt = now;
        UpdatedAt = now;
    }

    public const int MaxPhaseLength = 20;

    /// <summary>0049: não retoma a sessão registrada — o executor abre uma nova (e informa o id dela no início).</summary>
    public void StartInNewSession(DateTimeOffset now)
    {
        if (Status != ExecutionRequestStatus.Claimed) return;
        SessionId = null;
        SessionCwd = null;
        NewSession = true;
        UpdatedAt = now;
    }

    /// <summary>
    /// 0049: espera antes de começar (comentários em sequência viram uma retomada só). Só pedido na fila; nunca
    /// antecipa uma espera maior (nova tentativa, limite da conta).
    /// </summary>
    public bool Delay(DateTimeOffset until, string reason, DateTimeOffset now)
    {
        if (Status != ExecutionRequestStatus.Queued || (NotBefore is { } nb && nb >= until)) return false;
        NotBefore = until;
        WaitReason = Clean(reason, 500);
        UpdatedAt = now;
        return true;
    }

    /// <summary>0049: "Continuar" pela tela não espera os comentários seguintes — começa assim que uma máquina pegar.</summary>
    public bool RunNow(DateTimeOffset now)
    {
        if (Status != ExecutionRequestStatus.Queued || Attempts > 0 || NotBefore is not { } nb || nb <= now) return false;
        NotBefore = null;
        WaitReason = null;
        UpdatedAt = now;
        return true;
    }

    /// <summary>O executor subiu o processo do Claude.</summary>
    public void Start(Guid workerId, int? pid, string? sessionId, DateTimeOffset now)
    {
        EnsureWorker(workerId);
        if (Status is not (ExecutionRequestStatus.Claimed or ExecutionRequestStatus.Running))
            throw new DomainException("O pedido não está mais com este executor.");
        Status = ExecutionRequestStatus.Running;
        StartedAt ??= now;
        Pid = pid;
        if (!string.IsNullOrWhiteSpace(sessionId))
            SessionId = Clean(sessionId, ExecutionSession.MaxSessionIdLength);
        LeaseUntil = now + LeaseDuration;
        LastHeartbeatAt = now;
        UpdatedAt = now;
    }

    public void Heartbeat(Guid workerId, int? pid, string? stderrTail, DateTimeOffset now)
    {
        EnsureWorker(workerId);
        if (!IsActive || Status == ExecutionRequestStatus.Queued)
            return;
        if (pid is not null) Pid = pid;
        if (stderrTail is not null) StderrTail = Tail(stderrTail, MaxStderrLength);
        LeaseUntil = now + LeaseDuration;
        LastHeartbeatAt = now;
        UpdatedAt = now;
    }

    /// <summary>
    /// 0050: atividade do Claude informada pelo executor (no heartbeat). Não mexe na trava nem em
    /// <c>LastActivityAt</c> do plano — é só o que a tela mostra. Devolve se a atividade atual mudou.
    /// </summary>
    public bool RecordActivity(Guid workerId, ExecutionActivity? current, IEnumerable<ExecutionActivity>? recent)
    {
        EnsureWorker(workerId);
        if (Status is not (ExecutionRequestStatus.Claimed or ExecutionRequestStatus.Running) || (current is null && recent is null))
            return false;
        var changed = false;
        if (current?.Normalize() is { } c && (c.Label != CurrentActivity || c.At != CurrentActivityAt))
        {
            CurrentActivity = c.Label;
            CurrentActivityTool = c.Tool;
            CurrentActivityAt = c.At;
            changed = true;
        }
        if (recent is not null)
        {
            var list = recent.Select(a => a.Normalize()).OfType<ExecutionActivity>()
                .OrderByDescending(a => a.At).Take(ExecutionActivity.MaxRecent).ToList();
            var json = list.Count == 0 ? null : ExecutionActivity.Serialize(list);
            if (json != RecentActivities)
            {
                RecentActivities = json;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>Tira a atividade atual. <paramref name="keepRecent"/>: o pedido terminou — o histórico fica para a sessão mostrar depois.</summary>
    private void ClearActivity(bool keepRecent = false)
    {
        CurrentActivity = null;
        CurrentActivityTool = null;
        CurrentActivityAt = null;
        if (!keepRecent) RecentActivities = null;
    }

    public const int MaxModelLength = 100;

    /// <summary>
    /// Consumo da tentativa. <paramref name="sessionCostUsd"/> é o acumulado da sessão (o Claude Code soma as
    /// retomadas); <paramref name="previousSessionCostUsd"/> é o acumulado no fim do pedido anterior da mesma sessão —
    /// o custo deste pedido é a diferença (0044). Acumulado menor que o anterior = sessão recomeçou: vale inteiro.
    /// </summary>
    public void RecordUsage(decimal? sessionCostUsd, decimal? previousSessionCostUsd, long? inputTokens, long? outputTokens, int? turns,
        long? freshInputTokens = null, long? cacheReadTokens = null, long? cacheWriteTokens = null, string? model = null)
    {
        if (sessionCostUsd is { } total)
        {
            total = Math.Max(0, total);
            var previous = SessionCostUsd ?? previousSessionCostUsd;
            var delta = previous is { } p && total >= p ? total - p : total;
            CostUsd = (CostUsd ?? 0) + delta;
            SessionCostUsd = total;
        }
        if (inputTokens is not null) InputTokens = (InputTokens ?? 0) + Math.Max(0, inputTokens.Value);
        if (outputTokens is not null) OutputTokens = (OutputTokens ?? 0) + Math.Max(0, outputTokens.Value);
        if (turns is not null) Turns = (Turns ?? 0) + Math.Max(0, turns.Value);
        if (freshInputTokens is not null) FreshInputTokens = (FreshInputTokens ?? 0) + Math.Max(0, freshInputTokens.Value);
        if (cacheReadTokens is not null) CacheReadTokens = (CacheReadTokens ?? 0) + Math.Max(0, cacheReadTokens.Value);
        if (cacheWriteTokens is not null) CacheWriteTokens = (CacheWriteTokens ?? 0) + Math.Max(0, cacheWriteTokens.Value);
        if (!string.IsNullOrWhiteSpace(model)) Model = Clean(model, MaxModelLength);
    }

    /// <summary>O processo terminou bem (a skill encerrou a vez: pergunta, PR aberto, plano concluído...).</summary>
    public void Complete(Guid workerId, int? exitCode, string? reason, DateTimeOffset now)
    {
        EnsureWorker(workerId);
        if (!IsActive) return;
        Finish(ExecutionRequestStatus.Done, Clean(reason, MaxErrorLength) ?? "Concluído", null, now);
        ExitCode = exitCode;
    }

    /// <summary>Falhou. <paramref name="retryable"/>: volta para a fila com espera (até o máximo de tentativas).</summary>
    public void Fail(Guid? workerId, string error, int? exitCode, string? stderrTail, bool retryable, DateTimeOffset now)
    {
        if (workerId is not null) EnsureWorker(workerId.Value);
        if (!IsActive) return;
        LastError = Clean(error, MaxErrorLength) ?? "Falha sem detalhe";
        ExitCode = exitCode;
        if (stderrTail is not null) StderrTail = Tail(stderrTail, MaxStderrLength);

        if (retryable && Attempts < MaxAttempts)
        {
            Status = ExecutionRequestStatus.Queued;
            NotBefore = now + Backoff[Math.Clamp(Attempts - 1, 0, Backoff.Length - 1)];
            LeaseUntil = null;
            Pid = null;
            ClearActivity();
            WaitReason = $"Nova tentativa ({Attempts + 1}/{MaxAttempts}) depois de: {LastError}";
            UpdatedAt = now;
            return;
        }
        Finish(ExecutionRequestStatus.Failed, LastError, null, now);
    }

    /// <summary>
    /// Limite de uso da conta do Claude (0041): volta para a fila até o reset, sem gastar tentativa — tentar antes só
    /// queimaria as tentativas.
    /// </summary>
    public void Throttle(Guid workerId, DateTimeOffset retryAt, string reason, string? stderrTail, DateTimeOffset now)
    {
        EnsureWorker(workerId);
        if (!IsActive) return;
        Status = ExecutionRequestStatus.Queued;
        Attempts = Math.Max(0, Attempts - 1);
        NotBefore = retryAt;
        LeaseUntil = null;
        Pid = null;
        LastError = Clean(reason, MaxErrorLength);
        WaitReason = Clean(reason, 500);
        ClearActivity();
        if (stderrTail is not null) StderrTail = Tail(stderrTail, MaxStderrLength);
        UpdatedAt = now;
    }

    /// <summary>Trava vencida: o executor sumiu (máquina desligou, processo morreu).</summary>
    public bool ExpireLease(DateTimeOffset now)
    {
        if (Status is not (ExecutionRequestStatus.Claimed or ExecutionRequestStatus.Running) || LeaseUntil is null || LeaseUntil > now)
            return false;
        Fail(null, WorkerName is null ? "O executor parou de dar sinal" : $"O executor {WorkerName} parou de dar sinal",
            null, null, retryable: true, now);
        return true;
    }

    /// <summary>Ninguém pegou o pedido a tempo.</summary>
    public bool ExpireQueued(DateTimeOffset now)
    {
        if (Status != ExecutionRequestStatus.Queued || now - CreatedAt < QueueExpiration)
            return false;
        Finish(ExecutionRequestStatus.Expired, WaitReason is null
            ? "Nenhum executor pegou o pedido em 24 h"
            : $"Nenhum executor pegou o pedido em 24 h ({WaitReason})", null, now);
        return true;
    }

    public void Cancel(string actor, string? reason, DateTimeOffset now)
    {
        if (!IsActive)
            throw new DomainException("Este pedido já terminou.");
        Finish(ExecutionRequestStatus.Cancelled, Clean(reason, MaxErrorLength) ?? $"Cancelado por {actor}", actor, now);
    }

    /// <summary>O dono libera o pedido mesmo com o orçamento do dia estourado.</summary>
    public void AllowOverBudget(DateTimeOffset now)
    {
        if (Status != ExecutionRequestStatus.Queued)
            throw new DomainException("Só dá para liberar um pedido que está na fila.");
        Force = true;
        UpdatedAt = now;
    }

    public void SetWaitReason(string? reason, DateTimeOffset now)
    {
        var r = Clean(reason, 500);
        if (Status != ExecutionRequestStatus.Queued || r == WaitReason) return;
        WaitReason = r;
        UpdatedAt = now;
    }

    private void Finish(string status, string? reason, string? actor, DateTimeOffset now)
    {
        Status = status;
        FinishedReason = reason;
        FinishedBy = actor;
        FinishedAt = now;
        ClearActivity(keepRecent: true);
        LeaseUntil = null;
        NotBefore = null;
        WaitReason = null;
        UpdatedAt = now;
    }

    private void EnsureWorker(Guid workerId)
    {
        if (WorkerId != workerId)
            throw new DomainException("O pedido não está com este executor.");
    }

    private static string? Clean(string? value, int max)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        return v.Length <= max ? v : v[..max];
    }

    private static string Tail(string value, int max) => value.Length <= max ? value : value[^max..];
}
