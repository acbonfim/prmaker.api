using System.Security.Claims;
using System.Text;
using Cime.BuildingBlocks.Security.AccessKeys;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using solvace.prform.domain.Entities.Usage;
using solvace.prform.Usage;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0135: online/último acesso só com interação real na tela; uso por fora (executor, MCP, skills, API) separado.</summary>
public class ExternalUsage0135Tests
{
    private static readonly Guid Alex = Guid.Parse("7c1d7f0e-2f53-4b0c-9a35-0d3b7f6f8a11");
    private const string Browser = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 Chrome/131 Safari/537.36";

    // ---------------------------------------------------------------- de onde veio

    [Theory]
    [InlineData(AccessKeyKinds.Session, "/api/v1/Azure/cards/summary", Browser, null, null)]          // tela
    [InlineData(null, "/api/v1/Vpn", Browser, null, null)]                                              // tela com chave antiga
    [InlineData(AccessKeyKinds.Executor, "/api/v1/ExecutionQueue/claim", "prmake-agent/1.23.0", "agent", "executor")]
    [InlineData(AccessKeyKinds.Job, "/api/v1/ExecutionPlan/12/logs", "curl/8.7.1", null, "executor")]
    [InlineData(AccessKeyKinds.Claude, "/mcp", "claude-code/2.1", null, "mcp")]
    [InlineData(AccessKeyKinds.Session, "/mcp", Browser, null, "mcp")]                                 // MCP nunca é tela
    [InlineData(AccessKeyKinds.Personal, "/api/v1/ReverseEngineering/search", "curl/8.7.1", "skill", "skills")]
    [InlineData(AccessKeyKinds.Personal, "/api/v1/Usage/summary", "python-requests/2.32", null, "api")]
    [InlineData(null, "/api/v1/ExecutionQueue/next", "prmake-agent/1.10.0", "agent", "executor")]      // executor com chave antiga
    [InlineData(AccessKeyKinds.Session, "/api/v1/Azure/cards", "curl/8.7.1", null, "api")]             // chave da sessão copiada num script
    public void Classifies_screen_and_outside_calls(string? kind, string path, string userAgent, string? client, string? channel)
    {
        var http = Http(kind, path, userAgent, client);
        var result = ExternalUsageClassifier.Classify(http.User, http.Request);
        Assert.Equal(channel, result?.Channel);
        if (result is { } r) Assert.Equal(kind ?? "legacy", r.KeyKind);
    }

    [Theory]
    [InlineData("GET", "/api/v1/ExecutionQueue/claim", null, null, "ExecutionQueue/claim")]
    [InlineData("GET", "/api/v1/ExecutionPlan/1234/logs", null, null, "ExecutionPlan/logs")]
    [InlineData("POST", "/api/v1.0/WorkItems/3f2b8a8e-5d4c-4b7e-9a1e-2c7d6b5a4f30/tasks/7", null, null, "WorkItems/tasks")]
    [InlineData("POST", "/mcp", "tools/call", "prmake_plan", "mcp:prmake_plan")]
    [InlineData("POST", "/mcp", "tools/list", null, "mcp:tools/list")]
    [InlineData("GET", "/mcp", null, null, "mcp:get")]
    [InlineData("GET", "/install.sh", null, null, "install.sh")]
    public void Area_is_the_endpoint_not_the_item(string method, string path, string? rpc, string? tool, string area) =>
        Assert.Equal(area, ExternalUsageClassifier.AreaOf(method, new PathString(path), rpc, tool));

    // ---------------------------------------------------------------- soma em memória, uma linha por hora

