using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cime.ExecutionAgent;

/// <summary>Configuração dos repositórios gerenciados vinda do PRMake (<c>GET ExecutionWorker/repositories</c>) — sem segredo.</summary>
public sealed class ManagedReposSettings
{
    public string? Owner { get; set; }
    public string Host { get; set; } = "https://github.com";
    public List<string> Prefetch { get; set; } = [];
    public List<ManagedRepoPattern> Patterns { get; set; } = [];
    public bool GitHubConnected { get; set; }
}

public sealed class ManagedRepoPattern
{
    public string Match { get; set; } = string.Empty;
    public string? Kind { get; set; }
}

/// <summary>0110: token do GitHub do dono (<c>POST ExecutionWorker/git-credential</c>) — só para o git desta máquina, nunca gravado.</summary>
public sealed class GitCredentialResponse
{
    public string Token { get; set; } = string.Empty;
    public string? Login { get; set; }
    public string? Method { get; set; }
}

/// <summary>O que os repositórios gerenciados pedem ao PRMake (o <see cref="PrmakeClient"/>; nos testes, um falso).</summary>
public interface IManagedReposApi
{
    Task<ManagedReposSettings?> ManagedReposSettingsAsync(CancellationToken ct);
}

/// <summary>Resultado de "preciso do repositório X".</summary>
public enum EnsureOutcome
{
    /// <summary>Clone da pessoa (scan, repos set, variável) — o mapa dela manda.</summary>
    Mapped,
    /// <summary>Clone gerenciado pronto (acabou de clonar, já existia ou foi adotado).</summary>
    Managed,
    /// <summary>Mais de um clone da pessoa: ela escolhe (tela ou repos set) — nada é clonado.</summary>
    Ambiguous,
    /// <summary>Clonando (em segundo plano ou em outro processo).</summary>
    Cloning,
    /// <summary>Nome fora das regras de repositório do PRMake (BranchStrategy) e dos clones adiantados.</summary>
    NotAllowed,
    Failed
}

public sealed record EnsureResult(EnsureOutcome Outcome, string? Name, string? Path, string? Message, IReadOnlyList<string>? Candidates = null);

/// <summary>
/// 0110: repositórios gerenciados pelo executor. Quando um trabalho precisa de um repositório que NÃO está no mapa da máquina
/// (<c>~/.prmake/repos.json</c>, 0048), o executor clona sozinho em <c>~/.prmake/repos/&lt;repo&gt;</c> com clone parcial
/// (<c>--filter=blob:none</c>) e põe no mapa como <c>source: "managed"</c>; antes de cada trabalho faz <c>fetch</c>.
/// <list type="bullet">
/// <item><b>O mapa da pessoa manda</b>: clone próprio (busca, <c>repos set</c>, variável) sempre vence — o gerenciado só existe
/// para o que falta; a busca das skills troca o gerenciado pelo clone da pessoa quando acha um.</item>
/// <item><b>Credencial</b>: primeiro o git da pessoa como está (helper/keychain, sem perguntar nada); se não alcançar, só naquele
/// comando um credential helper do próprio executor (<c>prmake-agent git-credential</c>) que entrega o token do <c>gh</c> da
/// máquina ou, sem ele, o da integração do GitHub no PRMake — nunca a configuração global do git, nunca o login do gh.
/// Clone feito assim guarda o helper só na configuração LOCAL do clone gerenciado (o clone parcial busca arquivos depois).</item>
/// <item>Só clona nomes que casam com as regras de repositório do PRMake (<c>BranchStrategy.repositories</c>) ou com a lista
/// de clones adiantados (<c>ManagedRepositoriesPrefetch</c>).</item>
/// </list>
/// </summary>
public static partial class ManagedRepos
{
    public const string Source = "managed";
    /// <summary>Marca de "último fetch" dentro do <c>.git</c> do clone gerenciado.</summary>
    private const string FetchMarker = "prmake-fetched";
    private static readonly TimeSpan SettingsMaxAge = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan CloneTimeout = TimeSpan.FromMinutes(45);
    public static readonly TimeSpan FetchTimeout = TimeSpan.FromMinutes(3);

    public delegate Task<(int Code, string Output)> GitRunner(IReadOnlyList<string> args, string? cwd, IReadOnlyDictionary<string, string> env,
        TimeSpan timeout, CancellationToken ct);

