using System.Net;
using System.Xml.Linq;

namespace Cime.ExecutionAgent;

/// <summary>
/// Checagens da máquina (0039): o que faltar aparece em "Meus executores" ANTES de uma análise precisar (mesmo cuidado
/// da 0037 com falta de permissão).
/// </summary>
public static class Doctor
{
    public const string McpPendingMessage = "Falta autorizar o Claude Code desta máquina no PRMake (botão Autorizar na tela)";

    /// <summary>0131: situação do MCP do PRMake para o doctor.</summary>
    public static (bool Ok, string Message) McpDoctor(ClaudeMcp.State state) => state switch
    {
        { Mode: ClaudeMcp.ModeOAuth, Connected: true } => (true, "Claude Code autorizado no PRMake"),
        { Mode: ClaudeMcp.ModeOAuth } => (false, McpPendingMessage),
        { Mode: ClaudeMcp.ModeHeader, Connected: true } => (false, McpPendingMessage),
        { Mode: ClaudeMcp.ModeHeader } => (false, "O PRMake não respondeu ao Claude Code desta máquina — " + McpPendingMessage.ToLowerInvariant()),
        _ => (false, "PRMake não cadastrado no Claude Code desta máquina — " + McpPendingMessage.ToLowerInvariant())
    };

    public static async Task<List<DoctorCheck>> RunChecksAsync(AgentConfig config, PrmakeClient? client, CancellationToken ct)
    {
        var checks = new List<DoctorCheck>();
        void Add(string name, bool ok, string? message, bool warning = false) =>
            checks.Add(new DoctorCheck { Name = name, Ok = ok, Message = message, Severity = warning ? "warning" : "error" });

        var claude = ClaudeLocator.Find(config);
        var version = claude is null ? null : await ClaudeLocator.VersionAsync(config);
        // 0134: mensagens com o código da correção ("[fix:…]") — a tela troca pelo botão (os NOMES das checagens não mudam).
        Add("Claude Code", version is not null, version ?? FixCodes.Tag(FixCodes.ClaudeMissing, claude is null
            ? "não instalado nesta máquina — o PRMake instala pelo botão Instalar o Claude Code"
            : $"não respondeu ({claude}) — o PRMake reinstala pelo botão Instalar o Claude Code"));

        if (claude is not null)
        {
            var psi = ClaudeLocator.StartInfo(claude, ["auth", "status"]);
            var (code, output) = await Shell.RunAsync(psi.FileName, psi.ArgumentList, timeout: TimeSpan.FromSeconds(20), ct: ct);
            var loggedOut = output.Contains("not logged", StringComparison.OrdinalIgnoreCase) || output.Contains("no auth", StringComparison.OrdinalIgnoreCase);
            Add("Login do Claude Code", code == 0 && !loggedOut, code == 0 && !loggedOut ? "ok"
                : FixCodes.Tag(FixCodes.ClaudeLogin, "entre com a sua conta do Claude pelo botão Entrar no Claude"), warning: code != 0 && !loggedOut);

            // 0131: ok só autorizado pelo navegador (sem chave em arquivo); com a chave da máquina ou sem cadastro, aviso.
            var mcp = await ClaudeMcp.ReadAsync(ClaudeMcp.DefaultRunner(config), ct);
            var (mcpOk, mcpMessage) = McpDoctor(mcp);
            Add("MCP do PRMake", mcpOk, mcpOk ? mcpMessage : FixCodes.Tag(FixCodes.McpAuth, mcpMessage), warning: true);
        }

        var skill = Path.Combine(Paths.ClaudeHome, "skills", "analisar-bug", "SKILL.md");
        Add("Skills do PRMake", File.Exists(skill), File.Exists(skill) ? $"analisar-bug {Runner.SkillsVersion() ?? "?"}"
            : FixCodes.Tag(FixCodes.SkillsMissing, "não instaladas — o PRMake instala pelo botão Reinstalar as skills"));

        // 0130: a chave das skills vem do executor (curta, com validade); o arquivo antigo só vale enquanto existir.
        // O nome da checagem continua "api-key do usuário" (a tela procura por ele).
        HttpStatusCode? keyStatus = null;
        var fromExecutor = false;
        if (client is not null)
        {
            try
            {
                if (await UserTokens.GetAsync(config, ct, client) is { } shortKey)
                {
                    using var keyClient = new PrmakeClient(ConfigStore.ResolveApiBase(config), shortKey.Token);
                    keyStatus = await SafeProbe(keyClient, "Skills/config", ct);
                    fromExecutor = keyStatus == HttpStatusCode.OK;
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // servidor sem a 0130 ou fora do ar: tenta o arquivo
            }
        }
        if (keyStatus != HttpStatusCode.OK && ConfigStore.UserToken() is { } userToken)
        {
            using var userClient = new PrmakeClient(ConfigStore.ResolveApiBase(config), userToken);
            keyStatus = await SafeProbe(userClient, "Skills/config", ct);
        }
        Add("api-key do usuário", keyStatus == HttpStatusCode.OK,
            keyStatus == HttpStatusCode.OK
                ? fromExecutor ? "ok — as skills pedem uma chave curta ao executor" : "válida"
                : keyStatus is null
                    ? "esta máquina não tem chave do PRMake — refaça a instalação pela tela Skills"
                    : $"recusada pelo PRMake ({(int)keyStatus}) — refaça a instalação pela tela Skills");

        if (client is not null)
        {
            var status = await SafeProbe(client, "ExecutionWorker/me", ct);
            Add("Credencial do executor", status == HttpStatusCode.OK, status == HttpStatusCode.OK ? "válida" : $"recusada ({(int?)status}) — rode: prmake-agent register");
        }

        var workspace = ConfigStore.ResolveWorkspace(config);
        Add("Workspace", Directory.Exists(workspace), workspace);
        // 0048: os repositórios vêm do mapa da máquina (prmake-skills.sh repos), não de caminho fixo.
        var (mapOk, mapMessage) = RepoMap.DoctorLine(RepoMap.Load());
        Add("Mapa de repositórios", mapOk, mapOk ? mapMessage : FixCodes.Tag(FixCodes.ReposMissing, mapMessage), warning: true);
        foreach (var (name, value) in new[] { ("EDV_SOLVACE_DIR", Environment.GetEnvironmentVariable("EDV_SOLVACE_DIR")), ("REVAMP_DIR", Environment.GetEnvironmentVariable("REVAMP_DIR")) })
            if (value is { Length: > 0 } && !Directory.Exists(value))
                Add(name, false, $"a variável aponta para uma pasta que não existe: {value}", warning: true);

        // 0110: gh — caminho B do GitHub (0108) e credencial dos repositórios gerenciados quando o git da pessoa não alcança.
        // Só informa quando há gh: sem ele nada falta (o GitHub conecta pela tela) — não vira "problema" no diagnóstico de ninguém.
        if (GitHubLocal.FindGh() is { } gh)
            Add("GitHub CLI (gh)", true, gh, warning: true);

        foreach (var tool in new[] { "git", "bash", "jq", "python3" })
        {
            var found = Shell.Which(tool) ?? (tool == "python3" && Paths.IsWindows ? Shell.Which("py") : null);
            Add($"Ferramenta {tool}", found is not null, found ?? "não encontrada no PATH");
        }

        // 0100: aba AWS da Bancada — a coleta das esteiras usa a CLI da AWS desta máquina (só leitura).
        var aws = Shell.Which("aws");
        Add("CLI da AWS (aba AWS)", aws is not null, aws ?? FixCodes.Tag(FixCodes.AwsCliMissing,
            "não instalada — sem ela a aba AWS não coleta nesta máquina; o PRMake instala pelo botão Instalar a CLI da AWS"), warning: true);
        if (!File.Exists(AwsDeployRunner.Script))
            Add("Skill aws-deploy", false, "não instalada — rode: bash ~/.claude/skills/.prmake/prmake-skills.sh update aws-deploy", warning: true);

        if (await CodeArtifactCheckAsync(ct) is { } codeArtifact)
            checks.Add(codeArtifact);

        // Banco: o mesmo teste da skill no início da análise (VPN + credencial), sem consulta.
        var sql = Path.Combine(Paths.ClaudeHome, "skills", "analisar-bug", "scripts", "sql-query.sh");
        var creds = Path.Combine(Paths.ClaudeHome, "sqlserver-credentials.json");
        if (!File.Exists(creds))
            Add("Acesso aos bancos (SQL Server)", false, $"sem credenciais em {creds} — cadastre em PRMake → Meus acessos (ou no terminal: prmake-skills.sh db-credentials); análises que precisam do banco vão parar pedindo acesso", warning: true);
        else if (File.Exists(sql) && Shell.Bash() is { } bash)
        {
            foreach (var alias in new[] { "prod", "prod3", "prod4" })
            {
                var (code, output) = await Shell.RunAsync(bash, [sql, "--host", alias, "-d", "master", "--ping"], timeout: TimeSpan.FromSeconds(30), ct: ct);
                Add($"Banco {alias}", code == 0, code == 0 ? "acessível" : $"sem acesso (VPN/credencial?): {Last(output)}", warning: true);
            }
        }
        return checks;
    }

    private const string CodeArtifactProviderInstall =
        "dotnet tool install -g AWS.CodeArtifact.NuGet.CredentialProvider && dotnet codeartifact-creds install";

    /// <summary>
    /// Token do CodeArtifact no NuGet.Config dura 12 h e o <c>aws codeartifact login</c> só renova a fonte que ele
    /// criou — vencido, o restore do revamp cai em 401 (card 75648). O credential provider renova sozinho. Máquina sem
    /// CodeArtifact (nem fonte, nem credencial, nem provider) → sem checagem.
    /// </summary>
    private static async Task<DoctorCheck?> CodeArtifactCheckAsync(CancellationToken ct)
    {
        var config = Path.Combine(Paths.IsWindows ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) : Path.Combine(Paths.Home, ".nuget"),
            "NuGet", "NuGet.Config");
        var provider = Directory.Exists(Path.Combine(Paths.Home, ".nuget", "plugins", "netcore", "AWS.CodeArtifact.NuGetCredentialProvider"));
        string? url = null;
        var credentials = new List<(string Source, string Password)>();
        if (File.Exists(config))
        {
            try
            {
                var xml = XDocument.Load(config);
                url = xml.Descendants("packageSources").Elements("add").Select(e => (string?)e.Attribute("value"))
                    .FirstOrDefault(v => v?.Contains(".codeartifact.", StringComparison.OrdinalIgnoreCase) == true);
                foreach (var source in xml.Descendants("packageSourceCredentials").Elements())
                {
                    string? Value(string key) => (string?)source.Elements("add").FirstOrDefault(a => (string?)a.Attribute("key") == key)?.Attribute("value");
                    if (Value("Username") == "aws" && Value("ClearTextPassword") is { Length: > 0 } password)
                        credentials.Add((System.Xml.XmlConvert.DecodeName(source.Name.LocalName), password));
                }
            }
            catch (Exception e)
            {
                return Check(false, $"não consegui ler {config}: {e.Message}");
            }
        }
        if (url is null && credentials.Count == 0 && !provider) return null;

        var expired = new List<string>();
        if (url is not null)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            foreach (var (source, password) in credentials)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("aws:" + password)));
                try
                {
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) expired.Add(source);
                }
                catch
                {
                    // sem rede agora: não acusa token vencido
                }
            }
        }

        if (expired.Count > 0)
            return Check(false, $"token vencido em {string.Join(", ", expired)} no {config} (restore do revamp falha) — " +
                (provider ? "apague essas credenciais: o credential provider instalado renova sozinho"
                          : $"instale o credential provider ({CodeArtifactProviderInstall}) e apague as credenciais, ou rode aws codeartifact login"));
        if (provider)
            return Check(true, credentials.Count == 0 ? "credential provider instalado (renova o token sozinho)"
                : "credential provider instalado — apague as credenciais fixas do NuGet.Config, elas vencem em 12 h e têm prioridade");
        if (credentials.Count > 0)
            return Check(true, $"token válido, mas vence em 12 h — instale o credential provider: {CodeArtifactProviderInstall}");
        return Check(false, $"fonte do CodeArtifact sem credencial — instale o credential provider: {CodeArtifactProviderInstall}");

        static DoctorCheck Check(bool ok, string message) =>
            new() { Name = "NuGet CodeArtifact", Ok = ok, Message = message, Severity = "warning" };
    }

    private static async Task<HttpStatusCode?> SafeProbe(PrmakeClient client, string path, CancellationToken ct)
    {
        try
        {
            return await client.ProbeAsync(path, ct);
        }
        catch
        {
            return null;
        }
    }

    private static string Last(string output)
    {
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? "";
        return line.Length > 200 ? line[..200] : line;
    }
}