    [Fact]
    public async Task Calls_are_summed_per_hour_and_written_once_a_minute()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 11, 15, 10, 0, TimeSpan.Zero));
        var store = new MemoryStore();
        var meter = Meter(clock, store);

        meter.Record(Call("ExecutionQueue/claim", 200, 40));
        await store.Written.WaitAsync(TimeSpan.FromSeconds(5)); // a primeira grava na hora
        meter.Record(Call("ExecutionQueue/claim", 200, 60));
        meter.Record(Call("ExecutionQueue/claim", 500, 100));
        clock.Advance(TimeSpan.FromSeconds(30));
        meter.Record(Call("ExecutionQueue/claim", 200, 10));
        await Task.Delay(100);
        Assert.Single(store.Batches); // menos de um minuto: segue em memória

        var pending = Assert.Single(meter.Pending());
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.Zero), pending.Key.Hour);
        Assert.Equal(3, pending.Value.Requests);
        Assert.Equal(1, pending.Value.Errors);
        Assert.Equal(170, pending.Value.TotalMs);

        await meter.StopAsync(default); // desligando: grava o que falta
        Assert.Equal(2, store.Batches.Count);
        Assert.Empty(meter.Pending());
    }

    [Fact]
    public async Task Database_down_keeps_the_sum_for_the_next_write()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 11, 15, 10, 0, TimeSpan.Zero));
        var store = new MemoryStore { Fail = true };
        var meter = Meter(clock, store);
        meter.Record(Call("mcp:prmake_plan", 200, 5));
        await Task.Delay(200); // a primeira gravação (em segundo plano) falha e devolve a soma
        await meter.FlushAsync(default);
        Assert.Equal(1, Assert.Single(meter.Pending()).Value.Requests);

        store.Fail = false;
        meter.Record(Call("mcp:prmake_plan", 200, 5));
        await meter.FlushAsync(default);
        var written = Assert.Single(store.Batches.SelectMany(b => b));
        Assert.Equal(2, written.Value.Requests);
    }

    // ---------------------------------------------------------------- último acesso = interação real

    [Fact]
    public void Session_keeps_the_last_real_interaction_apart_from_the_last_batch()
    {
        var start = new DateTimeOffset(2026, 12, 11, 11, 0, 0, TimeSpan.Zero);
        var s = new UsageSession(Guid.NewGuid(), Alex, "alex", start);
        s.Report(start.AddMinutes(10), null, null, null, null, null, null, null, null, null, "Bancada", "/auth/x", 1, 0, 0, false, 1, 0, 1,
            lastInputAt: start.AddMinutes(9));
        // Aba parada há horas: o lote chega (chamadas automáticas), mas a última interação não anda.
        s.Report(start.AddHours(4), null, null, null, null, null, null, null, null, null, "Bancada", "/auth/x", 1, 0, 0, false, 0, 0, 1,
            lastInputAt: start.AddMinutes(9));
        Assert.Equal(start.AddHours(4), s.LastSeenAt);
        Assert.Equal(start.AddMinutes(9), s.LastInputAt);

        // Nunca no futuro nem para trás.
        s.Report(start.AddHours(5), null, null, null, null, null, null, null, null, null, null, null, 1, 0, 0, false, 0, 0, 0,
            lastInputAt: start.AddHours(9));
        Assert.Equal(start.AddHours(5), s.LastInputAt);
        s.Report(start.AddHours(6), null, null, null, null, null, null, null, null, null, null, null, 1, 0, 0, false, 0, 0, 0,
            lastInputAt: start.AddMinutes(1));
        Assert.Equal(start.AddHours(5), s.LastInputAt);
    }

    // ---------------------------------------------------------------- apoio

    private static ExternalUsageCall Call(string area, int status, long ms) =>
        new(Alex, "alex", "executor", AccessKeyKinds.Executor, area, status, ms, "GET /api/v1/" + area, "prmake-agent/1.23.0", "10.0.0.1");

    private static ExternalUsageMeter Meter(TimeProvider clock, MemoryStore store)
    {
        var services = new ServiceCollection().AddScoped<IExternalUsageStore>(_ => store).BuildServiceProvider();
        return new ExternalUsageMeter(services.GetRequiredService<IServiceScopeFactory>(), clock, NullLogger<ExternalUsageMeter>.Instance);
    }

    private static DefaultHttpContext Http(string? kind, string path, string userAgent, string? client)
    {
        var claims = new List<Claim> { new("ExternalId", Alex.ToString()), new(ClaimTypes.Name, "alex") };
        if (kind is not null) claims.Add(new Claim(AccessKeyClaims.Kind, kind));
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "x-api-key")) };
        http.Request.Path = path;
        http.Request.Headers.UserAgent = userAgent;
        if (client is not null) http.Request.Headers["X-Execution-Client"] = client;
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{}"));
        return http;
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class MemoryStore : IExternalUsageStore
    {
        public List<List<KeyValuePair<ExternalUsageKey, ExternalUsageBucket>>> Batches { get; } = [];
        public bool Fail { get; set; }
        private readonly SemaphoreSlim _written = new(0);
        public Task Written => _written.WaitAsync();

        public Task AddAsync(IReadOnlyList<KeyValuePair<ExternalUsageKey, ExternalUsageBucket>> rows, CancellationToken ct)
        {
            if (Fail) throw new InvalidOperationException("banco fora do ar");
            lock (Batches) Batches.Add([.. rows]);
            _written.Release();
            return Task.CompletedTask;
        }
    }
}
