using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cime.BuildingBlocks.RealTime;
using Microsoft.Extensions.Options;

namespace Cime.RealTime.Relay;

/// <summary>0133: onde está a API (o relay acorda o Mako por ela).</summary>
public sealed class MakoWatchOptions
{
    public const string SectionName = "MakoWatch";
    /// <summary>Base da API, com o "api/v1/" (ex.: https://api.softhouse.app.br/api/v1/). Vazio = vigia desligado.</summary>
    public string? ApiBaseUrl { get; set; }
}

/// <summary>Estado do vigia para o /health.</summary>
public sealed class MakoWatchStatus
{
    private readonly object _lock = new();
    private string _state = "starting";
    private DateTimeOffset? _polledAt, _wokeAt, _configAt;
    private string? _lastError;
    private int _repos, _wakes;

    public void Set(string state) { lock (_lock) _state = state; }
    public void Configured(int repos) { lock (_lock) { _configAt = DateTimeOffset.UtcNow; _repos = repos; } }
    public void Polled() { lock (_lock) _polledAt = DateTimeOffset.UtcNow; }
    public void Woke() { lock (_lock) { _wokeAt = DateTimeOffset.UtcNow; _wakes++; } }
    public void Error(string? message) { lock (_lock) _lastError = message; }

    public object Snapshot()
    {
        lock (_lock) return new { state = _state, repos = _repos, configAt = _configAt, polledAt = _polledAt, wokeAt = _wokeAt, wakes = _wakes, lastError = _lastError };
    }
}

