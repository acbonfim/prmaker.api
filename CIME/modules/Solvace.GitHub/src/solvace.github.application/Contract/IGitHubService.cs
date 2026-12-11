using solvace.github.domain.Responses;

namespace solvace.github.application.Contract;

public interface IGitHubService
{
    /// <param name="repository">Repositório do owner configurado; quando nulo usa o "Repo" do plugin.</param>
    Task<PullRequestResponse?> CreatePullRequestAsync(string sourceBranch, string targetBranch, string title, bool draft, string? descriptionRaw, CancellationToken cancellationToken = default, string? repository = null);
    Task<PullRequestResponse?> UpdatePullRequestAsync(string repository, int number, string title, string? descriptionRaw, CancellationToken cancellationToken = default);
    /// <param name="targetStatus">OPEN, DRAFT ou CLOSED (ver PullRequestStatusTarget).</param>
    Task<PullRequestResponse?> SetPullRequestStatusAsync(string repository, int number, string targetStatus, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RepositoryResponse>> ListRepositoriesAsync(CancellationToken cancellationToken = default);
    /// <param name="bypassCache">true ignora o cache de status (ex.: botão "atualizar" da tela).</param>
    Task<IReadOnlyList<PullRequestStatusResponse>> GetPullRequestsStatusAsync(IEnumerable<(string Repository, int Number)> pullRequests, CancellationToken cancellationToken = default, bool bypassCache = false);
    /// <summary>0069: CI do PR (check runs + statuses do commit de cabeça), com cache de 1 min.</summary>
    Task<PullRequestChecksResponse> GetPullRequestChecksAsync(string repository, int number, CancellationToken cancellationToken = default);
    Task<CardReferencesResponse?> GetCardReferencesAsync(string cardNumber, int maxPerType, CancellationToken cancellationToken = default);
    Task<CommitDiffResponse?> GetCommitDiffAsync(string sha, CancellationToken cancellationToken = default, string? repository = null);
    /// <summary>Compare base...head; 0091: <paramref name="repository"/> = repositório do card (padrão: o configurado).</summary>
    Task<CompareDiffResponse?> CompareRefsDiffAsync(string @base, string head, CancellationToken cancellationToken = default, string? repository = null);
    Task<List<BranchCommitResponse>> GetBranchCommitsAsync(string repository, string branch, CancellationToken cancellationToken = default);

    /// <summary>0074: nomes de todas as branches do repositório (cache curto). Quem chama filtra.</summary>
    /// <param name="bypassCache">true consulta o GitHub de novo (branch recém-criada).</param>
    Task<IReadOnlyList<string>> ListBranchesAsync(string repository, CancellationToken cancellationToken = default, bool bypassCache = false);
    /// <summary>
    /// 0085 r3: branches do repositório com <c>protected</c> e <c>isDefault</c> (cache de 60 s por repositório e token).
    /// Repositório inexistente/sem acesso: <see cref="Octokit.NotFoundException"/>. Quem chama filtra/ordena (<c>BranchSearch</c>).
    /// </summary>
    Task<IReadOnlyList<BranchInfoResponse>> ListBranchInfosAsync(string repository, CancellationToken cancellationToken = default);
    /// <summary>0074: a branch existe no remoto?</summary>
    Task<bool> BranchExistsAsync(string repository, string branch, CancellationToken cancellationToken = default);
    /// <summary>0074: commits de <paramref name="head"/> que não estão em <paramref name="base"/> (sem merges); null se alguma das refs não existe.</summary>
    Task<BranchDeltaResponse?> GetBranchDeltaAsync(string repository, string @base, string head, CancellationToken cancellationToken = default);

    // 0106: review do PR (pedido de mudanças): ler, responder comentário, comentar na conversa e pedir nova revisão.
    Task<PullRequestReviewsResponse> GetPullRequestReviewsAsync(string repository, int number, CancellationToken cancellationToken = default);
    /// <summary>
    /// 0115: arquivo numa branch/commit (padrão: a branch padrão do repositório), lido no commit da branch agora. Erros
    /// (sem acesso, não achou) como <see cref="InvalidOperationException"/> com a mensagem para quem pediu.
    /// </summary>
    Task<GitHubFileResponse> GetFileAsync(string repository, string path, string? gitRef, CancellationToken cancellationToken = default);
    /// <summary>0115: busca de código (API de busca do GitHub, branch padrão) num repositório ou na organização do plugin.</summary>
    Task<IReadOnlyList<GitHubCodeHit>> SearchCodeAsync(string? repository, string query, int max, CancellationToken cancellationToken = default);
    Task<string?> ReplyToReviewCommentAsync(string repository, int number, long commentId, string body, CancellationToken cancellationToken = default);
    Task<string?> CommentOnPullRequestAsync(string repository, int number, string body, CancellationToken cancellationToken = default);
    Task RequestReviewAsync(string repository, int number, IReadOnlyCollection<string> reviewers, CancellationToken cancellationToken = default);
    /// <summary>0123: aprova o PR (review APPROVE) pela integração de quem clicou.</summary>
    Task<string?> ApprovePullRequestAsync(string repository, int number, string? body, CancellationToken cancellationToken = default);
    /// <summary>0123: mescla o PR pela integração de quem clicou (o GitHub aplica a proteção da branch).</summary>
    Task<string?> MergePullRequestAsync(string repository, int number, string? method, CancellationToken cancellationToken = default);

    // 0133: caixa de PRs (barra do topo e monitor do Mako) — PRs abertos dos repositórios do time, inclusive os de fora do PRMake.
    /// <summary>PRs abertos do repositório (com ETag: o 304 não gasta o limite do GitHub).</summary>
    Task<IReadOnlyList<OpenPullRequestResponse>> ListOpenPullRequestsAsync(string repository, CancellationToken cancellationToken = default);
    /// <summary>Membros da organização (login e avatar), com ETag; organização sem acesso ou conta pessoal = lista vazia.</summary>
    Task<IReadOnlyList<(string Login, string? Avatar)>> ListOrganizationMembersAsync(string organization, CancellationToken cancellationToken = default);
    /// <summary>Login do GitHub do dono do token (cache de 6 h).</summary>
    Task<string?> GetViewerLoginAsync(CancellationToken cancellationToken = default);
    /// <summary>Revisões do PR (a última de cada pessoa) e a de <paramref name="me"/>.</summary>
    Task<PullRequestReviewSummary> GetPullRequestReviewSummaryAsync(string repository, int number, string? me, CancellationToken cancellationToken = default);
    /// <summary>Liga/desliga o auto-merge do PR pela integração de quem clicou (o GitHub recusa quando o repositório não permite).</summary>
    Task SetAutoMergeAsync(string repository, int number, bool enabled, string? method, CancellationToken cancellationToken = default);
    /// <summary>Regras de merge do repositório e a situação de cada PR aberto (GraphQL, 20 s de cache) — null = o GitHub não respondeu.</summary>
    Task<RepositoryMergeInfo?> GetMergeInfoAsync(string repository, CancellationToken cancellationToken = default);
    /// <summary>Revisão REQUEST_CHANGES ou COMMENT (com texto) pela integração pessoal de quem clicou.</summary>
    Task<string?> ReviewPullRequestAsync(string repository, int number, string reviewEvent, string body, CancellationToken cancellationToken = default);
    /// <summary>Fecha o PR sem mesclar, pela integração pessoal de quem clicou.</summary>
    Task ClosePullRequestAsync(string repository, int number, CancellationToken cancellationToken = default);
    /// <summary>0133: endereço da API, token e owner da integração de quem pede (o vigia do relay lista PRs com ele).</summary>
    Task<(string ApiBase, string Token, string Owner)> GetAccessAsync(CancellationToken cancellationToken = default);
}