/// <summary>
/// Worktrees por card (0039): a skill cria em <c>&lt;pasta-do-repo&gt;/../.prmake-wt/&lt;card&gt;/&lt;repo&gt;</c> para dois
/// cards nunca dividirem o mesmo checkout. Plano terminado há mais de N dias (ou card sem plano) → remove.
/// </summary>
public static class Worktrees
{
    /// <summary>Pastas <c>.prmake-wt</c> do workspace e ao lado dos repositórios do mapa.</summary>
    private static List<string> Roots(AgentConfig config)
    {
        var workspace = ConfigStore.ResolveWorkspace(config);
        var roots = new List<string>();
        try
        {
            roots.AddRange(Directory.EnumerateDirectories(workspace, ".prmake-wt", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }));
        }
        catch
        {
            // workspace sumiu — ainda olha ao lado dos repositórios do mapa
        }
        // 0048: o worktree fica em <pasta-do-repo>/../.prmake-wt — repositórios do mapa fora do workspace também.
        foreach (var repo in RepoMap.Folders(RepoMap.Load()))
            if (Path.GetDirectoryName(repo) is { } parent && Path.Combine(parent, ".prmake-wt") is var wtRoot && Directory.Exists(wtRoot))
                roots.Add(wtRoot);
        return roots.Select(Path.GetFullPath).Distinct(Paths.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Worktrees de uma pasta do card: as diretas e (0085) as dos itens de trabalho (<c>item-&lt;n&gt;/&lt;repo&gt;</c>).
    /// </summary>
    private static IEnumerable<string> WorktreesUnder(string cardDir)
    {
        foreach (var dir in Directory.EnumerateDirectories(cardDir))
        {
            if (Path.GetFileName(dir).StartsWith("item-", StringComparison.Ordinal) && !File.Exists(Path.Combine(dir, ".git")) && !Directory.Exists(Path.Combine(dir, ".git")))
            {
                foreach (var nested in Directory.EnumerateDirectories(dir)) yield return nested;
                continue;
            }
            yield return dir;
        }
    }

    private static async Task RemoveAsync(string wt, CancellationToken ct)
    {
        var (code, common) = await Shell.RunAsync("git", ["-C", wt, "rev-parse", "--path-format=absolute", "--git-common-dir"], ct: ct);
        if (code == 0)
            await Shell.RunAsync("git", ["--git-dir", common.Trim(), "worktree", "remove", "--force", wt], ct: ct);
        if (Directory.Exists(wt))
        {
            try { Directory.Delete(wt, recursive: true); } catch { /* fica para a próxima */ }
        }
        if (code == 0)
            await Shell.RunAsync("git", ["--git-dir", common.Trim(), "worktree", "prune"], ct: ct);
    }

    private static void DeleteIfEmpty(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch
        {
            // fica para a próxima
        }
    }

    /// <summary>
    /// 0085: fim de um pedido de item de trabalho (executar/desfazer) que terminou bem — remove os worktrees do item
    /// (<c>.prmake-wt/&lt;card&gt;/item-&lt;n&gt;/</c>). O que a skill subiu já está no remoto; falha fica para a limpeza de 12 h.
    /// </summary>
    public static async Task CleanItemAsync(AgentConfig config, string card, long itemNumber, CancellationToken ct)
    {
        foreach (var root in Roots(config))
        {
            var cardDir = Path.Combine(root, card);
            var itemDir = Path.Combine(cardDir, $"item-{itemNumber}");
            if (!Directory.Exists(itemDir)) continue;
            try
            {
                foreach (var wt in Directory.EnumerateDirectories(itemDir).ToList())
                    await RemoveAsync(wt, ct);
                DeleteIfEmpty(itemDir);
                DeleteIfEmpty(cardDir);
                Log.Info($"card {card}: worktrees do item #{itemNumber} removidos");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log.Warn($"card {card}: não consegui limpar os worktrees do item #{itemNumber} ({e.Message})");
            }
        }
    }

    public static async Task CleanAsync(AgentConfig config, PrmakeClient client, CancellationToken ct)
    {
        var retention = TimeSpan.FromDays(Math.Max(1, config.WorktreeRetentionDays));
        foreach (var root in Roots(config))
        {
            foreach (var cardDir in Directory.EnumerateDirectories(root))
            {
                var card = Path.GetFileName(cardDir);
                var age = DateTime.UtcNow - Directory.GetLastWriteTimeUtc(cardDir);
                if (age < retention) continue;
                string? status = null;
                try
                {
                    status = (await client.CurrentPlanAsync(card, ct))?.Status;
                }
                catch
                {
                    continue; // sem resposta do PRMake: tenta na próxima
                }
                if (status is not (null or "completed" or "cancelled")) continue;

                foreach (var wt in WorktreesUnder(cardDir).ToList())
                    await RemoveAsync(wt, ct);
                foreach (var itemDir in Directory.EnumerateDirectories(cardDir, "item-*").ToList())
                    DeleteIfEmpty(itemDir);
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(cardDir).Any()) Directory.Delete(cardDir);
                    Log.Info($"worktrees do card {card} removidas ({status ?? "sem plano"}, {age.TotalDays:0} dias)");
                }
                catch
                {
                    // fica para a próxima
                }
            }
        }
    }
}

