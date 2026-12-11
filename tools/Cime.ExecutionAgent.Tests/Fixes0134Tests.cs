using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>0134: códigos de correção, CLI da AWS (passo opcional + correções), canal local e o script da aws-deploy.</summary>
public class Fixes0134Tests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("agent-0134-").FullName;

    public Fixes0134Tests() => Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", _home);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", null);
        Environment.SetEnvironmentVariable("AWS_CONFIG_FILE", null);
        try { Directory.Delete(_home, true); } catch (IOException) { }
    }

    private sealed class FakeHost : ISetupHost
    {
        public bool IsMac { get; init; }
        public bool IsWindows { get; init; }
        public bool IsLinux { get; init; }
        public bool IsArm64 { get; init; } = true;
        public string Home { get; init; } = "/Users/ana";
        public Dictionary<string, string> Tools { get; } = new();
        public HashSet<string> Files { get; } = new();
        public List<string> Commands { get; } = new();
        public List<string> TerminalCommands { get; } = new();
        public Func<string, IReadOnlyList<string>, (int, string)> Reply { get; set; } = (_, _) => (0, "");
        public Action<string>? OnRun { get; set; }

        public string? Which(string name) => Tools.GetValueOrDefault(name);
        public bool FileExists(string path) => Files.Contains(path);

        public Task<(int Code, string Output)> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct,
            IReadOnlyDictionary<string, string>? env = null)
        {
            var line = file + " " + string.Join(' ', args);
            Commands.Add(line);
            OnRun?.Invoke(line);
            return Task.FromResult(Reply(file, args));
        }

        public Task<(int Code, string Output)> RunInTerminalAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
        {
            TerminalCommands.Add(file + " " + string.Join(' ', args));
            return Task.FromResult(Reply(file, args));
        }

        public Task<bool> DownloadAsync(string url, string target, CancellationToken ct)
        {
            Commands.Add("download " + url);
            return Task.FromResult(true);
        }

        public Task<string?> GetTextAsync(string url, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    // ── códigos ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Tag_parse_and_script_output_map_to_the_fix_prefix()
    {
        Assert.Equal("[fix:aws-cli-missing] sem CLI", FixCodes.Tag(FixCodes.AwsCliMissing, "sem CLI"));
        Assert.Equal("[fix:aws-cli-missing] sem CLI", FixCodes.Tag(FixCodes.AwsCliSlow, "[fix:aws-cli-missing] sem CLI"));
        Assert.Equal(("aws-cli-slow", "demorou"), FixCodes.Parse("[fix:aws-cli-slow] demorou"));
        Assert.Equal(((string?)null, "texto"), FixCodes.Parse("texto"));

        var output = "coletando…\nTraceback?\nERRO[aws-sso-expired]: o login da AWS (perfil default) venceu — clique em Entrar na AWS\n";
        Assert.Equal("[fix:aws-sso-expired] O login da AWS (perfil default) venceu — clique em Entrar na AWS", FixCodes.FromScriptOutput(output));
        Assert.Equal("ERRO: sem token do PRMake", FixCodes.FromScriptOutput("x\nERRO: sem token do PRMake"));
        Assert.Equal("ERRO[inventado]: x", FixCodes.FromScriptOutput("ERRO[inventado]: x"));
    }

    [Theory]
    [InlineData("aws-cli-missing", "aws", "aws-cli-missing")]
    [InlineData("aws-sso-expired", "aws", "aws-sso-expired")]
    [InlineData("claude-missing", "claude", null)]
    [InlineData("claude-login", "claude-login", "claude-login")]
    [InlineData("mcp-auth", "mcp", "claude-connect")]
    [InlineData("gh-missing", "deps", null)]
    [InlineData("skills-missing", "skills", null)]
    [InlineData("repos-missing", "repos", null)]
    public void Catalog_maps_each_code_to_the_step_that_fixes_it(string code, string step, string? action) =>
        Assert.Equal((step, action), FixCatalog.Resolve(code)!.Value);

    [Fact]
    public void Unknown_code_has_no_fix_and_actions_map_back_to_codes()
    {
        Assert.Null(FixCatalog.Resolve("nada"));
        Assert.Equal(FixCodes.McpAuth, FixCatalog.CodeOfAction(McpStep.ActionConnect));
        Assert.Equal(FixCodes.ClaudeLogin, FixCatalog.CodeOfAction(ClaudeLoginStep.ActionLogin));
        Assert.Equal(FixCodes.AwsCliMissing, FixCatalog.CodeOfAction(FixCodes.AwsCliMissing));
        Assert.Null(FixCatalog.CodeOfAction(DepsStep.ActionXcode));
    }

    // ── CLI da AWS ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Aws_step_is_optional_and_reports_missing_slow_or_ok()
    {
        var host = new FakeHost { IsMac = true };
        var step = new AwsCliStep(host);
        Assert.True(step.Optional);
        Assert.False(step.Automatic);
        Assert.Equal((SetupCheck.NeedsUser, FixCodes.AwsCliMissing), Pair(await step.CheckAsync(CancellationToken.None)));

        host.Tools["aws"] = "/usr/local/bin/aws";
        host.Reply = (_, _) => (-2, "tempo esgotado");
        Assert.Equal((SetupCheck.NeedsUser, FixCodes.AwsCliSlow), Pair(await step.CheckAsync(CancellationToken.None)));

        host.Reply = (_, _) => (0, "aws-cli/2.17.0 Python/3.12");
        var ok = await step.CheckAsync(CancellationToken.None);
        Assert.Equal(SetupCheck.Ok, ok.Status);
        Assert.Contains("aws-cli/2.17.0", ok.Message);
        Assert.Equal(SetupCheck.Ok, (await step.RunAsync(FixCodes.AwsCliSlow, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Install_on_mac_uses_brew_when_present()
    {
        var host = new FakeHost { IsMac = true };
        host.Tools["brew"] = "/opt/homebrew/bin/brew";
        host.OnRun = line => { if (line.Contains("install awscli")) host.Tools["aws"] = "/opt/homebrew/bin/aws"; };
        var result = await new AwsCliStep(host).RunAsync(FixCodes.AwsCliMissing, CancellationToken.None);
        Assert.Contains("/opt/homebrew/bin/brew install awscli", host.Commands);
        Assert.Equal(SetupCheck.Ok, result.Status);
    }

    [Fact]
    public async Task Install_on_mac_without_brew_downloads_the_pkg_and_asks_the_admin_password()
    {
        var host = new FakeHost { IsMac = true };
        host.OnRun = line => { if (line.StartsWith("/usr/bin/osascript", StringComparison.Ordinal)) host.Files.Add("/usr/local/bin/aws"); };
        var result = await new AwsCliStep(host).RunAsync(FixCodes.AwsCliMissing, CancellationToken.None);
        Assert.Contains("download " + AwsCliStep.PkgUrl, host.Commands);
        Assert.Contains(host.Commands, c => c.StartsWith("/usr/bin/osascript", StringComparison.Ordinal) && c.Contains("installer -pkg")
                                             && c.Contains("administrator privileges"));
        Assert.Equal(SetupCheck.Ok, result.Status);

        var cancelled = new FakeHost { IsMac = true, Reply = (f, _) => f == "/usr/bin/osascript" ? (1, "User canceled. (-128)") : (0, "") };
        var again = await new AwsCliStep(cancelled).RunAsync(FixCodes.AwsCliMissing, CancellationToken.None);
        Assert.Equal((SetupCheck.NeedsUser, FixCodes.AwsCliMissing), Pair(again));
        Assert.Contains("cancelada", again.Message);
    }

    [Fact]
    public async Task Install_on_windows_uses_winget_and_linux_asks_the_admin()
    {
        var win = new FakeHost { IsWindows = true, Home = "C:\\Users\\ana" };
        win.OnRun = line => { if (line.Contains("Amazon.AWSCLI")) win.Tools["aws"] = "C:\\Program Files\\Amazon\\AWSCLIV2\\aws.exe"; };
        Assert.Equal(SetupCheck.Ok, (await new AwsCliStep(win).RunAsync(FixCodes.AwsCliMissing, CancellationToken.None)).Status);
        Assert.Contains(win.Commands, c => c.StartsWith("winget install --id Amazon.AWSCLI -e --silent", StringComparison.Ordinal));

        var linux = new FakeHost { IsLinux = true, Home = "/home/ana" };
        var r = await new AwsCliStep(linux).RunAsync(FixCodes.AwsCliMissing, CancellationToken.None);
        Assert.Equal((SetupCheck.NeedsUser, FixCodes.AwsCliMissing), Pair(r));
        Assert.Empty(linux.Commands);
    }

    [Fact]
    public async Task Sso_login_runs_in_a_terminal_for_the_sso_profile_and_without_sso_asks_for_access()
    {
        var config = Path.Combine(_home, "aws-config");
        await File.WriteAllTextAsync(config, "[profile toolkit]\nregion = us-east-1\n[profile solvace]\nsso_session = solvace\n[default]\nsso_start_url = https://x.awsapps.com/start\n");
        Environment.SetEnvironmentVariable("AWS_CONFIG_FILE", config);
        Assert.Equal(["default", "solvace"], AwsCliStep.SsoProfiles(_home));

        var host = new FakeHost { IsMac = true };
        host.Tools["aws"] = "/usr/local/bin/aws";
        var ok = await new AwsCliStep(host).RunAsync(FixCodes.AwsSsoExpired, CancellationToken.None);
        Assert.Equal(["/usr/local/bin/aws sso login --profile default"], host.TerminalCommands);
        Assert.Equal(SetupCheck.Ok, ok.Status);

        await File.WriteAllTextAsync(config, "[default]\nregion = us-east-1\n");
        var none = await new AwsCliStep(host).RunAsync(FixCodes.AwsNoProfile, CancellationToken.None);
        Assert.Equal((SetupCheck.NeedsUser, FixCodes.AwsNoProfile), Pair(none));
    }

    // ── execução e canal local ───────────────────────────────────────────────────────────────────

    private sealed class FakeStep(string id, bool optional = false) : ISetupStep
    {
        public string Id => id;
        public string Label => id;
        public bool Automatic => false;
        public bool Optional => optional;
        public TaskCompletionSource Hold { get; } = new();
        public List<string?> Actions { get; } = new();
        public SetupCheck Result { get; set; } = new(SetupCheck.Ok, "feito");

        public Task<SetupCheck> CheckAsync(CancellationToken ct) => Task.FromResult(new SetupCheck(SetupCheck.NeedsUser, "falta", FixCodes.AwsCliMissing));

        public async Task<SetupCheck> RunAsync(string? action, CancellationToken ct)
        {
            Actions.Add(action);
            await Hold.Task;
            return Result;
        }
    }

    private static LocalRequest Req(string method, string action, string body = "") => new(method, action, "", body, "t");

    private static JsonElement Json(LocalResponse r) => JsonDocument.Parse(Encoding.UTF8.GetString(r.Body)).RootElement;

    [Fact]
    public async Task Fix_endpoints_run_one_at_a_time_and_report_the_result()
    {
        var aws = new FakeStep("aws", optional: true);
        var local = new SetupLocal(new SetupEngine([aws]));

        Assert.Equal(404, (await local.HandleAsync(Req("POST", "fix", "{\"code\":\"inventado\"}"), CancellationToken.None)).Status);
        Assert.Equal(400, (await local.HandleAsync(Req("POST", "fix", "{}"), CancellationToken.None)).Status);
        var start = await local.HandleAsync(Req("POST", "fix", "{\"code\":\"aws-cli-missing\"}"), CancellationToken.None);
        Assert.Equal(200, start.Status);
        Assert.True(Json(start).GetProperty("started").GetBoolean());
        Assert.Equal(409, (await local.HandleAsync(Req("POST", "fix", "{\"code\":\"aws-sso-expired\"}"), CancellationToken.None)).Status);

        var running = Json(await local.HandleAsync(Req("GET", "fix/aws-cli-missing"), CancellationToken.None));
        Assert.True(running.GetProperty("running").GetBoolean());

        aws.Result = new SetupCheck(SetupCheck.NeedsUser, "falta o login da AWS", FixCodes.AwsSsoExpired);
        aws.Hold.SetResult();
        JsonElement done = default;
        for (var i = 0; i < 100; i++)
        {
            done = Json(await local.HandleAsync(Req("GET", "fix/aws-cli-missing"), CancellationToken.None));
            if (!done.GetProperty("running").GetBoolean()) break;
            await Task.Delay(20);
        }
        Assert.Equal(SetupCheck.NeedsUser, done.GetProperty("status").GetString());
        Assert.Equal("[fix:aws-sso-expired] falta o login da AWS", done.GetProperty("message").GetString());
        Assert.Equal(["aws-cli-missing"], aws.Actions);
        Assert.Equal(404, (await local.HandleAsync(Req("GET", "fix/inventado"), CancellationToken.None)).Status);

        var status = Json(await local.HandleAsync(Req("GET", "status"), CancellationToken.None));
        var step = status.GetProperty("steps")[0];
        Assert.True(step.GetProperty("optional").GetBoolean());
    }

    [Fact]
    public void Claude_logged_out_errors_are_recognized()
    {
        Assert.True(JobRunner.IsClaudeLoggedOut("Invalid API key · Please run /login"));
        Assert.True(JobRunner.IsClaudeLoggedOut("You are not logged in"));
        Assert.False(JobRunner.IsClaudeLoggedOut("network error"));
    }

    // ── script da aws-deploy (python de verdade, "aws" falso no PATH) ───────────────────────────────

    private static string Script => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "skills", "aws-deploy", "scripts"));

    private (int Code, string Output) PickProfile(string? fakeAws, string extraEnv = "")
    {
        var bin = Path.Combine(_home, "bin-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(bin);
        if (fakeAws is not null)
        {
            var aws = Path.Combine(bin, "aws");
            File.WriteAllText(aws, "#!/bin/sh\n" + fakeAws + "\n");
            File.SetUnixFileMode(aws, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var psi = new ProcessStartInfo("/bin/sh", ["-c", $"{extraEnv} PATH='{bin}:/usr/bin:/bin' python3 -c 'import aws_deploy; aws_deploy.pick_profile()'"])
        {
            WorkingDirectory = Script, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        psi.Environment.Remove("AWS_PROFILE");
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(60_000);
        return (p.ExitCode, output);
    }

    [Fact]
    public void Script_reports_each_aws_problem_with_its_code()
    {
        if (OperatingSystem.IsWindows() || !File.Exists(Path.Combine(Script, "aws_deploy.py"))) return;

        Assert.Contains("ERRO[aws-cli-missing]", PickProfile(null).Output);

        var slow = PickProfile("sleep 5", "PRMAKE_AWS_CLI_TIMEOUT=1");
        Assert.Contains("ERRO[aws-cli-slow]", slow.Output);
        Assert.DoesNotContain("Traceback", slow.Output);

        const string expired = """
            case "$1" in
              configure) echo default ;;
              sts) echo "Error when retrieving token from sso: Token has expired and refresh failed" >&2; exit 255 ;;
            esac
            """;
        var sso = PickProfile(expired);
        Assert.Contains("ERRO[aws-sso-expired]", sso.Output);
        Assert.Contains("perfil default", sso.Output);

        const string otherAccount = """
            case "$1" in
              configure) echo default ;;
              sts) echo '{"Account": "111111111111"}' ;;
            esac
            """;
        var none = PickProfile(otherAccount);
        Assert.Contains("ERRO[aws-no-profile]", none.Output);
        Assert.Contains("367983645102", none.Output);
    }

    private static (string, string?) Pair(SetupCheck c) => (c.Status, c.Action);
}