    /// <summary>git usado (trocado nos testes).</summary>
    public static GitRunner Git { get; set; } = DefaultGit;
    /// <summary>Comando do credential helper do executor (trocado nos testes); null = o binário instalado.</summary>
    public static string? HelperCommandOverride { get; set; }

    private static readonly ConcurrentDictionary<string, Task<EnsureResult>> Running = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> LastErrors = new(StringComparer.OrdinalIgnoreCase);
    private static ManagedReposSettings? _settings;
    private static DateTimeOffset _settingsAt = DateTimeOffset.MinValue;

    public static string Root => Path.Combine(Paths.PrmakeHome, "repos");
    private static string LocksDir => Path.Combine(Root, ".locks");
    private static string SettingsCache => Path.Combine(Paths.PrmakeHome, ".managed-repos.json");

    /// <summary>Cria a pasta dos gerenciados (liberada ao Claude com --add-dir — um clone feito no meio da sessão já é legível).</summary>
    public static string EnsureRoot()
    {
        Directory.CreateDirectory(Root);
        return Root;
    }

    [GeneratedRegex(@"^([A-Za-z0-9][A-Za-z0-9-]{0,38}/)?[A-Za-z0-9_][A-Za-z0-9._-]{0,99}$")]
    private static partial Regex NameRegex();

    /// <summary><c>repo</c> ou <c>owner/repo</c>, sem caminho, sem ".." e sem ponto no início.</summary>
    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && NameRegex().IsMatch(name.Trim()) && !name.Contains("..", StringComparison.Ordinal);

