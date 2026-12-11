using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Cime.BuildingBlocks.Security;
using Cime.BuildingBlocks.Security.AccessKeys;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using solvace.prform.Security;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0130: chaveiro, chave nova × antiga no handler, registro, corte das antigas e permissões.</summary>
public class AccessKeys0130Tests
{
    // Mesmo segredo e vetor do teste da auth (cime.auth.tests/AccessKeys0130Tests) — os dois lados derivam igual.
    private const string Secret = "0123456789abcdefghijklmnopqrstuvwxyz0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Auth:Secret"] = Secret,
        ["Auth:UrlBase"] = "http://127.0.0.1:1/api",
        ["Auth:ServicesAllowed:0"] = "svc",
        ["Auth:VerifyOnlineUserServices"] = "false"
    }).Build();

    private static readonly SigningKeyRing Ring = SigningKeyRing.FromConfiguration(Config);
    private static readonly AccessKeyTokens Tokens = new(Ring, TimeProvider.System);

    // Sem ClaimTypes.Name o handler não consulta "usuário ativo" na auth (teste sem rede).
    private static Claim[] Owner => [new("ExternalId", Guid.NewGuid().ToString()), new("Services", "svc"), new(ClaimTypes.Role, "user")];

    [Fact]
    public void Derived_k1_matches_the_shared_vector()
    {
        Assert.Equal("3b38ddf27df508a60c5320e6eaa34a1b", Convert.ToHexString(SigningKeyRing.Derive(Secret, "k1"))[..32].ToLowerInvariant());
        Assert.Equal("e252412102a5bc434837126298e8d9e43394cb4c60b215038870cc1e7f9748a7", XApiKeyAuthenticationHandler.InternalKey(Secret));
        Assert.Equal("k1", Ring.ActiveKid);
    }

    [Fact]
    public async Task New_registered_key_passes_and_records_the_use()
    {
        var registry = new FakeRegistry();
        var id = Guid.NewGuid();
        registry.Keys[id] = new AccessKeyState(id, AccessKeyKinds.Personal, DateTimeOffset.UtcNow.AddDays(1), null);
        var token = Tokens.Create(Owner, AccessKeyKinds.Personal, id, DateTimeOffset.UtcNow.AddDays(1), [AccessKeyScopes.Skills]);

        var (result, http) = await AuthenticateAsync(token, registry);

        Assert.True(result.Succeeded);
        Assert.Equal(["skills"], AccessKeyClaims.ScopesOf(result.Principal!));
        Assert.Equal(AccessKeyKinds.Personal, AccessKeyClaims.KindOf(result.Principal!));
        Assert.Equal(id, AccessKeyClaims.IdOf(result.Principal!));
        Assert.Contains(id, registry.Touched);
        Assert.Equal(200, http.Response.StatusCode);
    }

    [Fact]
    public async Task Revoked_missing_and_expired_keys_get_401_with_the_reason()
    {
        var registry = new FakeRegistry();
        var revoked = Guid.NewGuid();
        registry.Keys[revoked] = new AccessKeyState(revoked, AccessKeyKinds.Session, DateTimeOffset.UtcNow.AddHours(1), DateTimeOffset.UtcNow);
        var stale = Guid.NewGuid(); // JWT no prazo, mas o registro diz que venceu (validade encurtada)
        registry.Keys[stale] = new AccessKeyState(stale, AccessKeyKinds.Session, DateTimeOffset.UtcNow.AddMinutes(-1), null);

        Assert.Equal("revoked", await ErrorOf(Tokens.Create(Owner, AccessKeyKinds.Session, revoked, DateTimeOffset.UtcNow.AddHours(1), ["full"]), registry));
        Assert.Equal("revoked", await ErrorOf(Tokens.Create(Owner, AccessKeyKinds.Session, Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1), ["full"]), registry));
        Assert.Equal("expired", await ErrorOf(Tokens.Create(Owner, AccessKeyKinds.Session, stale, DateTimeOffset.UtcNow.AddHours(1), ["full"]), registry));
        Assert.Equal("expired", await ErrorOf(TokenExpiredAgo(TimeSpan.FromMinutes(5)), registry));
    }

    [Fact]
    public async Task Registry_down_is_503_and_unknown_kid_is_invalid()
    {
        var token = Tokens.Create(Owner, AccessKeyKinds.Personal, Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(1), ["read"]);
        var (_, http) = await AuthenticateAsync(token, new FakeRegistry { Down = true });
        Assert.Equal(503, http.Response.StatusCode);

        var otherRing = new SigningKeyRing([("k9", Secret + "-outro")], "k9", null);
        var foreign = new AccessKeyTokens(otherRing, TimeProvider.System)
            .Create(Owner, AccessKeyKinds.Personal, Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(1), ["read"]);
        Assert.Equal("invalid", await ErrorOf(foreign, new FakeRegistry()));
    }

    [Fact]
    public async Task Case_and_base_keys_skip_the_registry_but_respect_expiry()
    {
        var registry = new FakeRegistry();
        var ok = Tokens.Create(Owner, AccessKeyKinds.Case, Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(6));
        var (result, _) = await AuthenticateAsync(ok, registry);
        Assert.True(result.Succeeded);
        Assert.Empty(registry.Touched);
    }

    [Fact]
    public async Task Legacy_key_works_until_the_cutoff_and_its_use_is_recorded()
    {
        var legacy = LegacyToken(executor: false);
        var registry = new FakeRegistry();
        var (result, _) = await AuthenticateAsync(legacy, registry);
        Assert.True(result.Succeeded);
        var use = Assert.Single(registry.Legacy);
        Assert.Equal("api-key", use.Kind);
        Assert.Equal(AccessKeyTokens.Hash(legacy), use.TokenHash);

        registry.Cutoff = DateTimeOffset.UtcNow.AddMinutes(-1);
        Assert.Equal("legacy_disabled", await ErrorOf(legacy, registry));

        registry.Cutoff = DateTimeOffset.UtcNow.AddDays(3);
        var (executor, _) = await AuthenticateAsync(LegacyToken(executor: true), registry);
        Assert.True(executor.Succeeded);
        Assert.Equal("executor", registry.Legacy[^1].Kind);
    }

    [Fact]
    public async Task Bearer_of_the_web_does_not_open_the_api()
    {
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            claims: [new Claim("tokenType", "Bearer"), new Claim("Services", "svc")],
            signingCredentials: new SigningCredentials(Ring.LegacyKey, SecurityAlgorithms.HmacSha512)));
        Assert.Equal("invalid", await ErrorOf(token, new FakeRegistry()));
    }

    [Theory]
    [InlineData("skills", "POST", "/api/v1/ExecutionPlan/x/advance", false, null, true)]
    [InlineData("skills", "PUT", "/api/v1/PluginSettings/7", false, null, false)]
    [InlineData("skills", "POST", "/api/v1/Governance/hooks/events", false, null, true)]
    [InlineData("skills", "POST", "/api/v1/Governance/rules", false, null, false)]
    [InlineData("skills", "GET", "/api/v1/PluginConfiguration", false, null, true)]
    [InlineData("read", "GET", "/api/v1/ExecutionPlan/x", false, null, true)]
    [InlineData("read", "POST", "/api/v1/ExecutionPlan/x/advance", false, null, false)]
    [InlineData("read", "POST", "/mcp", true, null, true)] // tools/list, initialize
    [InlineData("read", "POST", "/mcp", true, "prmake_plan", true)]
    [InlineData("read", "POST", "/mcp", true, "prmake_advance", false)]
    [InlineData("base", "GET", "/api/v1/ReverseEngineering/items", false, null, true)]
    [InlineData("base", "GET", "/api/v1/ExecutionPlan/x", false, null, false)]
    [InlineData("base", "POST", "/mcp", true, "prmake_base_search", true)]
    [InlineData("base", "POST", "/mcp", true, "prmake_plan", false)]
    [InlineData("other", "GET", "/api/v1/x", false, null, false)]
    public void Scopes_allow_only_what_they_promise(string scope, string method, string path, bool mcp, string? tool, bool expected) =>
        Assert.Equal(expected, AccessKeyScopeMiddleware.Allows(scope, method, path, mcp, tool));

    [Fact]
    public void New_key_drops_control_claims_of_the_source()
    {
        var source = Tokens.Create(Owner, AccessKeyKinds.Executor, Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(30), ["skills"]);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new JwtSecurityTokenHandler().ReadJwtToken(source).Claims));
        var child = new JwtSecurityTokenHandler().ReadJwtToken(
            Tokens.Create(principal.Claims, AccessKeyKinds.Job, Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1), ["skills"]));
        Assert.Single(child.Claims, c => c.Type == "kk");
        Assert.Equal("job", child.Claims.First(c => c.Type == "kk").Value);
        Assert.Single(child.Claims, c => c.Type == "jti");
        Assert.Single(child.Claims, c => c.Type == "exp");
    }

    // ── apoio ─────────────────────────────────────────────────────────────────────────────────────

    private static string LegacyToken(bool executor)
    {
        var claims = new List<Claim> { new("tokenType", "x-api-key"), new("Services", "svc"), new("ExternalId", Guid.NewGuid().ToString()) };
        if (executor) claims.Add(new Claim("executorId", Guid.NewGuid().ToString()));
        var key = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(Secret));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(claims: claims, expires: DateTime.UtcNow.AddDays(-1),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha512)));
    }

    private static string TokenExpiredAgo(TimeSpan ago)
    {
        var past = new FixedTime(DateTimeOffset.UtcNow - ago - TimeSpan.FromHours(1));
        return new AccessKeyTokens(Ring, past).Create(Owner, AccessKeyKinds.Case, Guid.NewGuid(), DateTimeOffset.UtcNow - ago);
    }

    private static async Task<string?> ErrorOf(string token, FakeRegistry registry)
    {
        var (result, http) = await AuthenticateAsync(token, registry);
        Assert.False(result.Succeeded);
        http.Response.Body.Position = 0;
        var body = await new StreamReader(http.Response.Body).ReadToEndAsync();
        return System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("error").GetString();
    }

    private static async Task<(AuthenticateResult Result, HttpContext Http)> AuthenticateAsync(string token, FakeRegistry registry)
    {
        var services = new ServiceCollection().AddSingleton<IAccessKeyRegistry>(registry).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Path = "/api/v1/ExecutionPlan/x";
        http.Request.Headers["x-api-key"] = token;
        http.Response.Body = new MemoryStream();
#pragma warning disable CS0618
        var handler = new XApiKeyAuthenticationHandler(new StaticOptions(), NullLoggerFactory.Instance, UrlEncoder.Default,
            new SystemClock(), Config);
#pragma warning restore CS0618
        await handler.InitializeAsync(new AuthenticationScheme("XApiKey", null, typeof(XApiKeyAuthenticationHandler)), http);
        var result = await handler.AuthenticateAsync();
        // Como o ASP.NET: autenticação falhou → a autorização desafia, e a recusa é escrita no desafio (0131).
        if (!result.Succeeded) await handler.ChallengeAsync(null);
        return (result, http);
    }

    private sealed class StaticOptions : IOptionsMonitor<AuthenticationSchemeOptions>
    {
        public AuthenticationSchemeOptions CurrentValue { get; } = new();
        public AuthenticationSchemeOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<AuthenticationSchemeOptions, string?> listener) => null;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeRegistry : IAccessKeyRegistry
    {
        public Dictionary<Guid, AccessKeyState> Keys { get; } = new();
        public List<Guid> Touched { get; } = new();
        public List<LegacyKeyUse> Legacy { get; } = new();
        public DateTimeOffset? Cutoff { get; set; }
        public bool Down { get; set; }

        public Task<AccessKeyState?> FindAsync(Guid id, CancellationToken ct) =>
            Down ? throw new AccessKeyRegistryUnavailableException("fora") : Task.FromResult(Keys.GetValueOrDefault(id));

        public Task TouchAsync(Guid id, string origin, string? ip, CancellationToken ct)
        {
            Touched.Add(id);
            return Task.CompletedTask;
        }

        public Task RecordLegacyUseAsync(LegacyKeyUse use, CancellationToken ct)
        {
            Legacy.Add(use);
            return Task.CompletedTask;
        }

        public Task<DateTimeOffset?> LegacyKeysUntilAsync(CancellationToken ct) => Task.FromResult(Cutoff);
    }
}
