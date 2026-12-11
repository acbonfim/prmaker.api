using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Cime.ExecutionAgent;

/// <summary>Pastas e arquivos do executor.</summary>
public static class Paths
{
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string Root => Environment.GetEnvironmentVariable("PRMAKE_AGENT_HOME") is { Length: > 0 } h ? h : Path.Combine(Home, ".prmake-agent");
    public static string Config => Path.Combine(Root, "config.json");
    public static string Log => Path.Combine(Root, "agent.log");
    public static string Lock => Path.Combine(Root, "run.lock");
    public static string Bin => Path.Combine(Root, "bin", IsWindows ? "prmake-agent.exe" : "prmake-agent");
    public static string ClaudeSettings => Path.Combine(Root, "claude-settings.json");
    /// <summary>0080: perfil do Claude Code do Especialista do caso.</summary>
    public static string CaseClaudeSettings => Path.Combine(Root, "claude-settings-case.json");
    /// <summary>0102: perfil da pergunta da Base Solvace — só leitura, sem hooks.</summary>
    public static string BaseAskClaudeSettings => Path.Combine(Root, "claude-settings-base.json");
    /// <summary>Pasta do Claude Code (CLAUDE_CONFIG_DIR, como o próprio Claude Code, ou ~/.claude).</summary>
    public static string ClaudeHome => Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } c ? c : Path.Combine(Home, ".claude");
    public static string UserTokenFile => Path.Combine(ClaudeHome, "prmake-token.txt");
    /// <summary>
    /// Pastas dos cards da skill (CARDS_DIR ou ~/.prmake/cards — 0046). Fora de ~/.claude: o Claude Code protege aquela
    /// pasta e, em dontAsk, nega gravar nela mesmo com Write liberado (scripts e análises do card não eram salvos).
    /// </summary>
    /// <summary>Pasta do PRMake na máquina (PRMAKE_HOME ou ~/.prmake): cards (0046) e o mapa de repositórios (0048).</summary>
    public static string PrmakeHome => Environment.GetEnvironmentVariable("PRMAKE_HOME") is { Length: > 0 } p ? p : Path.Combine(Home, ".prmake");
    public static string CardsRoot => Environment.GetEnvironmentVariable("CARDS_DIR") is { Length: > 0 } d ? d : Path.Combine(Home, ".prmake", "cards");

    /// <summary>Cria a pasta dos cards (liberada ao Claude com --add-dir) e devolve o caminho.</summary>
    public static string EnsureCardsRoot()
    {
        Directory.CreateDirectory(CardsRoot);
        return CardsRoot;
    }

    /// <summary>
    /// 0099 (ajustes 2): pasta neutra dos pedidos de épico (<c>E…</c> — especialista e itens de gestão da Mesa): não
    /// precisam de workspace nem de repositórios (PO / gestor de problemas sem código na máquina).
    /// </summary>
    public static string DeskRoot => Path.Combine(PrmakeHome, "desk");

    /// <summary>Cria a pasta neutra da Mesa e devolve o caminho.</summary>
    public static string EnsureDeskRoot()
    {
        Directory.CreateDirectory(DeskRoot);
        return DeskRoot;
    }

    /// <summary>0123: pasta neutra do Mako (assistente pessoal) — sem workspace nem repositórios.</summary>
    public static string MakoRoot => Path.Combine(PrmakeHome, "mako");

    public static string EnsureMakoRoot()
    {
        Directory.CreateDirectory(MakoRoot);
        return MakoRoot;
    }

    /// <summary>0123: chave da conversa do Mako (<c>MAKO-&lt;32 hex&gt;</c>, sem caixa) — o mesmo formato do <c>MakoKey</c> do servidor.</summary>
    public static bool IsMakoKey(string? card)
    {
        var k = (card ?? string.Empty).Trim().TrimStart('#');
        return k.Length == 37 && k.StartsWith("MAKO-", StringComparison.OrdinalIgnoreCase) && k[5..].All(char.IsAsciiHexDigit);
    }

    /// <summary>Chave de épico do PRMake (<c>E123</c>, sem caixa) — o mesmo formato do <c>EpicKey</c> do servidor.</summary>
    public static bool IsEpicKey(string? card)
    {
        var k = (card ?? string.Empty).Trim().TrimStart('#');
        // 0116: conversa a mais do épico (E123~2) também roda na pasta neutra da Mesa.
        if (k.IndexOf('~') is > 0 and var i) k = k[..i];
        return k.Length is > 1 and <= 19 && (k[0] == 'E' || k[0] == 'e') && k.Skip(1).All(char.IsAsciiDigit);
    }

    public static bool IsWindows => OperatingSystem.IsWindows();
    public static bool IsMac => OperatingSystem.IsMacOS();

    public static string Rid
    {
        get
        {
            var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            if (IsWindows) return "win-x64";
            if (IsMac) return $"osx-{arch}";
            return $"linux-{arch}";
        }
    }

    public static string OsDescription => $"{RuntimeInformation.OSDescription.Trim()} ({Rid})";

    /// <summary>
    /// Nome da máquina (chave do executor no PRMake junto com o dono). 0132: quando o sistema devolve um IP (macOS sem nome
    /// na rede: "192.168.1.109" → "192"), máquinas diferentes colidiam — usa o LocalHostName do macOS ou o nome inteiro.
    /// </summary>
    public static string HostName => _hostName.Value;

    private static readonly Lazy<string> _hostName = new(() => ResolveHostName(Environment.MachineName, LocalHostName));

    public static string ResolveHostName(string machineName, Func<string?> localHostName)
    {
        var first = machineName.Split('.')[0];
        if (first.Length > 0 && !first.All(char.IsDigit)) return first;
        return localHostName() is { Length: > 0 } local ? local : machineName;
    }

    private static string? LocalHostName()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/sbin/scutil", "--get LocalHostName")
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(3000);
            return p.ExitCode == 0 && output.Length > 0 ? output : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

