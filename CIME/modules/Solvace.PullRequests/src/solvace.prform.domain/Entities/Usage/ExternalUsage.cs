namespace solvace.prform.domain.Entities.Usage;

/// <summary>
/// Uso por fora da tela (0135): chamadas do executor, do Claude pelo MCP, das skills e de scripts com chave pessoal.
/// Uma linha por hora × pessoa × canal × tipo de chave × área, somada sem ler antes (várias instâncias gravam juntas).
/// Não conta como "online" nem como último acesso — isso é só interação real na tela (<see cref="UsageSession.LastInputAt"/>).
/// </summary>
public class ExternalUsage
{
    public const int MaxChannelLength = 20;
    public const int MaxKeyKindLength = 20;
    public const int MaxAreaLength = 120;
    public const int MaxPathLength = 300;
    public const int MaxUserAgentLength = 200;

    /// <summary>Canais (de onde veio a chamada).</summary>
    public static readonly IReadOnlySet<string> Channels = new HashSet<string> { "executor", "mcp", "skills", "api" };

    public long Id { get; private set; }
    /// <summary>Início da hora (UTC).</summary>
    public DateTimeOffset Hour { get; private set; }
    /// <summary>Guid.Empty quando a chave não traz a pessoa.</summary>
    public Guid UserExternalId { get; private set; }
    public string UserName { get; private set; } = string.Empty;
    public string Channel { get; private set; } = string.Empty;
    /// <summary>Tipo da chave (executor, job, claude, personal, case, base, session) ou "legacy" (chave antiga).</summary>
    public string KeyKind { get; private set; } = string.Empty;
    /// <summary>Área chamada ("ExecutionQueue/claim", "mcp:prmake_plan").</summary>
    public string Area { get; private set; } = string.Empty;
    public int Requests { get; private set; }
    public int Errors { get; private set; }
    public long TotalMs { get; private set; }
    public DateTimeOffset FirstAt { get; private set; }
    public DateTimeOffset LastAt { get; private set; }
    public string? LastPath { get; private set; }
    public int? LastStatus { get; private set; }
    public string? LastUserAgent { get; private set; }
    public string? LastIp { get; private set; }

    protected ExternalUsage() { }
}
