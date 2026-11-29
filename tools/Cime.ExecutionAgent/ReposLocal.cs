using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0110: tela "Repositórios" em Meus executores — propósito <c>repos</c> do <see cref="LocalChannel"/>.
/// <list type="bullet">
/// <item><c>GET list</c> → o mapa da máquina com a origem (meu clone / gerenciado), pasta, branch, último fetch, erro do
/// gerenciado, clones em andamento, ambíguos, padrões sem clone e sugestões do que dá para clonar.</item>
/// <item><c>POST clone {repo}</c> → clona agora em segundo plano (gerenciado); o mapa da pessoa vence (já mapeado = nada a fazer).</item>
/// <item><c>POST fetch {repo}</c> → atualiza agora um clone gerenciado (o da pessoa nunca é tocado).</item>
/// <item><c>POST choose {repo, path}</c> → escolhe o clone de trabalho quando há mais de um (o mesmo <c>repos set</c> das
/// skills, só entre as pastas que a busca achou).</item>
/// </list>
/// </summary>
public sealed class ReposLocal(IManagedReposApi? api, ReposLocal.ToolRunner? runTool = null) : ILocalFeature
{
    public delegate Task<(int Code, string Output)> ToolRunner(string[] args, CancellationToken ct);

    private readonly ToolRunner _runTool = runTool ?? DefaultRunTool;

    public string Purpose => "repos";

    public async Task<LocalResponse> HandleAsync(LocalRequest request, CancellationToken ct) => (request.Method, request.Action) switch
    {
        ("GET", "list") => await ListAsync(ct),
        ("POST", "clone") => await CloneAsync(Body(request), ct),
        ("POST", "fetch") => await FetchAsync(Body(request), ct),
        ("POST", "choose") => await ChooseAsync(Body(request), ct),
        _ => LocalResponse.Error(404, "ação desconhecida")
    };

