using System.Text.Json;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0131: o MCP do PRMake no Claude Code desta máquina — como está cadastrado (lido do <c>claude mcp get prmake</c>).
/// Saída observada no Claude Code 2.1.289:
/// <code>
/// prmake:
///   Scope: User config (available in all your projects)
///   Status: ✔ Connected            (ou "! Needs authentication", "✘ Failed to connect")
///   Type: http
///   URL: https://api.softhouse.app.br/mcp
///   Headers:                       (cadastro com chave no cabeçalho — 0130)
///     x-api-key: …
///   OAuth: client_id configured, callback_port 47631   (cadastro pelo login no navegador — 0131)
/// </code>
/// Sem o servidor: <c>No MCP server named "prmake". …</c> (com saída 0).
/// </summary>
public static class ClaudeMcp
{
    public const string ServerName = "prmake";
    public const string ClientId = "prmake-claude-code";
    public const int CallbackPort = 47631;

    public const string ModeNone = "none";
    public const string ModeHeader = "header";
    public const string ModeOAuth = "oauth";

    /// <summary>Cadastro atual: modo (none|header|oauth), se está conectado e o endereço.</summary>
    public sealed record State(string Mode, bool Connected, string? Url);

    public static State Parse(string? output)
    {
        var text = output ?? string.Empty;
        if (text.Length == 0 || text.Contains("No MCP server named", StringComparison.OrdinalIgnoreCase)
            || !text.Contains("URL:", StringComparison.OrdinalIgnoreCase) && !text.Contains("Type:", StringComparison.OrdinalIgnoreCase))
            return new State(ModeNone, false, null);

        string? url = null, status = null;
        var headers = false;
        var oauth = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("URL:", StringComparison.OrdinalIgnoreCase)) url = line[4..].Trim();
            else if (line.StartsWith("Status:", StringComparison.OrdinalIgnoreCase)) status = line[7..].Trim();
            else if (line.StartsWith("Headers:", StringComparison.OrdinalIgnoreCase)) headers = true;
            else if (line.StartsWith("OAuth:", StringComparison.OrdinalIgnoreCase)) oauth = true;
        }
        // Com cabeçalho o Claude Code manda a chave; sem cabeçalho (com ou sem client_id) a conexão é pelo login no navegador.
        var mode = headers && !oauth ? ModeHeader : ModeOAuth;
        return new State(mode, IsConnected(status), url);
    }

    /// <summary>"✔ Connected" / "✓ Connected" = conectado; "Needs authentication", "Failed…" ou sem status = não.</summary>
    public static bool IsConnected(string? status) =>
        status is not null
        && status.Contains("Connected", StringComparison.OrdinalIgnoreCase)
        && !status.Contains("Failed", StringComparison.OrdinalIgnoreCase)
        && !status.Contains("Needs", StringComparison.OrdinalIgnoreCase)
        && !status.Contains("not connected", StringComparison.OrdinalIgnoreCase);

    /// <summary>Roda o <c>claude</c> desta máquina (trocável nos testes).</summary>
    public delegate Task<(int Code, string Output)> Runner(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct);

    public static Runner DefaultRunner(AgentConfig config) => async (args, timeout, ct) =>
    {
        if (ClaudeLocator.Find(config) is not { } claude) return (-1, "Claude Code não encontrado");
        var psi = ClaudeLocator.StartInfo(claude, args);
        return await Shell.RunAsync(psi.FileName, psi.ArgumentList, timeout: timeout, ct: ct);
    };

    /// <summary>0132: o mesmo, mas num terminal virtual (para os comandos de login, que recusam rodar sem terminal).</summary>
    public static Runner TerminalRunner(AgentConfig config) => async (args, timeout, ct) =>
        ClaudeLocator.Find(config) is { } claude ? await Shell.InTerminal(claude, args.ToList(), timeout, ct) : (-1, "Claude Code não encontrado");

    public static async Task<State> ReadAsync(Runner run, CancellationToken ct)
    {
        var (code, output) = await run(["mcp", "get", ServerName], TimeSpan.FromSeconds(30), ct);
        return code < 0 ? new State(ModeNone, false, null) : Parse(output);
    }

    /// <summary>Um fluxo de "Autorizar" por vez neste processo (a manutenção da chave da máquina espera).</summary>
    public static volatile bool Busy;
}

