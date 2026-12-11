using System.Diagnostics;
using System.Text.Json;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0110: comandos do executor para as skills e o instalador.
/// <list type="bullet">
/// <item><c>repos ensure &lt;repo&gt; [--wait N]</c> — pasta do repositório (stdout): o do mapa ou um clone gerenciado novo
/// (em segundo plano, esperando até N s). Saída: 0 pasta · 2 fora das regras/falhou · 3 mais de um clone · 4 clonando.
/// Usado pelo <c>prmake-skills.sh repos path</c> quando o repositório não está no mapa.</item>
/// <item><c>repos clone &lt;repo&gt;</c> (espera terminar), <c>repos fetch [repo]</c>, <c>repos prefetch</c>, <c>repos list</c>.</item>
/// <item><c>git-credential get</c> — credential helper só dos repositórios gerenciados (ver <see cref="GitCredentialHelper"/>).</item>
/// <item><c>github status</c> / <c>github connect</c> — o instalador oferece conectar o GitHub do PRMake pelo gh desta máquina
/// (caminho B da 0108: o token vai do executor direto para a API, nunca pelo terminal).</item>
/// </list>
/// </summary>
public static class ReposCli
{
    public static async Task<int> ReposAsync(string[] args)
    {
        var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "list";
        var name = args.Length > 2 && !args[2].StartsWith("--", StringComparison.Ordinal) ? args[2] : null;
        using var client = Client();
        switch (sub)
        {
            case "ensure":
            {
                if (name is null) return Usage();
                var wait = int.TryParse(Option(args, "--wait"), out var w) ? Math.Clamp(w, 0, 600) : 90;
                return await EnsureAsync(name, client, TimeSpan.FromSeconds(wait));
            }
            case "clone":
            {
                if (name is null) return Usage();
                var result = await ManagedRepos.EnsureAsync(name, client, CancellationToken.None);
                return Print(result);
            }
            case "fetch":
            {
                var map = RepoMap.Load();
                var entries = (map?.Repos ?? []).Where(ManagedRepos.IsManaged)
                    .Where(r => name is null || string.Equals(r.Name, ManagedRepos.ShortName(name), StringComparison.OrdinalIgnoreCase)).ToList();
                if (entries.Count == 0)
                {
                    Console.Error.WriteLine(name is null ? "nenhum repositório gerenciado nesta máquina" : $"{name} não é um repositório gerenciado");
                    return name is null ? 0 : 2;
                }
                var failed = 0;
                foreach (var e in entries)
                {
                    var (ok, message) = await ManagedRepos.FetchAsync(e, null, CancellationToken.None);
                    Console.WriteLine($"{e.Name}: {message}");
                    if (!ok) failed++;
                }
                return failed == 0 ? 0 : 1;
            }
            case "prefetch":
            {
                var cloned = await ManagedRepos.PrefetchAsync(client, CancellationToken.None);
                Console.WriteLine($"{cloned} repositório(s) clonado(s) adiantado");
                return 0;
            }
            case "list":
            {
                var map = RepoMap.Load();
                if (map is null)
                {
                    Console.WriteLine($"sem mapa ({RepoMap.FilePath}) — rode: {RepoMap.Command} scan");
                    return 0;
                }
                foreach (var r in map.Repos.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var managed = ManagedRepos.IsManaged(r);
                    var fetched = ManagedRepos.LastFetch(r.Path, managed);
                    Console.WriteLine($"{r.Name,-28} {(managed ? "gerenciado" : "meu clone"),-11} {r.Path}" +
                                      (fetched is { } f ? $"  (fetch {f.ToLocalTime():dd/MM HH:mm})" : ""));
                }
                foreach (var (n, paths) in map.Ambiguous) Console.WriteLine($"{n,-28} AMBÍGUO     {string.Join(" | ", paths)}");
                return 0;
            }
            default:
                return Usage();
        }
    }

