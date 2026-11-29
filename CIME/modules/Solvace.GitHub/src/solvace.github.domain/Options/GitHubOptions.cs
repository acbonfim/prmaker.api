namespace solvace.github.domain.Options;

public class GitHubOptions
{
    public const string SectionName = "GitHub";

    public string Token { get; set; } = string.Empty;
    public string Owner { get; set; } = string.Empty;
    public string Repo { get; set; } = string.Empty;
    public string? Branch { get; set; }

    /// <summary>0108: "Conectar com GitHub" (OAuth App). O Client ID fica no plugin; aqui só o que é do ambiente.</summary>
    public GitHubOAuthOptions OAuth { get; set; } = new();
}

/// <summary>
/// 0108: parte do OAuth que depende do ambiente. <see cref="ClientSecret"/> só por configuração de ambiente (Secret Manager
/// em produção, <c>GitHub__OAuth__ClientSecret</c>) — vazio = o caminho "Conectar com GitHub" fica desligado.
/// </summary>
public class GitHubOAuthOptions
{
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>Callback registrado no app OAuth (a API recebe o <c>code</c> e devolve para o front).</summary>
    public string CallbackUrl { get; set; } = string.Empty;

    /// <summary>Endereço do front para onde a pessoa volta depois de autorizar (só caminhos relativos a ele).</summary>
    public string FrontUrl { get; set; } = string.Empty;

    /// <summary>GitHub web (autorização e troca do código). Outro valor só para GitHub Enterprise ou teste local.</summary>
    public string WebBaseUrl { get; set; } = "https://github.com";
}