/// <summary>
/// 0133: vigia do Mako — roda aqui no relay (MonsterASP, sempre ligado) para o Cloud Run não ficar acordado 24 h. A cada minuto
/// olha os PRs abertos dos repositórios do time no GitHub (com ETag: o 304 não gasta o limite) e os cards alterados no DevOps
/// (uma consulta WIQL) e só acorda a API (<c>POST MakoWatch/wake</c>) quando algo mudou: PR na hora, cards no máximo a cada
/// 5 min e, sem mudança nenhuma, um batimento a cada 30 min (monitores pela agenda, lembretes vencidos). A configuração
/// (repositórios e tokens de leitura) vem da API (<c>GET MakoWatch/config</c>) com a mesma chave do POST /publish.
/// </summary>
public sealed class MakoWatcher(IOptions<RealTimeOptions> realTime, IOptions<MakoWatchOptions> options, IHttpClientFactory http,
    MakoWatchStatus status, ILogger<MakoWatcher> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private WatchConfig? _config;
    private DateTimeOffset _configAt;
    private readonly Dictionary<string, (string? ETag, string Fingerprint)> _repos = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<int> _lastCards = [];
    private DateTimeOffset? _cardsCheckedAt;
    private readonly HashSet<string> _pendingRepos = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _pendingCards = [];
    private DateTimeOffset _lastWake = DateTimeOffset.MinValue;
    private DateTimeOffset _lastCardWake = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var api = options.Value.ApiBaseUrl?.Trim();
        if (string.IsNullOrWhiteSpace(api) || string.IsNullOrWhiteSpace(realTime.Value.RelayKey))
        {
            status.Set("disabled");
            logger.LogWarning("MakoWatch:ApiBaseUrl ou RealTime:RelayKey vazios: vigia do Mako desligado");
            return;
        }
        if (!api.EndsWith('/')) api += "/";
        // Deixa o relay subir antes (a API pode estar acordando também).
        try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); } catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = TimeSpan.FromSeconds(60);
            try
            {
                if (_config is null || DateTimeOffset.UtcNow - _configAt >= TimeSpan.FromSeconds(Math.Max(300, _config.ConfigSeconds)))
                    await LoadConfigAsync(api, stoppingToken);
                if (_config is { Enabled: true } c)
                {
                    wait = TimeSpan.FromSeconds(Math.Clamp(c.PollSeconds, 30, 600));
                    await PollAsync(c, stoppingToken);
                    await WakeIfNeededAsync(api, c, stoppingToken);
                    status.Set("watching");
                }
                else status.Set("idle");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                status.Error(e.Message);
                logger.LogWarning(e, "Vigia do Mako: ciclo falhou");
            }
            try { await Task.Delay(wait, stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task LoadConfigAsync(string api, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, api + "MakoWatch/config");
        request.Headers.Add(RelayRealTimeNotifier.RelayKeyHeader, realTime.Value.RelayKey);
        using var response = await Client(TimeSpan.FromSeconds(60)).SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"config da API: HTTP {(int)response.StatusCode}");
        _config = await response.Content.ReadFromJsonAsync<WatchConfig>(Json, ct) ?? new WatchConfig();
        _configAt = DateTimeOffset.UtcNow;
        status.Configured(_config.GitHub?.Repos.Count ?? 0);
        // Repositório que saiu da lista não é mais olhado.
        foreach (var gone in _repos.Keys.Where(r => _config.GitHub?.Repos.Contains(r, StringComparer.OrdinalIgnoreCase) != true).ToList())
            _repos.Remove(gone);
    }

    private async Task PollAsync(WatchConfig c, CancellationToken ct)
    {
        if (c.GitHub is { Token.Length: > 0 } gh)
        {
            foreach (var repo in gh.Repos)
            {
                try { await PollRepoAsync(gh, repo, ct); }
                catch (UnauthorizedAccessException) { _config = null; status.Error($"GitHub recusou o token ({repo}) — pego a configuração de novo"); break; }
                catch (Exception e) when (e is not OperationCanceledException) { status.Error($"{repo}: {e.Message}"); }
            }
        }
        if (c.DevOps is { Token.Length: > 0 } devops)
        {
            try { await PollCardsAsync(devops, ct); }
            catch (UnauthorizedAccessException) { _config = null; status.Error("DevOps recusou o token — pego a configuração de novo"); }
            catch (Exception e) when (e is not OperationCanceledException) { status.Error($"DevOps: {e.Message}"); }
        }
        status.Polled();
    }

    /// <summary>PRs abertos do repositório: 304 = nada mudou; 200 = compara a "impressão" (número, commit, rascunho, auto-merge).</summary>
    private async Task PollRepoAsync(WatchGitHub gh, string repo, CancellationToken ct)
    {
        var baseUrl = gh.ApiBase.EndsWith('/') ? gh.ApiBase : gh.ApiBase + "/";
        _repos.TryGetValue(repo, out var known);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}repos/{repo}/pulls?state=open&per_page=100");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", gh.Token);
        request.Headers.UserAgent.ParseAdd("CimeRelayMakoWatch");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (known.ETag is { Length: > 0 }) request.Headers.TryAddWithoutValidation("If-None-Match", known.ETag);
        using var response = await Client(TimeSpan.FromSeconds(20)).SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotModified) return;
        if (response.StatusCode is HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException();
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");
        var body = await response.Content.ReadAsStringAsync(ct);
        var fingerprint = Fingerprint(body);
        var etag = response.Headers.ETag?.ToString();
        // Primeira leitura (relay reiniciou) também acorda: o que chegou enquanto estava fora entra agora.
        if (known.Fingerprint != fingerprint) _pendingRepos.Add(repo);
        _repos[repo] = (etag, fingerprint);
    }

    public static string Fingerprint(string pullsJson)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(pullsJson) ? "[]" : pullsJson);
        var parts = new List<string>();
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
            foreach (var p in doc.RootElement.EnumerateArray())
            {
                var number = p.TryGetProperty("number", out var n) ? n.ToString() : "?";
                var sha = p.TryGetProperty("head", out var h) && h.TryGetProperty("sha", out var s) ? s.GetString() : null;
                var draft = p.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True;
                var auto = p.TryGetProperty("auto_merge", out var a) && a.ValueKind == JsonValueKind.Object;
                var reviewers = p.TryGetProperty("requested_reviewers", out var rr) && rr.ValueKind == JsonValueKind.Array ? rr.GetArrayLength() : 0;
                parts.Add($"{number}:{sha}:{draft}:{auto}:{reviewers}");
            }
        parts.Sort(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', parts))))[..16];
    }

    /// <summary>Cards alterados desde a última olhada (ids que não estavam na anterior).</summary>
    private async Task PollCardsAsync(WatchDevOps devops, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var since = (_cardsCheckedAt ?? now.AddMinutes(-2)).AddSeconds(-30);
        _cardsCheckedAt = now;
        var url = $"https://dev.azure.com/{Uri.EscapeDataString(devops.Organization)}/{Uri.EscapeDataString(devops.Project)}/_apis/wit/wiql?api-version=7.0&timePrecision=true&$top=200";
        var query = "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.ChangedDate] > '" +
                    since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ") + "' ORDER BY [System.ChangedDate] DESC";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { query }), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes(":" + devops.Token)));
        using var response = await Client(TimeSpan.FromSeconds(20)).SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NonAuthoritativeInformation) throw new UnauthorizedAccessException();
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var ids = new HashSet<int>();
        if (doc.RootElement.TryGetProperty("workItems", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var i in items.EnumerateArray())
                if (i.TryGetProperty("id", out var id) && id.TryGetInt32(out var v)) ids.Add(v);
        foreach (var id in ids.Where(i => !_lastCards.Contains(i))) _pendingCards.Add(id);
        _lastCards = ids;
    }

    private async Task WakeIfNeededAsync(string api, WatchConfig c, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var prs = _pendingRepos.Count > 0;
        var cards = _pendingCards.Count > 0 && now - _lastCardWake >= TimeSpan.FromSeconds(Math.Max(60, c.CardWakeSeconds));
        var heartbeat = now - _lastWake >= TimeSpan.FromSeconds(Math.Max(300, c.HeartbeatSeconds));
        if (!prs && !cards && !heartbeat) return;

        var body = new { repos = prs ? _pendingRepos.ToList() : null, cards = cards ? _pendingCards.Take(200).ToList() : null, heartbeat = !prs && !cards };
        using var request = new HttpRequestMessage(HttpMethod.Post, api + "MakoWatch/wake")
        {
            Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json")
        };
        request.Headers.Add(RelayRealTimeNotifier.RelayKeyHeader, realTime.Value.RelayKey);
        using var response = await Client(TimeSpan.FromSeconds(120)).SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"wake da API: HTTP {(int)response.StatusCode}");
        _lastWake = now;
        if (prs) _pendingRepos.Clear();
        if (cards)
        {
            _pendingCards.Clear();
            _lastCardWake = now;
        }
        status.Woke();
    }

    private HttpClient Client(TimeSpan timeout)
    {
        var client = http.CreateClient(nameof(MakoWatcher));
        client.Timeout = timeout;
        return client;
    }

    private sealed class WatchConfig
    {
        public bool Enabled { get; set; }
        public int PollSeconds { get; set; } = 60;
        public int CardWakeSeconds { get; set; } = 300;
        public int HeartbeatSeconds { get; set; } = 1800;
        public int ConfigSeconds { get; set; } = 1800;
        public WatchGitHub? GitHub { get; set; }
        public WatchDevOps? DevOps { get; set; }
    }

    private sealed class WatchGitHub
    {
        public string ApiBase { get; set; } = "https://api.github.com/";
        public string Token { get; set; } = string.Empty;
        public List<string> Repos { get; set; } = [];
    }

    private sealed class WatchDevOps
    {
        public string Organization { get; set; } = string.Empty;
        public string Project { get; set; } = string.Empty;
        public string Token { get; set; } = string.Empty;
    }
}
