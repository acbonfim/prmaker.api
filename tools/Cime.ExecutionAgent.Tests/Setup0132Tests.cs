using System.Text;
using System.Text.Json;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>
/// 0132: instalação por cliques — pareamento pela tela "Permitir" (código no terminal, espera o Permitir, grava a credencial),
/// PATH do serviço e a preparação da máquina (passos, ordem, uma execução por vez, canal local <c>setup</c>).
/// </summary>
[Collection("env")]
public class Setup0132Tests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("agent-0132-").FullName;

    public Setup0132Tests() => Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", _home);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", null);
        try { Directory.Delete(_home, true); } catch (IOException) { }
    }

    // ── pareamento ───────────────────────────────────────────────────────────────────────────────

    private sealed class FakePairApi(params (int Status, PairPollResponse? Body)[] polls) : IPairApi
    {
        public int Polls;
        public PairStartRequest? Started;

        public Task<PairStartResponse> StartAsync(PairStartRequest request, CancellationToken ct)
        {
            Started = request;
            return Task.FromResult(new PairStartResponse
            {
                PairingId = "p1", DeviceSecret = "s3cr3t", UserCode = "ABCD-2345",
                VerificationUrl = "https://app.softhouse.app.br/maquina/conectar?code=ABCD-2345", ExpiresIn = 900, Interval = 3
            });
        }

        public Task<(int Status, PairPollResponse? Body)> PollAsync(PairPollRequest request, CancellationToken ct)
        {
            Assert.Equal("p1", request.PairingId);
            Assert.Equal("s3cr3t", request.DeviceSecret);
            var i = Math.Min(Polls++, polls.Length - 1);
            return Task.FromResult(polls[i]);
        }
    }

    private static readonly PairPollResponse Pending = new() { Status = "pending" };

    [Fact]
    public async Task Pairing_waits_for_Permitir_and_saves_the_credential()
    {
        var worker = Guid.NewGuid();
        var api = new FakePairApi((202, Pending), (202, Pending), (200, new PairPollResponse
        {
            Status = "approved", Token = "exec-token", Worker = new WorkerInfo { Id = worker, Name = "MacBook da Ana" },
            LiveViewOrigins = ["https://app.softhouse.app.br", "https://novo.softhouse.app.br/"]
        }));
        var printed = new List<string>();
        string? opened = null;
        var delays = new List<TimeSpan>();
        var config = new AgentConfig();

        var outcome = await Pairing.RunAsync(config, "https://api.softhouse.app.br", api,
            new PairStartRequest { Host = "mac", Name = "MacBook da Ana" }, url => { opened = url; return true; }, printed.Add,
            (d, _) => { delays.Add(d); return Task.CompletedTask; });

        Assert.Equal(0, outcome.ExitCode);
        Assert.Contains("MacBook da Ana", outcome.Message);
        Assert.Contains(printed, l => l.Contains("ABCD-2345"));
        Assert.Equal("https://app.softhouse.app.br/maquina/conectar?code=ABCD-2345", opened);
        Assert.Equal(3, api.Polls);
        Assert.All(delays, d => Assert.Equal(TimeSpan.FromSeconds(3), d));

        var saved = ConfigStore.Load();
        Assert.Equal("exec-token", saved.Token);
        Assert.Equal(worker, saved.WorkerId);
        Assert.Equal("MacBook da Ana", saved.Name);
        Assert.Equal("https://api.softhouse.app.br/api/v1", saved.ApiBase);
        Assert.True(saved.SetupPending);
        Assert.Contains("https://novo.softhouse.app.br", saved.LiveViewOrigins);
        Assert.Single(saved.LiveViewOrigins, o => o == "https://app.softhouse.app.br");
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Paths.Config));
    }

    [Theory]
    [InlineData(410, "denied", "negada")]
    [InlineData(410, "expired", "venceu")]
    [InlineData(410, "used", "já foi usado")]
    public async Task Pairing_denied_or_expired_exits_3(int status, string state, string message)
    {
        var api = new FakePairApi((202, Pending), (status, new PairPollResponse { Status = state }));
        var outcome = await Pairing.RunAsync(new AgentConfig(), "https://api", api, new PairStartRequest { Host = "h" }, null, _ => { },
            (_, _) => Task.CompletedTask);
        Assert.Equal(3, outcome.ExitCode);
        Assert.Contains(message, outcome.Message);
        Assert.Null(ConfigStore.Load().Token);
    }

    [Fact]
    public async Task Pairing_slows_down_on_429_and_gives_up_after_the_deadline()
    {
        var api = new FakePairApi((429, null), (202, Pending));
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var delays = new List<TimeSpan>();
        var outcome = await Pairing.RunAsync(new AgentConfig(), "https://api", api, new PairStartRequest { Host = "h" }, null, _ => { },
            (d, _) => { delays.Add(d); time.Advance(TimeSpan.FromMinutes(5)); return Task.CompletedTask; }, time);
        Assert.Equal(3, outcome.ExitCode);
        Assert.Contains("a tempo", outcome.Message);
        Assert.Equal(TimeSpan.FromSeconds(3), delays[0]);
        Assert.Equal(TimeSpan.FromSeconds(8), delays[1]);
    }

    [Theory]
    [InlineData("https://api.softhouse.app.br/api/v1", "https://api.softhouse.app.br")]
    [InlineData("https://api.softhouse.app.br/", "https://api.softhouse.app.br")]
    [InlineData("http://localhost:5083/api/v1/", "http://localhost:5083")]
    public void Origin_without_api_prefix(string input, string origin)
    {
        Assert.Equal(origin, Pairing.OriginOf(input));
        Assert.Equal(origin + "/api/v1", Pairing.ApiBaseOf(input));
    }

    // ── PATH do serviço ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Service_path_keeps_current_and_adds_the_usual_places_once()
    {
        var path = ServicePath.Compose("/usr/bin:/bin:/opt/homebrew/bin/", "/Users/ana", false).Split(':');
        Assert.Equal("/usr/bin", path[0]);
        Assert.Contains("/usr/local/bin", path);
        Assert.Contains("/Users/ana/.local/bin", path);
        Assert.Contains("/Users/ana/bin", path);
        Assert.Contains("/usr/sbin", path);
        Assert.Single(path, p => p.TrimEnd('/') == "/opt/homebrew/bin");
        Assert.Single(path, p => p == "/usr/bin");

        var win = ServicePath.Compose(@"C:\Windows\system32", @"C:\Users\ana", true, @"C:\Users\ana\AppData\Local", @"C:\Program Files").Split(';');
        Assert.Equal(@"C:\Windows\system32", win[0]);
        Assert.Contains(win, p => p.EndsWith(Path.Combine("Git", "usr", "bin")));
        Assert.Contains(win, p => p.EndsWith(Path.Combine("WinGet", "Links")));
        Assert.Equal(win.Length, win.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    // ── passos ───────────────────────────────────────────────────────────────────────────────────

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
        public Func<string, IReadOnlyList<string>, (int, string)> Reply { get; set; } = (_, _) => (0, "");

        public string? Which(string name) => Tools.GetValueOrDefault(name);
        public bool FileExists(string path) => Files.Contains(path);

        public Task<(int Code, string Output)> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct,
            IReadOnlyDictionary<string, string>? env = null)
        {
            Commands.Add(file + " " + string.Join(' ', args));
            return Task.FromResult(Reply(file, args));
        }

        public Task<bool> DownloadAsync(string url, string target, CancellationToken ct)
        {
            Commands.Add("download " + url);
            Files.Add(target);
            return Task.FromResult(true);
        }

        public Task<string?> GetTextAsync(string url, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task Mac_without_apple_tools_asks_the_person_and_the_button_opens_the_dialog()
    {
        var host = new FakeHost { IsMac = true, Reply = (f, _) => f == "xcode-select" ? (2, "error") : (0, "") };
        host.Tools["git"] = "/usr/bin/git";
        host.Tools["python3"] = "/usr/bin/python3";
        var step = new DepsStep(host);

        var check = await step.CheckAsync(CancellationToken.None);
        Assert.Equal(SetupCheck.NeedsUser, check.Status);
        Assert.Equal(DepsStep.ActionXcode, check.Action);

        var run = await step.RunAsync(DepsStep.ActionXcode, CancellationToken.None);
        Assert.Contains("xcode-select --install", host.Commands);
        Assert.Equal(SetupCheck.NeedsUser, run.Status);
    }

    [Fact]
    public async Task Mac_with_brew_installs_what_is_missing_without_asking()
    {
        var host = new FakeHost { IsMac = true };
        host.Tools["brew"] = "/opt/homebrew/bin/brew";
        host.Tools["git"] = "/usr/bin/git";
        host.Tools["python3"] = "/usr/bin/python3";
        host.Tools["gh"] = "/opt/homebrew/bin/gh";
        host.Tools["ffmpeg"] = "/opt/homebrew/bin/ffmpeg";
        var step = new DepsStep(host);

        Assert.Equal(SetupCheck.Pending, (await step.CheckAsync(CancellationToken.None)).Status);
        host.Reply = (f, args) =>
        {
            if (f.EndsWith("brew") && args.Contains("jq")) host.Tools["jq"] = "/opt/homebrew/bin/jq";
            return (0, "");
        };
        var run = await step.RunAsync(null, CancellationToken.None);
        Assert.Contains("/opt/homebrew/bin/brew install jq", host.Commands);
        Assert.Equal(SetupCheck.Ok, run.Status);
    }

    [Fact]
    public async Task Mac_without_brew_downloads_jq_into_local_bin()
    {
        var host = new FakeHost { IsMac = true, IsArm64 = true };
        foreach (var t in new[] { "git", "python3", "gh", "ffmpeg" }) host.Tools[t] = "/opt/homebrew/bin/" + t;
        var run = await new DepsStep(host).RunAsync(null, CancellationToken.None);
        Assert.Contains("download https://github.com/jqlang/jq/releases/latest/download/jq-macos-arm64", host.Commands);
        Assert.Contains($"chmod +x {Path.Combine("/Users/ana", ".local", "bin", "jq")}", host.Commands);
        Assert.Equal(SetupCheck.Ok, run.Status);
    }

    [Fact]
    public async Task Windows_uses_winget_per_user()
    {
        var host = new FakeHost { IsWindows = true, Home = @"C:\Users\ana" };
        host.Tools["jq"] = "jq.exe";
        host.Tools["py"] = @"C:\Python\py.exe";
        host.Tools["bash"] = @"C:\Program Files\Git\bin\bash.exe";
        host.Tools["ffmpeg"] = "ffmpeg.exe";
        await new DepsStep(host).RunAsync(null, CancellationToken.None);
        Assert.Contains(host.Commands, c => c.StartsWith("winget install -e --id GitHub.cli") && c.EndsWith("--scope user"));
    }

    [Fact]
    public async Task Linux_without_python_names_the_packages()
    {
        var host = new FakeHost { IsLinux = true, Home = "/home/ana" };
        host.Tools["git"] = "/usr/bin/git";
        var check = await new DepsStep(host).CheckAsync(CancellationToken.None);
        Assert.Equal(SetupCheck.NeedsUser, check.Status);
        Assert.Contains("sudo apt-get install -y", check.Message);
        Assert.Contains("python3", check.Message);
        Assert.Null(check.Action);
    }

    [Theory]
    [InlineData(0, "Logged in as ana@solvace.com", true)]
    [InlineData(0, "{\"loggedIn\": false}", false)]
    [InlineData(1, "Not logged in", false)]
    [InlineData(0, "No auth configured", false)]
    public void Claude_login_reading(int code, string output, bool logged) =>
        Assert.Equal(logged, ClaudeLoginStep.IsLoggedIn(code, output));

    [Fact]
    public async Task Claude_login_button_runs_auth_login()
    {
        var logged = false;
        var host = new FakeHost
        {
            IsMac = true,
            Reply = (_, args) =>
            {
                if (args.Contains("login")) logged = true;
                return args.Contains("status") ? (logged ? 0 : 1, logged ? "Logged in" : "Not logged in") : (0, "");
            }
        };
        var step = new ClaudeLoginStep(host, () => "/Users/ana/.local/bin/claude");
        var check = await step.CheckAsync(CancellationToken.None);
        Assert.Equal((SetupCheck.NeedsUser, ClaudeLoginStep.ActionLogin), (check.Status, check.Action));
        var run = await step.RunAsync(ClaudeLoginStep.ActionLogin, CancellationToken.None);
        Assert.Contains("/Users/ana/.local/bin/claude auth login --claudeai", host.Commands);
        Assert.Equal(SetupCheck.Ok, run.Status);
    }

    [Fact]
    public async Task Skills_install_uses_the_short_key_and_never_prompts()
    {
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.Combine(_home, "claude"));
        try
        {
            var host = new FakeHost { IsMac = true };
            IReadOnlyDictionary<string, string>? env = null;
            var step = new SkillsStep(new EnvSpy(host, e => env = e), _ => Task.FromResult<string?>("short-key"),
                (token, _) => Task.FromResult<string?>(token == "short-key" ? "#!/usr/bin/env bash\necho ok\n" : null), () => "/bin/bash");
            host.Reply = (_, args) =>
            {
                if (args.Contains("install")) { host.Files.Add(SkillsStep.ToolPath); host.Files.Add(SkillsStep.MarkerSkill); }
                return (0, "");
            };
            var run = await step.RunAsync(null, CancellationToken.None);
            Assert.Equal(SetupCheck.Ok, run.Status);
            Assert.True(File.Exists(SkillsStep.ToolPath));
            Assert.Contains($"/bin/bash {SkillsStep.ToolPath} install --quiet", host.Commands);
            Assert.Equal("short-key", env!["PRMAKE_TOKEN"]);
            Assert.Equal("1", env["PRMAKE_NO_PROMPT"]);
            Assert.Equal("0", env["PRMAKE_AGENT"]);
            Assert.Equal("0", env["PRMAKE_GITHUB"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", null);
        }
    }

    private sealed class EnvSpy(FakeHost inner, Action<IReadOnlyDictionary<string, string>?> spy) : ISetupHost
    {
        public bool IsMac => inner.IsMac;
        public bool IsWindows => inner.IsWindows;
        public bool IsLinux => inner.IsLinux;
        public bool IsArm64 => inner.IsArm64;
        public string Home => inner.Home;
        public string? Which(string name) => inner.Which(name);
        public bool FileExists(string path) => inner.FileExists(path);
        public Task<(int Code, string Output)> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct,
            IReadOnlyDictionary<string, string>? env = null)
        {
            spy(env);
            return inner.RunAsync(file, args, timeout, ct, env);
        }
        public Task<bool> DownloadAsync(string url, string target, CancellationToken ct) => inner.DownloadAsync(url, target, ct);
        public Task<string?> GetTextAsync(string url, CancellationToken ct) => inner.GetTextAsync(url, ct);
    }

    // ── leitor de vídeos (ffmpeg): instala sozinho, sem senha ────────────────────────────────────

    [Fact]
    public async Task Ffmpeg_on_mac_without_brew_downloads_the_notarized_builds_into_local_bin()
    {
        var host = new FakeHost { IsMac = true, IsArm64 = true };
        var step = new FfmpegStep(host);
        Assert.True(step.Optional);
        Assert.True(step.Automatic);
        Assert.Equal(SetupCheck.Pending, (await step.CheckAsync(CancellationToken.None)).Status);

        host.Reply = (f, args) =>
        {
            if (f == "unzip") host.Files.Add(Path.Combine(args[^1], args[3]));
            return (0, "");
        };
        var run = await step.RunAsync(null, CancellationToken.None);

        Assert.Contains("download " + FfmpegStep.MacUrl(true, "ffmpeg"), host.Commands);
        Assert.Contains("download " + FfmpegStep.MacUrl(true, "ffprobe"), host.Commands);
        Assert.Contains($"chmod +x {Path.Combine("/Users/ana", ".local", "bin", "ffprobe")}", host.Commands);
        Assert.DoesNotContain(host.Commands, c => c.Contains("sudo") || c.Contains("osascript"));
        Assert.Equal(SetupCheck.Ok, run.Status);
    }

    [Fact]
    public async Task Ffmpeg_uses_brew_or_winget_when_there_is_one_and_skips_when_installed()
    {
        var mac = new FakeHost { IsMac = true };
        mac.Tools["brew"] = "/opt/homebrew/bin/brew";
        mac.Reply = (f, args) =>
        {
            if (f.EndsWith("brew")) { mac.Tools["ffmpeg"] = "/opt/homebrew/bin/ffmpeg"; mac.Tools["ffprobe"] = "/opt/homebrew/bin/ffprobe"; }
            return (0, "");
        };
        Assert.Equal(SetupCheck.Ok, (await new FfmpegStep(mac).RunAsync(null, CancellationToken.None)).Status);
        Assert.Contains("/opt/homebrew/bin/brew install ffmpeg", mac.Commands);
        Assert.DoesNotContain(mac.Commands, c => c.StartsWith("download"));

        var win = new FakeHost { IsWindows = true, Home = @"C:\Users\ana" };
        await new FfmpegStep(win).RunAsync(null, CancellationToken.None);
        Assert.Contains(win.Commands, c => c.StartsWith("winget install -e --id Gyan.FFmpeg") && c.EndsWith("--scope user"));

        var ready = new FakeHost { IsLinux = true, Home = "/home/ana" };
        ready.Tools["ffmpeg"] = "/usr/bin/ffmpeg";
        ready.Tools["ffprobe"] = "/usr/bin/ffprobe";
        Assert.Equal(SetupCheck.Ok, (await new FfmpegStep(ready).RunAsync(null, CancellationToken.None)).Status);
        Assert.Empty(ready.Commands);
    }

    [Fact]
    public async Task Ffmpeg_failure_is_plain_and_the_engine_retries_it_alone_in_the_background()
    {
        var linux = new FakeHost { IsLinux = true, Home = "/home/ana" };
        var failed = await new FfmpegStep(linux).RunAsync(null, CancellationToken.None);
        Assert.Contains("download " + FfmpegStep.LinuxUrl(true), linux.Commands);
        Assert.Equal(SetupCheck.Error, failed.Status);
        Assert.Contains("tenta de novo sozinho", failed.Message);

        var ffmpeg = new FakeStep(FfmpegStep.StepId, true, new SetupCheck(SetupCheck.Pending), new SetupCheck(SetupCheck.Ok));
        var other = new FakeStep("deps", true, new SetupCheck(SetupCheck.Pending), new SetupCheck(SetupCheck.Ok));
        var engine = new SetupEngine([other, ffmpeg]);
        await engine.EnsureAsync(FfmpegStep.StepId, CancellationToken.None);
        Assert.Single(ffmpeg.Runs);
        Assert.Empty(other.Runs);
        await engine.EnsureAsync(FfmpegStep.StepId, CancellationToken.None);
        Assert.Single(ffmpeg.Runs);
        Assert.False(engine.Running);
    }

    // ── motor e canal local ──────────────────────────────────────────────────────────────────────

    private sealed class FakeStep(string id, bool automatic, SetupCheck initial, SetupCheck afterRun, TaskCompletionSource? gate = null) : ISetupStep
    {
        public string Id => id;
        public string Label => "Passo " + id;
        public bool Automatic => automatic;
        public SetupCheck State = initial;
        public List<string?> Runs { get; } = new();
        public Task<SetupCheck> CheckAsync(CancellationToken ct) => Task.FromResult(State);
        public async Task<SetupCheck> RunAsync(string? action, CancellationToken ct)
        {
            Runs.Add(action);
            if (gate is not null) await gate.Task;
            State = afterRun;
            return afterRun;
        }
    }

    [Fact]
    public async Task Run_all_does_only_the_automatic_steps_that_are_not_ready()
    {
        var deps = new FakeStep("deps", true, new SetupCheck(SetupCheck.Pending), new SetupCheck(SetupCheck.Ok));
        var claude = new FakeStep("claude", true, new SetupCheck(SetupCheck.Ok), new SetupCheck(SetupCheck.Ok));
        var login = new FakeStep("claude-login", false, new SetupCheck(SetupCheck.NeedsUser, "Entre", "claude-login"), new SetupCheck(SetupCheck.Ok));
        var apple = new FakeStep("apple", true, new SetupCheck(SetupCheck.NeedsUser, null, "xcode-clt"), new SetupCheck(SetupCheck.Ok));
        var engine = new SetupEngine([deps, claude, login, apple]);

        await engine.RunAllAsync(CancellationToken.None);

        Assert.Single(deps.Runs);
        Assert.Empty(claude.Runs);
        Assert.Empty(login.Runs);
        Assert.Empty(apple.Runs);
        var snap = engine.Snapshot().ToDictionary(s => s.Id, s => s.Check.Status);
        Assert.Equal(SetupCheck.Ok, snap["deps"]);
        Assert.Equal(SetupCheck.NeedsUser, snap["claude-login"]);
        Assert.False(engine.Running);
    }

    [Fact]
    public async Task One_run_at_a_time_and_the_button_sends_the_step_action()
    {
        var gate = new TaskCompletionSource();
        var login = new FakeStep("claude-login", false, new SetupCheck(SetupCheck.NeedsUser, "Entre", "claude-login"), new SetupCheck(SetupCheck.Ok), gate);
        var engine = new SetupEngine([login]);
        await engine.RefreshAsync(CancellationToken.None, force: true);

        Assert.True(engine.TryStart("claude-login", null, out _));
        Assert.False(engine.TryStart(null, null, out var busy));
        Assert.Contains("andando", busy);
        Assert.False(engine.TryStart("nada", null, out var unknown));
        Assert.Equal("passo desconhecido", unknown);
        await Task.Delay(50);
        Assert.Equal(SetupCheck.Running, engine.Snapshot()[0].Check.Status);

        gate.SetResult();
        await engine.Current!;
        Assert.Equal(["claude-login"], login.Runs);
        Assert.Equal(SetupCheck.Ok, engine.Snapshot()[0].Check.Status);
    }

    [Fact]
    public async Task Local_channel_setup_status_and_run()
    {
        var gate = new TaskCompletionSource();
        var deps = new FakeStep("deps", true, new SetupCheck(SetupCheck.Pending, "Faltam: jq."), new SetupCheck(SetupCheck.Ok, "Tudo instalado."), gate);
        var mcp = new FakeStep("mcp", false, new SetupCheck(SetupCheck.NeedsUser, "Autorize", "claude-connect"), new SetupCheck(SetupCheck.Ok));
        var engine = new SetupEngine([deps, mcp]);
        var local = new SetupLocal(engine);

        var status = await local.HandleAsync(new LocalRequest("GET", "status", "", "", "t"), CancellationToken.None);
        using (var doc = JsonDocument.Parse(status.Body))
        {
            Assert.False(doc.RootElement.GetProperty("running").GetBoolean());
            var steps = doc.RootElement.GetProperty("steps");
            Assert.Equal("deps", steps[0].GetProperty("id").GetString());
            Assert.Equal("pending", steps[0].GetProperty("status").GetString());
            Assert.Equal("claude-connect", steps[1].GetProperty("action").GetString());
        }

        var run = await local.HandleAsync(new LocalRequest("POST", "run", "", "{}", "t"), CancellationToken.None);
        Assert.Equal(200, run.Status);
        var again = await local.HandleAsync(new LocalRequest("POST", "run", "", "{\"step\":\"mcp\"}", "t"), CancellationToken.None);
        Assert.Equal(409, again.Status);
        gate.SetResult();
        await engine.Current!;
        Assert.Equal(404, (await local.HandleAsync(new LocalRequest("POST", "run", "", "{\"step\":\"xyz\"}", "t"), CancellationToken.None)).Status);
        Assert.Equal(404, (await local.HandleAsync(new LocalRequest("DELETE", "run", "", "", "t"), CancellationToken.None)).Status);
        Assert.Equal(SetupLocal.PurposeName, local.Purpose);
        Assert.Contains("Tudo instalado", Encoding.UTF8.GetString((await local.HandleAsync(new LocalRequest("GET", "status", "", "", "t"), CancellationToken.None)).Body));
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public void Advance(TimeSpan by) => _now += by;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    [Theory]
    [InlineData("MacBook-Pro.local", "x", "MacBook-Pro")]
    [InlineData("192.168.1.109", "MacBook-Pro", "MacBook-Pro")]
    [InlineData("192.168.1.109", null, "192.168.1.109")]
    [InlineData("DESKTOP-AB12", null, "DESKTOP-AB12")]
    public void Host_name_never_collapses_to_an_ip_prefix(string machine, string? local, string expected) =>
        Assert.Equal(expected, Paths.ResolveHostName(machine, () => local));

    [Fact]
    public void Broken_symlink_is_not_a_usable_tool()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("which-").FullName;
        var real = Path.Combine(dir, "real");
        File.WriteAllText(real, "#!/bin/sh\n");
        var good = Path.Combine(dir, "good");
        var broken = Path.Combine(dir, "broken");
        File.CreateSymbolicLink(good, real);
        File.CreateSymbolicLink(broken, Path.Combine(dir, "sumiu"));
        Assert.True(Shell.IsUsableFile(real));
        Assert.True(Shell.IsUsableFile(good));
        Assert.False(Shell.IsUsableFile(broken));
        Assert.False(Shell.IsUsableFile(Path.Combine(dir, "nada")));
    }

    [Fact]
    public void Claude_login_runs_inside_a_terminal_on_every_system()
    {
        var (mac, macArgs) = Shell.TerminalCommand("/x/claude", ["mcp", "login", "prmake"], "mac");
        Assert.Equal("/usr/bin/script", mac);
        Assert.Equal(["-q", "/dev/null", "/x/claude", "mcp", "login", "prmake"], macArgs);
        var (linux, linuxArgs) = Shell.TerminalCommand("/x/claude", ["auth", "login", "--claudeai"], "linux");
        Assert.Equal("script", linux);
        Assert.Equal("'/x/claude' 'auth' 'login' '--claudeai'", linuxArgs[1]);
        var (win, winArgs) = Shell.TerminalCommand(@"C:\c\claude.exe", ["mcp", "login", "prmake"], "windows");
        Assert.Equal("cmd.exe", win);
        Assert.Contains("/wait", winArgs);
    }
}