public static class Agent
{
    public static string Version =>
        typeof(Agent).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";
}

/// <summary>Log em arquivo com rotação (5 MB, mantém um .1) e espelho no console.</summary>
public static class Log
{
    private static readonly object Gate = new();
    public static bool Console { get; set; } = true;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERRO", message);

    private static void Write(string level, string message)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {level} {message}";
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Paths.Root);
                var info = new FileInfo(Paths.Log);
                if (info.Exists && info.Length > 5 * 1024 * 1024)
                {
                    File.Copy(Paths.Log, Paths.Log + ".1", overwrite: true);
                    File.WriteAllText(Paths.Log, string.Empty);
                }
                File.AppendAllText(Paths.Log, line + Environment.NewLine);
            }
            catch
            {
                // log nunca derruba o executor
            }
            if (Console) System.Console.Error.WriteLine(line);
        }
    }
}

public static class ConfigStore
{
    public static AgentConfig Load()
    {
        if (!File.Exists(Paths.Config)) return new AgentConfig();
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(Paths.Config), AgentConfigJson.Default.AgentConfig) ?? new AgentConfig();
        }
        catch (JsonException e)
        {
            throw new InvalidOperationException($"config inválida em {Paths.Config}: {e.Message}");
        }
    }

    public static void Save(AgentConfig config)
    {
        Directory.CreateDirectory(Paths.Root);
        var tmp = Paths.Config + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, AgentConfigJson.Default.AgentConfig));
        if (!Paths.IsWindows)
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, Paths.Config, overwrite: true);
    }

    /// <summary>
    /// api-key do usuário: PRMAKE_TOKEN ou ~/.claude/prmake-token.txt (o arquivo antigo — 0130: some quando a máquina passa a
    /// pedir a chave curta ao executor; continua sendo o que o instalador usa para o primeiro registro).
    /// </summary>
    public static string? UserToken()
    {
        if (Environment.GetEnvironmentVariable("PRMAKE_TOKEN") is { Length: > 0 } t) return t.Trim();
        return File.Exists(Paths.UserTokenFile) ? File.ReadAllText(Paths.UserTokenFile).Trim() : null;
    }

    public static string ResolveApiBase(AgentConfig config) =>
        (Environment.GetEnvironmentVariable("PRMAKE_API_BASE") is { Length: > 0 } b ? b : config.ApiBase).TrimEnd('/');

    /// <summary>
    /// Raiz dos repositórios: config, PRMAKE_WORKSPACE, pai do EDV_SOLVACE_DIR, pasta comum aos repositórios do mapa
    /// (0048 — só os clones da pessoa, 0110), ~/repos/solvace, a pasta dos gerenciados (0110) ou a home.
    /// </summary>
    public static string ResolveWorkspace(AgentConfig config)
    {
        if (config.Workspace is { Length: > 0 } w && Directory.Exists(w)) return w;
        if (Environment.GetEnvironmentVariable("PRMAKE_WORKSPACE") is { Length: > 0 } env && Directory.Exists(env)) return env;
        if (Environment.GetEnvironmentVariable("EDV_SOLVACE_DIR") is { Length: > 0 } edv && Directory.GetParent(edv) is { Exists: true } parent)
            return parent.FullName;
        // 0110: a pasta comum é a dos clones da PESSOA — os gerenciados (~/.prmake/repos) não mudam a pasta de quem já tinha.
        var map = RepoMap.Load();
        if (RepoMap.CommonAncestor(RepoMap.PersonalFolders(map)) is { } common)
            return common;
        var solvace = Path.Combine(Paths.Home, "repos", "solvace");
        if (Directory.Exists(solvace)) return solvace;
        // Só clones gerenciados (a pessoa não clonou nada): o Claude abre na pasta deles, não na home.
        if (map?.Repos.Any(ManagedRepos.IsManaged) == true && Directory.Exists(ManagedRepos.Root))
            return ManagedRepos.Root;
        return Paths.Home;
    }
}

