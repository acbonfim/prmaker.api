using System.Text.Json;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>
/// 0131: MCP do PRMake no Claude Code pelo login no navegador — leitura do <c>claude mcp get</c> (saídas reais do 2.1.289),
/// doctor, o "Autorizar" (cadastra com o cliente do PRMake, login, confere; falhou → volta para a chave da máquina) e o
/// canal local <c>claude</c>.
/// </summary>
[Collection("env")]
public class ClaudeLocal0131Tests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("agent-0131-").FullName;

    // Saídas observadas no Claude Code 2.1.289 (valores trocados).
    private const string HeaderConnected = """
        prmake:
          Scope: User config (available in all your projects)
          Status: ✔ Connected
          Type: http
          URL: https://api.softhouse.app.br/mcp
          Headers:
            x-api-key: eyJ...

        To remove this server, run: claude mcp remove prmake -s user
        """;

    private const string OAuthNeedsAuth = """
        prmake:
          Scope: User config (available in all your projects)
          Status: ! Needs authentication
          Type: http
          URL: https://api.softhouse.app.br/mcp
          OAuth: client_id configured, callback_port 47631

        To remove this server, run: claude mcp remove prmake -s user
        """;

    private const string OAuthConnected = """
        prmake:
          Scope: User config (available in all your projects)
          Status: ✔ Connected
          Type: http
          URL: https://api.softhouse.app.br/mcp
          OAuth: client_id configured, callback_port 47631
        """;

    private const string Failed = """
        prmake:
          Scope: User config (available in all your projects)
          Status: ✘ Failed to connect
          Issue: ECONNREFUSED: ECONNREFUSED: Unable to connect. Is the computer able to access the url?
          Type: http
          URL: http://127.0.0.1:9/mcp
          OAuth: client_id configured, callback_port 47631
        """;

    public ClaudeLocal0131Tests() => Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", _home);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", null);
        ClaudeMcp.Busy = false;
        try { Directory.Delete(_home, true); } catch (IOException) { }
    }

    [Fact]
    public void Parses_the_real_outputs()
    {
        Assert.Equal(new ClaudeMcp.State("header", true, "https://api.softhouse.app.br/mcp"), ClaudeMcp.Parse(HeaderConnected));
        Assert.Equal(new ClaudeMcp.State("oauth", false, "https://api.softhouse.app.br/mcp"), ClaudeMcp.Parse(OAuthNeedsAuth));
        Assert.Equal(new ClaudeMcp.State("oauth", true, "https://api.softhouse.app.br/mcp"), ClaudeMcp.Parse(OAuthConnected));
        Assert.Equal(new ClaudeMcp.State("oauth", false, "http://127.0.0.1:9/mcp"), ClaudeMcp.Parse(Failed));
        Assert.Equal("none", ClaudeMcp.Parse("No MCP server named \"prmake\". Configured servers: demo").Mode);
        Assert.Equal("none", ClaudeMcp.Parse("").Mode);
        Assert.Equal("none", ClaudeMcp.Parse(null).Mode);
    }

    [Fact]
    public void Doctor_is_ok_only_when_authorized_in_the_browser()
    {
        Assert.True(Doctor.McpDoctor(ClaudeMcp.Parse(OAuthConnected)).Ok);
        var header = Doctor.McpDoctor(ClaudeMcp.Parse(HeaderConnected));
        Assert.False(header.Ok);
        Assert.Equal(Doctor.McpPendingMessage, header.Message);
        Assert.False(Doctor.McpDoctor(ClaudeMcp.Parse(OAuthNeedsAuth)).Ok);
        Assert.Contains("não cadastrado", Doctor.McpDoctor(new ClaudeMcp.State("none", false, null)).Message);
    }

    /// <summary>Claude falso: grava os comandos e devolve a saída de <c>mcp get</c> conforme o roteiro.</summary>
    private sealed class FakeClaude
    {
        public readonly List<string> Calls = new();
        public string GetOutput = HeaderConnected;
        public int AddCode;
        public int LoginCode;
        public string? AfterLogin; // saída do get depois do login
        public TaskCompletionSource? HoldLogin;

        public async Task<(int, string)> Run(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
        {
            var line = string.Join(' ', args);
            lock (Calls) Calls.Add(line);
            switch (args[1])
            {
                case "get": return (0, GetOutput);
                case "add": return (AddCode, "");
                case "login":
                    if (HoldLogin is not null) await HoldLogin.Task;
                    if (AfterLogin is not null) GetOutput = AfterLogin;
                    return (LoginCode, LoginCode == 0 ? "Authentication successful" : "Authentication cancelled");
                default: return (0, "");
            }
        }
    }

    private static AgentConfig Config() => new() { ApiBase = "https://api.softhouse.app.br/api/v1", McpKeyId = Guid.NewGuid() };

    [Fact]
    public async Task Connect_registers_with_the_prmake_client_logs_in_and_marks_oauth()
    {
        var claude = new FakeClaude { AfterLogin = OAuthConnected };
        var config = Config();
        var steps = new List<string>();
        var keyAsked = false;
        var result = await new ClaudeConnector(config, claude.Run, (_, _) => { keyAsked = true; return Task.FromResult<AccessTokenResponse?>(null); })
            .ConnectAsync(steps.Add, default);

        Assert.True(result.Ok);
        Assert.Equal(["registrando", "aguardando-permitir", "pronto"], steps);
        Assert.Equal("oauth", config.McpAuth);
        Assert.False(keyAsked);
        Assert.Contains("mcp remove --scope user prmake", claude.Calls);
        Assert.Contains("mcp add --transport http --scope user prmake https://api.softhouse.app.br/mcp --client-id prmake-claude-code --callback-port 47631", claude.Calls);
        Assert.Contains("mcp login prmake", claude.Calls);
        Assert.Equal("oauth", ConfigStore.Load().McpAuth);
        Assert.False(ClaudeMcp.Busy);
    }

    [Fact]
    public async Task Not_allowed_goes_back_to_the_machine_key()
    {
        var claude = new FakeClaude { LoginCode = 1, AfterLogin = OAuthNeedsAuth };
        var config = Config();
        var previous = config.McpKeyId;
        Guid? askedWith = null;
        var newKey = new AccessTokenResponse { Id = Guid.NewGuid(), Token = "segredo-da-maquina", ExpiresAt = DateTimeOffset.UtcNow.AddDays(30) };
        var steps = new List<string>();
        var result = await new ClaudeConnector(config, claude.Run, (prev, _) => { askedWith = prev; return Task.FromResult<AccessTokenResponse?>(newKey); })
            .ConnectAsync(steps.Add, default);

        Assert.False(result.Ok);
        Assert.Contains("Autorizar de novo", result.Error);
        Assert.Equal("erro", steps[^1]);
        Assert.Equal(previous, askedWith);
        Assert.Equal("header", config.McpAuth);
        Assert.Equal(newKey.Id, config.McpKeyId);
        Assert.Contains("mcp add --transport http --scope user prmake https://api.softhouse.app.br/mcp --header x-api-key: segredo-da-maquina", claude.Calls);
    }

    [Fact]
    public async Task Failed_registration_does_not_open_the_browser()
    {
        var claude = new FakeClaude { AddCode = 1 };
        var result = await new ClaudeConnector(Config(), claude.Run, null).ConnectAsync(_ => { }, default);
        Assert.False(result.Ok);
        Assert.Contains("cadastrar", result.Error);
        Assert.DoesNotContain("mcp login prmake", claude.Calls);
    }

    private static async Task<(int Status, JsonElement Body)> Call(ClaudeLocal local, string method, string action)
    {
        var r = await local.HandleAsync(new LocalRequest(method, action, "", "", "t"), default);
        return (r.Status, JsonDocument.Parse(System.Text.Encoding.UTF8.GetString(r.Body)).RootElement.Clone());
    }

    [Fact]
    public async Task Local_status_and_single_connect_at_a_time()
    {
        var claude = new FakeClaude { HoldLogin = new TaskCompletionSource(), AfterLogin = OAuthConnected };
        var local = new ClaudeLocal(Config(), claude.Run, (_, _) => Task.FromResult<AccessTokenResponse?>(null), () => true);

        var (s0, b0) = await Call(local, "GET", "status");
        Assert.Equal(200, s0);
        Assert.True(b0.GetProperty("claudeFound").GetBoolean());
        Assert.Equal("header", b0.GetProperty("mcp").GetString());
        Assert.True(b0.GetProperty("connected").GetBoolean());
        Assert.False(b0.GetProperty("running").GetBoolean());

        var (s1, b1) = await Call(local, "POST", "connect");
        Assert.Equal(200, s1);
        Assert.True(b1.GetProperty("started").GetBoolean());
        for (var i = 0; i < 50 && !claude.Calls.Contains("mcp login prmake"); i++) await Task.Delay(20);
        var (s2, _) = await Call(local, "POST", "connect");
        Assert.Equal(409, s2);
        var (_, waiting) = await Call(local, "GET", "status");
        Assert.True(waiting.GetProperty("running").GetBoolean());
        Assert.Equal("aguardando-permitir", waiting.GetProperty("step").GetString());

        claude.HoldLogin.SetResult();
        await local.Current!;
        var (_, done) = await Call(local, "GET", "status");
        Assert.False(done.GetProperty("running").GetBoolean());
        Assert.Equal("pronto", done.GetProperty("step").GetString());
        Assert.Equal("oauth", done.GetProperty("mcp").GetString());
        Assert.True(done.GetProperty("connected").GetBoolean());
    }

    [Fact]
    public async Task Without_claude_code_nothing_starts()
    {
        var local = new ClaudeLocal(Config(), new FakeClaude().Run, null, () => false);
        var (status, body) = await Call(local, "POST", "connect");
        Assert.Equal(409, status);
        Assert.Contains("Claude Code", body.GetProperty("error").GetString());
        var (_, st) = await Call(local, "GET", "status");
        Assert.False(st.GetProperty("claudeFound").GetBoolean());
        Assert.Equal("none", st.GetProperty("mcp").GetString());
    }
}
