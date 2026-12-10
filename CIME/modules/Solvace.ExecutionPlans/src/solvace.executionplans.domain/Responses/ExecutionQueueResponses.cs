using System.Text.Json;
using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.domain.Responses;

public class ExecutionRequestResponse
{
    public Guid Id { get; set; }
    public string CardNumber { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    /// <summary>0080: especialista em "investigar a fundo".</summary>
    /// <summary>0123: nível do roteador do Mako (modelo/effort do pedido na conversa do Mako).</summary>
    public string? Route { get; set; }
    public bool Deep { get; set; }
    /// <summary>"A fundo" pedido pela pessoa: modelo de investigação (o deduzido do texto usa o modelo rápido).</summary>
    public bool DeepModel { get; set; }
    public string Source { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public Guid? PlanId { get; set; }
    public string? SessionId { get; set; }
    public string? SessionHost { get; set; }
    public Guid OwnerUserId { get; set; }
    public string OwnerName { get; set; } = string.Empty;
    public string RequestedBy { get; set; } = string.Empty;
    public Guid? TargetWorkerId { get; set; }
    public Guid? WorkerId { get; set; }
    public string? WorkerName { get; set; }
    public string? Note { get; set; }
    public bool Force { get; set; }
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; }
    public DateTimeOffset? NotBefore { get; set; }
    public string? WaitReason { get; set; }
    /// <summary>Código do motivo de espera para a tela: no-worker | offline | paused | busy | budget | retry | gathering | throttled | updating (0050) | null.</summary>
    public string? WaitCode { get; set; }
    public string? LastError { get; set; }
    public string? StderrTail { get; set; }
    public int? ExitCode { get; set; }
    public string? FinishedReason { get; set; }
    public string? FinishedBy { get; set; }
    /// <summary>Custo deste pedido (0044: já sem o acumulado das execuções anteriores da mesma sessão).</summary>
    public decimal? CostUsd { get; set; }
    /// <summary>Acumulado da sessão no fim do pedido (como o Claude Code informa).</summary>
    public decimal? SessionCostUsd { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public long? FreshInputTokens { get; set; }
    public long? CacheReadTokens { get; set; }
    public long? CacheWriteTokens { get; set; }
    public string? Model { get; set; }
    public int? Turns { get; set; }
    /// <summary>0049: fase do card quando a máquina pegou o pedido (analysis | correction).</summary>
    public string? Phase { get; set; }
    /// <summary>0049: a correção começou numa sessão nova (não retomou a da análise).</summary>
    public bool NewSession { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public DateTimeOffset? LastHeartbeatAt { get; set; }
    /// <summary>0050: o que o Claude está fazendo agora (rótulo do executor) e as últimas atividades, mais novas primeiro.</summary>
    public ExecutionActivityResponse? CurrentActivity { get; set; }
    public List<ExecutionActivityResponse> RecentActivities { get; set; } = [];
}

public class ExecutionActivityResponse
{
    public string Label { get; set; } = string.Empty;
    public string? Tool { get; set; }
    public string? Detail { get; set; }
    public DateTimeOffset At { get; set; }

    public static ExecutionActivityResponse From(ExecutionActivity a) => new() { Label = a.Label, Tool = a.Tool, Detail = a.Detail, At = a.At };
}

public class ExecutionWorkerResponse
{
    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }
    public string OwnerName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public string? Os { get; set; }
    public string? AgentVersion { get; set; }
    public string? ClaudeVersion { get; set; }
    public string? SkillsVersion { get; set; }
    public string? Workspace { get; set; }
    public int MaxConcurrency { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool Online { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public JsonElement? Capabilities { get; set; }
    public JsonElement? Doctor { get; set; }
    public DateTimeOffset? DoctorAt { get; set; }
    /// <summary>Diagnóstico pedido pela tela e ainda não recebido.</summary>
    public bool DoctorPending { get; set; }
    /// <summary>Limite de uso da conta do Claude atingido até este horário (null = livre).</summary>
    public DateTimeOffset? ThrottledUntil { get; set; }
    /// <summary>Checagens do doctor que falharam (resumo para a tela).</summary>
    public int DoctorProblems { get; set; }
    public int Running { get; set; }
    /// <summary>Versão do executor publicada pelo PRMake (para avisar "desatualizado").</summary>
    public string? LatestAgentVersion { get; set; }

    /// <summary>
    /// 0099 (ajustes 2): perfil do dono para os primeiros passos e o doctor — <c>management</c> (só management, sem papel de dev
    /// nem admin) ou <c>dev</c>. Preenchido nas respostas para o próprio dono (<c>GET ExecutionWorker/mine</c> e ações dele).
    /// </summary>
    public string? Profile { get; set; }

    /// <summary>
    /// 0099 (ajustes 2): para cada checagem do doctor (pelo nome), os perfis que precisam dela (<c>["dev","management"]</c> ou
    /// <c>["dev"]</c>). Fora do perfil = "não necessário para o seu perfil" (nunca erro).
    /// </summary>
    public Dictionary<string, List<string>>? DoctorRequiredFor { get; set; }

    /// <summary>0099 (ajustes 2): checagens que falharam e são necessárias para o <see cref="Profile"/>.</summary>
    public int? ProfileDoctorProblems { get; set; }
}

/// <summary>
/// 0099 (ajustes 2): o que o doctor exige por perfil. PO / gestor de problemas (<c>management</c>): Claude Code instalado e com
/// login, skills do PRMake (+ api-key e MCP), executor registrado e as ferramentas que as skills usam (bash, jq, python3) — sem
/// workspace/repositórios, git, AWS, NuGet/CodeArtifact nem bancos. O resto é só do perfil <c>dev</c>.
/// </summary>
public static class DoctorProfiles
{
    public const string Dev = "dev";
    public const string Management = "management";

    /// <summary>Checagens (nome exato do doctor do executor) que o perfil management também precisa.</summary>
    public static readonly IReadOnlySet<string> ManagementChecks = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Claude Code", "Login do Claude Code", "MCP do PRMake", "Skills do PRMake", "api-key do usuário", "Credencial do executor",
        "Ferramenta bash", "Ferramenta jq", "Ferramenta python3"
    };

    public static List<string> RequiredFor(string? check) =>
        ManagementChecks.Contains((check ?? string.Empty).Trim()) ? [Dev, Management] : [Dev];

    /// <summary>Preenche perfil, exigências por checagem e os problemas que contam para o perfil.</summary>
    public static ExecutionWorkerResponse Apply(ExecutionWorkerResponse w, string profile)
    {
        w.Profile = profile;
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var problems = 0;
        if (w.Doctor is { ValueKind: System.Text.Json.JsonValueKind.Array } checks)
            foreach (var c in checks.EnumerateArray())
            {
                if (c.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                var name = c.TryGetProperty("name", out var n) && n.ValueKind == System.Text.Json.JsonValueKind.String ? n.GetString() ?? string.Empty : string.Empty;
                var required = RequiredFor(name);
                map[name] = required;
                if (c.TryGetProperty("ok", out var ok) && ok.ValueKind == System.Text.Json.JsonValueKind.False && required.Contains(profile))
                    problems++;
            }
        foreach (var name in ManagementChecks)
            map.TryAdd(name, [Dev, Management]);
        w.DoctorRequiredFor = map;
        w.ProfileDoctorProblems = problems;
        return w;
    }
}

/// <summary>Registro do executor: a credencial só aparece aqui (guarde-a).</summary>
public class ExecutionWorkerRegistrationResponse
{
    public ExecutionWorkerResponse Worker { get; set; } = new();
    public string Token { get; set; } = string.Empty;
}

/// <summary>Estado da fila no card: pedido ativo, últimos pedidos e as máquinas de quem está vendo.</summary>
public class ExecutionCardQueueResponse
{
    public ExecutionRequestResponse? Active { get; set; }
    public List<ExecutionRequestResponse> Recent { get; set; } = [];
    public List<ExecutionWorkerResponse> MyWorkers { get; set; } = [];
    /// <summary>Máquinas do dono do pedido ativo (quando não é quem está vendo).</summary>
    public List<ExecutionWorkerResponse> OwnerWorkers { get; set; } = [];
}

/// <summary>O que o executor recebe ao pegar um pedido.</summary>
public class ExecutionClaimResponse
{
    public ExecutionRequestResponse Request { get; set; } = new();
    /// <summary>Prompt para continuar a sessão (<c>claude --resume</c>).</summary>
    public string ResumePrompt { get; set; } = string.Empty;
    /// <summary>Prompt de uma sessão nova (sem a sessão nesta máquina ou pedido de análise).</summary>
    public string FreshPrompt { get; set; } = string.Empty;
    /// <summary>Saldo do orçamento do dia (para <c>--max-budget-usd</c>); null = sem limite.</summary>
    public decimal? RemainingBudgetUsd { get; set; }
    /// <summary>
    /// 0047: fase do card nesta execução (analysis | correction) e o modelo que o executor passa ao Claude Code
    /// (<c>--model</c>; ex.: <c>opus</c> na análise, <c>sonnet</c> na correção). Modelo null = o padrão da máquina.
    /// </summary>
    public string Phase { get; set; } = ExecutionPhase.Analysis;
    public string? Model { get; set; }
    /// <summary>
    /// 0080: pedido do Especialista do caso — token restrito ao caso (leitura, conversa e o que a pessoa pede — CaseSpecialistMiddleware), que o
    /// executor passa ao MCP (<c>--mcp-config --strict-mcp-config</c>) e aos scripts (<c>PRMAKE_TOKEN</c>). Vale só
    /// enquanto o pedido estiver ativo.
    /// </summary>
    public string? CaseToken { get; set; }
    /// <summary>0085: número do item de trabalho (pedidos work-item/work-item-undo) — o executor limpa os worktrees do item no fim.</summary>
    public long? WorkItemNumber { get; set; }
    /// <summary>0102: esforço do Claude Code (<c>--effort</c>: low | medium | high | xhigh | max); null = o padrão da máquina.</summary>
    public string? Effort { get; set; }
    /// <summary>0102: anexos da pergunta da Base Solvace — o executor grava na pasta do pedido (<c>PRMAKE_FILES_DIR</c>).</summary>
    public List<BaseQuestionFile>? Files { get; set; }
    /// <summary>
    /// Card 80284: skill que o executor (1.16.0+) carrega no prompt de sistema (<c>--append-system-prompt-file</c> com o
    /// SKILL.md instalado) — o prompt já diz que as instruções estão lá. Null = o Claude lê o SKILL.md (executor antigo, análise).
    /// </summary>
    public string? SystemSkill { get; set; }
}

public class ExecutionHeartbeatResponse
{
    /// <summary>continue | cancel.</summary>
    public string Action { get; set; } = "continue";
    public string RequestStatus { get; set; } = string.Empty;
    public string? PlanStatus { get; set; }
    public string? Reason { get; set; }
}

public class ExecutionWorkerStateResponse
{
    public string Status { get; set; } = string.Empty;
    public int MaxConcurrency { get; set; }
    public string? LatestAgentVersion { get; set; }
    /// <summary>A tela pediu "rodar diagnóstico agora".</summary>
    public bool DoctorRequested { get; set; }
    /// <summary>Pedidos que o PRMake ainda considera deste executor (o executor reconcilia com os processos dele).</summary>
    public List<Guid> ActiveRequestIds { get; set; } = [];
    /// <summary>0068: há pedido que este executor pode pegar agora — ele chama o next (cobre o que fica pronto com o tempo).</summary>
    public bool QueueReady { get; set; }
    /// <summary>0085: itens de trabalho rodando ao mesmo tempo nesta máquina (fora do <see cref="MaxConcurrency"/>).</summary>
    public int WorkItemSlots { get; set; } = 2;
    /// <summary>
    /// Intervalo do próximo sinal de vida. Preenchido só com o relay falhando (o aviso de fila pode não chegar): o
    /// executor volta a perguntar mais cedo; nulo = o padrão dele (60 s).
    /// </summary>
    public int? ReportEverySeconds { get; set; }
}

/// <summary>0068: conexão do executor ao relay de tempo real.</summary>
public class ExecutionWorkerRealTimeResponse
{
    /// <summary>URL do hub; nula = sem relay (desenvolvimento) — o executor segue consultando a fila.</summary>
    public string? Url { get; set; }
    public string? AccessToken { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string Group { get; set; } = string.Empty;
    public string Event { get; set; } = string.Empty;
}

public class ExecutionUserSettingsResponse
{
    public decimal? DailyBudgetUsd { get; set; }
    public decimal SpentTodayUsd { get; set; }
    public bool AutoAnalyzeEnabled { get; set; }
    public List<string> AutoWorkItemTypes { get; set; } = [];
    public List<string> AutoStates { get; set; } = [];
    public List<string> AutoAreaPaths { get; set; } = [];
    public string? AutoAssignedTo { get; set; }
    public int AutoMaxPerDay { get; set; }
    public DateTimeOffset? AutoLastCheckAt { get; set; }
    public string? AutoLastError { get; set; }
}

/// <summary>0076: preferência de publicação da situação na discussion (do usuário logado) e o padrão global.</summary>
public class SituationPostSettingsResponse
{
    public bool? AutoPost { get; set; }
    public bool GlobalDefault { get; set; }
    public bool Effective => AutoPost ?? GlobalDefault;
}

public static class ExecutionQueueResponseExtensions
{
    public static ExecutionRequestResponse ToResponse(this ExecutionRequest r) => new()
    {
        Id = r.Id,
        CardNumber = r.CardNumber,
        Kind = r.Kind,
        Deep = r.Deep,
        DeepModel = r.DeepModel,
        Route = r.Route,
        Source = r.Source,
        Status = r.Status,
        PlanId = r.PlanId,
        SessionId = r.SessionId,
        SessionHost = r.SessionHost,
        OwnerUserId = r.OwnerUserId,
        OwnerName = r.OwnerName,
        RequestedBy = r.RequestedBy,
        TargetWorkerId = r.TargetWorkerId,
        WorkerId = r.WorkerId,
        WorkerName = r.WorkerName,
        Note = r.Note,
        Force = r.Force,
        Attempts = r.Attempts,
        MaxAttempts = r.MaxAttempts,
        NotBefore = r.NotBefore,
        WaitReason = r.WaitReason,
        LastError = r.LastError,
        StderrTail = r.StderrTail,
        ExitCode = r.ExitCode,
        FinishedReason = r.FinishedReason,
        FinishedBy = r.FinishedBy,
        CostUsd = r.CostUsd,
        SessionCostUsd = r.SessionCostUsd,
        InputTokens = r.InputTokens,
        OutputTokens = r.OutputTokens,
        FreshInputTokens = r.FreshInputTokens,
        CacheReadTokens = r.CacheReadTokens,
        CacheWriteTokens = r.CacheWriteTokens,
        Model = r.Model,
        Turns = r.Turns,
        Phase = r.Phase,
        NewSession = r.NewSession,
        CreatedAt = r.CreatedAt,
        ClaimedAt = r.ClaimedAt,
        StartedAt = r.StartedAt,
        FinishedAt = r.FinishedAt,
        LastHeartbeatAt = r.LastHeartbeatAt,
        CurrentActivity = r.CurrentActivity is { } label && r.CurrentActivityAt is { } at
            ? new ExecutionActivityResponse { Label = label, Tool = r.CurrentActivityTool, At = at }
            : null,
        RecentActivities = ExecutionActivity.Parse(r.RecentActivities).Select(ExecutionActivityResponse.From).ToList()
    };

    public static ExecutionWorkerResponse ToResponse(this ExecutionWorker w, DateTimeOffset now, int running = 0, string? latestAgentVersion = null)
    {
        var doctor = Parse(w.Doctor);
        return new ExecutionWorkerResponse
        {
            Id = w.Id,
            OwnerUserId = w.OwnerUserId,
            OwnerName = w.OwnerName,
            Name = w.Name,
            Host = w.Host,
            Os = w.Os,
            AgentVersion = w.AgentVersion,
            ClaudeVersion = w.ClaudeVersion,
            SkillsVersion = w.SkillsVersion,
            Workspace = w.Workspace,
            MaxConcurrency = w.MaxConcurrency,
            Status = w.Status,
            Online = w.IsOnline(now),
            LastSeenAt = w.LastSeenAt,
            CreatedAt = w.CreatedAt,
            Capabilities = Parse(w.Capabilities),
            Doctor = doctor,
            DoctorAt = w.DoctorAt,
            DoctorPending = w.DoctorPending,
            ThrottledUntil = w.IsThrottled(now) ? w.ThrottledUntil : null,
            DoctorProblems = doctor is { ValueKind: JsonValueKind.Array } arr
                ? arr.EnumerateArray().Count(c => c.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
                : 0,
            Running = running,
            LatestAgentVersion = latestAgentVersion
        };
    }

    private static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Resposta do GET ExecutionQueue/ready (o executor com o relay fora).</summary>
public class ExecutionQueueReadyResponse
{
    public bool Ready { get; set; }
}

/// <summary>0102: pergunta à Base Solvace respondida pelo executor — andamento (do pedido) e a resposta.</summary>
public class BaseQuestionResponse
{
    public Guid Id { get; set; }
    /// <summary>Chave da pergunta na fila: a tela ouve <c>execplan:{Key}</c>.</summary>
    public string Key { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    public bool Deep { get; set; }
    public bool HasFiles { get; set; }
    /// <summary>queued | claimed | running | done | failed | cancelled | expired (done sem resposta vira failed).</summary>
    public string Status { get; set; } = ExecutionRequestStatus.Queued;
    public Guid RequestId { get; set; }
    public string? WaitReason { get; set; }
    public string? WaitCode { get; set; }
    public string? WorkerName { get; set; }
    public ExecutionActivityResponse? Activity { get; set; }
    /// <summary>JSON do <c>ArchitectureAskResponse</c> (o mesmo formato do Pergunte pelo provedor).</summary>
    public JsonElement? Answer { get; set; }
    public string? Error { get; set; }
    public string? Model { get; set; }
    public decimal? CostUsd { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
}