    /// <summary>Do mapa na hora; senão começa o clone num processo à parte (sobrevive ao fim deste) e espera até <paramref name="wait"/>.</summary>
    public static async Task<int> EnsureAsync(string name, IManagedReposApi? api, TimeSpan wait)
    {
        var (resolved, _, _) = await ManagedRepos.ResolveAsync(name, api, CancellationToken.None);
        if (resolved is null && !ConfigStore.Load().ManagedRepos)
        {
            Console.Error.WriteLine($"ERRO: {name} não está no mapa desta máquina e os repositórios gerenciados estão desligados (managedRepos=false em {Paths.Config})");
            return 2;
        }
        if (resolved is not null && resolved.Outcome != EnsureOutcome.Cloning) return Print(resolved);
        if (resolved is null)
        {
            Console.Error.WriteLine($"PRMake: {name} não está nesta máquina — o executor está clonando em {ManagedRepos.Root} (clone parcial)…");
            ManagedRepos.ClearError(name);
            SpawnDetached(["repos", "clone", name]);
        }
        var until = DateTimeOffset.UtcNow + wait;
        var startedAt = DateTimeOffset.UtcNow;
        while (DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            if (ManagedRepos.FindEntry(RepoMap.Load(), name) is { } e && Directory.Exists(e.Path) && !ManagedRepos.IsCloning(e.Name))
                return Print(new EnsureResult(ManagedRepos.IsManaged(e) ? EnsureOutcome.Managed : EnsureOutcome.Mapped, e.Name, e.Path, null));
            // O clone em segundo plano terminou com erro (gravado por ele).
            if (DateTimeOffset.UtcNow - startedAt > TimeSpan.FromSeconds(3) && !ManagedRepos.CandidatesCloning(name)
                && (ManagedRepos.LastError(name) ?? ManagedRepos.LastError("revamp-" + ManagedRepos.ShortName(name))) is { } error)
                return Print(new EnsureResult(EnsureOutcome.Failed, ManagedRepos.ShortName(name), null, error));
        }
        Console.Error.WriteLine($"PRMake: o clone de {name} continua em segundo plano ({ManagedRepos.Root}) — tente de novo em alguns minutos.");
        return 4;
    }

    private static int Print(EnsureResult r)
    {
        switch (r.Outcome)
        {
            case EnsureOutcome.Mapped or EnsureOutcome.Managed:
                Console.WriteLine(ManagedRepos.NormPath(r.Path!));
                return 0;
            case EnsureOutcome.Ambiguous:
                Console.Error.WriteLine($"ERRO: {r.Message}");
                foreach (var c in r.Candidates ?? []) Console.Error.WriteLine($"  {c}");
                return 3;
            case EnsureOutcome.Cloning:
                Console.Error.WriteLine($"PRMake: {r.Message} ({r.Path}) — tente de novo em alguns minutos.");
                return 4;
            default:
                Console.Error.WriteLine($"ERRO: {r.Message}");
                return 2;
        }
    }

