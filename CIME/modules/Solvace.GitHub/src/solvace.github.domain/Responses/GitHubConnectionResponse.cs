namespace solvace.github.domain.Responses;

/// <summary>0108: resultado de conectar/conferir o GitHub (nunca traz o token).</summary>
public class GitHubConnectionResponse
{
    public bool Connected { get; set; }

    /// <summary><c>oauth</c> | <c>gh</c> | <c>token</c>.</summary>
    public string? Method { get; set; }
    public string? Login { get; set; }
    public string? Organization { get; set; }

    /// <summary><c>ok</c> | <c>restricted</c> (organização não aprovou o app) | <c>sso</c> | <c>none</c> | <c>unknown</c>.</summary>
    public string? Access { get; set; }
    public string? AccessMessage { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>Onde pedir a aprovação do app à organização (só no OAuth).</summary>
    public string? ApprovalUrl { get; set; }
}

/// <summary>0108: o caminho "Conectar com GitHub" está ligado neste servidor?</summary>
public class GitHubOAuthStatusResponse
{
    public bool Enabled { get; set; }

    /// <summary>Por que está desligado (para o admin): sem Client ID, sem client secret, plugin não pessoal…</summary>
    public string? Reason { get; set; }
    public string? Organization { get; set; }
    public string? ApprovalUrl { get; set; }
}

public class GitHubOAuthStartResponse
{
    public string Url { get; set; } = string.Empty;
}
