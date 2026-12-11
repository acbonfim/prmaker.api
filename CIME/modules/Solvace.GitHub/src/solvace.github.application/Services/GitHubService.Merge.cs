using System.Collections.Concurrent;
using System.Text.Json;
using solvace.github.domain.Responses;

namespace solvace.github.application.Services;

/// <summary>
/// Caixa de PRs: as regras do GitHub para os botões — a proteção da branch (revisão exigida, checks, branch desatualizada,
/// conflitos), os métodos de merge liberados no repositório, o auto-merge e a permissão de quem pergunta. Uma consulta GraphQL
/// por repositório para todos os PRs abertos, guardada por 20 s (a tela e o tempo real pedem em rajada); as ações limpam.
/// </summary>
public partial class GitHubService
{
    private static readonly ConcurrentDictionary<string, (RepositoryMergeInfo Info, DateTimeOffset At)> MergeInfos = new();
    private static readonly TimeSpan MergeInfoTtl = TimeSpan.FromSeconds(20);

    private const string MergeInfoQuery =
        "query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) { " +
        "autoMergeAllowed mergeCommitAllowed squashMergeAllowed rebaseMergeAllowed viewerDefaultMergeMethod viewerPermission " +
        "pullRequests(states: OPEN, first: 100, orderBy: { field: CREATED_AT, direction: DESC }) { nodes { number reviewDecision mergeStateStatus mergeable } } } }";

    public async Task<RepositoryMergeInfo?> GetMergeInfoAsync(string repository, CancellationToken cancellationToken = default)
    {
        await EnsureClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(repository);
        var key = $"{_tokenScope}|{owner}/{repo}".ToLowerInvariant();
        if (MergeInfos.TryGetValue(key, out var hit) && DateTimeOffset.UtcNow - hit.At < MergeInfoTtl) return hit.Info;
        var (data, error) = await GraphQlAsync(MergeInfoQuery, new { owner, name = repo }, cancellationToken);
        using (data)
        {
            if (error is not null || data is null || !data.RootElement.TryGetProperty("repository", out var r) || r.ValueKind != JsonValueKind.Object)
                return null;
            var info = ParseMergeInfo(r);
            if (MergeInfos.Count > 500) MergeInfos.Clear();
            MergeInfos[key] = (info, DateTimeOffset.UtcNow);
            return info;
        }
    }

    public static RepositoryMergeInfo ParseMergeInfo(JsonElement repository)
    {
        var info = new RepositoryMergeInfo
        {
            AutoMergeAllowed = Bool(repository, "autoMergeAllowed"),
            MergeCommitAllowed = Bool(repository, "mergeCommitAllowed"),
            SquashMergeAllowed = Bool(repository, "squashMergeAllowed"),
            RebaseMergeAllowed = Bool(repository, "rebaseMergeAllowed"),
            DefaultMethod = Str(repository, "viewerDefaultMergeMethod")?.ToLowerInvariant(),
            ViewerPermission = Str(repository, "viewerPermission")
        };
        if (repository.TryGetProperty("pullRequests", out var prs) && prs.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
            foreach (var n in nodes.EnumerateArray())
                if (Int(n, "number") is { } number)
                    info.PullRequests[number] = new PullRequestMergeInfo
                    {
                        ReviewDecision = Str(n, "reviewDecision"), MergeState = Str(n, "mergeStateStatus"), Mergeable = Str(n, "mergeable")
                    };
        return info;
    }

    /// <summary>Sugestão de mudança (REQUEST_CHANGES) ou comentário (COMMENT) como revisão do PR — o GitHub exige o texto nos dois.</summary>
    public async Task<string?> ReviewPullRequestAsync(string repository, int number, string reviewEvent, string body, CancellationToken cancellationToken = default)
    {
        await EnsureWriteClientAsync(cancellationToken);
        var e = (reviewEvent ?? string.Empty).Trim().ToUpperInvariant();
        if (e is not ("REQUEST_CHANGES" or "COMMENT")) throw new InvalidOperationException("Revisão inválida — use REQUEST_CHANGES ou COMMENT.");
        if (string.IsNullOrWhiteSpace(body)) throw new InvalidOperationException("Escreva o comentário da revisão.");
        var (owner, repo) = ResolveRepository(repository);
        using var review = await RestAsync(HttpMethod.Post, $"repos/{owner}/{repo}/pulls/{number}/reviews", new { @event = e, body = body.Trim() }, cancellationToken);
        ForgetMergeInfo(owner, repo);
        return Str(review.RootElement, "html_url");
    }

    /// <summary>Fecha o PR sem mesclar (o comentário, quando há, vai antes pela conversa).</summary>
    public async Task ClosePullRequestAsync(string repository, int number, CancellationToken cancellationToken = default)
    {
        await EnsureWriteClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(repository);
        using var _ = await RestAsync(HttpMethod.Patch, $"repos/{owner}/{repo}/pulls/{number}", new { state = "closed" }, cancellationToken);
        ForgetMergeInfo(owner, repo);
    }

    /// <summary>Depois de uma ação no PR, a próxima leitura das regras vai ao GitHub.</summary>
    private void ForgetMergeInfo(string owner, string repo) =>
        MergeInfos.TryRemove($"{_tokenScope}|{owner}/{repo}".ToLowerInvariant(), out _);

    private static bool? Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
}
