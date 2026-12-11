namespace solvace.github.application.Services;

/// <summary>
/// 0123: aprovar e mesclar o PR pela integração do GitHub de quem clica (ações rápidas do Mako para quem revisa). O GitHub
/// aplica as regras dele (proteção da branch, revisões exigidas, checks): o PRMake só repassa o clique de uma pessoa — nenhum
/// agente aprova nem mescla (o host recusa o token do especialista e o do executor).
/// </summary>
public partial class GitHubService
{
    public async Task<string?> ApprovePullRequestAsync(string repository, int number, string? body, CancellationToken cancellationToken = default)
    {
        await EnsureWriteClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(repository);
        using var review = await RestAsync(HttpMethod.Post, $"repos/{owner}/{repo}/pulls/{number}/reviews",
            new { @event = "APPROVE", body = string.IsNullOrWhiteSpace(body) ? "Aprovado pelo PRMake." : body.Trim() }, cancellationToken);
        ForgetMergeInfo(owner, repo);
        return Str(review.RootElement, "html_url");
    }

    /// <summary>Mescla (merge | squash | rebase). Devolve o sha do merge; o GitHub recusa (405/409) quando não pode.</summary>
    public async Task<string?> MergePullRequestAsync(string repository, int number, string? method, CancellationToken cancellationToken = default)
    {
        await EnsureWriteClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(repository);
        var m = (method ?? "merge").Trim().ToLowerInvariant();
        if (m is not ("merge" or "squash" or "rebase")) m = "merge";
        using var merged = await RestAsync(HttpMethod.Put, $"repos/{owner}/{repo}/pulls/{number}/merge", new { merge_method = m }, cancellationToken);
        ForgetMergeInfo(owner, repo);
        return Str(merged.RootElement, "sha");
    }
}