    /// <summary>
    /// Processo à parte para o clone: no macOS/Linux num grupo de processos próprio (<c>set -m</c>), para o fim (ou o tempo
    /// esgotado) de quem pediu — a sessão do Claude — não matar o clone no meio.
    /// </summary>
    public static void SpawnDetached(string[] args)
    {
        var self = Environment.ProcessPath ?? Paths.Bin;
        try
        {
            ProcessStartInfo psi;
            if (Paths.IsWindows)
            {
                psi = new ProcessStartInfo(self) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in args) psi.ArgumentList.Add(a);
            }
            else
            {
                psi = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("set -m; nohup \"$0\" \"$@\" >/dev/null 2>&1 </dev/null &");
                psi.ArgumentList.Add(self);
                foreach (var a in args) psi.ArgumentList.Add(a);
            }
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"não consegui começar o clone em segundo plano: {e.Message}");
        }
    }

    // ── credential helper ───────────────────────────────────────────────────────────────────────────────────────

    public static async Task<int> GitCredentialAsync(string[] args)
    {
        Log.Console = false; // o stdout é do git; nada de log no meio
        var action = args.Length > 1 ? args[1] : "get";
        var settings = await ManagedRepos.SettingsAsync(null, CancellationToken.None);
        return await GitCredentialHelper.RunAsync(action, Console.In, Console.Out, GitCredentialHelper.GhTokenAsync, PrmakeTokenAsync,
            GitCredentialHelper.AllowedHosts(settings), CancellationToken.None);
    }

    private static async Task<string?> PrmakeTokenAsync(string host, CancellationToken ct)
    {
        try
        {
            var config = ConfigStore.Load();
            if (config.Token is null) return null;
            using var client = new PrmakeClient(ConfigStore.ResolveApiBase(config), config.Token);
            return (await client.GitCredentialAsync(ct))?.Token;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ── GitHub pelo gh desta máquina (instalador) ───────────────────────────────────────────────────────────────

    /// <summary><c>github status</c>: linhas <c>chave=valor</c> (installed, loggedIn, login) — sem token.</summary>
    public static async Task<int> GitHubAsync(string[] args)
    {
        var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
        var config = ConfigStore.Load();
        if (config.Token is null)
        {
            Console.Error.WriteLine("ERRO: registre a máquina antes (prmake-agent register)");
            return 2;
        }
        using var client = new PrmakeClient(ConfigStore.ResolveApiBase(config), config.Token);
        var gh = new GitHubLocal(client);
        var status = await CallAsync(gh, "GET", "status", "");
        var installed = Bool(status.Json, "installed");
        var loggedIn = Bool(status.Json, "loggedIn");
        var login = Str(status.Json, "login");
        if (sub == "status")
        {
            Console.WriteLine($"installed={(installed ? 1 : 0)}");
            Console.WriteLine($"loggedIn={(loggedIn ? 1 : 0)}");
            Console.WriteLine($"login={login}");
            return 0;
        }
        if (sub != "connect") return Usage();
        if (!installed)
        {
            Console.Error.WriteLine("GitHub CLI (gh) não instalado nesta máquina — conecte em PRMake → Minhas integrações → GitHub.");
            return 3;
        }
        // 0130: o instalador ainda passa a api-key (PRMAKE_TOKEN); depois, a chave curta do executor.
        var userToken = await UserTokens.ResolveAsync(config, CancellationToken.None);
        if (userToken is null)
        {
            Console.Error.WriteLine("ERRO: chave do PRMake não encontrada nesta máquina");
            return 2;
        }
        // Token local de quem está instalando (a api-key da pessoa) — a API confere que é o dono deste executor (78723).
        string localToken;
        using (var userClient = new PrmakeClient(ConfigStore.ResolveApiBase(config), userToken))
            localToken = (await userClient.IssueLocalTokenAsync(gh.Purpose, CancellationToken.None)).Token;

        if (!loggedIn)
        {
            var start = await CallAsync(gh, "POST", "login", localToken);
            var code = Str(start.Json, "code");
            var url = Str(start.Json, "url") ?? "https://github.com/login/device";
            if (code is null)
            {
                Console.Error.WriteLine($"não consegui começar o login do gh: {Str(start.Json, "error") ?? "sem código"}");
                return 1;
            }
            Console.WriteLine($"   Abra {url} e digite o código: {code}");
            OpenBrowser(url);
            var until = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(15);
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                var state = await CallAsync(gh, "GET", "login", localToken);
                var s = Str(state.Json, "state");
                if (s == "done") break;
                if (s == "failed" || DateTimeOffset.UtcNow > until)
                {
                    Console.Error.WriteLine($"o login do gh não terminou: {Str(state.Json, "error") ?? "tempo esgotado"}");
                    return 1;
                }
            }
        }
        var use = await CallAsync(gh, "POST", "use", localToken);
        if (use.Status >= 400)
        {
            Console.Error.WriteLine($"o PRMake recusou: {Str(use.Json, "error") ?? use.Status.ToString()}");
            return 1;
        }
        var account = Str(use.Json, "login");
        Console.WriteLine($"   GitHub conectado no PRMake{(account is null ? "" : $" como @{account}")} (gh desta máquina).");
        if (Str(use.Json, "accessMessage") is { } message && Str(use.Json, "access") is { } access && access != "ok")
            Console.WriteLine($"   Atenção: {message}");
        return 0;
    }

    private static async Task<(int Status, JsonElement Json)> CallAsync(GitHubLocal gh, string method, string action, string token)
    {
        var r = await gh.HandleAsync(new LocalRequest(method, action, "", "", token), CancellationToken.None);
        using var doc = JsonDocument.Parse(r.Body);
        return (r.Status, doc.RootElement.Clone());
    }

    private static void OpenBrowser(string url)
    {
        try
        {
            if (Paths.IsMac) Process.Start("open", url)?.Dispose();
            else if (Paths.IsWindows) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            else if (Shell.Which("xdg-open") is { } xdg) Process.Start(xdg, url)?.Dispose();
        }
        catch
        {
            // o link está na tela
        }
    }

    // ── utilidades ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Credencial do executor (registrado) ou a api-key da pessoa — a configuração de repositórios não tem segredo.</summary>
    private static PrmakeClient? Client()
    {
        var config = ConfigStore.Load();
        var token = config.Token ?? ConfigStore.UserToken();
        return token is null ? null : new PrmakeClient(ConfigStore.ResolveApiBase(config), token);
    }

    private static string? Option(string[] args, string name) =>
        Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Usage()
    {
        Console.Error.WriteLine("uso: prmake-agent repos [list | ensure <repo> [--wait N] | clone <repo> | fetch [repo] | prefetch] · github [status | connect] · git-credential get");
        return 1;
    }
}