/// <summary>
/// 0131: "Autorizar o Claude Code desta máquina" — troca o cadastro do MCP do PRMake (chave no cabeçalho, 0130) pelo login
/// no navegador: cadastra com o cliente do PRMake e a porta fixa de retorno, roda <c>claude mcp login prmake</c> (abre a
/// página do PRMake onde a pessoa clica em Permitir) e confere. Não deu (cancelou, 5 min sem Permitir, erro): volta para a
/// chave da máquina — o Claude Code nunca fica sem o PRMake. Só roda quando a pessoa pede (tela ou CLI).
/// </summary>
public sealed class ClaudeConnector(AgentConfig config, ClaudeMcp.Runner run,
    Func<Guid?, CancellationToken, Task<AccessTokenResponse?>>? machineKey, ClaudeMcp.Runner? loginRun = null)
{
    public static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(5);

    public const string StepRegistering = "registrando";
    public const string StepWaiting = "aguardando-permitir";
    public const string StepDone = "pronto";
    public const string StepError = "erro";

    public sealed record Result(bool Ok, string? Error);

    public async Task<Result> ConnectAsync(Action<string> step, CancellationToken ct)
    {
        ClaudeMcp.Busy = true;
        try
        {
            var url = ClaudeMcpKey.McpUrl(ConfigStore.ResolveApiBase(config));
            step(StepRegistering);
            await run(["mcp", "remove", "--scope", "user", ClaudeMcp.ServerName], TimeSpan.FromSeconds(30), ct);
            var (addCode, _) = await run(["mcp", "add", "--transport", "http", "--scope", "user", ClaudeMcp.ServerName, url,
                "--client-id", ClaudeMcp.ClientId, "--callback-port", ClaudeMcp.CallbackPort.ToString()], TimeSpan.FromSeconds(30), ct);
            if (addCode != 0)
                return await FailAsync(step, "Não consegui cadastrar o PRMake no Claude Code desta máquina.", ct);

            step(StepWaiting);
            // 0132: o login do Claude Code exige terminal — em produção roda num terminal virtual (o serviço não tem um).
            var (loginCode, loginOutput) = await (loginRun ?? run)(["mcp", "login", ClaudeMcp.ServerName], LoginTimeout, ct);
            var state = await ClaudeMcp.ReadAsync(run, ct);
            if (state is { Mode: ClaudeMcp.ModeOAuth, Connected: true })
            {
                config.McpAuth = ClaudeMcp.ModeOAuth;
                ConfigStore.Save(config);
                step(StepDone);
                Log.Info("Claude Code desta máquina autorizado no PRMake (login no navegador)");
                return new Result(true, null);
            }
            Log.Warn($"autorização do Claude Code não concluída (login saiu com {loginCode}: {Short(loginOutput)})");
            return await FailAsync(step, loginCode == -2
                ? "Não recebemos o Permitir a tempo. Clique em Autorizar de novo e confirme na página do PRMake que abrir."
                : "A autorização não foi concluída. Clique em Autorizar de novo e confirme na página do PRMake que abrir.", ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return await FailAsync(step, $"A autorização falhou: {e.Message}", ct);
        }
        finally
        {
            ClaudeMcp.Busy = false;
        }
    }

    /// <summary>Volta o cadastro para a chave desta máquina (0130) e informa o erro.</summary>
    private async Task<Result> FailAsync(Action<string> step, string error, CancellationToken ct)
    {
        await RestoreHeaderAsync(ct);
        step(StepError);
        return new Result(false, error);
    }

    private async Task RestoreHeaderAsync(CancellationToken ct)
    {
        if (machineKey is null) return;
        try
        {
            var key = await machineKey(config.McpKeyId, ct);
            if (key is null || string.IsNullOrEmpty(key.Token)) return;
            config.McpKeyId = key.Id;
            config.McpKeyIssuedAt = DateTimeOffset.UtcNow;
            config.McpKeyExpiresAt = key.ExpiresAt;
            config.McpAuth = ClaudeMcp.ModeHeader;
            ConfigStore.Save(config);
            var url = ClaudeMcpKey.McpUrl(ConfigStore.ResolveApiBase(config));
            await run(["mcp", "remove", "--scope", "user", ClaudeMcp.ServerName], TimeSpan.FromSeconds(30), ct);
            await run(["mcp", "add", "--transport", "http", "--scope", "user", ClaudeMcp.ServerName, url, "--header", $"x-api-key: {key.Token}"],
                TimeSpan.FromSeconds(30), ct);
            Log.Info("MCP do PRMake de volta com a chave desta máquina");
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Log.Warn($"não consegui voltar o MCP do PRMake para a chave desta máquina: {e.Message}");
        }
    }

    private static string Short(string s)
    {
        var line = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return line.Length <= 200 ? line : line[..200] + "…";
    }

    /// <summary><c>prmake-agent claude [status|connect]</c> — o mesmo fluxo no terminal (suporte).</summary>
    public static async Task<int> CliAsync(string[] args)
    {
        var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
        var config = ConfigStore.Load();
        var run = ClaudeMcp.DefaultRunner(config);
        if (sub == "status")
        {
            var state = await ClaudeMcp.ReadAsync(run, CancellationToken.None);
            Console.WriteLine($"MCP do PRMake: {state.Mode}{(state.Connected ? " (conectado)" : " (não conectado)")}{(state.Url is { } u ? " · " + u : "")}");
            return 0;
        }
        if (sub != "connect")
        {
            Console.Error.WriteLine("uso: prmake-agent claude [status|connect]");
            return 2;
        }
        if (ClaudeLocator.Find(config) is null)
        {
            Console.Error.WriteLine("Claude Code não encontrado nesta máquina.");
            return 2;
        }
        Func<Guid?, CancellationToken, Task<AccessTokenResponse?>>? key = null;
        using var client = config.Token is { Length: > 0 } ? new PrmakeClient(ConfigStore.ResolveApiBase(config), config.Token) : null;
        if (client is not null) key = client.ClaudeKeyAsync;
        var connector = new ClaudeConnector(config, run, key, ClaudeMcp.TerminalRunner(config));
        var result = await connector.ConnectAsync(s => Console.WriteLine(s switch
        {
            StepRegistering => "cadastrando o PRMake no Claude Code…",
            StepWaiting => "abrindo o navegador: clique em Permitir na página do PRMake (até 5 min)…",
            StepDone => "pronto: Claude Code autorizado no PRMake.",
            _ => "não terminou."
        }), CancellationToken.None);
        if (!result.Ok) Console.Error.WriteLine(result.Error);
        return result.Ok ? 0 : 1;
    }
}

/// <summary>
/// 0131: propósito <c>claude</c> do <see cref="LocalChannel"/> — o botão "Autorizar" da tela aberta NESTA máquina.
/// <list type="bullet">
/// <item><c>GET status</c> → <c>{claudeFound, mcp: none|header|oauth, connected, running, step, error}</c></item>
/// <item><c>POST connect</c> → começa o "Autorizar" em segundo plano (<c>{started:true}</c>); 409 se já houver um andando.</item>
/// </list>
/// </summary>
public sealed class ClaudeLocal(AgentConfig config, ClaudeMcp.Runner? runner = null,
    Func<Guid?, CancellationToken, Task<AccessTokenResponse?>>? machineKey = null, Func<bool>? claudeFound = null) : ILocalFeature
{
    public const string PurposeName = "claude";

    private readonly ClaudeMcp.Runner _run = runner ?? ClaudeMcp.DefaultRunner(config);
    // Login no terminal virtual só na máquina real; com runner falso (testes) o login vai pelo mesmo runner.
    private readonly ClaudeMcp.Runner _loginRun = runner ?? ClaudeMcp.TerminalRunner(config);
    private readonly Func<bool> _found = claudeFound ?? (() => ClaudeLocator.Find(config) is not null);
    private readonly object _gate = new();
    private Job? _job;

    private sealed class Job
    {
        public bool Running = true;
        public string Step = ClaudeConnector.StepRegistering;
        public string? Error;
        public Task? Task;
    }

    public string Purpose => PurposeName;

    /// <summary>O "Autorizar" em andamento (testes esperam por ele).</summary>
    public Task? Current { get { lock (_gate) return _job?.Task; } }

    public async Task<LocalResponse> HandleAsync(LocalRequest request, CancellationToken ct) => (request.Method, request.Action) switch
    {
        ("GET", "status") => await StatusAsync(ct),
        ("POST", "connect") => Start(),
        _ => LocalResponse.Error(404, "ação desconhecida")
    };

    private async Task<LocalResponse> StatusAsync(CancellationToken ct)
    {
        var found = _found();
        bool running;
        lock (_gate) running = _job?.Running == true;
        // Durante o "Autorizar" o cadastro está mudando: não consulta o Claude Code (evita estado no meio do caminho).
        var state = found && !running ? await ClaudeMcp.ReadAsync(_run, ct) : new ClaudeMcp.State(ClaudeMcp.ModeNone, false, null);
        return LocalResponse.Json(200, w =>
        {
            w.WriteBoolean("claudeFound", found);
            w.WriteString("mcp", state.Mode);
            w.WriteBoolean("connected", state.Connected);
            lock (_gate)
            {
                w.WriteBoolean("running", _job?.Running == true);
                if (_job is not null) w.WriteString("step", _job.Step);
                if (_job?.Error is { } e) w.WriteString("error", e);
            }
        });
    }

    private LocalResponse Start()
    {
        if (!_found())
            return LocalResponse.Error(409, "O Claude Code não está instalado nesta máquina.");
        lock (_gate)
        {
            if (_job is { Running: true })
                return LocalResponse.Error(409, "A autorização já está andando — confirme na página do PRMake que abriu.");
            var job = new Job();
            _job = job;
            var connector = new ClaudeConnector(config, _run, machineKey, _loginRun);
            job.Task = Task.Run(async () =>
            {
                try
                {
                    var result = await connector.ConnectAsync(step => { lock (_gate) job.Step = step; }, CancellationToken.None);
                    lock (_gate) job.Error = result.Error;
                }
                catch (Exception e)
                {
                    lock (_gate)
                    {
                        job.Error = $"A autorização falhou: {e.Message}";
                        job.Step = ClaudeConnector.StepError;
                    }
                }
                finally
                {
                    lock (_gate) job.Running = false;
                }
            });
        }
        return LocalResponse.Json(200, w => w.WriteBoolean("started", true));
    }
}
