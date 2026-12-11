using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cime.ExecutionAgent;

/// <summary>Configuração local do executor (~/.prmake-agent/config.json, só o dono lê).</summary>
public sealed class AgentConfig
{
    public string ApiBase { get; set; } = "https://api.softhouse.app.br/api/v1";
    /// <summary>Credencial do executor (devolvida pelo register).</summary>
    public string? Token { get; set; }
    public Guid? WorkerId { get; set; }
    public string? Name { get; set; }
    /// <summary>Pasta onde o Claude roda (raiz dos repositórios).</summary>
    public string? Workspace { get; set; }
    public string? ClaudePath { get; set; }
    public int TimeoutMinutes { get; set; } = 120;
    public int PauseGraceMinutes { get; set; } = 10;
    public int WorktreeRetentionDays { get; set; } = 7;
    public bool AutoUpdate { get; set; } = true;
    public bool Notifications { get; set; } = true;
    /// <summary>0095: porta da tela ao vivo (só 127.0.0.1) — a Bancada procura nesta porta; 0 desliga.</summary>
    public int LiveViewPort { get; set; } = 47615;
    /// <summary>0095: origens do PRMake que podem listar as sessões do navegador desta máquina.</summary>
    public List<string> LiveViewOrigins { get; set; } = ["https://app.softhouse.app.br", "http://localhost:4200"];
    /// <summary>0110: o executor clona sozinho (em ~/.prmake/repos) o repositório que falta no mapa; false desliga nesta máquina.</summary>
    public bool ManagedRepos { get; set; } = true;
    /// <summary>0130: chave do MCP do Claude Code desta máquina (só o id e a validade — o token fica no Claude Code).</summary>
    public Guid? McpKeyId { get; set; }
    public DateTimeOffset? McpKeyIssuedAt { get; set; }
    public DateTimeOffset? McpKeyExpiresAt { get; set; }
    /// <summary>
    /// 0131: como o MCP do PRMake está no Claude Code desta máquina — <c>header</c> (chave da máquina, 0130) ou <c>oauth</c>
    /// (a pessoa autorizou pelo navegador; a chave da máquina deixa de ser renovada e vence sozinha).
    /// </summary>
    public string? McpAuth { get; set; }
    /// <summary>0132: máquina recém-conectada pelo Permitir — o serviço roda a preparação automática uma vez ao subir.</summary>
    public bool SetupPending { get; set; }
}

public sealed class RegisterRequest
{
    public string Host { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Os { get; set; }
    public string? AgentVersion { get; set; }
}

public sealed class RegistrationResponse
{
    public WorkerInfo Worker { get; set; } = new();
    public string Token { get; set; } = string.Empty;
}

public sealed class WorkerInfo
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool Online { get; set; }
    public int MaxConcurrency { get; set; }
    public string? AgentVersion { get; set; }
    public string? LatestAgentVersion { get; set; }
    public int Running { get; set; }
    public int DoctorProblems { get; set; }
}

public sealed class ReportRequest
{
    public string? AgentVersion { get; set; }
    public string? ClaudeVersion { get; set; }
    public string? SkillsVersion { get; set; }
    public string? Workspace { get; set; }
    public JsonElement? Capabilities { get; set; }
}

public sealed class WorkerState
{
    public string Status { get; set; } = "active";
    public int MaxConcurrency { get; set; } = 1;
    public string? LatestAgentVersion { get; set; }
    public bool DoctorRequested { get; set; }
    public List<Guid> ActiveRequestIds { get; set; } = [];
    /// <summary>0068: há pedido que esta máquina pode pegar agora.</summary>
    public bool QueueReady { get; set; }
    /// <summary>0085: itens de trabalho ao mesmo tempo (pista própria, fora do MaxConcurrency); o PRMake confere a mesma regra.</summary>
    public int WorkItemSlots { get; set; } = 2;
    /// <summary>Próximo sinal de vida em N s (relay falhando no PRMake); nulo = 60 s.</summary>
    public int? ReportEverySeconds { get; set; }
}

/// <summary>0068: conexão ao relay de tempo real (GET ExecutionWorker/realtime).</summary>
public sealed class RealTimeInfo
{
    public string? Url { get; set; }
    public string? AccessToken { get; set; }
    public string Group { get; set; } = string.Empty;
    public string Event { get; set; } = string.Empty;
}

public sealed class DoctorCheck
{
    public string Name { get; set; } = string.Empty;
    public bool Ok { get; set; }
    public string? Message { get; set; }
    public string? Severity { get; set; }
}

public sealed class DoctorRequest
{
    public List<DoctorCheck> Checks { get; set; } = [];
}

