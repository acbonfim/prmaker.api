using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using solvace.github.domain.Responses;
using solvace.prform.domain.Extensions;

namespace solvace.github.application.Services;

/// <summary>
/// 0133: caixa de PRs — os PRs abertos dos repositórios do time (inclusive os abertos direto no GitHub), as revisões de cada um
/// e o auto-merge, pela integração de quem pede. As listas vão com <c>If-None-Match</c>: o 304 do GitHub não conta no limite
/// de chamadas, então dá para olhar a cada minuto.
/// </summary>
public partial class GitHubService
{
    /// <summary>Respostas guardadas por token+URL (ETag e corpo) — o 304 devolve a guardada.</summary>
    private static readonly ConcurrentDictionary<string, (string ETag, string Body, DateTimeOffset At)> EtagCache = new();
    private const int EtagCacheMax = 2000;
    private static readonly ConcurrentDictionary<string, (string Login, DateTimeOffset At)> Viewers = new();

    public async Task<IReadOnlyList<OpenPullRequestResponse>> ListOpenPullRequestsAsync(string repository, CancellationToken cancellationToken = default)
    {
        await EnsureClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(repository);
        using var doc = await ConditionalGetAsync($"repos/{owner}/{repo}/pulls?state=open&per_page=100&sort=created&direction=desc", cancellationToken);
        var list = new List<OpenPullRequestResponse>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var p in doc.RootElement.EnumerateArray())
        {
            var head = p.TryGetProperty("head", out var h) ? h : default;
            var @base = p.TryGetProperty("base", out var b) ? b : default;
            var auto = p.TryGetProperty("auto_merge", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
            list.Add(new OpenPullRequestResponse
            {
                Repository = repository,
                Number = Int(p, "number") ?? 0,
                NodeId = Str(p, "node_id") ?? string.Empty,
                Title = Str(p, "title") ?? string.Empty,
                Url = Str(p, "html_url") ?? string.Empty,
                Author = Login(p),
                AuthorAvatar = p.TryGetProperty("user", out var u) ? Str(u, "avatar_url") : null,
                Head = head.ValueKind == JsonValueKind.Object ? Str(head, "ref") ?? string.Empty : string.Empty,
                HeadSha = head.ValueKind == JsonValueKind.Object ? Str(head, "sha") ?? string.Empty : string.Empty,
                Base = @base.ValueKind == JsonValueKind.Object ? Str(@base, "ref") ?? string.Empty : string.Empty,
                Draft = p.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True,
                CreatedAt = Date(p, "created_at") ?? DateTimeOffset.MinValue,
                UpdatedAt = Date(p, "updated_at") ?? DateTimeOffset.MinValue,
                AutoMerge = auto.ValueKind == JsonValueKind.Object ? Str(auto, "merge_method") ?? "merge" : null,
                AutoMergeBy = auto.ValueKind == JsonValueKind.Object && auto.TryGetProperty("enabled_by", out var by) ? Str(by, "login") : null,
                RequestedReviewers = p.TryGetProperty("requested_reviewers", out var rr) && rr.ValueKind == JsonValueKind.Array
                    ? rr.EnumerateArray().Select(r => Str(r, "login")).OfType<string>().ToList() : [],
                Labels = p.TryGetProperty("labels", out var lb) && lb.ValueKind == JsonValueKind.Array
                    ? lb.EnumerateArray().Select(l => Str(l, "name")).OfType<string>().ToList() : []
            });
        }
        return list;
    }

    public async Task<(string ApiBase, string Token, string Owner)> GetAccessAsync(CancellationToken cancellationToken = default)
    {
        await EnsureClientAsync(cancellationToken);
        return (_apiBase.AbsoluteUri, _token, Config.GetConfigurationValue("Owner") ?? string.Empty);
    }

