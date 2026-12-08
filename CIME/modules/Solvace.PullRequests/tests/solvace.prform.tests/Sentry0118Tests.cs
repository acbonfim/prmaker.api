using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;
using solvace.prform.Execution;
using solvace.prform.infra.Migrations;
using solvace.prform.Sentry;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0118: Sentry — semente × código, resolução de projeto/ambiente/janela, resumo do JSON e o cliente (só GET, token de quem pediu).</summary>
public class Sentry0118Tests
{
    private static readonly IReadOnlyList<SentryService.SentryProject> Projects =
    [
        new("11", "bos-api", "csharp"), new("12", "bos-lambda-schema-user", "csharp"), new("13", "actionplan-api", "csharp"),
        new("14", "revamp-angular-bos", "javascript-angular"), new("15", "cil-api", "csharp"), new("16", "users-api", "csharp")
    ];

    // ------------------------------------------------------------------ configuração

    [Fact]
    public void Seed_is_the_same_as_the_code_default()
    {
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(SeedSentry0118.Environments), JsonNode.Parse(SentrySettings.DefaultEnvironmentsJson)));
        Assert.Equal(SeedSentry0118.Projects, SentrySettings.DefaultProjectsJson);
        Assert.Equal(SeedSentry0118.ApiBaseUrl, SentrySettings.DefaultApiBaseUrl);
        Assert.Equal(SeedSentry0118.Organization, SentrySettings.DefaultOrganization);
        Assert.Equal(SeedSentry0118.MaxDays, "7"); // 79047: a 0118 semeou 7; a SentryWindow79047 sobe para o padrao do codigo
        Assert.Equal(SentryWindow79047.MaxDays, SentrySettings.DefaultMaxDays.ToString());
        Assert.Equal(SeedSentry0118.MaxIssues, SentrySettings.DefaultMaxIssues.ToString());
        Assert.Equal(SeedSentry0118.MaxEvents, SentrySettings.DefaultMaxEvents.ToString());
    }

    [Fact]
    public void Defaults_when_nothing_is_configured()
    {
        var c = SentrySettings.From(_ => null);
        Assert.Equal("https://us.sentry.io/api/0/", c.ApiBaseUrl);
        Assert.Equal("4507857881726976", c.Organization);
        Assert.Empty(c.Projects);
        Assert.Equal(["dev", "qa", "sandboxefeso", "sandboxrt", "edge", "demo", "prod"], c.Environments.Select(e => e.Key));
        Assert.Equal(["production", "Production"], c.Environments[^1].Environments);
        Assert.Equal((30, 10, 20), (c.MaxDays, c.MaxIssues, c.MaxEvents));
    }

    [Fact]
    public void Invalid_values_fall_back_and_limits_are_clamped()
    {
        var values = new Dictionary<string, string>
        {
            [SentryConfigurationKeys.ApiBaseUrl] = "http://inseguro/api/0",
            [SentryConfigurationKeys.Environments] = "{não é json",
            [SentryConfigurationKeys.Projects] = """[{"module":"revamp-bos","projects":["bos-api","bos-worker"]},{"module":"","projects":"x"}]""",
            [SentryConfigurationKeys.MaxDays] = "90",
            [SentryConfigurationKeys.MaxIssues] = "abc",
        };
        var c = SentrySettings.From(k => values.GetValueOrDefault(k));
        Assert.Equal(SentrySettings.DefaultApiBaseUrl, c.ApiBaseUrl);
        Assert.Equal("http://127.0.0.1:55918/api/0/", SentrySettings.From(k => k == SentryConfigurationKeys.ApiBaseUrl ? "http://127.0.0.1:55918/api/0" : null).ApiBaseUrl);
        Assert.Equal(7, c.Environments.Count);
        Assert.Equal(["bos-api", "bos-worker"], Assert.Single(c.Projects).Projects);
        Assert.Equal(30, c.MaxDays);
        Assert.Equal(10, c.MaxIssues);
    }

    // ------------------------------------------------------------------ resolução

    [Theory]
    [InlineData("revamp-BOS", new[] { "bos-api", "bos-lambda-schema-user", "revamp-angular-bos" })]
    [InlineData("revamp-ActionPlan", new[] { "actionplan-api" })]
    [InlineData("revamp_separado/revamp-CIL", new[] { "cil-api" })]
    [InlineData("Solvace.Users", new[] { "users-api" })]
    public void Module_finds_the_projects_by_name(string module, string[] expected)
    {
        var found = SentryService.ResolveProjects(SentrySettings.From(_ => null), Projects, module, null, out var note);
        Assert.Equal(expected, found.Select(p => p.Slug));
        Assert.Null(note);
    }

    [Fact]
    public void Explicit_project_wins_and_the_config_map_wins_over_discovery()
    {
        var config = SentrySettings.From(k => k == SentryConfigurationKeys.Projects ? """[{"module":"bos","projects":"bos-api"}]""" : null);
        Assert.Equal(["bos-api"], SentryService.ResolveProjects(config, Projects, "revamp-bos", null, out _).Select(p => p.Slug));
        Assert.Equal(["cil-api"], SentryService.ResolveProjects(config, Projects, "revamp-bos", "cil-api, nada", out var note).Select(p => p.Slug));
        Assert.Contains("nada", note);
        Assert.Empty(SentryService.ResolveProjects(config, Projects, null, null, out _));
    }

    [Fact]
    public void Unknown_module_or_project_says_what_exists()
    {
        var config = SentrySettings.From(_ => null);
        var e = Assert.Throws<DomainException>(() => SentryService.ResolveProjects(config, Projects, "revamp-Kaizen", null, out _));
        Assert.Contains("bos-api", e.Message);
        Assert.Throws<DomainException>(() => SentryService.ResolveProjects(config, Projects, null, "nao-existe", out _));
    }

    [Fact]
    public void Environment_key_or_label_maps_and_other_text_is_literal()
    {
        var config = SentrySettings.From(_ => null);
        Assert.Equal(["rc", "ReleaseVersion"], SentryService.ResolveEnvironments(config, "sandboxefeso"));
        Assert.Equal(["production", "Production"], SentryService.ResolveEnvironments(config, "Produção"));
        Assert.Equal(["staging", "qa", "QA"], SentryService.ResolveEnvironments(config, "staging, QA"));
        Assert.Empty(SentryService.ResolveEnvironments(config, " "));
    }

    [Fact]
    public void Only_environments_that_exist_in_sentry_are_used()
    {
        var existing = new[] { "production", "ReleaseVersion", "qa" };
        Assert.Equal(["ReleaseVersion"], SentryService.KnownEnvironments(["rc", "releaseversion"], existing, "sandboxefeso", out var note));
        Assert.Null(note);
        // nenhum existe: busca em todos e diz quais há (nunca um falso "sem ocorrências")
        Assert.Empty(SentryService.KnownEnvironments(["rt", "HotfixVersion"], existing, "sandboxrt", out note));
        Assert.Contains("production, ReleaseVersion, qa", note);
        // lista desconhecida: mantém o pedido
        Assert.Equal(["rc"], SentryService.KnownEnvironments(["rc"], null, "sandboxefeso", out note));
        Assert.Null(note);
    }

    [Fact]
    public void Window_defaults_to_24h_and_never_passes_the_max()
    {
        var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        var (from, to, note) = SentryService.Window(null, null, 7, now);
        Assert.Equal((now.AddDays(-1), now), (from, to));
        Assert.Null(note);
        (from, to, note) = SentryService.Window(now.AddDays(-30), now, 7, now);
        Assert.Equal(now.AddDays(-7), from);
        Assert.NotNull(note);
    }

    [Theory]
    [InlineData("https://solvace.sentry.io/issues/6123456789/?project=11", "6123456789", null)]
    [InlineData("https://sentry.io/organizations/solvace/issues/42/events/abc/", "42", null)]
    [InlineData("6123456789", "6123456789", null)]
    [InlineData("bos-api-1a", null, "BOS-API-1A")]
    [InlineData("isso não é issue", null, null)]
    public void Issue_reference_is_link_id_or_short_id(string text, string? id, string? shortId) =>
        Assert.Equal((id, shortId), SentryService.ParseIssueRef(text));

    // ------------------------------------------------------------------ texto

    [Fact]
    public void Issue_summary_shows_our_frames_and_hides_secrets()
    {
        var text = SentryText.Issue(Json(Group), Json(Event), Json(Tags));
        Assert.Contains("## Sentry BOS-API-1A", text);
        Assert.Contains("Eventos: 37 · usuários: 4", text);
        // a exceção de fora primeiro, frames do nosso código do topo para baixo, sem os do framework
        Assert.True(text.IndexOf("NullReferenceException", StringComparison.Ordinal) < text.IndexOf("InvalidOperationException", StringComparison.Ordinal));
        Assert.Contains("Solvace.BOS.Application/Audits/CreateAuditHandler.cs:88  Handle", text);
        Assert.DoesNotContain("System.Private.CoreLib", text);
        // url sem querystring; JWT, Bearer e e-mail mascarados
        Assert.Contains("POST https://api-bos.solvacelabs.com/api/v1/Audit", text);
        Assert.DoesNotContain("access_token", text);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc", text);
        Assert.Contains("[jwt]", text);
        Assert.DoesNotContain("maria.silva@cliente.com", text);
        Assert.Contains("m***@cliente.com", text);
        Assert.DoesNotContain("10.0.0.5", text);
        // onde acontece: valores mais comuns das tags-chave
        Assert.Contains("- environment (2): ReleaseVersion (30) · Production (7)", text);
        Assert.Contains("logs e chamadas antes do erro (últimos 2)", text);
        Assert.Contains("GET https://api-bos.solvacelabs.com/api/v1/Audit/7 → 404", text);
    }

    [Fact]
    public void Issues_table_and_empty_result()
    {
        var header = new SentryText.IssuesHeader("bos-api", "rc, ReleaseVersion", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), null, null, null);
        var table = SentryText.Issues(Json($"[{Group}]"), header, 10);
        Assert.Contains("| [BOS-API-1A](https://solvace.sentry.io/issues/6123456789/) |", table);
        Assert.Contains("só não resolvidas", table);
        Assert.Contains("Sentry sem ocorrências no período", SentryText.Issues(Json("[]"), header, 10));
    }

    [Fact]
    public void Error_messages_say_what_to_do_without_the_token()
    {
        var unauthorized = SentryService.Error(HttpStatusCode.Unauthorized, """{"detail":"Invalid token"}""");
        Assert.Contains("Minhas integrações → Sentry", unauthorized.Message);
        Assert.Contains("event:read", SentryService.Error(HttpStatusCode.Forbidden, null).Message);
        Assert.IsType<SentryNotFoundException>(SentryService.Error(HttpStatusCode.NotFound, "{}"));
        Assert.Contains("Espere um minuto", SentryService.Error(HttpStatusCode.TooManyRequests, null).Message);
        Assert.DoesNotContain("sntryu_abcdefghijklmnop", SentryService.Error(HttpStatusCode.BadRequest, "Bearer sntryu_abcdefghijklmnop invalid").Message);
    }

    // ------------------------------------------------------------------ cliente

    [Fact]
    public async Task Issues_search_sends_only_get_with_the_person_token_project_ids_and_environments()
    {
        var http = new FakeHttp(req => req.RequestUri!.AbsolutePath switch
        {
            var p when p.EndsWith("/projects/") => """[{"id":"11","slug":"bos-api"},{"id":"13","slug":"actionplan-api"}]""",
            var p when p.EndsWith("/issues/") => $"[{Group}]",
            _ => null
        });
        var service = Service(http, new Dictionary<string, string> { ["AuthToken"] = "sntryu_token_da_pessoa" });
        var text = await service.IssuesAsync(new SentryIssueQuery(Module: "revamp-bos", Environment: "sandboxefeso",
            From: new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), To: new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero)), default);

        Assert.Contains("BOS-API-1A", text);
        Assert.All(http.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.All(http.Requests, r => Assert.Equal("Bearer sntryu_token_da_pessoa", r.Headers.Authorization!.ToString()));
        var search = http.Requests.Single(r => r.RequestUri!.AbsolutePath.EndsWith("/issues/")).RequestUri!;
        Assert.StartsWith("https://us.sentry.io/api/0/organizations/4507857881726976/issues/", search.ToString());
        var query = Uri.UnescapeDataString(search.Query);
        Assert.Contains("project=11", query);
        Assert.DoesNotContain("project=13", query);
        Assert.Contains("environment=rc", query);
        Assert.Contains("environment=ReleaseVersion", query);
        Assert.Contains("start=2026-12-01T00:00:00", query);
        Assert.Contains("query=is:unresolved", query);
    }

    [Fact]
    public async Task Environment_missing_in_sentry_searches_all_and_says_so()
    {
        var http = new FakeHttp(req => req.RequestUri!.AbsolutePath switch
        {
            var p when p.EndsWith("/projects/") => """[{"id":"11","slug":"bos-api"}]""",
            var p when p.EndsWith("/environments/") => """[{"name":"production"},{"name":"Edge"}]""",
            var p when p.EndsWith("/issues/") => "[]",
            _ => null
        });
        var text = await Service(http, new Dictionary<string, string> { ["AuthToken"] = "t" })
            .IssuesAsync(new SentryIssueQuery(Project: "bos-api", Environment: "sandboxrt"), default);
        Assert.Contains("não existe no Sentry", text);
        Assert.Contains("ambientes: todos", text);
        var search = http.Requests.Single(r => r.RequestUri!.AbsolutePath.EndsWith("/issues/")).RequestUri!.Query;
        Assert.DoesNotContain("environment=", search);
    }

    [Fact]
    public async Task Short_id_is_resolved_and_missing_recommended_event_falls_back_to_latest()
    {
        var http = new FakeHttp(req => req.RequestUri!.AbsolutePath switch
        {
            var p when p.Contains("/shortids/BOS-API-1A/") => """{"groupId":"6123456789"}""",
            var p when p.EndsWith("/issues/6123456789/") => Group,
            var p when p.EndsWith("/events/recommended/") => null,
            var p when p.EndsWith("/events/latest/") => Event,
            var p when p.EndsWith("/tags/") => Tags,
            _ => null
        });
        var text = await Service(http, new Dictionary<string, string> { ["AuthToken"] = "t" }).IssueAsync("bos-api-1a", null, default);
        Assert.Contains("CreateAuditHandler.cs:88", text);
        Assert.Contains(http.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("/events/latest/"));
    }

    [Fact]
    public async Task Without_the_personal_token_the_tool_says_how_to_turn_it_on()
    {
        var tools = new SentryMcpTools(Service(new FakeHttp(_ => "[]"), null));
        var e = await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() => tools.Issues("79000", module: "revamp-bos"));
        Assert.Contains("Minhas integrações → Sentry", e.Message);
        Assert.Contains("Sentry não consultado", e.Message);
    }

    [Fact]
    public void Sentry_tools_are_read_only_and_run_as_the_requester()
    {
        foreach (var name in new[] { "prmake_sentry_issues", "prmake_sentry_issue", "prmake_sentry_events" })
        {
            Assert.Contains(name, CaseSpecialistMiddleware.ActingTools);
            Assert.True(CaseSpecialistMiddleware.IsAllowed(name));
        }
        var attrs = typeof(SentryMcpTools).GetMethods()
            .Select(m => m.GetCustomAttributes(typeof(ModelContextProtocol.Server.McpServerToolAttribute), false).Cast<ModelContextProtocol.Server.McpServerToolAttribute>().SingleOrDefault())
            .Where(a => a is not null).ToList();
        Assert.Equal(3, attrs.Count);
        Assert.All(attrs, a => Assert.True(a!.ReadOnly));
    }

    // ------------------------------------------------------------------ parte 2: sub-tarefa, análise e fluxos

    [Fact]
    public void Seed_kind_type_and_tools_are_the_sentry_sub_task()
    {
        var kind = JsonNode.Parse(SeedSentryFlows0118.NewKind)!.AsObject();
        Assert.Equal(solvace.executionplans.domain.Entities.WorkTaskKind.Sentry, (string?)kind["kind"]);
        Assert.Contains("sentry", solvace.executionplans.domain.Entities.WorkTaskKind.Known);
        Assert.Contains(kind["params"]!.AsArray(), p => (string?)p!["key"] == "mode" && (bool?)p["required"] == true);
        Assert.Equal("observability", (string?)JsonNode.Parse(SeedSentryFlows0118.NewItemType)!["key"]);

        var modes = new Dictionary<string, string>();
        foreach (var json in new[] { SeedSentryFlows0118.InvestigateTemplate, SeedSentryFlows0118.VerifyTemplate })
        {
            var t = JsonNode.Parse(json)!;
            Assert.Equal("observability", (string?)t["type"]);
            Assert.Equal(["bug"], t["when"]!["type"]!.AsArray().Select(x => (string?)x));
            var task = Assert.Single(t["tasks"]!.AsArray())!;
            Assert.Equal("sentry", (string?)task["kind"]);
            modes[(string)t["key"]!] = (string)task["params"]!["mode"]!;
        }
        Assert.Equal(new Dictionary<string, string> { ["investigar-no-sentry"] = "investigate", ["conferir-no-sentry"] = "verify" }, modes);
    }

    [Fact]
    public void Analysis_gets_its_own_sentry_step_and_the_environment_step_goes_back()
    {
        var step = JsonNode.Parse(SeedSentryFlows0118.NewStep)!;
        Assert.Equal("consultar-sentry", (string?)step["key"]);
        Assert.Equal(solvace.executionplans.domain.Entities.WorkTaskKind.Sentry,
            solvace.executionplans.domain.Entities.WorkTaskKind.FromStep("task", "claude", "consultar-sentry", (string?)step["title"]));
        Assert.DoesNotContain("Sentry", SeedSentryFlows0118.AmbienteTextOriginal);
        Assert.Contains("Sentry", SeedSentryFlows0118.AmbienteText0118);
        // a reserva da skill tem a mesma etapa, antes de investigar-codigo
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "skills", "analisar-bug", "scripts", "prmake-plan.sh"));
        Assert.True(script.IndexOf("\"key\":\"consultar-sentry\"", StringComparison.Ordinal) is var i && i > 0 &&
                    i < script.IndexOf(" {\"key\":\"investigar-codigo\",\"title\":\"Confirmar", StringComparison.Ordinal));
        Assert.Contains(SeedSentryFlows0118.AmbienteTextOriginal, script);
    }

    [Theory]
    [InlineData("bug-codigo-qa")]
    [InlineData("bug-codigo-sem-qa")]
    [InlineData("bug-tratamento-pelos-itens")]
    public void Code_flows_check_sentry_after_the_deploy(string key)
    {
        var flow = solvace.governance.domain.Flows.KnownFlows.Find(key)!;
        var keys = flow.Stages.Select(st => st.Key).ToList();
        var verify = flow.Stages.Single(st => st.Key == "conferir-sentry");
        Assert.True(verify.Optional);
        if (keys.Contains("mapear-deploy-aws")) Assert.Equal(keys.IndexOf("mapear-deploy-aws") + 1, keys.IndexOf("conferir-sentry"));
        Assert.Equal(solvace.executionplans.domain.Entities.WorkTaskKind.Sentry,
            solvace.executionplans.domain.Entities.WorkTaskKind.FromStep(verify.Kind, verify.Executor, verify.Key, verify.Title));
    }

    [Fact]
    public void Not_reproduced_and_rca_flows_use_the_sentry()
    {
        var notRepro = solvace.governance.domain.Flows.KnownFlows.Find("bug-nao-reproduz")!;
        Assert.True(notRepro.Stages.Single(st => st.Key == "investigar-sentry").Optional);
        Assert.Contains(notRepro.Detours, d => d.When.Contains("Sentry mostra o erro"));
        Assert.Contains(solvace.governance.domain.Flows.KnownFlows.Find("rca-bug")!.Detours, d => d.When.Contains("Sentry"));
        Assert.Contains(solvace.governance.domain.Flows.KnownFlows.Find("bug-codigo-sem-qa")!.Detours, d => d.When.Contains("continua no Sentry"));
        // fluxos sem erro de código não ganham Sentry
        foreach (var key in new[] { "bug-acesso", "bug-configuracao", "bug-orientacao", "bug-duplicado", "bug-mudanca" })
            Assert.DoesNotContain(solvace.governance.domain.Flows.KnownFlows.Find(key)!.Stages, st => st.Key.Contains("sentry"));
    }

    [Fact]
    public void Events_table_has_the_event_id_and_issue_shows_more_logs_when_asked()
    {
        var table = SentryText.Events(Json($"[{Event}]"), 10);
        Assert.Contains("| a1b2c3d4e5f60718 |", table);
        Assert.Contains("breadcrumbs=60", table);
        var crumbs = string.Join(",", Enumerable.Range(0, 40).Select(i => $$"""{"timestamp":"2026-12-02T18:29:{{i % 60:00}}Z","category":"log","message":"passo {{i}}"}"""));
        var evt = Json(Event.Replace("""{"type":"breadcrumbs","data":{"values":[""", $$"""{"type":"breadcrumbs","data":{"values":[{{crumbs}},"""));
        Assert.Contains("(últimos 15 de 42)", SentryText.Issue(Json(Group), evt, null));
        Assert.Contains("(últimos 42)", SentryText.Issue(Json(Group), evt, null, 60));
    }

    [Fact]
    public async Task Issue_with_event_id_reads_that_event()
    {
        var http = new FakeHttp(req => req.RequestUri!.AbsolutePath switch
        {
            var p when p.EndsWith("/issues/6123456789/") => Group,
            var p when p.EndsWith("/events/a1b2c3d4e5f60718/") => Event,
            var p when p.EndsWith("/tags/") => Tags,
            _ => null
        });
        var text = await Service(http, new Dictionary<string, string> { ["AuthToken"] = "t" }).IssueAsync("6123456789", null, default, "a1b2c3d4e5f60718", 60);
        Assert.Contains("Evento a1b2c3d4", text);
        Assert.DoesNotContain(http.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("/recommended/"));
    }

    // ------------------------------------------------------------------ apoio

    private static SentryService Service(FakeHttp http, Dictionary<string, string>? personal) =>
        new(new FakeResolver(personal), new FakeFactory(http), new MemoryCache(new MemoryCacheOptions()), NullLogger<SentryService>.Instance);

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "skills", "_tooling"))) return dir.FullName;
        throw new InvalidOperationException("Repositório não encontrado.");
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private const string Group = """
    {"id":"6123456789","shortId":"BOS-API-1A","title":"NullReferenceException: Object reference not set to an instance of an object.",
     "culprit":"Solvace.BOS.Application.Audits.CreateAuditHandler in Handle","permalink":"https://solvace.sentry.io/issues/6123456789/",
     "level":"error","status":"unresolved","count":"37","userCount":4,"firstSeen":"2026-11-28T10:01:00Z","lastSeen":"2026-12-02T18:30:00Z",
     "project":{"slug":"bos-api"},"firstRelease":{"version":"bos-api@2026.11.27"}}
    """;

    private const string Event = """
    {"eventID":"a1b2c3d4e5f60718","dateCreated":"2026-12-02T18:30:00Z",
     "tags":[{"key":"environment","value":"ReleaseVersion"},{"key":"url","value":"https://api-bos.solvacelabs.com/api/v1/Audit?access_token=xyz"},
             {"key":"server_name","value":"ip-10-0-0-5"}],
     "user":{"id":"77","email":"maria.silva@cliente.com","ip_address":"10.0.0.5"},
     "entries":[
       {"type":"request","data":{"method":"POST","url":"https://api-bos.solvacelabs.com/api/v1/Audit?access_token=xyz",
         "headers":[["Authorization","Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc"]],"cookies":"session=1"}},
       {"type":"exception","data":{"values":[
         {"type":"InvalidOperationException","value":"inner","stacktrace":{"frames":[]}},
         {"type":"System.NullReferenceException","value":"Object reference not set; token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc",
          "stacktrace":{"frames":[
            {"filename":"System.Private.CoreLib/Task.cs","function":"Run","lineNo":10,"inApp":false},
            {"filename":"Solvace.BOS.API/Controllers/AuditController.cs","function":"Post","lineNo":40,"inApp":true},
            {"filename":"Solvace.BOS.Application/Audits/CreateAuditHandler.cs","function":"Handle","lineNo":88,"inApp":true}]}}]}},
       {"type":"breadcrumbs","data":{"values":[
         {"timestamp":"2026-12-02T18:29:59Z","category":"http","level":"info","data":{"method":"GET","url":"https://api-bos.solvacelabs.com/api/v1/Audit/7?x=1","status_code":404}},
         {"timestamp":"2026-12-02T18:30:00Z","category":"log","level":"error","message":"falhou para maria.silva@cliente.com"}]}}]}
    """;

    private const string Tags = """
    [{"key":"environment","totalValues":2,"topValues":[{"value":"ReleaseVersion","count":30},{"value":"Production","count":7}]},
     {"key":"url","totalValues":1,"topValues":[{"value":"https://api-bos.solvacelabs.com/api/v1/Audit?access_token=xyz","count":37}]},
     {"key":"browser","totalValues":0,"topValues":[]},{"key":"mechanism","totalValues":1,"topValues":[{"value":"generic","count":37}]}]
    """;

    private sealed class FakeResolver(Dictionary<string, string>? personal) : IPluginConfigurationResolver
    {
        public Guid? CurrentUserExternalId => Guid.NewGuid();

        public Task<PluginConfiguration> GetEffectiveConfigurationAsync(string pluginName, CancellationToken cancellationToken = default) =>
            personal is null
                ? throw new PersonalIntegrationRequiredException([pluginName])
                : Task.FromResult(new PluginConfiguration(new List<IDictionary<string, string>> { personal }));
    }

    private sealed class FakeHttp(Func<HttpRequestMessage, string?> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var body = respond(request);
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"detail":"Not found"}""") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
