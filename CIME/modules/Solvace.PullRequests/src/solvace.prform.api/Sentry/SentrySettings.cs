using System.Globalization;
using System.Text.Json;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Extensions;

namespace solvace.prform.Sentry;

/// <summary>
/// 0118: chaves do plugin "Sentry Configurations" (pessoal e opcional). <see cref="AuthToken"/> é de cada pessoa (Minhas
/// integrações, cifrado pelo nome); as demais são fixas, do admin (Configurações → Integrações → Sentry).
/// </summary>
public static class SentryConfigurationKeys
{
    public const string PluginName = "Sentry Configurations";

    public const string AuthToken = "AuthToken";
    public const string ApiBaseUrl = "ApiBaseUrl";
    public const string Organization = "Organization";
    public const string Projects = "Projects";
    public const string Environments = "Environments";
    public const string MaxDays = "MaxDays";
    public const string MaxIssues = "MaxIssues";
    public const string MaxEvents = "MaxEvents";
}

/// <summary>Módulo (chave da Base Solvace, repositório ou nome curto) → projetos do Sentry (slugs).</summary>
public sealed record SentryProjectMap(string Module, IReadOnlyList<string> Projects);

/// <summary>Ambiente do PRMake (mesmas chaves da aba AWS) → environments do Sentry (back e front usam nomes diferentes).</summary>
public sealed record SentryEnvironmentMap(string Key, string Label, IReadOnlyList<string> Environments);

public sealed record SentryConfig(
    string ApiBaseUrl,
    string Organization,
    IReadOnlyList<SentryProjectMap> Projects,
    IReadOnlyList<SentryEnvironmentMap> Environments,
    int MaxDays,
    int MaxIssues,
    int MaxEvents);

/// <summary>
/// 0118: leitura da configuração do Sentry. Valor ausente ou inválido → padrão (os mesmos da migração
/// <c>SeedSentry0118</c>; o teste confere).
/// </summary>
public static class SentrySettings
{
    public const string DefaultApiBaseUrl = "https://us.sentry.io/api/0/";

    /// <summary>Id da organização (a API aceita id ou slug) — o mesmo dos DSNs dos módulos revamp.</summary>
    public const string DefaultOrganization = "4507857881726976";

    /// <summary>Vazio = descoberta pelo nome dos projetos do Sentry (o módulo bate com um pedaço do slug).</summary>
    public const string DefaultProjectsJson = "[]";

    /// <summary>
    /// Back revamp: environment = nome do ambiente do host (Development, Edge, ReleaseVersion, HotfixVersion, Production);
    /// front (lib-shared-core): dev, qa, rc, demo, production.
    /// </summary>
    public const string DefaultEnvironmentsJson = """
[
  { "key": "dev", "label": "DEV", "environments": "dev, Development" },
  { "key": "qa", "label": "QA", "environments": "qa, QA" },
  { "key": "sandboxefeso", "label": "Sandboxefeso", "environments": "rc, ReleaseVersion" },
  { "key": "sandboxrt", "label": "SandboxRT", "environments": "rt, HotfixVersion" },
  { "key": "edge", "label": "Sandbox de cliente (edge)", "environments": "edge, Edge" },
  { "key": "demo", "label": "DEMO", "environments": "demo" },
  { "key": "prod", "label": "Produção", "environments": "production, Production" }
]
""";

    public const int DefaultMaxDays = 30; // 79047: a skill comeca em 7 dias e amplia em degraus ate aqui
    public const int DefaultMaxIssues = 10;
    public const int DefaultMaxEvents = 20;

    public static SentryConfig From(PluginConfiguration? config) => From(key => config?.GetConfigurationValue(key));

    public static SentryConfig From(Func<string, string?> value)
    {
        var baseUrl = value(SentryConfigurationKeys.ApiBaseUrl)?.Trim();
        // O token vai no header: só https (http apenas no loopback, para o Sentry falso dos testes locais).
        if (string.IsNullOrEmpty(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            baseUrl = DefaultApiBaseUrl;
        if (!baseUrl.EndsWith('/')) baseUrl += "/";
        var org = value(SentryConfigurationKeys.Organization)?.Trim();
        return new SentryConfig(
            baseUrl,
            string.IsNullOrEmpty(org) ? DefaultOrganization : org,
            ParseProjects(value(SentryConfigurationKeys.Projects)) ?? [],
            ParseEnvironments(value(SentryConfigurationKeys.Environments)) ?? ParseEnvironments(DefaultEnvironmentsJson)!,
            Int(value(SentryConfigurationKeys.MaxDays), DefaultMaxDays, 1, 30),
            Int(value(SentryConfigurationKeys.MaxIssues), DefaultMaxIssues, 1, 50),
            Int(value(SentryConfigurationKeys.MaxEvents), DefaultMaxEvents, 1, 100));
    }

    /// <summary>Linhas com módulo e ao menos um projeto; null = vazia ou inválida.</summary>
    public static List<SentryProjectMap>? ParseProjects(string? json)
    {
        var rows = Rows(json);
        if (rows is null) return null;
        var list = rows
            .Select(r => new SentryProjectMap(Str(r, "module") ?? string.Empty, Csv(Str(r, "projects"))))
            .Where(r => r.Module.Length > 0 && r.Projects.Count > 0)
            .GroupBy(r => r.Module, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .ToList();
        return list.Count == 0 ? null : list;
    }

    /// <summary>Linhas com chave e ao menos um environment; null = vazia ou inválida.</summary>
    public static List<SentryEnvironmentMap>? ParseEnvironments(string? json)
    {
        var rows = Rows(json);
        if (rows is null) return null;
        var list = rows
            .Select(r =>
            {
                var key = (Str(r, "key") ?? string.Empty).ToLowerInvariant();
                return new SentryEnvironmentMap(key, Str(r, "label") ?? key, Csv(Str(r, "environments")));
            })
            .Where(r => r.Key.Length > 0 && r.Environments.Count > 0)
            .GroupBy(r => r.Key).Select(g => g.First())
            .ToList();
        return list.Count == 0 ? null : list;
    }

    /// <summary>"a, b; c" ou lista JSON → itens sem repetir, na ordem.</summary>
    public static IReadOnlyList<string> Csv(string? value) =>
        (value ?? string.Empty).Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.Ordinal).ToList();

    private static List<JsonElement>? Rows(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => e.Clone()).ToList()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Texto da coluna (lista JSON vira "a, b" — a tabela da tela grava texto, o admin pode colar lista).</summary>
    private static string? Str(JsonElement row, string name)
    {
        foreach (var p in row.EnumerateObject())
        {
            if (!string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            var text = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.Array => string.Join(", ", p.Value.EnumerateArray().Select(v => v.ToString())),
                JsonValueKind.Number => p.Value.GetRawText(),
                _ => null
            };
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        return null;
    }

    private static int Int(string? value, int fallback, int min, int max) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, min, max) : fallback;
}