    private async Task<LocalResponse> ListAsync(CancellationToken ct)
    {
        var map = RepoMap.Load();
        var settings = await ManagedRepos.SettingsAsync(api, ct);
        var cloning = ManagedRepos.CloningNow().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suggestions = Suggestions(map, settings, cloning);
        return LocalResponse.Json(200, w =>
        {
            w.WriteString("machine", Paths.HostName);
            w.WriteString("root", ManagedRepos.NormPath(ManagedRepos.Root));
            w.WriteString("owner", settings?.Owner);
            w.WriteBoolean("canClone", settings is { Owner.Length: > 0 });
            w.WriteBoolean("mapExists", map is not null);
            if (map?.UpdatedAt is { } at) w.WriteString("updatedAt", at);
            w.WriteStartArray("items");
            foreach (var r in (map?.Repos ?? []).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                var managed = ManagedRepos.IsManaged(r);
                w.WriteStartObject();
                w.WriteString("name", r.Name);
                w.WriteString("path", r.Path);
                if (r.Kind is { Length: > 0 }) w.WriteString("kind", r.Kind);
                w.WriteString("source", r.Source);
                w.WriteBoolean("managed", managed);
                var exists = Directory.Exists(r.Path);
                w.WriteBoolean("exists", exists);
                if (exists && RepoMap.Branch(r.Path) is { } b) w.WriteString("branch", b);
                if (ManagedRepos.LastFetch(r.Path, managed) is { } f) w.WriteString("fetchedAt", f);
                if (managed && ManagedRepos.LastError(r.Name) is { } e) w.WriteString("error", e);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartObject("ambiguous");
            foreach (var (name, paths) in map?.Ambiguous ?? [])
            {
                w.WriteStartArray(name);
                foreach (var p in paths) w.WriteStringValue(p);
                w.WriteEndArray();
            }
            w.WriteEndObject();
            w.WriteStartArray("missing");
            foreach (var m in map?.Missing ?? []) w.WriteStringValue(m);
            w.WriteEndArray();
            w.WriteStartArray("cloning");
            foreach (var c in cloning) w.WriteStringValue(c);
            w.WriteEndArray();
            w.WriteStartArray("failed");
            foreach (var name in suggestions.Concat(cloning).Distinct(StringComparer.OrdinalIgnoreCase))
                if (ManagedRepos.LastError(name) is { } error)
                {
                    w.WriteStartObject();
                    w.WriteString("name", name);
                    w.WriteString("error", error);
                    w.WriteEndObject();
                }
            w.WriteEndArray();
            w.WriteStartArray("suggestions");
            foreach (var s in suggestions) w.WriteStringValue(s);
            w.WriteEndArray();
            w.WriteStartArray("patterns");
            foreach (var p in settings?.Patterns ?? []) w.WriteStringValue(p.Match);
            w.WriteEndArray();
        });
    }

    /// <summary>O que dá para clonar agora: clones adiantados e padrões sem curinga que ainda não estão no mapa.</summary>
    public static List<string> Suggestions(RepoMapFile? map, ManagedReposSettings? settings, ICollection<string> cloning)
    {
        var names = new List<string>();
        foreach (var p in settings?.Prefetch ?? []) names.Add(ManagedRepos.ShortName(p));
        foreach (var m in map?.Missing ?? [])
            if (!m.Contains('*') && !m.Contains('?')) names.Add(m);
        foreach (var p in settings?.Patterns ?? [])
            if (!p.Match.Contains('*') && !p.Match.Contains('?')) names.Add(p.Match);
        return names.Where(ManagedRepos.IsValidName)
            .Where(n => ManagedRepos.FindEntry(map, n) is not { } e || !Directory.Exists(e.Path))
            .Where(n => map?.Ambiguous.ContainsKey(n) != true && !cloning.Contains(n))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async Task<LocalResponse> CloneAsync(JsonObject? body, CancellationToken ct)
    {
        var repo = Str(body, "repo");
        if (!ManagedRepos.IsValidName(repo)) return LocalResponse.Error(400, "informe o nome do repositório (ex.: edv-solvace)");
        if (!ConfigStore.Load().ManagedRepos)
            return LocalResponse.Error(409, $"os repositórios gerenciados estão desligados nesta máquina (managedRepos=false em {Paths.Config})");
        var result = await ManagedRepos.EnsureAsync(repo!, api, ct, background: true);
        Log.Info($"canal local: clonar {repo} → {result.Outcome}");
        return Result(result);
    }

    private static async Task<LocalResponse> FetchAsync(JsonObject? body, CancellationToken ct)
    {
        var repo = Str(body, "repo");
        var entry = ManagedRepos.FindEntry(RepoMap.Load(), repo ?? "");
        if (entry is null) return LocalResponse.Error(404, "repositório fora do mapa desta máquina");
        if (!ManagedRepos.IsManaged(entry)) return LocalResponse.Error(409, "é um clone seu — o executor não atualiza (use o seu git)");
        var (ok, message) = await ManagedRepos.FetchAsync(entry, null, ct);
        return LocalResponse.Json(ok ? 200 : 502, w =>
        {
            w.WriteBoolean("ok", ok);
            w.WriteString("message", message);
            if (ManagedRepos.LastFetch(entry.Path, true) is { } at) w.WriteString("fetchedAt", at);
        });
    }

    private async Task<LocalResponse> ChooseAsync(JsonObject? body, CancellationToken ct)
    {
        var repo = Str(body, "repo");
        var path = Str(body, "path");
        if (string.IsNullOrWhiteSpace(repo) || string.IsNullOrWhiteSpace(path)) return LocalResponse.Error(400, "informe o repositório e a pasta");
        var map = RepoMap.Load();
        var key = map?.Ambiguous.Keys.FirstOrDefault(k => string.Equals(k, repo, StringComparison.OrdinalIgnoreCase));
        // Só entre as pastas que a busca achou (a tela não fixa uma pasta qualquer da máquina).
        if (key is null || !map!.Ambiguous[key].Any(p => SamePath(p, path)))
            return LocalResponse.Error(409, "essa pasta não está entre os clones achados deste repositório — rode a busca de novo");
        var (code, output) = await _runTool(["repos", "set", key, path!], ct);
        if (code != 0) return LocalResponse.Error(502, $"não consegui fixar: {Last(output)}");
        Log.Info($"canal local: clone de trabalho de {key} escolhido pela tela");
        return LocalResponse.Json(200, w =>
        {
            w.WriteBoolean("ok", true);
            w.WriteString("repo", key);
            w.WriteString("path", path);
        });
    }

    private static LocalResponse Result(EnsureResult r) => LocalResponse.Json(r.Outcome is EnsureOutcome.Failed or EnsureOutcome.NotAllowed ? 409 : 200, w =>
    {
        w.WriteString("state", r.Outcome switch
        {
            EnsureOutcome.Mapped => "mapped",
            EnsureOutcome.Managed => "done",
            EnsureOutcome.Ambiguous => "ambiguous",
            EnsureOutcome.Cloning => "cloning",
            EnsureOutcome.NotAllowed => "refused",
            _ => "failed"
        });
        w.WriteString("repo", r.Name);
        w.WriteString("path", r.Path);
        w.WriteString("message", r.Message);
        if (r.Outcome is EnsureOutcome.Failed or EnsureOutcome.NotAllowed) w.WriteString("error", r.Message);
    });

    private static JsonObject? Body(LocalRequest request)
    {
        try
        {
            return JsonNode.Parse(string.IsNullOrWhiteSpace(request.Body) ? "{}" : request.Body) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonObject? o, string key) =>
        o?[key] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>().Trim() : null;

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Replace('\\', '/').TrimEnd('/'), b.Replace('\\', '/').TrimEnd('/'),
            Paths.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string Last(string output)
    {
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? "";
        return line.Length > 200 ? line[..200] : line;
    }

    private static async Task<(int Code, string Output)> DefaultRunTool(string[] args, CancellationToken ct)
    {
        var tool = Path.Combine(Paths.ClaudeHome, "skills", ".prmake", "prmake-skills.sh");
        if (!File.Exists(tool) || Shell.Bash() is not { } bash) return (-1, "ferramenta das skills não encontrada (instale pela tela Skills)");
        return await Shell.RunAsync(bash, [tool, .. args], timeout: TimeSpan.FromMinutes(1), ct: ct);
    }
}
