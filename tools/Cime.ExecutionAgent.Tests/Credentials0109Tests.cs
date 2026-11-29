using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>
/// 0109: "Meus acessos" — o executor lê/grava os MESMOS arquivos do terminal (prmake-skills.sh db-credentials /
/// env-credentials) sem nunca devolver a senha (resposta, log); testa pelo caminho das skills. Tudo em arquivos e portas
/// temporários: nada aqui toca os arquivos reais de ~/.claude nem o log real do executor.
/// </summary>
[Collection("env")]
public class Credentials0109Tests : IDisposable
{
    private const string DbPassword = "S3nh@-Banco\"Secreta";
    private const string EnvPassword = "Amb!ente#2026";

    private readonly string _dir = Directory.CreateTempSubdirectory("prmake-0109-").FullName;
    private readonly string _agentHome = Directory.CreateTempSubdirectory("agent-0109-").FullName;
    private readonly List<string> _log = [];
    private readonly List<(string Script, string[] Args, IReadOnlyDictionary<string, string> Env)> _runs = [];
    private (int Code, string Output) _next = (0, "OK ping");

    public Credentials0109Tests()
    {
        Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", _agentHome); // log do LiveView fora do log real
        Directory.CreateDirectory(Path.Combine(_dir, "skills", "analisar-bug", "scripts"));
        Directory.CreateDirectory(Path.Combine(_dir, "skills", "validar-ambiente", "scripts"));
        File.WriteAllText(Path.Combine(_dir, "skills", "analisar-bug", "scripts", "sql-query.sh"), "#!/bin/bash\n");
        File.WriteAllText(Path.Combine(_dir, "skills", "validar-ambiente", "scripts", "env.sh"), "#!/bin/bash\n");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", null);
        try { Directory.Delete(_dir, true); Directory.Delete(_agentHome, true); } catch (IOException) { }
    }

    private string DbFile => Path.Combine(_dir, "claude", "sqlserver-credentials.json");
    private string EnvFile => Path.Combine(_dir, "claude", "solvace-env-credentials.json");

    private CredentialsLocal Feature() => new(DbFile, EnvFile, Path.Combine(_dir, "skills"),
        (script, args, env, _, _) =>
        {
            _runs.Add((script, args, env));
            return Task.FromResult(_next);
        }, _log.Add, () => new DateTimeOffset(2026, 11, 29, 10, 30, 0, TimeSpan.Zero));

    private static async Task<(int Status, JsonObject Json, string Raw)> Call(CredentialsLocal f, string method, string action, object? body = null)
    {
        var text = body is null ? "" : body is string s ? s : JsonSerializer.Serialize(body, TestJson.Default.DictionaryStringObject);
        var r = await f.HandleAsync(new LocalRequest(method, action, "", text, "tok"), CancellationToken.None);
        var raw = Encoding.UTF8.GetString(r.Body);
        return (r.Status, (JsonObject)JsonNode.Parse(raw)!, raw);
    }

    private static Dictionary<string, object?> Body(params (string Key, object? Value)[] pairs) => pairs.ToDictionary(p => p.Key, p => p.Value);

