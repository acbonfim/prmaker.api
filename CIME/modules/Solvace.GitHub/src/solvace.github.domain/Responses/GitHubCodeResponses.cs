namespace solvace.github.domain.Responses;

/// <summary>0115: arquivo lido do GitHub numa branch/commit (o texto inteiro, para recortar as linhas).</summary>
public class GitHubFileResponse
{
    /// <summary>Repositório como o PRMake usa (<c>nome</c> do Owner do plugin ou <c>dono/nome</c>).</summary>
    public string Repository { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    /// <summary>Branch (ou referência) pedida — a padrão do repositório quando não informada.</summary>
    public string Ref { get; set; } = string.Empty;
    /// <summary>Commit em que o arquivo foi lido (a fotografia fica presa a ele).</summary>
    public string CommitSha { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string? Url { get; set; }
}

/// <summary>0115: resultado da busca de código no GitHub (sem número de linha — a API não dá; os trechos vêm do text-match).</summary>
public class GitHubCodeHit
{
    public string Repository { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string? Url { get; set; }
    public List<string> Fragments { get; set; } = [];
}