/// <summary>Atualização do executor pelo próprio PRMake (binário publicado na imagem da API).</summary>
public static class Updater
{
    public static bool IsNewer(string latest, string current) =>
        Version.TryParse(latest, out var l) && Version.TryParse(current, out var c) ? l > c : !string.Equals(latest, current, StringComparison.Ordinal);

    public static async Task<bool> UpdateAsync(PrmakeClient client, CancellationToken ct)
    {
        var self = Environment.ProcessPath;
        if (self is null || !File.Exists(self)) return false;
        var tmp = self + ".new";
        try
        {
            await client.DownloadAgentAsync(Paths.Rid, tmp, ct);
            if (!Paths.IsWindows)
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            if (Paths.IsMac)
                await Shell.RunAsync("codesign", ["--force", "--sign", "-", tmp], ct: ct);
            var (code, output) = await Shell.RunAsync(tmp, ["version"], timeout: TimeSpan.FromSeconds(20), ct: ct);
            if (code != 0)
            {
                Log.Warn($"binário novo não rodou ({output}) — mantendo a versão atual");
                File.Delete(tmp);
                return false;
            }
            // Windows deixa renomear o executável em uso (não sobrescrever).
            var old = self + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(self, old);
            File.Move(tmp, self);
            Log.Info($"executor atualizado para {output.Trim()}");
            return true;
        }
        catch (Exception e)
        {
            Log.Warn($"atualização falhou: {e.Message}");
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignora */ }
            return false;
        }
    }

    /// <summary>
    /// macOS/Linux: o LaunchAgent/systemd reinicia ao sair. Windows (Agendador de Tarefas não reinicia): sobe a versão
    /// nova e sai (o lock garante uma instância só).
    /// </summary>
    public static void Restart()
    {
        if (Paths.IsWindows && Environment.ProcessPath is { } self)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(self) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("run");
            psi.ArgumentList.Add("--wait-lock");
            System.Diagnostics.Process.Start(psi);
        }
        Environment.Exit(75);
    }
}