    /// <summary>
    /// Membros da organização (até 500, de 100 em 100, com ETag — o 304 não gasta o limite). Só leitura. Dono que não é organização
    /// (conta pessoal) ou token sem permissão de ler os membros: lista vazia.
    /// </summary>
    public async Task<IReadOnlyList<(string Login, string? Avatar)>> ListOrganizationMembersAsync(string organization, CancellationToken cancellationToken = default)
    {
        await EnsureClientAsync(cancellationToken);
        var list = new List<(string, string?)>();
        if (string.IsNullOrWhiteSpace(organization)) return list;
        for (var page = 1; page <= 5; page++)
        {
            JsonDocument doc;
            try { doc = await ConditionalGetAsync($"orgs/{Uri.EscapeDataString(organization.Trim())}/members?per_page=100&page={page}", cancellationToken); }
            catch (GitHubRestException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) { break; }
            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array) break;
                var n = 0;
                foreach (var m in doc.RootElement.EnumerateArray())
                {
                    n++;
                    if (Str(m, "login") is { Length: > 0 } login && Str(m, "type") != "Bot") list.Add((login, Str(m, "avatar_url")));
                }
                if (n < 100) break;
            }
        }
        return list;
    }

    /// <summary>Login do dono do token (cache de 6 h).</summary>
    public async Task<string?> GetViewerLoginAsync(CancellationToken cancellationToken = default)
    {
        await EnsureClientAsync(cancellationToken);
        if (Viewers.TryGetValue(_tokenScope, out var v) && DateTimeOffset.UtcNow - v.At < TimeSpan.FromHours(6)) return v.Login;
        using var me = await RestAsync(HttpMethod.Get, "user", null, cancellationToken);
        var login = Str(me.RootElement, "login");
        if (!string.IsNullOrEmpty(login)) Viewers[_tokenScope] = (login, DateTimeOffset.UtcNow);
        return login;
    }

    public async Task<PullRequestReviewSummary> GetPullRequestReviewSummaryAsync(string repository, int number, string? me, CancellationToken cancellationToken = default)
    {
        await EnsureClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(repository);
        using var doc = await ConditionalGetAsync($"repos/{owner}/{repo}/pulls/{number}/reviews?per_page=100", cancellationToken);
        return SummarizeReviews(doc.RootElement, me);
    }

    /// <summary>A última revisão de cada pessoa vale (COMMENTED não apaga uma aprovação anterior, como no GitHub).</summary>
    public static PullRequestReviewSummary SummarizeReviews(JsonElement reviews, string? me)
    {
        var last = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var commented = new List<string>();
        if (reviews.ValueKind == JsonValueKind.Array)
            foreach (var r in reviews.EnumerateArray())
            {
                var who = Login(r);
                var state = Str(r, "state") ?? string.Empty;
                if (who.Length == 0) continue;
                if (state is "APPROVED" or "CHANGES_REQUESTED" or "DISMISSED") last[who] = state;
                else if (state == "COMMENTED" && !commented.Contains(who, StringComparer.OrdinalIgnoreCase)) commented.Add(who);
            }
        return new PullRequestReviewSummary
        {
            ApprovedBy = last.Where(k => k.Value == "APPROVED").Select(k => k.Key).ToList(),
            ChangesRequestedBy = last.Where(k => k.Value == "CHANGES_REQUESTED").Select(k => k.Key).ToList(),
            CommentedBy = commented.Where(c => !last.ContainsKey(c)).ToList(),
            Mine = me is { Length: > 0 } && last.TryGetValue(me, out var mine) ? mine
                : me is { Length: > 0 } && commented.Contains(me, StringComparer.OrdinalIgnoreCase) ? "COMMENTED" : null
        };
    }

    /// <summary>
    /// Liga ou desliga o auto-merge (GraphQL). O GitHub recusa quando o repositório não permite auto-merge ou quando o PR já pode
    /// ser mesclado agora ("clean status") — a mensagem volta traduzida.
    /// </summary>
    public async Task SetAutoMergeAsync(string repository, int number, bool enabled, string? method, CancellationToken cancellationToken = default)
    {
        await EnsureWriteClientAsync(cancellationToken);
        var (owner, repo) = ResolveRepository(repository);
        string nodeId;
        using (var pr = await RestAsync(HttpMethod.Get, $"repos/{owner}/{repo}/pulls/{number}", null, cancellationToken))
            nodeId = Str(pr.RootElement, "node_id") ?? throw new InvalidOperationException("PR não encontrado no GitHub.");
        var m = (method ?? "merge").Trim().ToUpperInvariant();
        if (m is not ("MERGE" or "SQUASH" or "REBASE")) m = "MERGE";
        var error = enabled
            ? await RunGraphQlAsync("mutation($id: ID!, $m: PullRequestMergeMethod!) { enablePullRequestAutoMerge(input: { pullRequestId: $id, mergeMethod: $m }) { pullRequest { number } } }",
                new { id = nodeId, m }, cancellationToken)
            : await RunGraphQlAsync("mutation($id: ID!) { disablePullRequestAutoMerge(input: { pullRequestId: $id }) { pullRequest { number } } }",
                new { id = nodeId }, cancellationToken);
        if (error is not null) throw new InvalidOperationException(AutoMergeMessage(error));
        // A lista guardada mudou (auto_merge): a próxima leitura vai ao GitHub.
        foreach (var key in EtagCache.Keys.Where(k => k.StartsWith(_tokenScope + "|", StringComparison.Ordinal)
                                                   && k.Contains($"repos/{owner}/{repo}/pulls?", StringComparison.OrdinalIgnoreCase)))
            EtagCache.TryRemove(key, out _);
        ForgetMergeInfo(owner, repo);
    }

    public static string AutoMergeMessage(string error) =>
        error.Contains("clean status", StringComparison.OrdinalIgnoreCase)
            ? "O PR já pode ser mesclado agora (aprovado e com os checks em dia) — o GitHub só liga o auto-merge quando falta algo. Use Mesclar."
            : error.Contains("not allowed", StringComparison.OrdinalIgnoreCase) || error.Contains("auto merge is not", StringComparison.OrdinalIgnoreCase)
                ? "O auto-merge não está liberado neste repositório (no GitHub: Settings → General → Allow auto-merge)."
                : error;

    private async Task<string?> RunGraphQlAsync(string query, object variables, CancellationToken cancellationToken)
    {
        var (data, error) = await GraphQlAsync(query, variables, cancellationToken);
        data?.Dispose();
        return error;
    }

    /// <summary>GraphQL com o token de quem pede: o <c>data</c> (quem chama descarta) ou o erro do GitHub.</summary>
    private async Task<(JsonDocument? Data, string? Error)> GraphQlAsync(string query, object variables, CancellationToken cancellationToken)
    {
        var graphqlUrl = string.Equals(_apiBase.Host, Octokit.GitHubClient.GitHubApiUrl.Host, StringComparison.OrdinalIgnoreCase)
            ? new Uri(Octokit.GitHubClient.GitHubApiUrl, "graphql")
            : new Uri(_apiBase.GetLeftPart(UriPartial.Authority) + "/api/graphql");
        using var request = new HttpRequestMessage(HttpMethod.Post, graphqlUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { query, variables }), System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        request.Headers.UserAgent.ParseAdd("SolvacePRForm");
        // mergeStateStatus ainda pede o preview no GitHub Enterprise mais antigo (no github.com o cabeçalho é ignorado).
        request.Headers.Accept.ParseAdd("application/vnd.github.merge-info-preview+json");
        var http = _httpClientFactory.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(30);
        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode) return (null, $"GitHub {(int)response.StatusCode}: {Truncate(body, 300)}");
        var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            var message = string.Join("; ", errors.EnumerateArray().Select(e => e.TryGetProperty("message", out var msg) ? msg.GetString() : null)
                .Where(x => !string.IsNullOrWhiteSpace(x)));
            doc.Dispose();
            return (null, message);
        }
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            doc.Dispose();
            return (null, null);
        }
        var result = JsonDocument.Parse(data.GetRawText());
        doc.Dispose();
        return (result, null);
    }

    /// <summary>GET com ETag: 304 = a resposta guardada (sem gastar o limite do GitHub).</summary>
    private async Task<JsonDocument> ConditionalGetAsync(string path, CancellationToken ct)
    {
        var baseAddress = Client.Connection.BaseAddress;
        if (!baseAddress.AbsoluteUri.EndsWith('/')) baseAddress = new Uri(baseAddress.AbsoluteUri + "/");
        var key = $"{_tokenScope}|{path}";
        EtagCache.TryGetValue(key, out var cached);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseAddress, path));
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        request.Headers.UserAgent.ParseAdd("SolvacePRForm");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (cached.ETag is { Length: > 0 }) request.Headers.TryAddWithoutValidation("If-None-Match", cached.ETag);
        var http = _httpClientFactory.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(20);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotModified && cached.Body is not null)
            return JsonDocument.Parse(cached.Body);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new GitHubRestException(response.StatusCode, $"GitHub {(int)response.StatusCode}: {Truncate(text, 300)}");
        if (response.Headers.ETag?.ToString() is { Length: > 0 } etag)
        {
            if (EtagCache.Count >= EtagCacheMax)
                foreach (var old in EtagCache.OrderBy(e => e.Value.At).Take(EtagCacheMax / 4).Select(e => e.Key).ToList())
                    EtagCache.TryRemove(old, out _);
            EtagCache[key] = (etag, text, DateTimeOffset.UtcNow);
        }
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "[]" : text);
    }
}
