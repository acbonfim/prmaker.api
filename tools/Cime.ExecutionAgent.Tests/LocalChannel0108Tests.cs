using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>
/// 0108: canal local tela ↔ executor (/local/*) e o caminho B do GitHub (gh desta máquina). 0110: na coleção "env" com
/// <c>PRMAKE_AGENT_HOME</c> temporário — o servidor e o canal escrevem no log do executor, que não pode ser o real.
/// </summary>
[Collection("env")]
public class LocalChannel0108Tests : IDisposable
{
    private readonly string _agentHome = Directory.CreateTempSubdirectory("agent-0108-").FullName;

    public LocalChannel0108Tests() => Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", _agentHome);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", null);
        try { Directory.Delete(_agentHome, true); } catch (IOException) { }
    }

    private sealed class FakeVerifier(Func<string, string, bool> accept) : ILocalTokenVerifier
    {
        public int Calls;

        public Task<DateTimeOffset?> VerifyAsync(string token, string purpose, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult<DateTimeOffset?>(accept(token, purpose) ? DateTimeOffset.UtcNow.AddMinutes(5) : null);
        }
    }

    private sealed class EchoFeature : ILocalFeature
    {
        public string Purpose => "echo";

        public Task<LocalResponse> HandleAsync(LocalRequest request, CancellationToken ct) =>
            Task.FromResult(LocalResponse.Json(200, w =>
            {
                w.WriteString("action", request.Action);
                w.WriteString("method", request.Method);
                w.WriteString("body", request.Body);
            }));
    }

    private sealed class FakeSink : IGitHubTokenSink
    {
        public string? Token;
        public string? LocalToken;

        public Task<LocalResponse> SendGitHubTokenAsync(string token, string localToken, CancellationToken ct)
        {
            Token = token;
            LocalToken = localToken;
            return Task.FromResult(LocalResponse.Json(200, w => w.WriteString("login", "octocat")));
        }
    }

    private static Dictionary<string, string> Headers(string? token = null)
    {
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (token is not null) h[LocalChannel.TokenHeader] = token;
        return h;
    }

    private static JsonElement Json(LocalResponse r) => JsonDocument.Parse(r.Body).RootElement;

    [Fact]
    public async Task Hello_needs_no_token_and_lists_the_features()
    {
        var channel = new LocalChannel([new EchoFeature()], new FakeVerifier((_, _) => false), "mac-alex");
        var r = await channel.HandleAsync("GET", "/local/hello", "", Headers(), "", CancellationToken.None);
        Assert.Equal(200, r.Status);
        Assert.Equal("mac-alex", Json(r).GetProperty("worker").GetString());
        Assert.Equal("echo", Json(r).GetProperty("features")[0].GetString());
        Assert.Equal(LocalChannel.Protocol, Json(r).GetProperty("protocol").GetInt32());
    }

    [Fact]
    public async Task Feature_routes_require_a_token_accepted_by_the_api_for_that_purpose()
    {
        var verifier = new FakeVerifier((token, purpose) => token == "bom" && purpose == "echo");
        var channel = new LocalChannel([new EchoFeature()], verifier, null);

        Assert.Equal(401, (await channel.HandleAsync("GET", "/local/echo/x", "", Headers(), "", CancellationToken.None)).Status);
        Assert.Equal(403, (await channel.HandleAsync("GET", "/local/echo/x", "", Headers("ruim"), "", CancellationToken.None)).Status);
        Assert.Equal(404, (await channel.HandleAsync("GET", "/local/outro/x", "", Headers("bom"), "", CancellationToken.None)).Status);

        var ok = await channel.HandleAsync("POST", "/local/echo/do/it", "", Headers("bom"), "{\"a\":1}", CancellationToken.None);
        Assert.Equal(200, ok.Status);
        Assert.Equal("do/it", Json(ok).GetProperty("action").GetString());
        Assert.Equal("{\"a\":1}", Json(ok).GetProperty("body").GetString());
    }

    [Fact]
    public async Task Accepted_and_rejected_tokens_are_remembered()
    {
        var verifier = new FakeVerifier((token, _) => token == "bom");
        var channel = new LocalChannel([new EchoFeature()], verifier, null);
        for (var i = 0; i < 3; i++)
        {
            await channel.HandleAsync("GET", "/local/echo/x", "", Headers("bom"), "", CancellationToken.None);
            await channel.HandleAsync("GET", "/local/echo/x", "", Headers("ruim"), "", CancellationToken.None);
        }
        Assert.Equal(2, verifier.Calls); // uma consulta à API por token
    }

    [Theory]
    [InlineData("! First copy your one-time code: F6FA-B7BE", "F6FA-B7BE")]
    [InlineData("First copy your one-time code: 1a2b-3c4d", "1a2b-3c4d")]
    [InlineData("Open this URL to continue in your web browser: https://github.com/login/device", null)]
    public void Device_code_is_read_from_the_gh_output(string line, string? code) => Assert.Equal(code, GitHubLocal.ParseDeviceCode(line));

    [Fact]
    public void Device_url_version_and_token_are_parsed()
    {
        Assert.Equal("https://github.com/login/device", GitHubLocal.ParseDeviceUrl("Open this URL to continue in your web browser: https://github.com/login/device"));
        Assert.Equal("2.59.0", GitHubLocal.ParseVersion("gh version 2.59.0 (2024-10-15)\nhttps://github.com/cli/cli/releases/tag/v2.59.0"));
        Assert.Equal("gho_abcdefghijklmnopqrstuvwxyz0123", GitHubLocal.ExtractToken("gho_abcdefghijklmnopqrstuvwxyz0123\n"));
        Assert.Equal("gho_abcdefghijklmnopqrstuvwxyz0123", GitHubLocal.ExtractToken("A new release of gh is available\ngho_abcdefghijklmnopqrstuvwxyz0123"));
        Assert.Null(GitHubLocal.ExtractToken("no oauth token found for github.com"));
    }

    [Fact]
    public async Task Use_sends_the_gh_token_straight_to_the_api_with_the_local_token()
    {
        var sink = new FakeSink();
        var ran = new List<string>();
        var feature = new GitHubLocal(sink, (_, args, _, _) =>
        {
            ran.Add(string.Join(' ', args));
            return Task.FromResult((0, "gho_abcdefghijklmnopqrstuvwxyz0123"));
        }, () => "/opt/homebrew/bin/gh");

        var r = await feature.HandleAsync(new LocalRequest("POST", "use", "", "", "local-xyz"), CancellationToken.None);

        Assert.Equal(200, r.Status);
        Assert.Equal("gho_abcdefghijklmnopqrstuvwxyz0123", sink.Token);
        Assert.Equal("local-xyz", sink.LocalToken);
        Assert.DoesNotContain("gho_", Encoding.UTF8.GetString(r.Body)); // a tela só vê a resposta da API
        Assert.Equal(["auth token --hostname github.com"], ran);
    }

    [Fact]
    public async Task Login_never_runs_when_gh_is_already_logged_in()
    {
        var ran = new List<string>();
        var feature = new GitHubLocal(new FakeSink(), (_, args, _, _) =>
        {
            ran.Add(string.Join(' ', args));
            return Task.FromResult((0, "gho_abcdefghijklmnopqrstuvwxyz0123"));
        }, () => "/opt/homebrew/bin/gh");

        var r = await feature.HandleAsync(new LocalRequest("POST", "login", "", "", "t"), CancellationToken.None);

        Assert.Equal(409, r.Status);
        Assert.DoesNotContain(ran, a => a.StartsWith("auth login"));
    }

    [Fact]
    public async Task Status_without_gh_says_not_installed()
    {
        var feature = new GitHubLocal(new FakeSink(), (_, _, _, _) => throw new InvalidOperationException("não deveria rodar"), () => null);
        var r = await feature.HandleAsync(new LocalRequest("GET", "status", "", "", "t"), CancellationToken.None);
        Assert.Equal(200, r.Status);
        Assert.False(Json(r).GetProperty("installed").GetBoolean());
    }

    [Fact]
    public async Task Status_reports_the_login_without_the_token()
    {
        var feature = new GitHubLocal(new FakeSink(), (_, args, _, _) => Task.FromResult(args[0] switch
        {
            "--version" => (0, "gh version 2.59.0 (2024-10-15)"),
            "auth" => (0, "gho_abcdefghijklmnopqrstuvwxyz0123"),
            _ => (0, "octocat")
        }), () => "/opt/homebrew/bin/gh");
        var r = await feature.HandleAsync(new LocalRequest("GET", "status", "", "", "t"), CancellationToken.None);
        var json = Json(r);
        Assert.True(json.GetProperty("loggedIn").GetBoolean());
        Assert.Equal("octocat", json.GetProperty("login").GetString());
        Assert.DoesNotContain("gho_", Encoding.UTF8.GetString(r.Body));
    }

    /// <summary>Servidor de verdade: CORS só das origens do PRMake, preflight com rede privada, POST com corpo.</summary>
    [Fact]
    public async Task Live_server_serves_local_routes_only_to_prmake_origins()
    {
        var port = FreePort();
        var config = new AgentConfig { LiveViewPort = port, LiveViewOrigins = ["https://app.softhouse.app.br"] };
        var channel = new LocalChannel([new EchoFeature()], new FakeVerifier((t, _) => t == "bom"), "mac");
        using var stop = new CancellationTokenSource();
        var server = new LiveView(config, channel).RunAsync(stop.Token);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            await WaitUpAsync(http);

            using var pre = new HttpRequestMessage(HttpMethod.Options, "/local/echo/x");
            pre.Headers.Add("Origin", "https://app.softhouse.app.br");
            pre.Headers.Add("Access-Control-Request-Method", "POST");
            pre.Headers.Add("Access-Control-Request-Private-Network", "true");
            using var preResponse = await http.SendAsync(pre);
            Assert.Equal(HttpStatusCode.NoContent, preResponse.StatusCode);
            Assert.Equal("true", preResponse.Headers.GetValues("Access-Control-Allow-Private-Network").Single());
            Assert.Contains("POST", preResponse.Headers.GetValues("Access-Control-Allow-Methods").Single());

            using var post = new HttpRequestMessage(HttpMethod.Post, "/local/echo/x") { Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json") };
            post.Headers.Add("Origin", "https://app.softhouse.app.br");
            post.Headers.Add(LocalChannel.TokenHeader, "bom");
            using var postResponse = await http.SendAsync(post);
            Assert.Equal(HttpStatusCode.OK, postResponse.StatusCode);
            Assert.Equal("{\"ok\":true}", JsonDocument.Parse(await postResponse.Content.ReadAsStringAsync()).RootElement.GetProperty("body").GetString());

            using var evil = new HttpRequestMessage(HttpMethod.Get, "/local/hello");
            evil.Headers.Add("Origin", "https://evil.example");
            using var evilResponse = await http.SendAsync(evil);
            Assert.Equal(HttpStatusCode.Forbidden, evilResponse.StatusCode);
        }
        finally
        {
            stop.Cancel();
            await server;
        }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static async Task WaitUpAsync(HttpClient http)
    {
        for (var i = 0; i < 50; i++)
        {
            try
            {
                using var r = new HttpRequestMessage(HttpMethod.Get, "/local/hello");
                r.Headers.Add("Origin", "https://app.softhouse.app.br");
                using var response = await http.SendAsync(r);
                return;
            }
            catch (HttpRequestException)
            {
                await Task.Delay(100);
            }
        }
    }
}