    /// <summary>Arquivos como o terminal grava hoje (jq): quem já configurou vê tudo na tela.</summary>
    private void WriteTerminalFiles()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DbFile)!);
        File.WriteAllText(DbFile, $$"""
            {
              "port": 1433,
              "servers": [
                { "alias": "prod", "hosts": ["prod.rds.example.com"], "user": "leitura", "password": "{{DbPassword.Replace("\"", "\\\"")}}" },
                { "alias": "prod3", "hosts": ["p3a.example.com", "p3b.example.com"], "user": "ro", "password": "x", "extra": "fica" }
              ]
            }
            """);
        File.WriteAllText(EnvFile, $$"""
            {"environments":[{"env":"qa","url":"https://qa.solvacelabs.com/","user":"admin@ewcm.com.br","password":"{{EnvPassword}}","savedAt":"2026-11-01 09:00"}]}
            """);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(DbFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.SetUnixFileMode(EnvFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
    }

    private void AssertNoSecret(string text)
    {
        Assert.DoesNotContain(DbPassword, text);
        Assert.DoesNotContain(EnvPassword, text);
        Assert.DoesNotContain("nova-senha", text);
    }

    private void AssertLogClean() => Assert.All(_log, AssertNoSecret);

    [Fact]
    public async Task List_shows_what_the_terminal_saved_without_any_password()
    {
        WriteTerminalFiles();
        var (status, json, raw) = await Call(Feature(), "GET", "list");

        Assert.Equal(200, status);
        AssertNoSecret(raw);
        Assert.DoesNotContain("password\"", raw);
        var dbs = json["databases"]!["items"]!.AsArray();
        Assert.Equal(["prod", "prod3"], dbs.Select(d => (string)d!["alias"]!));
        Assert.Equal(["p3a.example.com", "p3b.example.com"], dbs[1]!["hosts"]!.AsArray().Select(h => (string)h!));
        Assert.True((bool)dbs[0]!["hasPassword"]!);
        var env = json["environments"]!["items"]![0]!;
        Assert.Equal("qa", (string)env["env"]!);
        Assert.Equal("admin@ewcm.com.br", (string)env["user"]!);
        Assert.Equal("2026-11-01 09:00", (string)env["savedAt"]!);
        Assert.True((bool)json["tools"]!["databaseTest"]!);
        if (!OperatingSystem.IsWindows())
        {
            Assert.True((bool)json["databases"]!["restricted"]!);
            Assert.False((bool)json["environments"]!["restricted"]!); // 644: a tela avisa
        }
    }

    [Fact]
    public async Task List_without_files_is_empty_and_valid()
    {
        var (status, json, _) = await Call(Feature(), "GET", "list");
        Assert.Equal(200, status);
        Assert.False((bool)json["databases"]!["exists"]!);
        Assert.True((bool)json["databases"]!["valid"]!);
        Assert.Empty(json["databases"]!["items"]!.AsArray());
    }

    [Fact]
    public async Task New_database_is_saved_in_the_terminal_format_with_600_and_no_leftovers()
    {
        var f = Feature();
        var (status, _, raw) = await Call(f, "POST", "databases/save",
            Body(("alias", "prod4"), ("hosts", "p4.example.com, p4b.example.com"), ("user", "leitura"), ("password", DbPassword)));

        Assert.Equal(200, status);
        AssertNoSecret(raw);
        AssertLogClean();
        var saved = JsonNode.Parse(File.ReadAllText(DbFile))!;
        Assert.Equal(1433, (int)saved["port"]!);
        var s = saved["servers"]![0]!;
        Assert.Equal("prod4", (string)s["alias"]!);
        Assert.Equal(["p4.example.com", "p4b.example.com"], s["hosts"]!.AsArray().Select(h => (string)h!));
        Assert.Equal("leitura", (string)s["user"]!);
        Assert.Equal(DbPassword, (string)s["password"]!);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(DbFile));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(DbFile)!)); // sem .tmp sobrando
    }

    [Fact]
    public async Task Editing_with_an_empty_password_keeps_it_and_preserves_unknown_fields()
    {
        WriteTerminalFiles();
        var f = Feature();
        var (status, _, _) = await Call(f, "POST", "databases/save",
            Body(("originalAlias", "prod3"), ("alias", "prod3"), ("hosts", new[] { "novo.example.com" }), ("user", "ro2"), ("password", "")));
        Assert.Equal(200, status);
        var s = JsonNode.Parse(File.ReadAllText(DbFile))!["servers"]![1]!;
        Assert.Equal("x", (string)s["password"]!);
        Assert.Equal("ro2", (string)s["user"]!);
        Assert.Equal("fica", (string)s["extra"]!);
        Assert.Equal("novo.example.com", (string)s["hosts"]![0]!);

        // renomear mantém a senha e a posição
        (status, _, _) = await Call(f, "POST", "databases/save", Body(("originalAlias", "prod"), ("alias", "prod-mdlz"), ("hosts", "prod.rds.example.com"), ("user", "leitura")));
        Assert.Equal(200, status);
        var first = JsonNode.Parse(File.ReadAllText(DbFile))!["servers"]![0]!;
        Assert.Equal("prod-mdlz", (string)first["alias"]!);
        Assert.Equal(DbPassword, (string)first["password"]!);
        AssertLogClean();
    }

    [Fact]
    public async Task New_database_needs_a_password_and_a_unique_alias()
    {
        WriteTerminalFiles();
        var f = Feature();
        Assert.Equal(400, (await Call(f, "POST", "databases/save", Body(("alias", "novo"), ("hosts", "h.example.com"), ("user", "u")))).Status);
        Assert.Equal(409, (await Call(f, "POST", "databases/save", Body(("alias", "prod"), ("hosts", "h.example.com"), ("user", "u"), ("password", "p")))).Status);
        Assert.Equal(409, (await Call(f, "POST", "databases/save", Body(("originalAlias", "prod3"), ("alias", "prod"), ("hosts", "h.example.com"), ("user", "u")))).Status);
        Assert.Equal(404, (await Call(f, "POST", "databases/save", Body(("originalAlias", "sumiu"), ("alias", "sumiu"), ("hosts", "h.example.com"), ("user", "u")))).Status);
        Assert.Equal(400, (await Call(f, "POST", "databases/save", Body(("alias", "com espaço"), ("hosts", "h"), ("user", "u"), ("password", "p")))).Status);
        Assert.Equal(400, (await Call(f, "POST", "databases/save", Body(("alias", "a"), ("hosts", "h;rm -rf"), ("user", "u"), ("password", "p")))).Status);
    }

    [Fact]
    public async Task Invalid_json_file_is_never_overwritten()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DbFile)!);
        File.WriteAllText(DbFile, "{ isto não é json");
        var f = Feature();
        var (status, json, _) = await Call(f, "POST", "databases/save", Body(("alias", "prod"), ("hosts", "h.example.com"), ("user", "u"), ("password", "p")));
        Assert.Equal(409, status);
        Assert.Contains("não é um JSON válido", (string)json["error"]!);
        Assert.Equal("{ isto não é json", File.ReadAllText(DbFile));
        var (_, list, _) = await Call(f, "GET", "list");
        Assert.False((bool)list["databases"]!["valid"]!);
    }

    [Fact]
    public async Task Removing_a_database_keeps_the_others()
    {
        WriteTerminalFiles();
        var f = Feature();
        Assert.Equal(200, (await Call(f, "POST", "databases/remove", Body(("alias", "prod")))).Status);
        Assert.Equal(404, (await Call(f, "POST", "databases/remove", Body(("alias", "prod")))).Status);
        var servers = JsonNode.Parse(File.ReadAllText(DbFile))!["servers"]!.AsArray();
        Assert.Equal("prod3", (string)servers.Single()!["alias"]!);
    }

    [Fact]
    public async Task Environments_follow_the_terminal_rules()
    {
        WriteTerminalFiles();
        var f = Feature();
        // usuário em minúsculas (como o terminal), savedAt de agora
        var (status, _, raw) = await Call(f, "POST", "environments/save",
            Body(("env", "sandboxefeso"), ("url", "https://sandboxefeso.solvacelabs.com/"), ("user", "AdminCor@SolvaceLabs.com"), ("password", "nova-senha")));
        Assert.Equal(200, status);
        AssertNoSecret(raw);
        var items = JsonNode.Parse(File.ReadAllText(EnvFile))!["environments"]!.AsArray();
        var added = items.Last()!;
        Assert.Equal("admincor@solvacelabs.com", (string)added["user"]!);
        Assert.Equal("nova-senha", (string)added["password"]!);
        Assert.Equal("2026-11-29 10:30", (string)added["savedAt"]!);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(EnvFile)); // 644 de antes vira 600

        // sem chave: vem da URL, como o terminal
        Assert.Equal(200, (await Call(f, "POST", "environments/save", Body(("url", "https://mondelez.solvacelabs.com/"), ("user", "x@y.com"), ("password", "p")))).Status);
        Assert.Contains(JsonNode.Parse(File.ReadAllText(EnvFile))!["environments"]!.AsArray(), e => (string)e!["env"]! == "mondelez");

        // editar sem senha mantém a senha e o savedAt
        Assert.Equal(200, (await Call(f, "POST", "environments/save",
            Body(("originalEnv", "qa"), ("originalUser", "ADMIN@ewcm.com.br"), ("env", "qa"), ("url", "https://qa.solvacelabs.com"), ("user", "admin@ewcm.com.br")))).Status);
        var qa = JsonNode.Parse(File.ReadAllText(EnvFile))!["environments"]!.AsArray().First(e => (string)e!["env"]! == "qa")!;
        Assert.Equal(EnvPassword, (string)qa["password"]!);
        Assert.Equal("2026-11-01 09:00", (string)qa["savedAt"]!);
        Assert.Equal("https://qa.solvacelabs.com", (string)qa["url"]!);

        // duplicado e senha obrigatória no novo
        Assert.Equal(409, (await Call(f, "POST", "environments/save", Body(("env", "qa"), ("url", "https://qa.solvacelabs.com/"), ("user", "admin@ewcm.com.br"), ("password", "p")))).Status);
        Assert.Equal(400, (await Call(f, "POST", "environments/save", Body(("env", "dev"), ("url", "https://devsp.solvacelabs.com/"), ("user", "a@b.com")))).Status);
        Assert.Equal(400, (await Call(f, "POST", "environments/save", Body(("env", "dev"), ("url", "javascript:alert(1)"), ("user", "a@b.com"), ("password", "p")))).Status);

        Assert.Equal(200, (await Call(f, "POST", "environments/remove", Body(("env", "qa"), ("user", "Admin@Ewcm.com.br")))).Status);
        Assert.DoesNotContain(JsonNode.Parse(File.ReadAllText(EnvFile))!["environments"]!.AsArray(), e => (string)e!["env"]! == "qa");
        AssertLogClean();
    }

    [Theory]
    [InlineData(0, "ok")]
    [InlineData(2, "network")]
    [InlineData(3, "auth")]
    [InlineData(4, "missing")]
    [InlineData(1, "error")]
    public async Task Database_test_runs_the_skill_ping_on_the_same_file(int code, string result)
    {
        WriteTerminalFiles();
        _next = (code, $"ERRO ping prod/master: algo\n  detalhe: Login failed password={DbPassword} para {DbPassword}");
        var (status, json, raw) = await Call(Feature(), "POST", "databases/test", Body(("alias", "prod")));

        Assert.Equal(200, status);
        Assert.Equal(result, (string)json["result"]!);
        AssertNoSecret(raw);
        AssertLogClean();
        var run = Assert.Single(_runs);
        Assert.EndsWith(Path.Combine("analisar-bug", "scripts", "sql-query.sh"), run.Script);
        Assert.Equal(["--host", "prod", "-d", "master", "--ping"], run.Args);
        Assert.Equal(DbFile, run.Env["SQLSERVER_CREDENTIALS"]);
    }

    [Theory]
    [InlineData(0, "ok")]
    [InlineData(3, "auth")]
    [InlineData(6, "network")]
    [InlineData(7, "down")]
    [InlineData(2, "unavailable")]
    public async Task Environment_test_tries_the_login_through_env_sh(int code, string result)
    {
        WriteTerminalFiles();
        _next = (code, "LOGIN RECUSADO para admin@ewcm.com.br em qa: senha inválida");
        var (status, json, raw) = await Call(Feature(), "POST", "environments/test", Body(("env", "qa"), ("user", "admin@ewcm.com.br")));

        Assert.Equal(200, status);
        Assert.Equal(result, (string)json["result"]!);
        AssertNoSecret(raw);
        var run = Assert.Single(_runs);
        Assert.EndsWith(Path.Combine("validar-ambiente", "scripts", "env.sh"), run.Script);
        Assert.Equal(["login-check", "qa", "admin@ewcm.com.br", "--url", "https://qa.solvacelabs.com/"], run.Args);
        Assert.Equal(EnvFile, run.Env["PRMAKE_ENV_CREDENTIALS"]);
    }

    [Fact]
    public async Task Tests_of_unknown_accesses_do_not_run_anything()
    {
        WriteTerminalFiles();
        var f = Feature();
        Assert.Equal(404, (await Call(f, "POST", "databases/test", Body(("alias", "nada")))).Status);
        Assert.Equal(404, (await Call(f, "POST", "environments/test", Body(("env", "qa"), ("user", "outro@x.com")))).Status);
        Assert.Empty(_runs);
        Assert.Equal(400, (await Call(f, "POST", "databases/save", "não é json")).Status);
        Assert.Equal(404, (await Call(f, "GET", "databases/save")).Status);
    }

    [Fact]
    public void Clean_removes_the_password_and_keeps_the_tail()
    {
        Assert.Equal("erro •••\npwd=•••", CredentialsLocal.Clean("ok\n\nerro segredo123\npwd=outra", "segredo123")!.Split('\n').TakeLast(2).Aggregate((a, b) => a + "\n" + b));
        Assert.Null(CredentialsLocal.Clean("  ", "x"));
        Assert.Equal("qa", CredentialsLocal.KeyFromUrl("https://qa.solvacelabs.com/"));
    }

    [Theory]
    [InlineData("cat ~/.claude/sqlserver-credentials.json")]
    [InlineData("jq '.servers[0].password' \"$HOME/.claude/sqlserver-credentials.json\"")]
    public void Claude_cannot_read_the_database_password_file(string command) => Assert.NotNull(Guard.Check(command));

    [Theory]
    [InlineData("bash ~/.claude/skills/analisar-bug/scripts/sql-query.sh --host prod -d master --ping")]
    [InlineData("bash ~/.claude/skills/.prmake/prmake-skills.sh db-credentials list")]
    public void Skill_commands_still_pass(string command) => Assert.Null(Guard.Check(command));

    [Fact]
    public void Settings_deny_reading_the_database_password_file()
    {
        Assert.Contains("Read(~/.claude/sqlserver-credentials.json)", File.ReadAllText(ClaudeSettings.Ensure()));
        Assert.Contains("Read(~/.claude/sqlserver-credentials.json)", File.ReadAllText(ClaudeSettings.Ensure(specialist: true)));
        Assert.Contains("Read(~/.claude/sqlserver-credentials.json)", File.ReadAllText(ClaudeSettings.EnsureBaseAsk()));
    }

    /// <summary>Servidor de verdade (porta livre): hello anuncia "credentials", token exigido, CORS só do PRMake, senha nunca volta.</summary>
    [Fact]
    public async Task Live_server_saves_and_lists_through_the_local_channel()
    {
        WriteTerminalFiles();
        var port = FreePort();
        var config = new AgentConfig { LiveViewPort = port, LiveViewOrigins = ["http://localhost:4200"] };
        var channel = new LocalChannel([Feature()], new Verifier(), "mac-teste");
        using var stop = new CancellationTokenSource();
        var server = new LiveView(config, channel).RunAsync(stop.Token);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            var hello = await SendAsync(http, HttpMethod.Get, "/local/hello", null, null, wait: true);
            Assert.Contains("credentials", hello.Body);

            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, HttpMethod.Get, "/local/credentials/list", null, null)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Get, "/local/credentials/list", "outro", null)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, HttpMethod.Get, "/local/credentials/list", "bom", null, origin: "https://evil.example")).Status);

            using (var pre = new HttpRequestMessage(HttpMethod.Options, "/local/credentials/databases/save"))
            {
                pre.Headers.Add("Origin", "http://localhost:4200");
                pre.Headers.Add("Access-Control-Request-Method", "POST");
                pre.Headers.Add("Access-Control-Request-Private-Network", "true");
                using var r = await http.SendAsync(pre);
                Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
                Assert.Equal("true", r.Headers.GetValues("Access-Control-Allow-Private-Network").Single());
            }

            var save = await SendAsync(http, HttpMethod.Post, "/local/credentials/databases/save", "bom",
                "{\"alias\":\"prod4\",\"hosts\":\"p4.example.com\",\"user\":\"leitura\",\"password\":\"nova-senha\"}");
            Assert.Equal(HttpStatusCode.OK, save.Status);
            var list = await SendAsync(http, HttpMethod.Get, "/local/credentials/list", "bom", null);
            Assert.Equal(HttpStatusCode.OK, list.Status);
            Assert.Contains("prod4", list.Body);
            AssertNoSecret(save.Body + list.Body);
            Assert.Equal("no-store", list.CacheControl);
            Assert.Contains("nova-senha", File.ReadAllText(DbFile));
            AssertLogClean();
        }
        finally
        {
            stop.Cancel();
            await server;
        }
    }

    private sealed class Verifier : ILocalTokenVerifier
    {
        public Task<DateTimeOffset?> VerifyAsync(string token, string purpose, CancellationToken ct) =>
            Task.FromResult<DateTimeOffset?>(token == "bom" && purpose == CredentialsLocal.PurposeName ? DateTimeOffset.UtcNow.AddMinutes(5) : null);
    }

    private static async Task<(HttpStatusCode Status, string Body, string? CacheControl)> SendAsync(HttpClient http, HttpMethod method, string path,
        string? token, string? body, string origin = "http://localhost:4200", bool wait = false)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                using var request = new HttpRequestMessage(method, path);
                request.Headers.Add("Origin", origin);
                if (token is not null) request.Headers.Add(LocalChannel.TokenHeader, token);
                if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await http.SendAsync(request);
                return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.CacheControl?.ToString());
            }
            catch (HttpRequestException) when (wait && i < 50)
            {
                await Task.Delay(100);
            }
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
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, object?>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(string[]))]
internal partial class TestJson : System.Text.Json.Serialization.JsonSerializerContext;
