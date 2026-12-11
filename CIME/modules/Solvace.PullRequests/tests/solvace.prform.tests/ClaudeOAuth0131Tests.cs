using System.Security.Claims;
using System.Web;
using Cime.BuildingBlocks.Security.AccessKeys;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using solvace.prform.Security;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0131: OAuth do MCP — retorno só loopback, clientes, pedido → consentimento → código, PKCE, renovação recalculável.</summary>
public class ClaudeOAuth0131Tests
{
    private const string Secret = "0123456789abcdefghijklmnopqrstuvwxyz0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private static readonly IConfiguration Config = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:Secret"] = Secret }).Build();

    // Só as partes sem banco (a troca do código e a renovação com banco estão no e2e).
    private static ClaudeOAuth OAuth() => new(null!, new AccessKeyTokens(SigningKeyRing.FromConfiguration(Config), TimeProvider.System),
        null!, Config, TimeProvider.System, NullLogger<ClaudeOAuth>.Instance);

    [Theory]
    [InlineData("http://localhost:47631/callback", true)]
    [InlineData("http://127.0.0.1:5555/callback", true)]
    [InlineData("https://localhost:47631/callback", false)]
    [InlineData("http://evil.com/callback", false)]
    [InlineData("http://localhost.evil.com:80/callback", false)]
    [InlineData("http://localhost:47631/callback#x", false)]
    [InlineData(null, false)]
    public void Only_loopback_http_redirects(string? uri, bool ok) => Assert.Equal(ok, ClaudeOAuth.IsLoopbackRedirect(uri));

    [Fact]
    public void Known_client_and_dynamic_clients_only_with_their_redirects()
    {
        var oauth = OAuth();
        Assert.Equal("Claude Code", oauth.ClientName("prmake-claude-code", "http://localhost:47631/callback"));
        Assert.Null(oauth.ClientName("prmake-claude-code", "http://evil.com/callback"));
        Assert.Null(oauth.ClientName("outro", "http://localhost:47631/callback"));

        var dcr = oauth.Register("Claude Code (MCP)", ["http://localhost:6000/callback"]);
        Assert.StartsWith("dcr.", dcr);
        Assert.Equal("Claude Code (MCP)", oauth.ClientName(dcr, "http://localhost:6000/callback"));
        Assert.Null(oauth.ClientName(dcr, "http://localhost:6001/callback"));
        Assert.Null(oauth.ClientName(dcr[..^3] + "abc", "http://localhost:6000/callback"));
        Assert.Throws<ClaudeOAuth.OAuthError>(() => oauth.Register("x", ["https://evil.com/cb"]));
    }

    [Fact]
    public void Consent_returns_code_or_denial_to_the_registered_redirect()
    {
        var oauth = OAuth();
        var req = oauth.CreateRequest("prmake-claude-code", "Claude Code", "http://localhost:47631/callback", "chal", "st8", null);
        var view = oauth.View(req);
        Assert.Equal(["skills"], view.Scopes);
        Assert.Equal("localhost:47631", view.RedirectHost);

        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "ana"), new Claim("kk", "session"), new Claim("jti", "x")]));
        var ok = new Uri(oauth.Decide(req, true, ["read"], user));
        var q = HttpUtility.ParseQueryString(ok.Query);
        Assert.Equal("localhost", ok.Host);
        Assert.Equal("st8", q["state"]);
        Assert.False(string.IsNullOrEmpty(q["code"]));

        var denied = HttpUtility.ParseQueryString(new Uri(oauth.Decide(req, false, null, user)).Query);
        Assert.Equal("access_denied", denied["error"]);
        Assert.Null(denied["code"]);

        Assert.Throws<ClaudeOAuth.OAuthError>(() => oauth.View(req + "x"));
    }

    [Fact]
    public void Pkce_s256_matches_rfc7636_example() =>
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", ClaudeOAuth.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

    [Fact]
    public void Refresh_token_is_recomputable_and_tamper_proof()
    {
        var oauth = OAuth();
        var id = Guid.NewGuid();
        var token = oauth.Refresh(id, 3);
        Assert.Equal((id, 3), oauth.ParseRefresh(token));
        var parts = token.Split('.');
        Assert.Null(oauth.ParseRefresh($"{parts[0]}.4.{parts[2]}"));
        Assert.Null(oauth.ParseRefresh("lixo"));
    }

    [Fact]
    public void Generic_request_suggests_only_skills()
    {
        Assert.Equal(["skills"], ClaudeOAuth.SuggestedScopes(["full skills read base"]));
        Assert.Equal(["skills"], ClaudeOAuth.SuggestedScopes(["full"]));
        Assert.Equal(["skills"], ClaudeOAuth.SuggestedScopes(null));
        Assert.Equal(["read"], ClaudeOAuth.SuggestedScopes(["read"]));
    }

    [Fact]
    public void Scopes_default_to_skills_and_accept_space_separated()
    {
        Assert.Equal(["skills"], ClaudeOAuth.NormalizeScopes(null));
        Assert.Equal(["read", "base"], ClaudeOAuth.NormalizeScopes(["read base"]));
        Assert.Equal(["full"], ClaudeOAuth.NormalizeScopes(["skills full"]));
    }
}