public sealed class RequestInfo
{
    public Guid Id { get; set; }
    public string CardNumber { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public Guid? PlanId { get; set; }
    public string? SessionId { get; set; }
    public string? SessionHost { get; set; }
    public string? SessionCwd { get; set; }
    public string RequestedBy { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; }
    /// <summary>79047: especialista investigando (a fundo ou diagnóstico detectado) — teto de tempo maior.</summary>
    public bool Deep { get; set; }
}

public sealed class ClaimResponse
{
    public RequestInfo Request { get; set; } = new();
    public string ResumePrompt { get; set; } = string.Empty;
    public string FreshPrompt { get; set; } = string.Empty;
    public decimal? RemainingBudgetUsd { get; set; }
    /// <summary>0047: fase do card (analysis | correction) e o modelo do Claude Code para ela (null = padrão da máquina).</summary>
    public string? Phase { get; set; }
    public string? Model { get; set; }
    /// <summary>0080: pedido do Especialista do caso — token restrito ao caso (MCP e scripts; nunca altera o plano).</summary>
    public string? CaseToken { get; set; }
    /// <summary>0085: número do item de trabalho (pedidos work-item/work-item-undo) — limpa os worktrees do item no fim.</summary>
    public long? WorkItemNumber { get; set; }
    /// <summary>0102: esforço do Claude Code (<c>--effort</c>); null = o padrão da máquina.</summary>
    public string? Effort { get; set; }
    /// <summary>0102: anexos da pergunta da Base Solvace (gravados na pasta do pedido, <c>PRMAKE_FILES_DIR</c>).</summary>
    public List<ClaimFile>? Files { get; set; }
    /// <summary>Card 80284: skill que vai no prompt de sistema (<c>--append-system-prompt-file</c>); o prompt já conta com ela.</summary>
    public string? SystemSkill { get; set; }
}

/// <summary>1.9.2: GET ExecutionQueue/ready.</summary>
public sealed class QueueReady
{
    public bool Ready { get; set; }
}

/// <summary>0102: anexo do pedido (base64).</summary>
public sealed class ClaimFile
{
    public string Name { get; set; } = string.Empty;
    public string MediaType { get; set; } = string.Empty;
    public string Data { get; set; } = string.Empty;
}

public sealed class StartRequest
{
    public int? Pid { get; set; }
    public string? SessionId { get; set; }
}

/// <summary>0126: o que o executor faz pelo Mako nesta máquina.</summary>
public sealed class MakoMachineConfig
{
    public bool Calendar { get; set; }
    public int IntervalSeconds { get; set; }
}

/// <summary>0126: a agenda da máquina (próximos 7 dias) ou o erro da leitura.</summary>
public sealed class MakoAgendaSync
{
    public string? Host { get; set; }
    public List<JsonElement>? Events { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
}

/// <summary>0124: rascunho da resposta do especialista/Mako (o texto até agora; <c>Done</c> = terminou de escrever).</summary>
public sealed class DraftRequest
{
    public string Text { get; set; } = string.Empty;
    public bool Done { get; set; }
}

public sealed class HeartbeatRequest
{
    public int? Pid { get; set; }
    public string? StderrTail { get; set; }
    /// <summary>0050: o que o Claude está fazendo agora e as últimas atividades (rótulos, nunca o comando).</summary>
    public ActivityItem? Activity { get; set; }
    public List<ActivityItem>? Recent { get; set; }
}

public sealed class HeartbeatResponse
{
    public string Action { get; set; } = "continue";
    public string RequestStatus { get; set; } = string.Empty;
    public string? PlanStatus { get; set; }
    public string? Reason { get; set; }
}

public sealed class FinishRequest
{
    public string Outcome { get; set; } = "done";
    public int? ExitCode { get; set; }
    public string? Reason { get; set; }
    public string? Error { get; set; }
    public string? StderrTail { get; set; }
    public bool Retryable { get; set; } = true;
    /// <summary>total_cost_usd do Claude Code: ACUMULADO da sessão quando ela é retomada (o PRMake grava a diferença).</summary>
    public decimal? CostUsd { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public int? Turns { get; set; }
    public DateTimeOffset? RetryAt { get; set; }
    // 0044: partes da entrada desta execução, modelo e o consumo final da sessão (transcript) para o plano.
    public long? FreshInputTokens { get; set; }
    public long? CacheReadTokens { get; set; }
    public long? CacheWriteTokens { get; set; }
    public string? Model { get; set; }
    public string? SessionId { get; set; }
    public SessionUsage? SessionUsage { get; set; }
    /// <summary>0111: texto final do Claude na ação de IA da tela (pedido ai-generate).</summary>
    public string? ResultText { get; set; }
}

/// <summary>Consumo acumulado da sessão (mesmo formato do <c>PUT ExecutionPlan/{id}/usage</c> da skill).</summary>
public sealed class SessionUsage
{
    public string SessionId { get; set; } = string.Empty;
    public string? Host { get; set; }
    public int Turns { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheReadTokens { get; set; }
    public long CacheWriteTokens { get; set; }
    public string? Model { get; set; }
    public int? McpCalls { get; set; }
    public int? ScriptCalls { get; set; }
    public int? KbCalls { get; set; }
    public int? SearchCalls { get; set; }
    /// <summary>0047: os mesmos tokens separados por modelo (Opus na análise, Sonnet na correção).</summary>
    public List<ModelTokens>? Models { get; set; }
    /// <summary>0055: de onde a sessão leu (engenharia reversa × base × código) e os arquivos de código explorados.</summary>
    public List<ReadSource>? Sources { get; set; }
    public List<ExploredFile>? ExploredFiles { get; set; }
}

/// <summary>Leituras de uma origem (0055): re | base | code-confirm | code-explore | code-search.</summary>
public sealed class ReadSource
{
    public string Key { get; set; } = string.Empty;
    public int Calls { get; set; }
    public long Tokens { get; set; }
}

/// <summary>Arquivo de código lido sem item da engenharia reversa que o cite (0055).</summary>
public sealed class ExploredFile
{
    public string Path { get; set; } = string.Empty;
    public int Reads { get; set; }
    public long Tokens { get; set; }
}

/// <summary>Consumo da sessão em um modelo (0047).</summary>
public sealed class ModelTokens
{
    public string Model { get; set; } = string.Empty;
    public int Turns { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheReadTokens { get; set; }
    public long CacheWriteTokens { get; set; }
}

public sealed class PlanPending
{
    public string Status { get; set; } = string.Empty;
    public List<JsonElement> UserActions { get; set; } = [];
}

public sealed class AgentDescriptor
{
    public string? Version { get; set; }
    public List<string> Rids { get; set; } = [];
}

/// <summary>0108: conferência do token do canal local (POST ExecutionWorker/local-token/verify).</summary>
public sealed class LocalTokenVerifyRequest
{
    public string Token { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
}

public sealed class LocalTokenVerifyResponse
{
    public bool Valid { get; set; }
    public string? Purpose { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>0108: token do gh desta máquina entregue à API (POST ExecutionWorker/github-token).</summary>
public sealed class GitHubTokenRequest
{
    public string Token { get; set; } = string.Empty;
    public string LocalToken { get; set; } = string.Empty;
}

/// <summary>0110: token do canal local pedido com a api-key da pessoa (instalador: conectar o GitHub pelo gh desta máquina).</summary>
public sealed class LocalTokenRequest
{
    public string Purpose { get; set; } = string.Empty;
}

public sealed class LocalTokenResponse
{
    public string Token { get; set; } = string.Empty;
    public string? Purpose { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentConfig))]
[JsonSerializable(typeof(RegisterRequest))]
[JsonSerializable(typeof(RegistrationResponse))]
[JsonSerializable(typeof(WorkerInfo))]
[JsonSerializable(typeof(ReportRequest))]
[JsonSerializable(typeof(WorkerState))]
[JsonSerializable(typeof(RealTimeInfo))]
[JsonSerializable(typeof(DoctorRequest))]
[JsonSerializable(typeof(ClaimResponse))]
[JsonSerializable(typeof(QueueReady))]
[JsonSerializable(typeof(StartRequest))]
[JsonSerializable(typeof(HeartbeatRequest))]
[JsonSerializable(typeof(HeartbeatResponse))]
[JsonSerializable(typeof(DraftRequest))]
[JsonSerializable(typeof(MakoMachineConfig))]
[JsonSerializable(typeof(MakoAgendaSync))]
[JsonSerializable(typeof(FinishRequest))]
[JsonSerializable(typeof(PlanPending))]
[JsonSerializable(typeof(AgentDescriptor))]
[JsonSerializable(typeof(PromotionClaim))]
[JsonSerializable(typeof(PromotionReport))]
[JsonSerializable(typeof(PromotionHeartbeat))]
[JsonSerializable(typeof(AwsRefreshClaim))]
[JsonSerializable(typeof(AwsRefreshReport))]
[JsonSerializable(typeof(AwsRefreshHeartbeat))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(LocalTokenVerifyRequest))]
[JsonSerializable(typeof(LocalTokenVerifyResponse))]
[JsonSerializable(typeof(GitHubTokenRequest))]
[JsonSerializable(typeof(LocalTokenRequest))]
[JsonSerializable(typeof(LocalTokenResponse))]
[JsonSerializable(typeof(ManagedReposSettings))]
[JsonSerializable(typeof(GitCredentialResponse))]
[JsonSerializable(typeof(AccessTokenResponse))]
[JsonSerializable(typeof(UserTokenRequest))]
[JsonSerializable(typeof(ClaudeKeyRequest))]
public partial class AgentJson : JsonSerializerContext;

/// <summary>Config com indentação (arquivo editável à mão).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true)]
[JsonSerializable(typeof(AgentConfig))]
public partial class AgentConfigJson : JsonSerializerContext;
