using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Extensions;

namespace solvace.prform.Sentry;

/// <summary>Busca de issues: módulo/projeto, ambiente, texto e período (UTC). Tudo opcional.</summary>
public sealed record SentryIssueQuery(
    string? Module = null,
    string? Project = null,
    string? Environment = null,
    string? Query = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    string? Sort = null,
    int? Limit = null);

/// <summary>
/// 0118: leitura do Sentry com o token pessoal de quem pediu (Minhas integrações → Sentry). SÓ GET — nada é gravado no
/// Sentry. As respostas são markdown curto e com teto (o JSON do Sentry é grande e traz dado sensível): é o que vai para o
/// Claude (MCP) e para os scripts (REST).
/// </summary>
public sealed partial class SentryService(
    IPluginConfigurationResolver resolver,
    IHttpClientFactory httpFactory,
    IMemoryCache cache,
    ILogger<SentryService> logger)
{
    public const string HttpClientName = "Sentry";

    private static readonly TimeSpan ProjectsCacheFor = TimeSpan.FromMinutes(10);

    private sealed record Session(SentryConfig Config, string Token, string Scope);

    public sealed record SentryProject(string Id, string Slug, string? Platform);

    // ------------------------------------------------------------------ operações

    /// <summary>Integração pronta? Organização, projetos visíveis e o mapa de ambientes.</summary>
    public async Task<string> StatusAsync(CancellationToken ct)
    {
        var s = await SessionAsync(ct);
        var projects = await ProjectsAsync(s, ct);
        var sb = new StringBuilder();
        sb.AppendLine($"Sentry ok — organização {s.Config.Organization}, {projects.Count} projeto(s) visíveis com o seu token.");
        sb.AppendLine();
        sb.AppendLine("Projetos: " + string.Join(", ", projects.Select(p => p.Slug)));
        sb.AppendLine();
        sb.AppendLine("Ambientes (PRMake → environments do Sentry):");
        foreach (var e in s.Config.Environments) sb.AppendLine($"- {e.Key} ({e.Label}): {string.Join(", ", e.Environments)}");
        if (s.Config.Projects.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Módulos com projeto fixo na configuração:");
            foreach (var m in s.Config.Projects) sb.AppendLine($"- {m.Module}: {string.Join(", ", m.Projects)}");
        }
        return sb.ToString().TrimEnd();
    }

    public async Task<string> IssuesAsync(SentryIssueQuery q, CancellationToken ct)
    {
        var s = await SessionAsync(ct);
        var all = await ProjectsAsync(s, ct);
        var projects = ResolveProjects(s.Config, all, q.Module, q.Project, out var projectNote);
        var envs = KnownEnvironments(ResolveEnvironments(s.Config, q.Environment), await EnvironmentsAsync(s, ct), q.Environment, out var envNote);
        if (envNote is not null) projectNote = projectNote is null ? envNote : projectNote + " " + envNote;
        var (from, to, windowNote) = Window(q.From, q.To, s.Config.MaxDays);
        var limit = Math.Clamp(q.Limit ?? s.Config.MaxIssues, 1, s.Config.MaxIssues);
        var sort = q.Sort?.Trim().ToLowerInvariant() is "freq" or "new" or "user" or "date" ? q.Sort.Trim().ToLowerInvariant() : "date";

        var args = new List<KeyValuePair<string, string>>
        {
            new("start", Iso(from)), new("end", Iso(to)), new("limit", limit.ToString(CultureInfo.InvariantCulture)),
            new("sort", sort), new("query", string.IsNullOrWhiteSpace(q.Query) ? "is:unresolved" : q.Query.Trim()),
            new("shortIdLookup", "1")
        };
        args.AddRange(projects.Select(p => new KeyValuePair<string, string>("project", p.Id)));
        args.AddRange(envs.Select(e => new KeyValuePair<string, string>("environment", e)));

        using var doc = await GetAsync(s, $"organizations/{Org(s)}/issues/", args, ct);
        return SentryText.Issues(doc.RootElement, new SentryText.IssuesHeader(
            projects.Count == 0 ? "todos os projetos" : string.Join(", ", projects.Select(p => p.Slug)),
            envs.Count == 0 ? "todos" : string.Join(", ", envs), from, to, q.Query, projectNote, windowNote), limit);
    }

    /// <summary>
    /// Uma issue (id, short id ou link) + um evento (o informado, senão o recomendado) e as tags que dizem onde/quem.
    /// <paramref name="breadcrumbs"/> = quantos logs antes do erro mostrar (o SDK guarda os do ILogger e as chamadas HTTP).
    /// </summary>
    public async Task<string> IssueAsync(string issue, string? environment, CancellationToken ct, string? eventId = null, int? breadcrumbs = null)
    {
        var s = await SessionAsync(ct);
        var id = await IssueIdAsync(s, issue, ct);
        var envs = KnownEnvironments(ResolveEnvironments(s.Config, environment), await EnvironmentsAsync(s, ct), environment, out _);
        var envArgs = envs.Select(e => new KeyValuePair<string, string>("environment", e)).ToList();

        using var group = await GetAsync(s, $"organizations/{Org(s)}/issues/{id}/", [], ct);
        JsonDocument? evt = null, tags = null;
        try
        {
            evt = !string.IsNullOrWhiteSpace(eventId)
                ? await GetAsync(s, $"organizations/{Org(s)}/issues/{id}/events/{Uri.EscapeDataString(eventId.Trim())}/", [], ct)
                : await TryGetAsync(s, $"organizations/{Org(s)}/issues/{id}/events/recommended/", envArgs, ct)
                  ?? await TryGetAsync(s, $"organizations/{Org(s)}/issues/{id}/events/latest/", envArgs, ct);
            tags = await TryGetAsync(s, $"organizations/{Org(s)}/issues/{id}/tags/", envArgs, ct);
            return SentryText.Issue(group.RootElement, evt?.RootElement, tags?.RootElement,
                Math.Clamp(breadcrumbs ?? SentryText.MaxBreadcrumbs, 1, SentryText.MaxBreadcrumbsDeep));
        }
        finally
        {
            evt?.Dispose();
            tags?.Dispose();
        }
    }

    /// <summary>Eventos de uma issue (quando, ambiente, URL, cliente, release), com filtro do Sentry.</summary>
    public async Task<string> EventsAsync(string issue, string? query, string? environment, DateTimeOffset? from, DateTimeOffset? to,
        int? limit, CancellationToken ct)
    {
        var s = await SessionAsync(ct);
        var id = await IssueIdAsync(s, issue, ct);
        var envs = KnownEnvironments(ResolveEnvironments(s.Config, environment), await EnvironmentsAsync(s, ct), environment, out _);
        var max = Math.Clamp(limit ?? s.Config.MaxEvents, 1, s.Config.MaxEvents);
        // full=false: data, título e tags (url, ambiente, release, cliente) bastam e a página fica pequena.
        var args = new List<KeyValuePair<string, string>> { new("full", "false") };
        if (!string.IsNullOrWhiteSpace(query)) args.Add(new("query", query.Trim()));
        if (from is not null || to is not null)
        {
            var (f, t, _) = Window(from, to, s.Config.MaxDays);
            args.Add(new("start", Iso(f)));
            args.Add(new("end", Iso(t)));
        }
        args.AddRange(envs.Select(e => new KeyValuePair<string, string>("environment", e)));
        using var doc = await GetAsync(s, $"organizations/{Org(s)}/issues/{id}/events/", args, ct);
        return SentryText.Events(doc.RootElement, max);
    }

    // ------------------------------------------------------------------ resolução (pura, testada)

    /// <summary>
    /// Projetos da busca: <paramref name="project"/> (slugs) vence; depois o mapa da configuração para o módulo; depois a
    /// descoberta pelo nome (o módulo normalizado é um pedaço do slug: "revamp-BOS" → bos-api, bos-lambda...). Nada
    /// informado = todos.
    /// </summary>
    public static List<SentryProject> ResolveProjects(SentryConfig config, IReadOnlyList<SentryProject> all, string? module, string? project,
        out string? note)
    {
        note = null;
        var bySlug = all.ToDictionary(p => p.Slug, StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(project))
        {
            var wanted = SentrySettings.Csv(project);
            var found = wanted.Where(bySlug.ContainsKey).Select(w => bySlug[w]).ToList();
            var missing = wanted.Where(w => !bySlug.ContainsKey(w)).ToList();
            if (found.Count == 0)
                throw new DomainException($"Projeto do Sentry não encontrado: {string.Join(", ", missing)}. Projetos visíveis: {string.Join(", ", all.Select(p => p.Slug))}.");
            if (missing.Count > 0) note = $"Ignorados (não existem no Sentry): {string.Join(", ", missing)}.";
            return found;
        }
        if (string.IsNullOrWhiteSpace(module)) return [];

        var token = ModuleToken(module);
        var mapped = config.Projects.FirstOrDefault(m =>
            string.Equals(m.Module, module.Trim(), StringComparison.OrdinalIgnoreCase) || ModuleToken(m.Module) == token);
        if (mapped is not null)
        {
            var list = mapped.Projects.Where(bySlug.ContainsKey).Select(w => bySlug[w]).ToList();
            if (list.Count > 0) return list;
            note = $"O mapa da configuração aponta {string.Join(", ", mapped.Projects)} para {mapped.Module}, mas o Sentry não tem esses projetos; usei a descoberta pelo nome.";
        }

        var discovered = all.Where(p => SlugParts(p.Slug).Contains(token)).ToList();
        if (discovered.Count == 0 && token.Length >= 4)
            discovered = all.Where(p => Normalize(p.Slug).Contains(token, StringComparison.Ordinal)).ToList();
        if (discovered.Count > 0) return discovered;
        throw new DomainException($"Nenhum projeto do Sentry para o módulo \"{module}\". Informe project=<slug> (visíveis: " +
                                  $"{string.Join(", ", all.Select(p => p.Slug))}) — se o módulo tem projeto fixo, o admin põe em Configurações → Integrações → Sentry.");
    }

    /// <summary>Ambiente do PRMake (chave ou nome) → environments do mapa; outro texto vale como environment do Sentry; vazio = todos.</summary>
    public static List<string> ResolveEnvironments(SentryConfig config, string? environment)
    {
        if (string.IsNullOrWhiteSpace(environment)) return [];
        var result = new List<string>();
        foreach (var part in SentrySettings.Csv(environment))
        {
            var map = config.Environments.FirstOrDefault(e =>
                string.Equals(e.Key, part, StringComparison.OrdinalIgnoreCase) || string.Equals(e.Label, part, StringComparison.OrdinalIgnoreCase));
            result.AddRange(map?.Environments ?? [part]);
        }
        return result.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Só os environments que existem no Sentry (sem diferenciar maiúsculas, com o nome de lá): filtro por um nome que não
    /// existe voltaria vazio e viraria um falso "sem ocorrências". Nenhum existe → busca em todos e avisa quais há.
    /// Lista desconhecida (falhou ao ler) → mantém o pedido.
    /// </summary>
    public static List<string> KnownEnvironments(List<string> wanted, IReadOnlyList<string>? existing, string? asked, out string? note)
    {
        note = null;
        if (wanted.Count == 0 || existing is null || existing.Count == 0) return wanted;
        var found = existing.Where(e => wanted.Contains(e, StringComparer.OrdinalIgnoreCase)).ToList();
        if (found.Count > 0) return found;
        note = $"O ambiente \"{asked}\" ({string.Join(", ", wanted)}) não existe no Sentry — busquei em todos. Environments do Sentry: " +
               $"{string.Join(", ", existing)} (o admin ajusta o mapa em Configurações → Integrações → Sentry).";
        return [];
    }

    /// <summary>Janela da busca: padrão = últimas 24 h; nunca maior que <paramref name="maxDays"/> (corta o começo e avisa).</summary>
    public static (DateTimeOffset From, DateTimeOffset To, string? Note) Window(DateTimeOffset? from, DateTimeOffset? to, int maxDays, DateTimeOffset? now = null)
    {
        var end = (to ?? now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var start = (from ?? end.AddDays(-1)).ToUniversalTime();
        if (start >= end) start = end.AddDays(-1);
        string? note = null;
        if (end - start > TimeSpan.FromDays(maxDays))
        {
            start = end.AddDays(-maxDays);
            note = $"Janela limitada a {maxDays} dia(s): de {start:yyyy-MM-dd HH:mm} a {end:yyyy-MM-dd HH:mm} UTC.";
        }
        return (start, end, note);
    }

    /// <summary>Id numérico de: "123", "BOS-API-1A" (short id), link do Sentry (…/issues/123/…).</summary>
    public static (string? Id, string? ShortId) ParseIssueRef(string issue)
    {
        var text = issue.Trim();
        var link = IssueLinkRegex().Match(text);
        if (link.Success) return (link.Groups[1].Value, null);
        if (text.All(char.IsAsciiDigit) && text.Length > 0) return (text, null);
        return ShortIdRegex().IsMatch(text) ? (null, text.ToUpperInvariant()) : (null, null);
    }

    public static string ModuleToken(string module)
    {
        var m = module.Trim().ToLowerInvariant();
        var slash = m.LastIndexOfAny(['/', '\\']);
        if (slash >= 0) m = m[(slash + 1)..];
        foreach (var prefix in new[] { "revamp-", "revamp_", "revamp", "legado-", "solvace.", "edv-solvace-" })
            if (m.StartsWith(prefix, StringComparison.Ordinal) && m.Length > prefix.Length) { m = m[prefix.Length..]; break; }
        return Normalize(m);
    }

    private static string Normalize(string text) => new(text.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());

    private static HashSet<string> SlugParts(string slug) =>
        slug.ToLowerInvariant().Split(['-', '_', '.'], StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    // ------------------------------------------------------------------ HTTP (só GET)

    private async Task<Session> SessionAsync(CancellationToken ct)
    {
        // Sem o token da pessoa: PersonalIntegrationRequiredException (Minhas integrações → Sentry).
        var cfg = await resolver.GetEffectiveConfigurationAsync(SentryConfigurationKeys.PluginName, ct);
        var token = cfg.GetConfigurationValue(SentryConfigurationKeys.AuthToken)?.Trim();
        if (string.IsNullOrEmpty(token))
            throw new PersonalIntegrationRequiredException([SentryConfigurationKeys.PluginName]);
        var scope = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))[..16];
        return new Session(SentrySettings.From(cfg), token, scope);
    }

    private static string Org(Session s) => Uri.EscapeDataString(s.Config.Organization);

    private async Task<IReadOnlyList<SentryProject>> ProjectsAsync(Session s, CancellationToken ct)
    {
        var key = $"sentry:projects:{s.Scope}:{s.Config.ApiBaseUrl}:{s.Config.Organization}";
        if (cache.TryGetValue(key, out IReadOnlyList<SentryProject>? cached) && cached is not null) return cached;
        var list = new List<SentryProject>();
        string? cursor = null;
        for (var page = 0; page < 5; page++)
        {
            var args = new List<KeyValuePair<string, string>> { new("per_page", "100") };
            if (cursor is not null) args.Add(new("cursor", cursor));
            var (doc, next) = await SendAsync(s, $"organizations/{Org(s)}/projects/", args, ct);
            using (doc)
            {
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    list.AddRange(doc.RootElement.EnumerateArray().Select(p => new SentryProject(
                        SentryText.Str(p, "id") ?? string.Empty, SentryText.Str(p, "slug") ?? string.Empty, SentryText.Str(p, "platform"))));
            }
            if (next is null) break;
            cursor = next;
        }
        var result = list.Where(p => p.Id.Length > 0 && p.Slug.Length > 0).OrderBy(p => p.Slug, StringComparer.Ordinal).ToList();
        cache.Set(key, (IReadOnlyList<SentryProject>)result, ProjectsCacheFor);
        return result;
    }

    /// <summary>Environments da organização (cache 10 min por token); null se o Sentry não devolveu a lista.</summary>
    private async Task<IReadOnlyList<string>?> EnvironmentsAsync(Session s, CancellationToken ct)
    {
        var key = $"sentry:environments:{s.Scope}:{s.Config.ApiBaseUrl}:{s.Config.Organization}";
        if (cache.TryGetValue(key, out IReadOnlyList<string>? cached) && cached is not null) return cached;
        try
        {
            using var doc = await GetAsync(s, $"organizations/{Org(s)}/environments/", [new("visibility", "visible")], ct);
            IReadOnlyList<string> list = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().Select(e => SentryText.Str(e, "name")).OfType<string>().Distinct(StringComparer.Ordinal).ToList()
                : [];
            cache.Set(key, list, ProjectsCacheFor);
            return list;
        }
        catch (DomainException e)
        {
            logger.LogInformation("Sentry: environments da organização indisponíveis ({Message}); filtro como pedido.", e.Message);
            return null;
        }
    }

    private async Task<string> IssueIdAsync(Session s, string issue, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(issue)) throw new DomainException("Informe a issue do Sentry (id, short id como BOS-API-1A ou o link).");
        var (id, shortId) = ParseIssueRef(issue);
        if (id is not null) return id;
        if (shortId is null) throw new DomainException($"\"{issue}\" não parece uma issue do Sentry (id, short id como BOS-API-1A ou o link).");
        using var doc = await GetAsync(s, $"organizations/{Org(s)}/shortids/{Uri.EscapeDataString(shortId)}/", [], ct);
        return SentryText.Str(doc.RootElement, "groupId")
               ?? (doc.RootElement.TryGetProperty("group", out var g) ? SentryText.Str(g, "id") : null)
               ?? throw new DomainException($"Issue {shortId} não encontrada no Sentry.");
    }

    private async Task<JsonDocument> GetAsync(Session s, string path, IReadOnlyList<KeyValuePair<string, string>> args, CancellationToken ct)
    {
        var (doc, _) = await SendAsync(s, path, args, ct);
        return doc;
    }

    /// <summary>404 = null (evento recomendado/tags podem não existir); o resto como em <see cref="SendAsync"/>.</summary>
    private async Task<JsonDocument?> TryGetAsync(Session s, string path, IReadOnlyList<KeyValuePair<string, string>> args, CancellationToken ct)
    {
        try
        {
            return await GetAsync(s, path, args, ct);
        }
        catch (SentryNotFoundException)
        {
            return null;
        }
    }

    private async Task<(JsonDocument Doc, string? NextCursor)> SendAsync(Session s, string path, IReadOnlyList<KeyValuePair<string, string>> args,
        CancellationToken ct)
    {
        var url = s.Config.ApiBaseUrl + path + (args.Count == 0 ? string.Empty
            : "?" + string.Join("&", args.Select(a => $"{Uri.EscapeDataString(a.Key)}={Uri.EscapeDataString(a.Value)}")));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var started = System.Diagnostics.Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await httpFactory.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new DomainException("O Sentry não respondeu a tempo. Tente de novo em instantes (ou diminua o período/filtre por projeto).");
        }
        catch (HttpRequestException e)
        {
            throw new DomainException($"Não consegui falar com o Sentry ({e.Message}).");
        }
        using (response)
        {
            logger.LogDebug("Sentry GET {Path} → {Status} em {Ms} ms", path, (int)response.StatusCode, started.ElapsedMilliseconds);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                throw Error(response.StatusCode, body);
            }
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return (doc, NextCursor(response));
        }
    }

    /// <summary>Erro do Sentry → o que a pessoa faz (nunca o token na mensagem).</summary>
    public static Exception Error(HttpStatusCode status, string? body)
    {
        var detail = SentryText.Clip(SentryText.ErrorDetail(body), 200);
        return status switch
        {
            HttpStatusCode.Unauthorized => new DomainException(
                "O Sentry recusou o seu token (expirado ou revogado). Gere outro no Sentry (User Settings → Personal Tokens, escopos " +
                "org:read, project:read e event:read) e atualize em Minhas integrações → Sentry."),
            HttpStatusCode.Forbidden => new DomainException(
                "O seu token do Sentry não tem acesso a isso. Confira os escopos (org:read, project:read, event:read) e se você é membro " +
                "da organização/projeto no Sentry." + (detail.Length > 0 ? $" ({detail})" : string.Empty)),
            HttpStatusCode.NotFound => new SentryNotFoundException("Não encontrado no Sentry (issue/evento/projeto inexistente ou sem acesso)." +
                                                                    (detail.Length > 0 ? $" ({detail})" : string.Empty)),
            HttpStatusCode.TooManyRequests => new DomainException("O Sentry limitou as consultas (muitas em pouco tempo). Espere um minuto e tente de novo."),
            HttpStatusCode.BadRequest => new DomainException("O Sentry não aceitou a busca" + (detail.Length > 0 ? $": {detail}" : ".") +
                                                             " Confira a sintaxe do filtro (ex.: is:unresolved url:*bos* \"texto\")."),
            _ => new DomainException($"O Sentry respondeu {(int)status}." + (detail.Length > 0 ? $" ({detail})" : string.Empty))
        };
    }

    /// <summary>Link: &lt;…&gt;; rel="next"; results="true"; cursor="…" → cursor da próxima página.</summary>
    private static string? NextCursor(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var values)) return null;
        foreach (var part in string.Join(",", values).Split(','))
        {
            if (!part.Contains("rel=\"next\"", StringComparison.Ordinal) || !part.Contains("results=\"true\"", StringComparison.Ordinal)) continue;
            var m = CursorRegex().Match(part);
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }

    private static string Iso(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"/issues/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex IssueLinkRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*-[A-Za-z0-9]+$")]
    private static partial Regex ShortIdRegex();

    [GeneratedRegex("cursor=\"([^\"]+)\"")]
    private static partial Regex CursorRegex();
}

/// <summary>404 do Sentry — algumas leituras (evento recomendado, tags) seguem sem ele.</summary>
public sealed class SentryNotFoundException(string message) : DomainException(message);
