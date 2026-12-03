using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace solvace.prform.Sentry;

/// <summary>
/// 0118: JSON do Sentry → markdown curto para o Claude e os scripts. Teto em tudo (frames, breadcrumbs, tags, texto) e
/// nada sensível: sem headers/cookies/corpo da requisição, querystring cortada, tokens/JWT/e-mails mascarados.
/// </summary>
public static partial class SentryText
{
    public const int MaxFrames = 12;
    public const int MaxBreadcrumbs = 15;
    /// <summary>Investigação a fundo (sub-tarefa sentry): até 60 logs antes do erro.</summary>
    public const int MaxBreadcrumbsDeep = 60;
    public const int MaxTagValues = 5;
    public const int MaxChars = 12_000;

    /// <summary>Tags que dizem onde/quem/qual versão — mostradas primeiro no evento e com os valores mais comuns na issue.</summary>
    public static readonly string[] KeyTags =
        ["environment", "url", "transaction", "server_name", "release", "tenant", "client", "site", "host", "browser", "os", "handled", "level"];

    public sealed record IssuesHeader(string Projects, string Environments, DateTimeOffset From, DateTimeOffset To, string? Query,
        string? ProjectNote, string? WindowNote);

    public static string Issues(JsonElement list, IssuesHeader h, int limit)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Sentry — projetos: {h.Projects}; ambientes: {h.Environments}; de {Utc(h.From)} a {Utc(h.To)} UTC" +
                      $"{(string.IsNullOrWhiteSpace(h.Query) ? "; só não resolvidas" : $"; filtro: {h.Query}")}.");
        if (h.ProjectNote is not null) sb.AppendLine(h.ProjectNote);
        if (h.WindowNote is not null) sb.AppendLine(h.WindowNote);
        var items = list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Take(limit).ToList() : [];
        if (items.Count == 0)
        {
            sb.AppendLine();
            sb.AppendLine("Nenhuma issue no período. (Não amplie a busca sem motivo: registre \"Sentry sem ocorrências no período\".)");
            return sb.ToString().TrimEnd();
        }
        sb.AppendLine();
        sb.AppendLine("| Issue | Título | Onde | Eventos | Usuários | 1ª vez | Última | Status |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var i in items)
        {
            var link = Str(i, "permalink");
            var shortId = Str(i, "shortId") ?? Str(i, "id") ?? "?";
            sb.AppendLine($"| {(link is null ? shortId : $"[{shortId}]({link})")} | {Cell(Mask(Str(i, "title")), 90)} | {Cell(Mask(Str(i, "culprit")), 60)} " +
                          $"| {Str(i, "count") ?? "?"} | {Str(i, "userCount") ?? "?"} | {Date(Str(i, "firstSeen"))} | {Date(Str(i, "lastSeen"))} " +
                          $"| {Str(i, "status") ?? "?"} |");
        }
        if (Count(list) > items.Count) sb.AppendLine($"\n(+{Count(list) - items.Count} não listadas — refine o filtro.)");
        sb.AppendLine();
        sb.AppendLine("Detalhe: prmake_sentry_issue(issue=<Issue>). Eventos (quem/qual cliente/quando): prmake_sentry_events.");
        return Cap(sb.ToString());
    }

    public static string Issue(JsonElement group, JsonElement? evt, JsonElement? tags, int breadcrumbs = MaxBreadcrumbs)
    {
        var sb = new StringBuilder();
        var shortId = Str(group, "shortId") ?? Str(group, "id");
        sb.AppendLine($"## Sentry {shortId} — {Mask(Str(group, "title"))}");
        var project = group.TryGetProperty("project", out var p) ? Str(p, "slug") : null;
        sb.AppendLine($"- Projeto: {project ?? "?"} · nível {Str(group, "level") ?? "?"} · status {Str(group, "status") ?? "?"}" +
                      (Str(group, "substatus") is { } sub ? $" ({sub})" : string.Empty));
        sb.AppendLine($"- Onde: {Mask(Str(group, "culprit")) ?? "?"}");
        sb.AppendLine($"- Eventos: {Str(group, "count") ?? "?"} · usuários: {Str(group, "userCount") ?? "?"} · 1ª vez {Date(Str(group, "firstSeen"))} · " +
                      $"última {Date(Str(group, "lastSeen"))} (UTC)");
        if (group.TryGetProperty("firstRelease", out var fr) && fr.ValueKind == JsonValueKind.Object && Str(fr, "version") is { } frv)
            sb.AppendLine($"- Primeira release: {frv}");
        if (Str(group, "permalink") is { } link) sb.AppendLine($"- Link: {link}");

        if (tags is { ValueKind: JsonValueKind.Array } t)
        {
            var rows = t.EnumerateArray()
                .Select(tag => (key: Str(tag, "key") ?? string.Empty, tag))
                .Where(x => KeyTags.Contains(x.key, StringComparer.OrdinalIgnoreCase))
                .OrderBy(x => Array.FindIndex(KeyTags, k => string.Equals(k, x.key, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (rows.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("### Onde acontece (valores mais comuns)");
                foreach (var (key, tag) in rows)
                {
                    var values = tag.TryGetProperty("topValues", out var tv) && tv.ValueKind == JsonValueKind.Array
                        ? tv.EnumerateArray().Take(MaxTagValues).Select(v => $"{Cell(Mask(Url(Str(v, "value") ?? Str(v, "name"))), 80)} ({Str(v, "count") ?? "?"})")
                        : [];
                    sb.AppendLine($"- {key} ({Str(tag, "totalValues") ?? "?"}): {string.Join(" · ", values)}");
                }
            }
        }

        if (evt is { ValueKind: JsonValueKind.Object } e) AppendEvent(sb, e, breadcrumbs);
        else sb.AppendLine("\n(Sem evento para mostrar o detalhe.)");
        return Cap(sb.ToString());
    }

    public static string Events(JsonElement list, int limit)
    {
        var items = list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Take(limit).ToList() : [];
        if (items.Count == 0) return "Nenhum evento com esse filtro.";
        var sb = new StringBuilder();
        sb.AppendLine("| Quando (UTC) | Evento | Ambiente | URL / transação | Release | Usuário | Mensagem |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var e in items)
        {
            var tags = Tags(e);
            var where = tags.GetValueOrDefault("url") is { } u ? Url(u) : tags.GetValueOrDefault("transaction");
            sb.AppendLine($"| {Date(Str(e, "dateCreated"), true)} | {Str(e, "eventID") ?? Str(e, "id") ?? "?"} | {tags.GetValueOrDefault("environment") ?? "?"} | {Cell(Mask(where), 70)} " +
                          $"| {Cell(tags.GetValueOrDefault("release"), 40)} | {Cell(User(e), 30)} | {Cell(Mask(Str(e, "message") ?? Str(e, "title")), 80)} |");
        }
        if (Count(list) > items.Count) sb.AppendLine($"\n(+{Count(list) - items.Count} eventos — filtre por query/ambiente/período.)");
        sb.AppendLine("\nLogs antes do erro de um evento: prmake_sentry_issue(issue, eventId=<Evento>, breadcrumbs=60).");
        return Cap(sb.ToString());
    }

    // ------------------------------------------------------------------ evento

    private static void AppendEvent(StringBuilder sb, JsonElement e, int breadcrumbs)
    {
        var tags = Tags(e);
        sb.AppendLine();
        var eventId = Str(e, "eventID") ?? Str(e, "id") ?? "?";
        sb.AppendLine($"### Evento {eventId[..Math.Min(8, eventId.Length)]} — {Date(Str(e, "dateCreated"), true)} UTC");
        var head = KeyTags.Where(tags.ContainsKey).Select(k => $"{k}={Cell(Mask(k == "url" ? Url(tags[k]) : tags[k]), 80)}");
        sb.AppendLine("- Tags: " + string.Join(" · ", head));
        if (User(e) is { } user) sb.AppendLine($"- Usuário: {user}");
        if (Trace(e) is { } trace) sb.AppendLine($"- Trace: {trace}");

        if (!e.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array) return;
        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("data", out var data)) continue;
            switch (Str(entry, "type"))
            {
                case "request":
                    sb.AppendLine($"- Requisição: {Str(data, "method") ?? "?"} {Mask(Url(Str(data, "url")))}");
                    break;
                case "message":
                    if ((Str(data, "formatted") ?? Str(data, "message")) is { } msg) sb.AppendLine($"- Mensagem: {Cell(Mask(msg), 300)}");
                    break;
                case "exception":
                    AppendExceptions(sb, data);
                    break;
                case "breadcrumbs":
                    AppendBreadcrumbs(sb, data, breadcrumbs);
                    break;
            }
        }
    }

    private static void AppendExceptions(StringBuilder sb, JsonElement data)
    {
        if (!data.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array) return;
        // O Sentry guarda da mais interna para a de fora; a última é a que estourou — mostra ela primeiro.
        foreach (var ex in values.EnumerateArray().Reverse().Take(3))
        {
            sb.AppendLine();
            sb.AppendLine($"**{Str(ex, "type") ?? "Exceção"}**: {Cell(Mask(Str(ex, "value")), 400)}");
            if (!ex.TryGetProperty("stacktrace", out var st) || st.ValueKind != JsonValueKind.Object ||
                !st.TryGetProperty("frames", out var frames) || frames.ValueKind != JsonValueKind.Array) continue;
            var all = frames.EnumerateArray().Reverse().ToList();  // do topo (onde estourou) para baixo
            var ours = all.Where(f => f.TryGetProperty("inApp", out var a) && a.ValueKind == JsonValueKind.True).ToList();
            var shown = (ours.Count > 0 ? ours : all).Take(MaxFrames).ToList();
            sb.AppendLine(ours.Count > 0 ? "Frames do nosso código (topo = onde estourou):" : "Frames (nenhum marcado como nosso código):");
            sb.AppendLine("```");
            foreach (var f in shown)
            {
                var file = Str(f, "filename") ?? Str(f, "absPath") ?? Str(f, "module") ?? "?";
                var line = Str(f, "lineNo");
                sb.AppendLine($"{Clip(file, 120)}{(line is null ? string.Empty : ":" + line)}  {Clip(Str(f, "function") ?? "?", 120)}");
            }
            sb.AppendLine("```");
        }
    }

    private static void AppendBreadcrumbs(StringBuilder sb, JsonElement data, int max)
    {
        if (!data.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array) return;
        var all = values.EnumerateArray().ToList();
        var last = all.TakeLast(max).ToList();
        if (last.Count == 0) return;
        sb.AppendLine();
        sb.AppendLine($"Breadcrumbs — logs e chamadas antes do erro (últimos {last.Count}{(all.Count > last.Count ? $" de {all.Count}" : string.Empty)}):");
        foreach (var b in last)
        {
            var text = Str(b, "message");
            if (text is null && b.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object)
            {
                var method = Str(d, "method");
                var url = Str(d, "url");
                var status = Str(d, "status_code");
                text = url is null ? null : $"{method} {Url(url)}{(status is null ? string.Empty : $" → {status}")}".Trim();
            }
            sb.AppendLine($"- {Time(Str(b, "timestamp"))} [{Str(b, "level") ?? "info"}] {Str(b, "category") ?? Str(b, "type") ?? ""}: {Cell(Mask(text), 160)}");
        }
    }

    private static Dictionary<string, string> Tags(JsonElement e)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!e.TryGetProperty("tags", out var t) || t.ValueKind != JsonValueKind.Array) return tags;
        foreach (var tag in t.EnumerateArray())
            if (Str(tag, "key") is { } k && Str(tag, "value") is { } v) tags.TryAdd(k, v);
        return tags;
    }

    /// <summary>Trace e transação do evento (contexts.trace) — liga o erro à requisição/operação.</summary>
    private static string? Trace(JsonElement e)
    {
        if (!e.TryGetProperty("contexts", out var c) || c.ValueKind != JsonValueKind.Object ||
            !c.TryGetProperty("trace", out var t) || t.ValueKind != JsonValueKind.Object) return null;
        var id = Str(t, "trace_id");
        var op = Str(t, "op");
        return id is null ? null : $"{id}{(op is null ? string.Empty : $" ({op})")}";
    }

    /// <summary>Usuário do evento sem e-mail inteiro nem IP: id/username, e-mail mascarado.</summary>
    private static string? User(JsonElement e)
    {
        if (!e.TryGetProperty("user", out var u) || u.ValueKind != JsonValueKind.Object) return null;
        var parts = new[] { Str(u, "username"), Str(u, "id"), Str(u, "email") is { } mail ? MaskEmail(mail) : null }
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        return parts.Count == 0 ? null : string.Join(" / ", parts);
    }

    // ------------------------------------------------------------------ texto

    public static string? Str(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    /// <summary>Mensagem de erro do Sentry ({"detail": "..."} ou texto), sem quebrar linha.</summary>
    public static string ErrorDetail(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && Str(doc.RootElement, "detail") is { } d) return Mask(d) ?? string.Empty;
        }
        catch (JsonException)
        {
            // texto/HTML: vai cortado
        }
        return Mask(body.ReplaceLineEndings(" ")) ?? string.Empty;
    }

    /// <summary>URL sem querystring nem fragmento (onde costumam ir token, e-mail, filtros do cliente).</summary>
    public static string? Url(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        var cut = url.IndexOfAny(['?', '#']);
        return cut >= 0 ? url[..cut] : url;
    }

    /// <summary>Tira tokens, JWT, Bearer, senhas em texto e e-mails.</summary>
    public static string? Mask(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = JwtRegex().Replace(text, "[jwt]");
        text = BearerRegex().Replace(text, "$1 [token]");
        text = SecretPairRegex().Replace(text, "$1=[oculto]");
        text = EmailRegex().Replace(text, m => MaskEmail(m.Value));
        return text;
    }

    private static string MaskEmail(string mail)
    {
        var at = mail.IndexOf('@');
        return at <= 1 ? "[e-mail]" : $"{mail[0]}***{mail[at..]}";
    }

    public static string Clip(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var one = text.ReplaceLineEndings(" ").Trim();
        return one.Length <= max ? one : one[..(max - 1)] + "…";
    }

    private static int Count(JsonElement list) => list.ValueKind == JsonValueKind.Array ? list.GetArrayLength() : 0;

    private static string Cell(string? text, int max) => Clip(text, max).Replace("|", "\\|");

    private static string Cap(string text)
    {
        text = text.TrimEnd();
        return text.Length <= MaxChars ? text : text[..MaxChars] + "\n\n(… cortado — peça o detalhe de uma issue/evento por vez.)";
    }

    private static string Date(string? iso, bool withTime = false) =>
        DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            ? d.UtcDateTime.ToString(withTime ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : iso ?? "?";

    private static string Time(string? iso) =>
        DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            ? d.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : iso ?? "";

    private static string Utc(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]+")]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"\b(Bearer|Basic)\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.IgnoreCase)]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"\b(password|senha|pwd|secret|token|api[_-]?key|access[_-]?key|authorization)\s*[=:]\s*[^\s&,;""']+", RegexOptions.IgnoreCase)]
    private static partial Regex SecretPairRegex();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailRegex();
}
