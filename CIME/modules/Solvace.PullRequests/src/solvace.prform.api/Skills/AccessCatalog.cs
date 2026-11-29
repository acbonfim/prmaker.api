using System.Text.Json;
using System.Text.Json.Nodes;

namespace solvace.prform.Skills;

/// <summary>Ambiente conhecido para "Meus acessos" (sem segredo).</summary>
public sealed record AccessEnvironment(string Key, string Label, string Url, string? User, bool ReadOnly, string? Kind);

/// <summary>Servidor de banco conhecido (alias das credenciais da máquina) para "Meus acessos".</summary>
/// <param name="Source">De onde veio: <c>config</c> (DatabaseServers), <c>environment</c> (banco de um ambiente) ou <c>reference</c>.</param>
public sealed record AccessDatabase(string Alias, string Label, IReadOnlyList<string> Hosts, string Source);

public sealed record AccessCatalogResult(IReadOnlyList<AccessEnvironment> Environments, IReadOnlyList<AccessDatabase> Databases, string PlantAdminPattern);

/// <summary>
/// 0109: o que a tela "Meus acessos" oferece para escolher numa lista (aceitando valor livre) — os ambientes de
/// <c>ValidationEnvironments</c> e os aliases de banco que as skills usam: <c>DatabaseServers</c> (configurável) + o
/// <c>database.host</c> de cada ambiente + o banco corporativo + o banco de referência da engenharia reversa. Nada de
/// senha: as senhas ficam só na máquina de cada pessoa (o executor grava os arquivos locais).
/// </summary>
public static class AccessCatalog
{
    public const string DefaultPlantAdminPattern = "admin{plant}@solvacelabs.com";

    /// <summary>Padrão semeado (o mesmo da migração <c>SeedAccesses0109</c>).</summary>
    public const string DefaultDatabaseServersJson = solvace.prform.infra.Migrations.SeedAccesses0109.DatabaseServers;

    public static AccessCatalogResult Build(string? validationEnvironmentsJson, string? databaseServersJson, string? referenceDatabaseJson)
    {
        var environments = ValidationEnvironments.Parse(validationEnvironmentsJson)
            .Select(e => new AccessEnvironment(e.Key, e.Label, e.Url, e.User, e.ReadOnly, e.Kind))
            .ToList();
        var root = ParseObject(validationEnvironmentsJson) ?? ParseObject(ValidationEnvironments.DefaultJson);
        var pattern = Str(root, "plantAdminPattern") ?? DefaultPlantAdminPattern;

        var databases = new List<AccessDatabase>();
        void Add(string? alias, string label, IReadOnlyList<string>? hosts, string source)
        {
            alias = alias?.Trim();
            if (string.IsNullOrEmpty(alias)) return;
            var existing = databases.FindIndex(d => string.Equals(d.Alias, alias, StringComparison.OrdinalIgnoreCase));
            if (existing < 0)
            {
                databases.Add(new AccessDatabase(alias, label, hosts ?? [], source));
                return;
            }
            // O da configuração vence; só completa os hosts que faltarem.
            if (databases[existing].Hosts.Count == 0 && hosts is { Count: > 0 })
                databases[existing] = databases[existing] with { Hosts = hosts };
        }

        foreach (var server in Servers(databaseServersJson) ?? Servers(DefaultDatabaseServersJson) ?? [])
            Add(Str(server, "alias"), Str(server, "label") ?? Str(server, "alias") ?? string.Empty, HostsOf(server["hosts"]), "config");

        if (root?["environments"] is JsonArray envs)
            foreach (var env in envs.OfType<JsonObject>())
                if (env["database"] is JsonObject db && Str(db, "host") is { } host)
                    Add(host, $"Banco do ambiente {Str(env, "label") ?? Str(env, "key")}", null, "environment");
        if (root?["corporate"] is JsonObject corporate)
            Add(Str(corporate, "host") ?? "corporate", "Banco corporativo (lista de todos os ambientes)", null, "environment");
        if (ParseObject(referenceDatabaseJson) is { } reference && Str(reference, "host") is { } refHost)
            Add(refHost, $"Banco de referência da engenharia reversa ({Str(reference, "environment") ?? "DEMO"})", null, "reference");

        return new AccessCatalogResult(environments, databases, pattern);
    }

    private static List<JsonObject>? Servers(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var node = JsonNode.Parse(json);
            var items = node switch
            {
                JsonArray a => a,
                JsonObject o => o["servers"] as JsonArray,
                _ => null
            };
            var list = items?.OfType<JsonObject>().Where(s => Str(s, "alias") is not null).ToList();
            return list is { Count: > 0 } ? list : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonObject? ParseObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static List<string> HostsOf(JsonNode? node) => node switch
    {
        JsonArray a => a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s.Trim() : null)
            .Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList(),
        JsonValue v when v.TryGetValue<string>(out var s) => s.Split([',', ';', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(),
        _ => []
    };

    private static string? Str(JsonObject? obj, string name) =>
        obj?[name] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
}