/// <summary>Erro HTTP do PRMake com o status (401 = credencial revogada).</summary>
public sealed class PrmakeException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>Cliente da API do PRMake com a credencial do executor (ou a api-key do usuário, no register).</summary>
public sealed class PrmakeClient : IDisposable, ILocalTokenVerifier, IGitHubTokenSink, IManagedReposApi, IVpnApi
{
    private readonly HttpClient _http;
    /// <summary>0130: a credencial é trocada no meio do caminho (renovação) — o cabeçalho sai daqui a cada requisição.</summary>
    private volatile string _token;

    public PrmakeClient(string apiBase, string token, TimeSpan? timeout = null)
    {
        _token = token;
        _http = new HttpClient(new ApiKeyHandler(() => _token)
        {
            InnerHandler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(15)
            }
        })
        {
            BaseAddress = new Uri(apiBase.TrimEnd('/') + "/"),
            Timeout = timeout ?? TimeSpan.FromSeconds(60)
        };
        _http.DefaultRequestHeaders.Add("X-Execution-Client", "agent");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"prmake-agent/{Agent.Version}");
    }

    /// <summary>0130: passa a usar a credencial renovada (a anterior ainda vale alguns minutos no servidor).</summary>
    public void UpdateToken(string token) => _token = token;

    /// <summary>0130: troca a credencial do executor (antiga → formato com validade; nova → renovação).</summary>
    public Task<AccessTokenResponse?> RenewCredentialAsync(CancellationToken ct) =>
        PostAsync("ExecutionWorker/credential/renew", new Dictionary<string, JsonElement>(), AgentJson.Default.DictionaryStringJsonElement,
            AgentJson.Default.AccessTokenResponse, ct);

    /// <summary>0130: chave curta da pessoa (skills); com o pedido, vale enquanto ele roda e é revogada no fim.</summary>
    public Task<AccessTokenResponse?> UserTokenAsync(Guid? requestId, CancellationToken ct) =>
        PostAsync("ExecutionWorker/user-token", new UserTokenRequest { RequestId = requestId }, AgentJson.Default.UserTokenRequest,
            AgentJson.Default.AccessTokenResponse, ct);

    /// <summary>0130: chave do MCP do Claude Code desta máquina (revoga a anterior).</summary>
    public Task<AccessTokenResponse?> ClaudeKeyAsync(Guid? previousId, CancellationToken ct) =>
        PostAsync("ExecutionWorker/claude-key", new ClaudeKeyRequest { PreviousId = previousId }, AgentJson.Default.ClaudeKeyRequest,
            AgentJson.Default.AccessTokenResponse, ct);

    public Task<RegistrationResponse> RegisterAsync(RegisterRequest request, CancellationToken ct) =>
        PostAsync("ExecutionWorker/register", request, AgentJson.Default.RegisterRequest, AgentJson.Default.RegistrationResponse, ct)!;

    public async Task<WorkerInfo> MeAsync(CancellationToken ct) => (await GetAsync("ExecutionWorker/me", AgentJson.Default.WorkerInfo, ct))!;

    public async Task<WorkerState> ReportAsync(ReportRequest request, CancellationToken ct) =>
        (await PostAsync("ExecutionWorker/report", request, AgentJson.Default.ReportRequest, AgentJson.Default.WorkerState, ct))!;

    public Task DoctorAsync(DoctorRequest request, CancellationToken ct) =>
        PostAsync("ExecutionWorker/doctor", request, AgentJson.Default.DoctorRequest, AgentJson.Default.WorkerInfo, ct);

    public async Task<RealTimeInfo?> RealTimeAsync(CancellationToken ct) =>
        await GetAsync("ExecutionWorker/realtime", AgentJson.Default.RealTimeInfo, ct);

    /// <summary>1.9.2: há pedido na fila pronto para começar? (1 consulta no PRMake — com o relay fora, a cada poucos segundos)</summary>
    public async Task<bool> ReadyAsync(CancellationToken ct) =>
        (await GetAsync("ExecutionQueue/ready", AgentJson.Default.QueueReady, ct))?.Ready == true;

    /// <summary>Consulta a fila (<paramref name="waitSeconds"/> = 0: responde na hora): null = nada na fila.</summary>
    public async Task<ClaimResponse?> NextAsync(int waitSeconds, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(waitSeconds + 30));
        using var response = await _http.GetAsync($"ExecutionQueue/next?wait={waitSeconds}", timeout.Token);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        await EnsureAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(AgentJson.Default.ClaimResponse, ct);
    }

    public Task StartAsync(Guid id, StartRequest request, CancellationToken ct) =>
        PostAsync($"ExecutionQueue/{id}/start", request, AgentJson.Default.StartRequest, AgentJson.Default.DictionaryStringJsonElement, ct);

    public async Task<HeartbeatResponse> HeartbeatAsync(Guid id, HeartbeatRequest request, CancellationToken ct) =>
        (await PostAsync($"ExecutionQueue/{id}/heartbeat", request, AgentJson.Default.HeartbeatRequest, AgentJson.Default.HeartbeatResponse, ct))!;

    /// <summary>0126: o que fazer pelo Mako nesta máquina (agenda ao vivo ligada?).</summary>
    public async Task<MakoMachineConfig> MakoConfigAsync(CancellationToken ct)
    {
        using var response = await _http.GetAsync("ExecutionWorker/mako", ct);
        await EnsureAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AgentJson.Default.MakoMachineConfig, ct)) ?? new MakoMachineConfig();
    }

    /// <summary>0126: manda a agenda da máquina (ou o erro da leitura) — o servidor compara e avisa no feed.</summary>
    public Task MakoAgendaAsync(MakoAgendaSync request, CancellationToken ct) =>
        PostAsync("ExecutionWorker/mako/agenda", request, AgentJson.Default.MakoAgendaSync, AgentJson.Default.DictionaryStringJsonElement, ct);

    /// <summary>0124: rascunho da resposta (só tempo real no PRMake; nada gravado).</summary>
    public Task DraftAsync(Guid id, DraftRequest request, CancellationToken ct) =>
        PostAsync($"ExecutionQueue/{id}/draft", request, AgentJson.Default.DraftRequest, AgentJson.Default.DictionaryStringJsonElement, ct);

    public Task FinishAsync(Guid id, FinishRequest request, CancellationToken ct) =>
        PostAsync($"ExecutionQueue/{id}/finish", request, AgentJson.Default.FinishRequest, AgentJson.Default.DictionaryStringJsonElement, ct);

    /// <summary>0074: próximo item de promoção de PRs do dono (cherry-pick local); null = nada agora.</summary>
    public async Task<PromotionClaim?> NextPromotionAsync(CancellationToken ct)
    {
        using var response = await _http.PostAsync("PromotionExecutor/next", null, ct);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        await EnsureAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(AgentJson.Default.PromotionClaim, ct);
    }

    public async Task<PromotionHeartbeat> PromotionHeartbeatAsync(Guid itemId, CancellationToken ct)
    {
        using var response = await _http.PostAsync($"PromotionExecutor/items/{itemId}/heartbeat", null, ct);
        await EnsureAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AgentJson.Default.PromotionHeartbeat, ct)) ?? new PromotionHeartbeat();
    }

    public async Task ReportPromotionAsync(Guid itemId, PromotionReport report, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync($"PromotionExecutor/items/{itemId}/report", report, AgentJson.Default.PromotionReport, ct);
        await EnsureAsync(response, ct);
    }

    /// <summary>0100: próxima coleta da AWS pedida pelo dono deste executor; null = nada agora.</summary>
    public async Task<AwsRefreshClaim?> NextAwsRefreshAsync(CancellationToken ct)
    {
        using var response = await _http.PostAsync("AwsDeployExecutor/next", null, ct);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        await EnsureAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(AgentJson.Default.AwsRefreshClaim, ct);
    }

    public async Task<AwsRefreshHeartbeat> AwsRefreshHeartbeatAsync(Guid id, CancellationToken ct)
    {
        using var response = await _http.PostAsync($"AwsDeployExecutor/{id}/heartbeat", null, ct);
        await EnsureAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AgentJson.Default.AwsRefreshHeartbeat, ct)) ?? new AwsRefreshHeartbeat();
    }

    public async Task ReportAwsRefreshAsync(Guid id, AwsRefreshReport report, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync($"AwsDeployExecutor/{id}/report", report, AgentJson.Default.AwsRefreshReport, ct);
        await EnsureAsync(response, ct);
    }

    /// <summary>0121: pedido da VPN para esta máquina (o código do autenticador só sai por aqui); null = nada.</summary>
    public async Task<VpnClaim?> NextVpnAsync(CancellationToken ct)
    {
        using var response = await _http.PostAsync("VpnExecutor/next", null, ct);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        await EnsureAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(VpnJson.Default.VpnClaim, ct);
    }

    /// <summary>0121: estado da VPN nesta máquina (só quando muda ou a cada 5 min).</summary>
    public async Task ReportVpnAsync(VpnReport report, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync("VpnExecutor/status", report, VpnJson.Default.VpnReport, ct);
        await EnsureAsync(response, ct);
    }

    public async Task<PlanPending?> CurrentPlanAsync(string card, CancellationToken ct)
    {
        using var response = await _http.GetAsync($"ExecutionPlan/card/{Uri.EscapeDataString(card)}/current", ct);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        await EnsureAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(AgentJson.Default.PlanPending, ct);
    }

    public async Task<AgentDescriptor?> AgentDescriptorAsync(CancellationToken ct) =>
        await GetAsync("ExecutionWorker/agent", AgentJson.Default.AgentDescriptor, ct);

    public async Task DownloadAgentAsync(string rid, string target, CancellationToken ct)
    {
        using var response = await _http.GetAsync($"ExecutionWorker/agent/{rid}", HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureAsync(response, ct);
        await using var file = File.Create(target);
        await response.Content.CopyToAsync(file, ct);
    }

    /// <summary>0108: o token local que a tela mandou é do dono deste executor e do propósito? Validade; null = recusado.</summary>
    public async Task<DateTimeOffset?> VerifyLocalTokenAsync(string token, string purpose, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync("ExecutionWorker/local-token/verify",
            new LocalTokenVerifyRequest { Token = token, Purpose = purpose }, AgentJson.Default.LocalTokenVerifyRequest, ct);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            return null;
        await EnsureAsync(response, ct);
        var body = await response.Content.ReadFromJsonAsync(AgentJson.Default.LocalTokenVerifyResponse, ct);
        return body is { Valid: true } ? body.ExpiresAt : null;
    }

    Task<DateTimeOffset?> ILocalTokenVerifier.VerifyAsync(string token, string purpose, CancellationToken ct) => VerifyLocalTokenAsync(token, purpose, ct);

    /// <summary>0108 (caminho B): token do gh direto para a API; a resposta (sem o token) volta para a tela como veio.</summary>
    public async Task<LocalResponse> SendGitHubTokenAsync(string token, string localToken, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync("ExecutionWorker/github-token",
            new GitHubTokenRequest { Token = token, LocalToken = localToken }, AgentJson.Default.GitHubTokenRequest, ct);
        var body = await response.Content.ReadAsByteArrayAsync(ct);
        if (body.Length == 0 || body[0] != (byte)'{')
            return LocalResponse.Error((int)response.StatusCode is >= 400 ? (int)response.StatusCode : 502, $"o PRMake respondeu {(int)response.StatusCode}");
        return new LocalResponse((int)response.StatusCode, body);
    }

    /// <summary>0110: configuração dos repositórios gerenciados (organização, padrões, clones adiantados) — sem segredo.</summary>
    public async Task<ManagedReposSettings?> ManagedReposSettingsAsync(CancellationToken ct) =>
        await GetAsync("ExecutionWorker/repositories", AgentJson.Default.ManagedReposSettings, ct);

    /// <summary>0110: token do GitHub do dono para o git desta máquina (credential helper); null = sem GitHub conectado no PRMake.</summary>
    public async Task<GitCredentialResponse?> GitCredentialAsync(CancellationToken ct)
    {
        using var response = await _http.PostAsync("ExecutionWorker/git-credential", null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(AgentJson.Default.GitCredentialResponse, ct);
    }

    /// <summary>0110: token do canal local com a api-key da pessoa (o instalador conecta o GitHub pelo gh desta máquina).</summary>
    public async Task<LocalTokenResponse> IssueLocalTokenAsync(string purpose, CancellationToken ct) =>
        (await PostAsync("ExecutionWorker/local-token", new LocalTokenRequest { Purpose = purpose }, AgentJson.Default.LocalTokenRequest,
            AgentJson.Default.LocalTokenResponse, ct))!;

    /// <summary>0132: texto de uma rota (ex.: a ferramenta das skills, <c>Skills/tool</c>); null = não veio.</summary>
    public async Task<string?> GetTextAsync(string path, CancellationToken ct)
    {
        using var response = await _http.GetAsync(path, ct);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(ct) : null;
    }

    /// <summary>GET simples devolvendo o status (para o doctor).</summary>
    public async Task<HttpStatusCode> ProbeAsync(string path, CancellationToken ct)
    {
        using var response = await _http.GetAsync(path, ct);
        return response.StatusCode;
    }

    private async Task<TOut?> GetAsync<TOut>(string path, JsonTypeInfo<TOut> output, CancellationToken ct)
    {
        using var response = await _http.GetAsync(path, ct);
        await EnsureAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(output, ct);
    }

    private async Task<TOut?> PostAsync<TIn, TOut>(string path, TIn body, JsonTypeInfo<TIn> input, JsonTypeInfo<TOut> output, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync(path, body, input, ct);
        await EnsureAsync(response, ct);
        if (response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0) return default;
        return await response.Content.ReadFromJsonAsync(output, ct);
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(ct);
        var message = body;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e)) message = e.GetString() ?? body;
        }
        catch (JsonException)
        {
        }
        throw new PrmakeException(response.StatusCode, $"HTTP {(int)response.StatusCode}: {Trim(message, 300)}");
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];

    public void Dispose() => _http.Dispose();
}

