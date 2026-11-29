namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0111: ação de IA da tela (descrição do PR, Root Cause, resumos, assistente…) que o Claude Code da máquina de quem pediu
/// gera em vez do provedor de IA do servidor (pedido <see cref="ExecutionRequestKind.AiGenerate"/>). A tela espera o texto na
/// mesma requisição (o servidor consulta esta linha); o prompt só serve ao executor e sai quando o pedido termina.
/// </summary>
public class AiGeneration
{
    public const string KeyPrefix = "AI-";
    public const int MaxActionLength = 80;
    /// <summary>Teto do prompt (o da descrição do PR com os diffs cabe com folga; acima disso o provedor também cortaria).</summary>
    public const int MaxPromptLength = 1_500_000;
    /// <summary>Teto da resposta guardada (a tela mostra texto; o Claude não escreve mais que isso numa ação).</summary>
    public const int MaxResultLength = 400_000;

    public Guid Id { get; private set; }
    /// <summary>"Card" do pedido na fila (<c>AI-</c> + 12 hex): um por geração.</summary>
    public string Key { get; private set; } = string.Empty;
    public Guid OwnerUserId { get; private set; }
    public string OwnerName { get; private set; } = string.Empty;
    /// <summary>Ação de negócio (ex.: pr:generate, devops:summary) — a mesma do consumo de IA.</summary>
    public string Action { get; private set; } = string.Empty;
    /// <summary>Prompt montado pela tela/servidor; null depois que o pedido termina.</summary>
    public string? Prompt { get; private set; }
    public Guid RequestId { get; private set; }
    /// <summary>Texto que o Claude devolveu (null enquanto não terminou ou se terminou sem resposta).</summary>
    public string? Result { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public uint Version { get; private set; }

    protected AiGeneration() { }

    public AiGeneration(Guid ownerUserId, string ownerName, string? action, string prompt, DateTimeOffset now)
    {
        var p = prompt ?? string.Empty;
        if (string.IsNullOrWhiteSpace(p))
            throw new DomainException("Prompt vazio.");
        if (ownerUserId == Guid.Empty)
            throw new DomainException("Usuário não identificado.");
        Id = Guid.NewGuid();
        Key = KeyOf(Id);
        OwnerUserId = ownerUserId;
        var name = (ownerName ?? string.Empty).Trim();
        OwnerName = name.Length == 0 ? "Usuário" : name[..Math.Min(name.Length, 200)];
        var a = (action ?? string.Empty).Trim();
        Action = a.Length == 0 ? "ai" : a[..Math.Min(a.Length, MaxActionLength)];
        Prompt = p.Length <= MaxPromptLength ? p : p[..MaxPromptLength];
        CreatedAt = now;
    }

    public static string KeyOf(Guid id) => KeyPrefix + id.ToString("N")[..12].ToUpperInvariant();

    public static bool IsKey(string? card) =>
        card is { Length: 15 } k && k.StartsWith(KeyPrefix, StringComparison.Ordinal) && k[3..].All(char.IsAsciiHexDigit);

    public void AttachRequest(Guid requestId) => RequestId = requestId;

    public bool HasResult => Result is not null;

    /// <summary>O pedido terminou: guarda o texto (quando veio) e solta o prompt.</summary>
    public void Finish(string? result, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(result))
            Result = result.Length <= MaxResultLength ? result : result[..MaxResultLength];
        Prompt = null;
        FinishedAt ??= now;
    }
}
