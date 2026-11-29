using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>
/// 0110: repositórios gerenciados pelo executor — clone parcial em ~/.prmake/repos do que falta no mapa, o mapa da pessoa
/// sempre vence, fetch antes do trabalho, clones adiantados, credencial só naquele comando e a tela "Repositórios". Tudo com
/// <c>PRMAKE_HOME</c>/<c>PRMAKE_AGENT_HOME</c> temporários e um repositório git LOCAL (bare) como remote.
/// </summary>
[Collection("env")]
public class ManagedRepos0110Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("prmake-0110-").FullName;
    private string PrmakeHome => Path.Combine(_dir, "prmake");
    private string Remotes => Path.Combine(_dir, "remotes");
    private readonly FakeApi _api = new();

    private sealed class FakeApi : IManagedReposApi
    {
        public ManagedReposSettings Settings = new();
        public int Calls;

        public Task<ManagedReposSettings?> ManagedReposSettingsAsync(CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<ManagedReposSettings?>(Settings);
        }
    }

    public ManagedRepos0110Tests()
    {
        Environment.SetEnvironmentVariable("PRMAKE_HOME", PrmakeHome);
        Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", Path.Combine(_dir, "agent"));
        ManagedRepos.ResetCache();
        ManagedRepos.Git = DefaultGitForTests;
        ManagedRepos.HelperCommandOverride = null;
        Directory.CreateDirectory(Remotes);
        _api.Settings = new ManagedReposSettings
        {
            Owner = "acme",
            Host = new Uri(Remotes).AbsoluteUri.TrimEnd('/'), // file:///…/remotes → {host}/{owner}/{repo}.git
            Patterns = [new() { Match = "edv-solvace", Kind = "legacy" }, new() { Match = "revamp-*", Kind = "revamp" }]
        };
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PRMAKE_HOME", null);
        Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", null);
        ManagedRepos.ResetCache();
        ManagedRepos.Git = DefaultGitForTests;
        ManagedRepos.HelperCommandOverride = null;
        try { Directory.Delete(_dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static readonly ManagedRepos.GitRunner DefaultGitForTests = (args, cwd, env, timeout, ct) =>
        Shell.RunAsync(Shell.Which("git") ?? "git", args, cwd, timeout, ct, env);

    // ── ajudantes ───────────────────────────────────────────────────────────────────────────────────────────────

    private static async Task<string> Git(string cwd, params string[] args)
    {
        var (code, output) = await Shell.RunAsync("git", args, cwd, TimeSpan.FromSeconds(60),
            env: new Dictionary<string, string> { ["GIT_AUTHOR_NAME"] = "t", ["GIT_AUTHOR_EMAIL"] = "t@t", ["GIT_COMMITTER_NAME"] = "t", ["GIT_COMMITTER_EMAIL"] = "t@t" });
        Assert.True(code == 0, $"git {string.Join(' ', args)}: {output}");
        return output;
    }

    /// <summary>Remote bare em remotes/acme/&lt;repo&gt;.git com um commit (e um clone de trabalho para empurrar mais).</summary>
    private async Task<string> RemoteAsync(string repo)
    {
        var bare = Path.Combine(Remotes, "acme", repo + ".git");
        Directory.CreateDirectory(bare);
        await Git(bare, "init", "--bare", "-q", "-b", "main");
        await Git(bare, "config", "uploadpack.allowFilter", "true");
        var work = Path.Combine(_dir, "work-" + repo);
        await Git(_dir, "clone", "-q", bare, work);
        File.WriteAllText(Path.Combine(work, "README.md"), "# " + repo);
        await Git(work, "add", ".");
        await Git(work, "commit", "-q", "-m", "inicial");
        await Git(work, "push", "-q", "origin", "HEAD:main");
        return work;
    }

    private void WriteMap(object map) =>
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(PrmakeHome).FullName, "repos.json"), JsonSerializer.Serialize(map, JsonSerializerOptionsForTests));

    private static readonly JsonSerializerOptions JsonSerializerOptionsForTests = new() { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };

    private JsonObject ReadMap() => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(PrmakeHome, "repos.json")))!;

    private string PersonalClone(string name)
    {
        var dir = Path.Combine(_dir, "meus", name);
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        return dir;
    }

    // ── clone sob demanda ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Missing_repository_is_cloned_partially_into_the_managed_folder_and_mapped_as_managed()
    {
        await RemoteAsync("revamp-alpha");
        WriteMap(new { version = 1, repos = new { }, ambiguous = new { }, missing = new[] { "revamp-*", "edv-solvace" } });

        // "alpha" é a forma curta (como o repos path): o executor tenta revamp-alpha, que casa com a regra revamp-*.
        var result = await ManagedRepos.EnsureAsync("alpha", _api, CancellationToken.None);

        Assert.Equal(EnsureOutcome.Managed, result.Outcome);
        var target = Path.Combine(PrmakeHome, "repos", "revamp-alpha");
        Assert.Equal(target, result.Path);
        Assert.True(File.Exists(Path.Combine(target, "README.md")));
        Assert.Equal("true", (await Git(target, "config", "remote.origin.promisor")).Trim());
        Assert.Equal("blob:none", (await Git(target, "config", "remote.origin.partialclonefilter")).Trim());
        // credencial da pessoa bastou (remote local): nada de helper na configuração do clone
        var (helperCode, _) = await Shell.RunAsync("git", ["config", "--local", "--get-all", "credential.helper"], target);
        Assert.NotEqual(0, helperCode);

        var map = ReadMap();
        var entry = map["repos"]!["revamp-alpha"]!;
        Assert.Equal("managed", entry["source"]!.GetValue<string>());
        Assert.Equal("revamp", entry["kind"]!.GetValue<string>());
        Assert.Equal(ManagedRepos.NormPath(target), entry["path"]!.GetValue<string>());
        // o padrão revamp-* passou a ter repositório; edv-solvace continua sem clone
        Assert.Equal(["edv-solvace"], map["missing"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.NotNull(ManagedRepos.LastFetch(target, true));
        Assert.False(Directory.EnumerateDirectories(Path.Combine(PrmakeHome, "repos"), ".tmp-*").Any());
    }

    [Fact]
    public async Task Personal_clone_always_wins_and_is_never_replaced()
    {
        await RemoteAsync("revamp-alpha");
        var mine = PersonalClone("revamp-alpha");
        WriteMap(new { version = 1, repos = new Dictionary<string, object> { ["revamp-alpha"] = new { path = mine, kind = "revamp", source = "manual", confirmed = true } } });

        var result = await ManagedRepos.EnsureAsync("revamp-alpha", _api, CancellationToken.None);

        Assert.Equal(EnsureOutcome.Mapped, result.Outcome);
        Assert.Equal(mine, result.Path);
        Assert.False(Directory.Exists(Path.Combine(PrmakeHome, "repos", "revamp-alpha")));
        // nem uma gravação direta troca o clone da pessoa
        Assert.False(ManagedRepos.AddToMap("revamp-alpha", Path.Combine(PrmakeHome, "repos", "revamp-alpha"), "revamp"));
        Assert.Equal("manual", ReadMap()["repos"]!["revamp-alpha"]!["source"]!.GetValue<string>());
        Assert.Equal(0, _api.Calls); // nem perguntou ao PRMake
    }

    [Fact]
    public async Task Two_personal_clones_are_the_persons_choice_nothing_is_cloned()
    {
        WriteMap(new { version = 1, repos = new { }, ambiguous = new Dictionary<string, string[]> { ["edv-solvace"] = ["/a/edv-solvace", "/b/edv-solvace"] } });

        var result = await ManagedRepos.EnsureAsync("edv-solvace", _api, CancellationToken.None);

        Assert.Equal(EnsureOutcome.Ambiguous, result.Outcome);
        Assert.Equal(["/a/edv-solvace", "/b/edv-solvace"], result.Candidates);
        Assert.False(Directory.Exists(Path.Combine(PrmakeHome, "repos", "edv-solvace")));
        Assert.False(ManagedRepos.AddToMap("edv-solvace", "/x", "legacy"));
    }

    [Theory]
    [InlineData("qualquer-coisa")]
    [InlineData("../fora")]
    [InlineData(".git")]
    public async Task Only_repositories_of_the_prmake_rules_are_cloned(string name)
    {
        _api.Settings.Patterns = [new() { Match = "edv-solvace", Kind = "legacy" }];
        var result = await ManagedRepos.EnsureAsync(name, _api, CancellationToken.None);
        Assert.Equal(EnsureOutcome.NotAllowed, result.Outcome);
        Assert.False(Directory.Exists(Path.Combine(PrmakeHome, "repos")) && Directory.EnumerateDirectories(Path.Combine(PrmakeHome, "repos")).Any(d => !Path.GetFileName(d).StartsWith('.')));
    }

    [Fact]
    public async Task Existing_managed_folder_is_adopted_without_cloning_again()
    {
        await RemoteAsync("edv-solvace");
        Assert.Equal(EnsureOutcome.Managed, (await ManagedRepos.EnsureAsync("edv-solvace", _api, CancellationToken.None)).Outcome);
        // a busca das skills refez o mapa sem o gerenciado
        WriteMap(new { version = 1, repos = new { } });
        var calls = new List<string>();
        ManagedRepos.Git = (args, cwd, env, timeout, ct) => { calls.Add(string.Join(' ', args)); return DefaultGitForTests(args, cwd, env, timeout, ct); };

        var result = await ManagedRepos.EnsureAsync("edv-solvace", _api, CancellationToken.None);

        Assert.Equal(EnsureOutcome.Managed, result.Outcome);
        Assert.DoesNotContain(calls, c => c.Contains("clone"));
        Assert.Equal("managed", ReadMap()["repos"]!["edv-solvace"]!["source"]!.GetValue<string>());
    }

    [Fact]
    public async Task Clone_without_owner_fails_with_a_clear_message()
    {
        _api.Settings.Owner = null;
        var result = await ManagedRepos.EnsureAsync("edv-solvace", _api, CancellationToken.None);
        Assert.Equal(EnsureOutcome.Failed, result.Outcome);
        Assert.Contains("Owner", result.Message);
        Assert.Contains("Owner", ManagedRepos.LastError("edv-solvace"));
    }

    [Fact]
    public async Task Background_clone_returns_cloning_and_finishes()
    {
        await RemoteAsync("revamp-beta");
        var started = await ManagedRepos.EnsureAsync("revamp-beta", _api, CancellationToken.None, background: true);
        Assert.Equal(EnsureOutcome.Cloning, started.Outcome);
        for (var i = 0; i < 100 && ManagedRepos.CloningNow().Count > 0; i++) await Task.Delay(100);
        Assert.Equal(EnsureOutcome.Managed, (await ManagedRepos.EnsureAsync("revamp-beta", _api, CancellationToken.None)).Outcome);
    }

    // ── fetch e clones adiantados ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Fetch_updates_only_managed_clones_and_fast_forwards_a_clean_branch()
    {
        var work = await RemoteAsync("revamp-alpha");
        var cloned = await ManagedRepos.EnsureAsync("revamp-alpha", _api, CancellationToken.None);
        File.WriteAllText(Path.Combine(work, "novo.txt"), "x");
        await Git(work, "add", ".");
        await Git(work, "commit", "-q", "-m", "segundo");
        await Git(work, "push", "-q", "origin", "HEAD:main");
        File.SetLastWriteTimeUtc(Path.Combine(cloned.Path!, ".git", "prmake-fetched"), DateTime.UtcNow.AddHours(-1));

        await ManagedRepos.FetchAllAsync(TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(60), CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(cloned.Path!, "novo.txt")));
        Assert.True(DateTimeOffset.UtcNow - ManagedRepos.LastFetch(cloned.Path!, true)!.Value < TimeSpan.FromMinutes(1));
        var personal = new RepoMapEntry("edv-solvace", PersonalClone("edv-solvace"), "legacy", "scan", true);
        Assert.False((await ManagedRepos.FetchAsync(personal, null, CancellationToken.None)).Ok);
    }

    [Fact]
    public async Task Recent_fetch_is_skipped()
    {
        await RemoteAsync("revamp-alpha");
        await ManagedRepos.EnsureAsync("revamp-alpha", _api, CancellationToken.None);
        var calls = new List<string>();
        ManagedRepos.Git = (args, cwd, env, timeout, ct) => { calls.Add(string.Join(' ', args)); return DefaultGitForTests(args, cwd, env, timeout, ct); };

        await ManagedRepos.FetchAllAsync(TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(30), CancellationToken.None);

        Assert.DoesNotContain(calls, c => c.Contains("fetch"));
    }

    [Fact]
    public async Task Prefetch_clones_the_configured_list_skipping_what_the_person_already_has()
    {
        await RemoteAsync("revamp-alpha");
        await RemoteAsync("revamp-beta");
        var mine = PersonalClone("revamp-alpha");
        WriteMap(new { version = 1, repos = new Dictionary<string, object> { ["revamp-alpha"] = new { path = mine, source = "scan", confirmed = true } } });
        _api.Settings.Prefetch = ["revamp-alpha", "revamp-beta"];

        var cloned = await ManagedRepos.PrefetchAsync(_api, CancellationToken.None);

        Assert.Equal(1, cloned);
        Assert.False(Directory.Exists(Path.Combine(PrmakeHome, "repos", "revamp-alpha")));
        Assert.True(Directory.Exists(Path.Combine(PrmakeHome, "repos", "revamp-beta", ".git")));
        Assert.Equal("scan", ReadMap()["repos"]!["revamp-alpha"]!["source"]!.GetValue<string>());
    }

    [Fact]
    public async Task Empty_prefetch_list_clones_nothing()
    {
        Assert.Equal(0, await ManagedRepos.PrefetchAsync(_api, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(PrmakeHome, "repos.json")));
    }

    // ── credencial ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Without_the_persons_git_the_executor_helper_is_used_only_in_that_command_and_in_the_local_config()
    {
        _api.Settings.Host = "https://github.com";
        ManagedRepos.HelperCommandOverride = "!fake-helper";
        var calls = new List<(string Args, string? Cwd)>();
        ManagedRepos.Git = (args, cwd, env, timeout, ct) =>
        {
            var line = string.Join(' ', args);
            calls.Add((line, cwd));
            Assert.Equal("0", env["GIT_TERMINAL_PROMPT"]);
            if (line.StartsWith("ls-remote", StringComparison.Ordinal)) return Task.FromResult((128, "Authentication failed"));
            if (line.Contains(" clone ")) Directory.CreateDirectory(Path.Combine(args[^1], ".git"));
            return Task.FromResult((0, ""));
        };

        var result = await ManagedRepos.EnsureAsync("edv-solvace", _api, CancellationToken.None);

        Assert.Equal(EnsureOutcome.Managed, result.Outcome);
        Assert.Equal("ls-remote --heads https://github.com/acme/edv-solvace.git", calls[0].Args);
        Assert.Equal("-c credential.helper= -c credential.helper=!fake-helper ls-remote --heads https://github.com/acme/edv-solvace.git", calls[1].Args);
        Assert.StartsWith("-c credential.helper= -c credential.helper=!fake-helper clone --filter=blob:none", calls[2].Args);
        Assert.Contains(calls, c => c.Args == "config --local --add credential.helper " && c.Cwd!.Contains(".tmp-edv-solvace"));
        Assert.Contains(calls, c => c.Args == "config --local --add credential.helper !fake-helper");
        Assert.DoesNotContain(calls, c => c.Args.Contains("--global"));
    }

    [Fact]
    public async Task No_access_at_all_fails_without_cloning()
    {
        ManagedRepos.Git = (args, cwd, env, timeout, ct) => Task.FromResult((128, "Repository not found"));
        var result = await ManagedRepos.EnsureAsync("edv-solvace", _api, CancellationToken.None);
        Assert.Equal(EnsureOutcome.Failed, result.Outcome);
        Assert.Contains("sem acesso", result.Message);
    }

    [Fact]
    public async Task Credential_helper_answers_only_github_over_https_with_gh_first()
    {
        static Task<string?> Gh(string host, CancellationToken ct) => Task.FromResult<string?>("gho_DO_GH_123456789012345");
        static Task<string?> NoGh(string host, CancellationToken ct) => Task.FromResult<string?>(null);
        static Task<string?> Prmake(string host, CancellationToken ct) => Task.FromResult<string?>("ghu_DO_PRMAKE_1234567890");
        async Task<string> Run(string action, string input, GitCredentialHelper.TokenSource gh)
        {
            var output = new StringWriter();
            await GitCredentialHelper.RunAsync(action, new StringReader(input), output, gh, Prmake, ["github.com"], CancellationToken.None);
            return output.ToString();
        }

        Assert.Equal("username=x-access-token\npassword=gho_DO_GH_123456789012345\n", await Run("get", "protocol=https\nhost=github.com\n\n", Gh));
        Assert.Equal("username=x-access-token\npassword=ghu_DO_PRMAKE_1234567890\n", await Run("get", "protocol=https\nhost=github.com\n\n", NoGh));
        Assert.Equal("", await Run("get", "protocol=https\nhost=evil.example.com\n\n", Gh));
        Assert.Equal("", await Run("get", "protocol=http\nhost=github.com\n\n", Gh));
        Assert.Equal("", await Run("store", "protocol=https\nhost=github.com\nusername=x\npassword=y\n\n", Gh));
        Assert.Equal(["github.com", "ghe.example.com"], GitCredentialHelper.AllowedHosts(new ManagedReposSettings { Host = "https://ghe.example.com" }));
    }

    // ── mapa, pasta de trabalho e relatório ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Workspace_of_who_already_had_clones_does_not_change_with_managed_ones()
    {
        await RemoteAsync("revamp-alpha");
        var a = PersonalClone("edv-solvace");
        var b = PersonalClone("revamp-x");
        WriteMap(new { version = 1, repos = new Dictionary<string, object>
        {
            ["edv-solvace"] = new { path = a, source = "scan", confirmed = true },
            ["revamp-x"] = new { path = b, source = "scan", confirmed = true }
        } });
        var before = ConfigStore.ResolveWorkspace(new AgentConfig());

        await ManagedRepos.EnsureAsync("revamp-alpha", _api, CancellationToken.None);

        Assert.Equal(Path.Combine(_dir, "meus"), before);
        Assert.Equal(before, ConfigStore.ResolveWorkspace(new AgentConfig()));
        // os gerenciados entram como pastas liberadas (--add-dir), fora da pasta de trabalho
        var extra = RepoMap.ExtraDirs(before, [.. RepoMap.Folders(RepoMap.Load()), ManagedRepos.EnsureRoot()]);
        Assert.Contains(ManagedRepos.Root, extra);
        Assert.DoesNotContain(extra, d => d.StartsWith(ManagedRepos.Root + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Report_marks_managed_items_with_the_last_fetch()
    {
        await RemoteAsync("revamp-alpha");
        await ManagedRepos.EnsureAsync("revamp-alpha", _api, CancellationToken.None);
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            RepoMap.WriteCapabilities(w, RepoMap.Load());
            w.WriteEndObject();
        }
        var repoMap = JsonNode.Parse(buffer.ToArray())!["repoMap"]!;
        var item = repoMap["items"]!.AsArray().Single()!;
        Assert.True(item["managed"]!.GetValue<bool>());
        Assert.Equal("managed", item["source"]!.GetValue<string>());
        Assert.NotNull(item["fetchedAt"]);
        Assert.Equal(ManagedRepos.NormPath(ManagedRepos.Root), repoMap["managedRoot"]!.GetValue<string>());
        Assert.Contains("gerenciado", RepoMap.DoctorLine(RepoMap.Load()).Message);
    }

    // ── tela Repositórios (canal local) ─────────────────────────────────────────────────────────────────────────

    private static JsonNode Json(LocalResponse r) => JsonNode.Parse(r.Body)!;

    [Fact]
    public async Task Local_list_shows_origin_folder_fetch_and_suggestions()
    {
        await RemoteAsync("revamp-alpha");
        var mine = PersonalClone("edv-solvace");
        WriteMap(new { version = 1, repos = new Dictionary<string, object> { ["edv-solvace"] = new { path = mine, kind = "legacy", source = "scan", confirmed = true } },
            ambiguous = new { }, missing = new[] { "revamp-*" } });
        _api.Settings.Prefetch = ["revamp-alpha"];
        await ManagedRepos.EnsureAsync("revamp-alpha", _api, CancellationToken.None);
        _api.Settings.Prefetch = ["revamp-alpha", "revamp-gamma"];
        ManagedRepos.ResetCache();
        var feature = new ReposLocal(_api);

        var list = Json(await feature.HandleAsync(new LocalRequest("GET", "list", "", "", "t"), CancellationToken.None));

        var items = list["items"]!.AsArray();
        Assert.Equal(["edv-solvace", "revamp-alpha"], items.Select(i => i!["name"]!.GetValue<string>()));
        Assert.False(items[0]!["managed"]!.GetValue<bool>());
        Assert.True(items[1]!["managed"]!.GetValue<bool>());
        Assert.NotNull(items[1]!["fetchedAt"]);
        Assert.Equal(["revamp-gamma"], list["suggestions"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.True(list["canClone"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Local_clone_now_starts_in_background_and_mapped_repositories_are_left_alone()
    {
        await RemoteAsync("revamp-delta");
        var mine = PersonalClone("edv-solvace");
        WriteMap(new { version = 1, repos = new Dictionary<string, object> { ["edv-solvace"] = new { path = mine, source = "manual", confirmed = true } } });
        var feature = new ReposLocal(_api);

        var mapped = Json(await feature.HandleAsync(new LocalRequest("POST", "clone", "", """{"repo":"edv-solvace"}""", "t"), CancellationToken.None));
        Assert.Equal("mapped", mapped["state"]!.GetValue<string>());

        var started = Json(await feature.HandleAsync(new LocalRequest("POST", "clone", "", """{"repo":"revamp-delta"}""", "t"), CancellationToken.None));
        Assert.Equal("cloning", started["state"]!.GetValue<string>());
        for (var i = 0; i < 100 && ManagedRepos.CloningNow().Count > 0; i++) await Task.Delay(100);
        Assert.True(Directory.Exists(Path.Combine(PrmakeHome, "repos", "revamp-delta", ".git")));

        var refused = await feature.HandleAsync(new LocalRequest("POST", "clone", "", """{"repo":"../x"}""", "t"), CancellationToken.None);
        Assert.Equal(400, refused.Status);
        var personalFetch = await feature.HandleAsync(new LocalRequest("POST", "fetch", "", """{"repo":"edv-solvace"}""", "t"), CancellationToken.None);
        Assert.Equal(409, personalFetch.Status);
    }

    [Fact]
    public async Task Local_choose_only_among_the_clones_the_scan_found_using_repos_set()
    {
        WriteMap(new { version = 1, repos = new { }, ambiguous = new Dictionary<string, string[]> { ["edv-solvace"] = ["/a/edv-solvace", "/b/edv-solvace"] } });
        var runs = new List<string>();
        var feature = new ReposLocal(_api, (args, ct) => { runs.Add(string.Join(' ', args)); return Task.FromResult((0, "ok")); });

        var outside = await feature.HandleAsync(new LocalRequest("POST", "choose", "", """{"repo":"edv-solvace","path":"/etc"}""", "t"), CancellationToken.None);
        Assert.Equal(409, outside.Status);
        Assert.Empty(runs);

        var ok = await feature.HandleAsync(new LocalRequest("POST", "choose", "", """{"repo":"EDV-SOLVACE","path":"/b/edv-solvace/"}""", "t"), CancellationToken.None);
        Assert.Equal(200, ok.Status);
        Assert.Equal(["repos set edv-solvace /b/edv-solvace/"], runs);
    }

    [Fact]
    public void Names_and_candidates_follow_the_rules()
    {
        var s = _api.Settings;
        Assert.Equal(["revamp-alpha"], ManagedRepos.Candidates("alpha", s));
        Assert.Equal(["edv-solvace"], ManagedRepos.Candidates("edv-solvace", s));
        Assert.Equal(["acme/revamp-x"], ManagedRepos.Candidates("acme/revamp-x", s));
        Assert.Equal(["revamp-outro"], ManagedRepos.Candidates("outro", s)); // forma curta do revamp, como o repos path
        Assert.Empty(ManagedRepos.Candidates("outro", new ManagedReposSettings { Patterns = [new() { Match = "edv-solvace" }] }));
        s.Prefetch = ["outro"];
        Assert.Equal(["outro"], ManagedRepos.Candidates("outro", s));
        Assert.Equal("https://github.com/acme/edv-solvace.git", ManagedRepos.RemoteUrl("edv-solvace", new ManagedReposSettings { Owner = "acme" }));
        Assert.Equal("https://github.com/outra/edv-solvace.git", ManagedRepos.RemoteUrl("outra/edv-solvace", new ManagedReposSettings { Owner = "acme" }));
        Assert.False(ManagedRepos.IsValidName("a/b/c"));
        Assert.True(ManagedRepos.GlobMatch("REVAMP-*", "revamp-auditoria"));
    }
}