/// <summary>0130: põe a credencial atual no cabeçalho <c>x-api-key</c> de cada requisição.</summary>
internal sealed class ApiKeyHandler(Func<string> token) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Remove("x-api-key");
        request.Headers.TryAddWithoutValidation("x-api-key", token());
        return base.SendAsync(request, ct);
    }
}

/// <summary>Processos auxiliares (git, claude --version, notificações).</summary>
public static class Shell
{
    public static async Task<(int Code, string Output)> RunAsync(string file, IEnumerable<string> args, string? cwd = null,
        TimeSpan? timeout = null, CancellationToken ct = default, IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = cwd ?? Environment.CurrentDirectory
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (env is not null)
            foreach (var (k, v) in env) psi.Environment[k] = v;
        using var p = new Process { StartInfo = psi };
        try
        {
            p.Start();
        }
        catch (Exception e)
        {
            return (-1, e.Message);
        }
        var output = new StringBuilder();
        var o = p.StandardOutput.ReadToEndAsync(ct);
        var er = p.StandardError.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(60));
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* já saiu */ }
            return (-2, "tempo esgotado");
        }
        output.Append(await o).Append(await er);
        return (p.ExitCode, output.ToString().Trim());
    }

    /// <summary>
    /// 0132: roda um comando que exige terminal (o <c>claude mcp login</c> e o <c>claude auth login</c> recusam sem um:
    /// "stdin isn't a terminal") a partir do serviço, que não tem terminal.
    /// <list type="bullet">
    /// <item>macOS: <c>script -q /dev/null …</c> (terminal virtual); Linux: <c>script -qfec "…" /dev/null</c>. A entrada fica
    /// aberta (sem fim de arquivo) até o comando terminar — senão o <c>script</c> manda Ctrl+D e o login desiste.</item>
    /// <item>Windows: abre uma janela de console própria (<c>start /wait</c>) — o login aparece nela e o navegador abre.</item>
    /// </list>
    /// </summary>
    public static Func<string, IReadOnlyList<string>, TimeSpan, CancellationToken, Task<(int Code, string Output)>> InTerminal { get; set; } =
        RunInTerminalAsync;

    public static async Task<(int Code, string Output)> RunInTerminalAsync(string file, IReadOnlyList<string> args, TimeSpan timeout,
        CancellationToken ct)
    {
        var (wrapper, wrapperArgs) = TerminalCommand(file, args, Paths.IsWindows ? "windows" : Paths.IsMac ? "mac" : "linux");
        var psi = new ProcessStartInfo(wrapper)
        {
            RedirectStandardOutput = !Paths.IsWindows,
            RedirectStandardError = !Paths.IsWindows,
            RedirectStandardInput = !Paths.IsWindows,
            UseShellExecute = false,
            CreateNoWindow = !Paths.IsWindows
        };
        foreach (var a in wrapperArgs) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        try
        {
            p.Start();
        }
        catch (Exception e)
        {
            return (-1, e.Message);
        }
        Task<string> o = Task.FromResult(""), er = Task.FromResult("");
        if (!Paths.IsWindows)
        {
            o = p.StandardOutput.ReadToEndAsync(ct);
            er = p.StandardError.ReadToEndAsync(ct);
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* já saiu */ }
            return (-2, "tempo esgotado");
        }
        finally
        {
            if (!Paths.IsWindows) try { p.StandardInput.Close(); } catch { /* já saiu */ }
        }
        var text = (await o) + (await er);
        // O terminal virtual devolve códigos de cor e \r: limpa para o log.
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\x1b\[[0-9;?]*[A-Za-z]|\x1b\][^\x07]*\x07|\r", "");
        return (p.ExitCode, text.Trim());
    }

    /// <summary>Como embrulhar o comando para ter terminal (testável).</summary>
    public static (string File, IReadOnlyList<string> Args) TerminalCommand(string file, IReadOnlyList<string> args, string os) => os switch
    {
        "mac" => ("/usr/bin/script", ["-q", "/dev/null", file, .. args]),
        "linux" => ("script", ["-qfec", string.Join(' ', new[] { file }.Concat(args).Select(Quote)), "/dev/null"]),
        _ => ("cmd.exe", ["/d", "/c", "start", "\"PRMake\"", "/wait", file, .. args])
    };

    private static string Quote(string a) => "'" + a.Replace("'", "'\\''") + "'";

    /// <summary>
    /// bash para rodar os scripts das skills: no Windows o do Git (CLAUDE_CODE_GIT_BASH_PATH ou a instalação padrão) — o
    /// bash.exe do System32 é o do WSL e não enxerga a home do Windows.
    /// </summary>
    public static string? Bash()
    {
        if (!Paths.IsWindows) return Which("bash");
        if (Environment.GetEnvironmentVariable("CLAUDE_CODE_GIT_BASH_PATH") is { Length: > 0 } b && File.Exists(b)) return b;
        foreach (var root in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramW6432"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") })
            if (root is { Length: > 0 } && Path.Combine(root, "Git", "bin", "bash.exe") is var candidate && File.Exists(candidate))
                return candidate;
        return Which("bash") is { } any && !any.Contains("System32", StringComparison.OrdinalIgnoreCase) ? any : null;
    }

    /// <summary>Executável no PATH (com as extensões do Windows).</summary>
    /// <summary>
    /// 0132: arquivo que dá para rodar — atalho (symlink) quebrado não conta. Ex.: /usr/local/bin/claude apontando para uma
    /// versão do Claude Code que o app Claude já apagou: o executor escolhia esse e o Claude Code "não respondia".
    /// </summary>
    public static bool IsUsableFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var info = new FileInfo(path);
            if (info.LinkTarget is null) return true;
            return info.ResolveLinkTarget(returnFinalTarget: true) is { Exists: true };
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static string? Which(string name)
    {
        var exts = Paths.IsWindows ? new[] { ".exe", ".cmd", ".bat", "" } : new[] { "" };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            foreach (var ext in exts)
            {
                var candidate = Path.Combine(dir.Trim(), name + ext);
                if (IsUsableFile(candidate)) return candidate;
            }
        }
        return null;
    }

    public static void Notify(string title, string message)
    {
        try
        {
            if (Paths.IsMac)
                _ = RunAsync("osascript", ["-e", $"display notification \"{Escape(message)}\" with title \"{Escape(title)}\""]);
            else if (OperatingSystem.IsLinux() && Which("notify-send") is { } ns)
                _ = RunAsync(ns, [title, message]);
            else if (Paths.IsWindows)
                _ = RunAsync("powershell", ["-NoProfile", "-WindowStyle", "Hidden", "-Command",
                    "[void][System.Reflection.Assembly]::LoadWithPartialName('System.Windows.Forms');" +
                    "$n=New-Object System.Windows.Forms.NotifyIcon;$n.Icon=[System.Drawing.SystemIcons]::Information;$n.Visible=$true;" +
                    $"$n.ShowBalloonTip(10000,'{title.Replace("'", "''")}','{message.Replace("'", "''")}','Info');Start-Sleep 11;$n.Dispose()"]);
        }
        catch
        {
            // notificação é cortesia
        }
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