    /// <summary>Nome curto (sem o dono) — é a pasta em <see cref="Root"/> e a chave do mapa.</summary>
    public static string ShortName(string name)
    {
        var n = name.Trim().TrimEnd('/');
        if (n.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        var slash = n.LastIndexOf('/');
        return slash >= 0 ? n[(slash + 1)..] : n;
    }

    public static string FolderFor(string name) => Path.Combine(Root, ShortName(name));

    /// <summary>Glob das regras (<c>*</c>, <c>?</c>), sem diferenciar maiúsculas — como o <c>kind_of</c> das skills.</summary>
    public static bool GlobMatch(string pattern, string name) =>
        Regex.IsMatch(name, "^" + Regex.Escape(pattern.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase);

    public static string? KindOf(string name, ManagedReposSettings? settings) =>
        settings?.Patterns.FirstOrDefault(p => p.Match.Length > 0 && GlobMatch(p.Match, name))?.Kind;

    /// <summary>
    /// Nomes a tentar para o pedido <paramref name="query"/> (como o <c>repos path</c>: o nome e a forma <c>revamp-</c>), só os
    /// que casam com as regras ou estão nos clones adiantados.
    /// </summary>
    public static List<string> Candidates(string query, ManagedReposSettings settings)
    {
        var q = query.Trim().TrimEnd('/');
        if (q.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) q = q[..^4];
        var owner = q.Contains('/') ? q[..q.LastIndexOf('/')] : null;
        var shortName = ShortName(q);
        bool Allowed(string n) => IsValidName(n) && (settings.Patterns.Any(p => GlobMatch(p.Match, n))
                                                    || settings.Prefetch.Any(x => string.Equals(ShortName(x), n, StringComparison.OrdinalIgnoreCase)));
        // O nome como veio; só se ele não for de nenhuma regra, a forma curta do revamp (auditoria → revamp-auditoria).
        var allowed = new List<string>();
        if (Allowed(shortName)) allowed.Add(shortName);
        else if (!shortName.StartsWith("revamp-", StringComparison.OrdinalIgnoreCase) && Allowed("revamp-" + shortName)) allowed.Add("revamp-" + shortName);
        return owner is null ? allowed : allowed.Select(n => $"{owner}/{n}").ToList();
    }

    /// <summary>URL HTTPS do repositório no GitHub (<c>{host}/{owner}/{repo}.git</c>); o dono vem do nome ou da integração.</summary>
    public static string? RemoteUrl(string name, ManagedReposSettings settings)
    {
        var n = name.Trim();
        var owner = n.Contains('/') ? n[..n.LastIndexOf('/')] : settings.Owner;
        if (string.IsNullOrWhiteSpace(owner)) return null;
        var host = (string.IsNullOrWhiteSpace(settings.Host) ? "https://github.com" : settings.Host.Trim()).TrimEnd('/');
        return $"{host}/{owner.Trim()}/{ShortName(n)}.git";
    }

    // ── configuração ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Configuração do PRMake (10 min em memória; sem rede, a última salva em <c>~/.prmake/.managed-repos.json</c>).</summary>
    public static async Task<ManagedReposSettings?> SettingsAsync(IManagedReposApi? api, CancellationToken ct, bool fresh = false)
    {
        if (!fresh && _settings is not null && DateTimeOffset.UtcNow - _settingsAt < SettingsMaxAge) return _settings;
        if (api is not null)
        {
            try
            {
                if (await api.ManagedReposSettingsAsync(ct) is { } s)
                {
                    _settings = s;
                    _settingsAt = DateTimeOffset.UtcNow;
                    try
                    {
                        Directory.CreateDirectory(Paths.PrmakeHome);
                        File.WriteAllText(SettingsCache, JsonSerializer.Serialize(s, AgentJson.Default.ManagedReposSettings));
                    }
                    catch (IOException)
                    {
                        // cache é cortesia
                    }
                    return s;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Log.Warn($"repositórios gerenciados: não li a configuração do PRMake ({e.Message}) — usando a última salva");
            }
        }
        try
        {
            if (File.Exists(SettingsCache))
                return _settings ??= JsonSerializer.Deserialize(File.ReadAllText(SettingsCache), AgentJson.Default.ManagedReposSettings);
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
        }
        return _settings;
    }

    /// <summary>Esquece a configuração em memória (testes).</summary>
    public static void ResetCache()
    {
        _settings = null;
        _settingsAt = DateTimeOffset.MinValue;
        Running.Clear();
        LastErrors.Clear();
    }

    // ── estado ──────────────────────────────────────────────────────────────────────────────────────────────────

    public static bool IsManaged(RepoMapEntry e) => string.Equals(e.Source, Source, StringComparison.OrdinalIgnoreCase);

    public static bool IsGitRepo(string path) => Directory.Exists(Path.Combine(path, ".git")) || File.Exists(Path.Combine(path, ".git"));

    /// <summary>Clonando agora (neste processo ou em outro — a trava do repositório está ocupada).</summary>
    public static bool IsCloning(string name)
    {
        var shortName = ShortName(name);
        if (Running.TryGetValue(shortName, out var t) && !t.IsCompleted) return true;
        var lockFile = Path.Combine(LocksDir, shortName.ToLowerInvariant() + ".lock");
        if (!File.Exists(lockFile)) return false;
        try
        {
            using var probe = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    public static IReadOnlyCollection<string> CloningNow() =>
        Running.Where(kv => !kv.Value.IsCompleted).Select(kv => kv.Key).ToList();

    /// <summary>Último erro de clone/fetch do repositório (deste processo ou gravado pelo clone em segundo plano de outro).</summary>
    public static string? LastError(string name)
    {
        if (LastErrors.TryGetValue(ShortName(name), out var e)) return e;
        try
        {
            var file = ErrorFile(name);
            return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Algum dos nomes do pedido (o nome ou <c>revamp-</c>) está clonando.</summary>
    public static bool CandidatesCloning(string query) =>
        IsCloning(ShortName(query)) || (!ShortName(query).StartsWith("revamp-", StringComparison.OrdinalIgnoreCase) && IsCloning("revamp-" + ShortName(query)));

    /// <summary>Esquece o erro antigo (antes de um clone novo).</summary>
    public static void ClearError(string name)
    {
        SetError(name, null);
        if (!ShortName(name).StartsWith("revamp-", StringComparison.OrdinalIgnoreCase)) SetError("revamp-" + ShortName(name), null);
    }

    private static string ErrorFile(string name) => Path.Combine(LocksDir, ShortName(name).ToLowerInvariant() + ".error");

    private static void SetError(string name, string? message)
    {
        var key = ShortName(name);
        try
        {
            if (message is null)
            {
                LastErrors.TryRemove(key, out _);
                if (File.Exists(ErrorFile(key))) File.Delete(ErrorFile(key));
            }
            else
            {
                LastErrors[key] = message;
                Directory.CreateDirectory(LocksDir);
                File.WriteAllText(ErrorFile(key), message);
            }
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Último fetch: a marca do gerenciado; num clone da pessoa, o <c>FETCH_HEAD</c> (só leitura).</summary>
    public static DateTimeOffset? LastFetch(string path, bool managed)
    {
        try
        {
            var gitDir = GitDir(path);
            if (gitDir is null) return null;
            foreach (var f in managed ? new[] { FetchMarker, "FETCH_HEAD" } : ["FETCH_HEAD"])
            {
                var file = Path.Combine(gitDir, f);
                if (File.Exists(file)) return new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
            }
        }
        catch (IOException)
        {
        }
        return null;
    }

    private static string? GitDir(string repo)
    {
        var git = Path.Combine(repo, ".git");
        if (Directory.Exists(git)) return git;
        if (File.Exists(git) && File.ReadAllText(git).Trim() is var link && link.StartsWith("gitdir:", StringComparison.Ordinal))
            return Path.GetFullPath(Path.Combine(repo, link["gitdir:".Length..].Trim()));
        return null;
    }

    /// <summary>Entrada do mapa para o pedido (nome exato ou forma <c>revamp-</c>).</summary>
    public static RepoMapEntry? FindEntry(RepoMapFile? map, string query)
    {
        if (map is null) return null;
        var n = ShortName(query);
        return map.Repos.FirstOrDefault(r => string.Equals(r.Name, n, StringComparison.OrdinalIgnoreCase))
               ?? map.Repos.FirstOrDefault(r => string.Equals(r.Name, "revamp-" + n, StringComparison.OrdinalIgnoreCase));
    }

    private static List<string>? FindAmbiguous(RepoMapFile? map, string query)
    {
        if (map is null) return null;
        var n = ShortName(query);
        foreach (var key in new[] { n, "revamp-" + n })
            if (map.Ambiguous.TryGetValue(key, out var paths)) return paths;
        return null;
    }

    // ── garantir / clonar ───────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// "Preciso do repositório <paramref name="query"/>": o do mapa (da pessoa ou gerenciado) ou um clone novo gerenciado.
    /// <paramref name="background"/>: começa o clone e volta na hora com <see cref="EnsureOutcome.Cloning"/>.
    /// </summary>
    public static async Task<EnsureResult> EnsureAsync(string query, IManagedReposApi? api, CancellationToken ct, bool background = false)
    {
        var (resolved, candidates, settings) = await ResolveAsync(query, api, ct);
        if (resolved is not null) return resolved;
        var key = ShortName(candidates![0]);
        Task<EnsureResult> task;
        lock (Running)
        {
            if (!Running.TryGetValue(key, out task!) || task.IsCompleted)
                Running[key] = task = Task.Run(() => CloneFirstAsync(candidates, settings!, CancellationToken.None));
        }
        if (background)
            return new EnsureResult(EnsureOutcome.Cloning, key, FolderFor(key), "clonando em segundo plano");
        return await task.WaitAsync(ct);
    }

    /// <summary>
    /// O que dá para responder sem clonar (mapa da pessoa, gerenciado pronto/adotado, ambíguo, fora das regras, clone em
    /// andamento); senão <c>Result = null</c> com os nomes a clonar.
    /// </summary>
    public static async Task<(EnsureResult? Result, List<string>? Candidates, ManagedReposSettings? Settings)> ResolveAsync(string query,
        IManagedReposApi? api, CancellationToken ct)
    {
        if (!IsValidName(query))
            return (new EnsureResult(EnsureOutcome.NotAllowed, null, null, $"nome de repositório inválido: {query}"), null, null);
        var map = RepoMap.Load();
        if (FindEntry(map, query) is { } entry)
        {
            if (!IsManaged(entry) && Directory.Exists(entry.Path))
                return (new EnsureResult(EnsureOutcome.Mapped, entry.Name, entry.Path, null), null, null);
            if (IsManaged(entry) && IsGitRepo(entry.Path))
                return (new EnsureResult(EnsureOutcome.Managed, entry.Name, entry.Path, null), null, null);
        }
        if (FindAmbiguous(map, query) is { Count: > 0 } paths)
            return (new EnsureResult(EnsureOutcome.Ambiguous, ShortName(query), null,
                $"mais de um clone de {ShortName(query)} nesta máquina — escolha em Meus executores → Repositórios (ou {RepoMap.Command} set {ShortName(query)} <pasta>)", paths), null, null);

        var settings = await SettingsAsync(api, ct);
        if (settings is null)
            return (new EnsureResult(EnsureOutcome.Failed, null, null, "sem a configuração de repositórios do PRMake (executor registrado? internet?)"), null, null);
        var candidates = Candidates(query, settings);
        if (candidates.Count == 0)
            return (new EnsureResult(EnsureOutcome.NotAllowed, ShortName(query), null,
                $"'{query}' não casa com as regras de repositório do PRMake (BranchStrategy) — o executor só clona os repositórios do fluxo"), null, settings);
        // Clone gerenciado que já está na pasta (o mapa foi refeito pela busca, por exemplo): adota sem clonar de novo.
        foreach (var c in candidates)
            if (IsGitRepo(FolderFor(c)) && !IsCloning(c))
            {
                AddToMap(ShortName(c), FolderFor(c), KindOf(ShortName(c), settings));
                return (new EnsureResult(EnsureOutcome.Managed, ShortName(c), FolderFor(c), null), null, settings);
            }
        if (candidates.FirstOrDefault(IsCloning) is { } cloning)
            return (new EnsureResult(EnsureOutcome.Cloning, ShortName(cloning), FolderFor(cloning), "clone em andamento"), null, settings);
        return (null, candidates, settings);
    }

    private static async Task<EnsureResult> CloneFirstAsync(List<string> candidates, ManagedReposSettings settings, CancellationToken ct)
    {
        EnsureResult? last = null;
        foreach (var c in candidates)
        {
            last = await CloneAsync(c, settings, ct);
            if (last.Outcome is EnsureOutcome.Managed or EnsureOutcome.Cloning) return last;
        }
        return last ?? new EnsureResult(EnsureOutcome.Failed, null, null, "nada a clonar");
    }

    /// <summary>
    /// Clona <paramref name="name"/> em <c>~/.prmake/repos/&lt;repo&gt;</c> (clone parcial numa pasta temporária, depois renomeia)
    /// com a trava do repositório (um clone por vez, em todos os processos) e põe no mapa como gerenciado.
    /// </summary>
    public static async Task<EnsureResult> CloneAsync(string name, ManagedReposSettings settings, CancellationToken ct)
    {
        var shortName = ShortName(name);
        var target = FolderFor(name);
        var url = RemoteUrl(name, settings);
        if (url is null)
            return Fail(shortName, "sem a organização do GitHub (Owner da integração do GitHub no PRMake) — não sei de onde clonar");
        using var gate = TryLock(shortName);
        if (gate is null)
            return new EnsureResult(EnsureOutcome.Cloning, shortName, target, "clone em andamento em outro processo");
        if (IsGitRepo(target))
        {
            AddToMap(shortName, target, KindOf(shortName, settings));
            return new EnsureResult(EnsureOutcome.Managed, shortName, target, null);
        }
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            return Fail(shortName, $"a pasta {target} já existe e não é um repositório git — apague ou mova e tente de novo");

        // Credencial: o git da pessoa como está; senão o helper do executor (gh da máquina ou integração do PRMake).
        var mode = await ProbeAccessAsync(url, ct);
        if (mode is null)
            return Fail(shortName, $"sem acesso a {url} (nem pelo git/gh desta máquina nem pelo GitHub conectado no PRMake) — o repositório existe e você tem acesso?");

        var temp = Path.Combine(Root, $".tmp-{shortName}-{Guid.NewGuid().ToString("N")[..8]}");
        Log.Info($"repositórios gerenciados: clonando {shortName} em {target} (clone parcial{(mode == CredentialMode.Helper ? ", credencial do executor" : "")})");
        var sw = Stopwatch.StartNew();
        var args = new List<string>(CredentialArgs(mode.Value)) { "clone", "--filter=blob:none", "--quiet", "--origin", "origin", url, temp };
        var (code, output) = await Git(args, Root, GitEnv(), CloneTimeout, ct);
        if (code != 0)
        {
            TryDelete(temp);
            return Fail(shortName, $"git clone falhou ({code}): {Last(output)}");
        }
        if (mode == CredentialMode.Helper)
        {
            // O clone parcial baixa os arquivos sob demanda (worktree, log -p): o helper fica só na config LOCAL deste clone.
            await Git(["config", "--local", "--add", "credential.helper", ""], temp, GitEnv(), TimeSpan.FromSeconds(20), ct);
            await Git(["config", "--local", "--add", "credential.helper", HelperCommand()], temp, GitEnv(), TimeSpan.FromSeconds(20), ct);
        }
        try
        {
            if (Directory.Exists(target)) Directory.Delete(target); // vazia (conferido acima)
            Directory.Move(temp, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            return Fail(shortName, $"não consegui mover o clone para {target}: {e.Message}");
        }
        TouchFetched(target);
        AddToMap(shortName, target, KindOf(shortName, settings));
        SetError(shortName, null);
        Log.Info($"repositórios gerenciados: {shortName} clonado em {sw.Elapsed.TotalSeconds:0} s");
        return new EnsureResult(EnsureOutcome.Managed, shortName, target, null);
    }

    private static EnsureResult Fail(string name, string message)
    {
        SetError(name, message);
        Log.Warn($"repositórios gerenciados: {name}: {message}");
        return new EnsureResult(EnsureOutcome.Failed, name, null, message);
    }

    // ── fetch ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>fetch</c> de um clone gerenciado (o da pessoa nunca é tocado) e avança a branch local se estiver limpa e só atrás
    /// (<c>merge --ff-only</c>). <paramref name="maxAge"/>: pula se o último fetch for mais novo.
    /// </summary>
    public static async Task<(bool Ok, string Message)> FetchAsync(RepoMapEntry entry, TimeSpan? maxAge, CancellationToken ct)
    {
        if (!IsManaged(entry)) return (false, "só os clones gerenciados são atualizados pelo executor");
        if (!IsGitRepo(entry.Path)) return (false, "a pasta do clone sumiu");
        if (maxAge is { } age && LastFetch(entry.Path, true) is { } at && DateTimeOffset.UtcNow - at < age) return (true, "em dia");
        using var gate = TryLock(entry.Name);
        if (gate is null) return (true, "clone/fetch em andamento");
        var (code, output) = await Git([.. CredentialArgs(CredentialMode.Plain), "fetch", "--prune", "--quiet", "origin"], entry.Path, GitEnv(), FetchTimeout, ct);
        if (code != 0)
            (code, output) = await Git([.. CredentialArgs(CredentialMode.Helper), "fetch", "--prune", "--quiet", "origin"], entry.Path, GitEnv(), FetchTimeout, ct);
        if (code != 0)
        {
            SetError(entry.Name, $"fetch falhou: {Last(output)}");
            return (false, $"fetch falhou ({code}): {Last(output)}");
        }
        TouchFetched(entry.Path);
        var (statusCode, status) = await Git(["status", "--porcelain", "--untracked-files=no"], entry.Path, GitEnv(), TimeSpan.FromSeconds(30), ct);
        if (statusCode == 0 && string.IsNullOrWhiteSpace(status))
            await Git(["merge", "--ff-only", "--quiet", "@{u}"], entry.Path, GitEnv(), TimeSpan.FromSeconds(60), ct);
        SetError(entry.Name, null);
        return (true, "atualizado");
    }

    /// <summary>Antes de um trabalho: fetch dos gerenciados com fetch mais velho que <paramref name="maxAge"/> (até 3 juntos, com prazo total).</summary>
    public static async Task FetchAllAsync(TimeSpan maxAge, TimeSpan budget, CancellationToken ct)
    {
        var managed = RepoMap.Load()?.Repos.Where(IsManaged).Where(r => IsGitRepo(r.Path)).ToList() ?? [];
        if (managed.Count == 0) return;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(budget);
        using var slots = new SemaphoreSlim(3);
        await Task.WhenAll(managed.Select(async r =>
        {
            try
            {
                await slots.WaitAsync(limit.Token);
                try
                {
                    var (ok, message) = await FetchAsync(r, maxAge, limit.Token);
                    if (!ok) Log.Warn($"repositórios gerenciados: {r.Name}: {message}");
                }
                finally
                {
                    slots.Release();
                }
            }
            catch (OperationCanceledException)
            {
                // prazo do trabalho: segue com o que já tem
            }
        }));
    }

    /// <summary>Clones adiantados (<c>ManagedRepositoriesPrefetch</c>): clona, um por vez, o que não está no mapa.</summary>
    public static async Task<int> PrefetchAsync(IManagedReposApi? api, CancellationToken ct)
    {
        var settings = await SettingsAsync(api, ct, fresh: true);
        if (settings is null || settings.Prefetch.Count == 0) return 0;
        var cloned = 0;
        foreach (var name in settings.Prefetch)
        {
            if (ct.IsCancellationRequested) break;
            var map = RepoMap.Load();
            if (FindEntry(map, name) is { } e && Directory.Exists(e.Path)) continue;
            if (FindAmbiguous(map, name) is { Count: > 0 }) continue;
            var result = await EnsureAsync(name, api, ct);
            if (result.Outcome == EnsureOutcome.Managed) cloned++;
        }
        return cloned;
    }

    // ── credencial ──────────────────────────────────────────────────────────────────────────────────────────────

    public enum CredentialMode { Plain, Helper }

    /// <summary>Plain = o git da pessoa como está; Helper = só naquele comando, o helper do executor no lugar dos dela.</summary>
    public static IReadOnlyList<string> CredentialArgs(CredentialMode mode) =>
        mode == CredentialMode.Plain ? [] : ["-c", "credential.helper=", "-c", "credential.helper=" + HelperCommand()];

    /// <summary><c>!'…/prmake-agent' git-credential</c> — o git roda pelo sh dele (no Windows, o do Git for Windows).</summary>
    public static string HelperCommand()
    {
        if (HelperCommandOverride is { Length: > 0 } custom) return custom;
        var bin = Paths.Bin.Replace('\\', '/').Replace("'", "'\\''");
        return $"!'{bin}' git-credential";
    }

    /// <summary>Qual credencial alcança a URL: <c>ls-remote</c> com o git da pessoa e, se não der, com o helper do executor.</summary>
    public static async Task<CredentialMode?> ProbeAccessAsync(string url, CancellationToken ct)
    {
        foreach (var mode in new[] { CredentialMode.Plain, CredentialMode.Helper })
        {
            var (code, _) = await Git([.. CredentialArgs(mode), "ls-remote", "--heads", url], null, GitEnv(), TimeSpan.FromSeconds(60), ct);
            if (code == 0) return mode;
        }
        return null;
    }

    /// <summary>Nenhum git pode parar pedindo senha (sem terminal) nem abrir janela do Git Credential Manager.</summary>
    public static Dictionary<string, string> GitEnv() => new()
    {
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GCM_INTERACTIVE"] = "never",
        ["GIT_ASKPASS"] = "",
        ["SSH_ASKPASS"] = "",
        ["LC_ALL"] = "C"
    };

    // ── mapa ────────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly object MapGate = new();

    /// <summary>
    /// Põe o clone gerenciado no mapa (<c>source: "managed"</c>) — nunca por cima de um clone da pessoa que exista nem de um
    /// repositório ambíguo; tira dos "sem clone" os padrões que passam a ter repositório. Gravação atômica.
    /// </summary>
    public static bool AddToMap(string name, string path, string? kind)
    {
        lock (MapGate)
        {
            JsonObject root;
            try
            {
                root = File.Exists(RepoMap.FilePath) && JsonNode.Parse(File.ReadAllText(RepoMap.FilePath)) is JsonObject o
                       && o["version"]?.GetValueKind() == JsonValueKind.Number && o["version"]!.GetValue<int>() == 1
                    ? o
                    : NewMap();
            }
            catch (Exception e) when (e is JsonException or IOException or InvalidOperationException or FormatException)
            {
                root = NewMap();
            }
            if (root["repos"] is not JsonObject repos) root["repos"] = repos = new JsonObject();
            var existing = repos.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase));
            if (existing.Value is JsonObject cur)
            {
                var src = cur["source"]?.GetValueKind() == JsonValueKind.String ? cur["source"]!.GetValue<string>() : null;
                var curPath = cur["path"]?.GetValueKind() == JsonValueKind.String ? cur["path"]!.GetValue<string>() : null;
                if (!string.Equals(src, Source, StringComparison.OrdinalIgnoreCase) && curPath is not null && Directory.Exists(curPath))
                    return false; // o clone da pessoa manda
                repos.Remove(existing.Key);
            }
            if (root["ambiguous"] is JsonObject amb && amb.Any(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)))
                return false;
            var entry = new JsonObject { ["path"] = NormPath(path) };
            if (!string.IsNullOrEmpty(kind)) entry["kind"] = kind;
            entry["source"] = Source;
            entry["confirmed"] = true;
            repos[name] = entry;
            if (root["missing"] is JsonArray missing)
            {
                var keep = missing.Where(m => m?.GetValueKind() == JsonValueKind.String)
                    .Select(m => m!.GetValue<string>())
                    .Where(p => !repos.Any(r => GlobMatch(p, r.Key)))
                    .Select(p => (JsonNode?)JsonValue.Create(p)).ToArray();
                root["missing"] = new JsonArray(keep);
            }
            Directory.CreateDirectory(Paths.PrmakeHome);
            var tmp = RepoMap.FilePath + $".tmp.{Environment.ProcessId}";
            using (var stream = File.Create(tmp))
            using (var w = new Utf8JsonWriter(stream, WriterOptions))
                root.WriteTo(w);
            File.Move(tmp, RepoMap.FilePath, overwrite: true);
            return true;
        }
    }

    private static JsonObject NewMap() => new()
    {
        ["version"] = 1, ["repos"] = new JsonObject(), ["ambiguous"] = new JsonObject(), ["missing"] = new JsonArray()
    };

    /// <summary>Como as skills gravam: barras normais (no Windows C:/...), sem barra no fim.</summary>
    public static string NormPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Replace('\\', '/');

    // ── utilidades ──────────────────────────────────────────────────────────────────────────────────────────────

    private static FileStream? TryLock(string name)
    {
        Directory.CreateDirectory(LocksDir);
        try
        {
            return new FileStream(Path.Combine(LocksDir, ShortName(name).ToLowerInvariant() + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void TouchFetched(string repo)
    {
        try
        {
            if (GitDir(repo) is { } gitDir) File.WriteAllText(Path.Combine(gitDir, FetchMarker), DateTimeOffset.UtcNow.ToString("O"));
        }
        catch (IOException)
        {
        }
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string Last(string output)
    {
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? "";
        return line.Length > 240 ? line[..240] : line;
    }

    private static Task<(int Code, string Output)> DefaultGit(IReadOnlyList<string> args, string? cwd, IReadOnlyDictionary<string, string> env,
        TimeSpan timeout, CancellationToken ct) =>
        Shell.RunAsync(Shell.Which("git") ?? "git", args, cwd, timeout, ct, env);
}

/// <summary>
/// 0110: <c>prmake-agent git-credential get</c> — credential helper do git usado SÓ naquele comando pelos repositórios
/// gerenciados (ou na config local do clone gerenciado). Entrega o token do <c>gh</c> desta máquina; sem ele, o do GitHub
/// conectado no PRMake (credencial do executor → <c>ExecutionWorker/git-credential</c>). Responde só ao host do GitHub
/// configurado e só por HTTPS; <c>store</c>/<c>erase</c> não fazem nada (nada é gravado). O token nunca vai para log.
/// </summary>
public static class GitCredentialHelper
{
    public delegate Task<string?> TokenSource(string host, CancellationToken ct);

    public static async Task<int> RunAsync(string action, TextReader input, TextWriter output, TokenSource gh, TokenSource prmake,
        IEnumerable<string> allowedHosts, CancellationToken ct)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? line;
        while ((line = await input.ReadLineAsync(ct)) is not null && line.Length > 0)
        {
            var eq = line.IndexOf('=');
            if (eq > 0) fields[line[..eq]] = line[(eq + 1)..];
        }
        if (!string.Equals(action, "get", StringComparison.OrdinalIgnoreCase)) return 0;
        if (!fields.TryGetValue("protocol", out var protocol) || !string.Equals(protocol, "https", StringComparison.OrdinalIgnoreCase)) return 0;
        if (!fields.TryGetValue("host", out var host) || !allowedHosts.Any(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase))) return 0;
        var token = await gh(host, ct) ?? await prmake(host, ct);
        if (string.IsNullOrEmpty(token)) return 0;
        await output.WriteAsync($"username=x-access-token\npassword={token}\n");
        await output.FlushAsync(ct);
        return 0;
    }

    /// <summary>Host do GitHub dos repositórios gerenciados (<c>github.com</c> ou o Enterprise configurado).</summary>
    public static List<string> AllowedHosts(ManagedReposSettings? settings)
    {
        var hosts = new List<string> { "github.com" };
        if (settings?.Host is { Length: > 0 } h && Uri.TryCreate(h, UriKind.Absolute, out var uri) && !hosts.Contains(uri.Authority, StringComparer.OrdinalIgnoreCase))
            hosts.Add(uri.Authority);
        return hosts;
    }

    /// <summary>Token do gh desta máquina para o host (null = gh ausente ou deslogado).</summary>
    public static async Task<string?> GhTokenAsync(string host, CancellationToken ct)
    {
        if (GitHubLocal.FindGh() is not { } gh) return null;
        var (code, output) = await Shell.RunAsync(gh, ["auth", "token", "--hostname", host], timeout: TimeSpan.FromSeconds(10), ct: ct,
            env: new Dictionary<string, string> { ["GH_PROMPT_DISABLED"] = "1", ["NO_COLOR"] = "1" });
        return code == 0 ? GitHubLocal.ExtractToken(output) : null;
    }
}
