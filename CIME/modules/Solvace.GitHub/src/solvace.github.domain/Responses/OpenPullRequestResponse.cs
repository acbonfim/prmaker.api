namespace solvace.github.domain.Responses;

/// <summary>
/// 0133: PR aberto de um repositório, como o GitHub lista (<c>GET pulls?state=open</c>) — inclusive os abertos direto no GitHub,
/// fora do PRMake. Base da caixa de PRs da barra do topo e do monitor "PRs para revisar".
/// </summary>
public sealed class OpenPullRequestResponse
{
    public string Repository { get; set; } = string.Empty;
    public int Number { get; set; }
    public string NodeId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string? AuthorAvatar { get; set; }
    public string Head { get; set; } = string.Empty;
    public string HeadSha { get; set; } = string.Empty;
    public string Base { get; set; } = string.Empty;
    public bool Draft { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>Auto-merge ligado no GitHub (o método: merge, squash, rebase) — null = desligado.</summary>
    public string? AutoMerge { get; set; }
    public string? AutoMergeBy { get; set; }
    public List<string> RequestedReviewers { get; set; } = [];
    public List<string> Labels { get; set; } = [];
}

/// <summary>0133: situação das revisões de um PR (a última de cada pessoa vale).</summary>
public sealed class PullRequestReviewSummary
{
    public List<string> ApprovedBy { get; set; } = [];
    public List<string> ChangesRequestedBy { get; set; } = [];
    public List<string> CommentedBy { get; set; } = [];
    /// <summary>A última revisão de quem pergunta (APPROVED, CHANGES_REQUESTED, COMMENTED…) — null = ainda não revisou.</summary>
    public string? Mine { get; set; }
}

/// <summary>
/// Regras de merge de um repositório como o GitHub as aplica (GraphQL): métodos liberados, auto-merge, permissão de quem pergunta
/// e a situação de cada PR aberto (decisão de revisão e estado do merge). Null nos campos = o GitHub não informou.
/// </summary>
public sealed class RepositoryMergeInfo
{
    public bool? AutoMergeAllowed { get; set; }
    public bool? MergeCommitAllowed { get; set; }
    public bool? SquashMergeAllowed { get; set; }
    public bool? RebaseMergeAllowed { get; set; }
    /// <summary>merge | squash | rebase — o último que quem pergunta usou neste repositório.</summary>
    public string? DefaultMethod { get; set; }
    /// <summary>ADMIN, MAINTAIN, WRITE, TRIAGE ou READ.</summary>
    public string? ViewerPermission { get; set; }
    public Dictionary<int, PullRequestMergeInfo> PullRequests { get; set; } = [];
}

public sealed class PullRequestMergeInfo
{
    /// <summary>REVIEW_REQUIRED, APPROVED, CHANGES_REQUESTED ou null (a branch não exige revisão).</summary>
    public string? ReviewDecision { get; set; }
    /// <summary>CLEAN, UNSTABLE, HAS_HOOKS, BLOCKED, BEHIND, DIRTY, DRAFT ou UNKNOWN (o GitHub ainda calculando).</summary>
    public string? MergeState { get; set; }
    /// <summary>MERGEABLE, CONFLICTING ou UNKNOWN.</summary>
    public string? Mergeable { get; set; }
}
