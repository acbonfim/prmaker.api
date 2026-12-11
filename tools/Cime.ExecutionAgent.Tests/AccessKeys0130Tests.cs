using System.Text;
using System.Text.Json;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>0130: credencial com validade, chave curta das skills e MCP do Claude Code com chave da máquina.</summary>
[Collection("env")]
public class AccessKeys0130Tests
{
    private static string Jwt(string headerJson, string payloadJson)
    {
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{B64(headerJson)}.{B64(payloadJson)}.assinatura";
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static string NewKey(DateTimeOffset iat, DateTimeOffset exp) =>
        Jwt("{\"alg\":\"HS512\",\"kid\":\"k1\"}", $"{{\"iat\":{iat.ToUnixTimeSeconds()},\"exp\":{exp.ToUnixTimeSeconds()},\"kk\":\"executor\"}}");

    [Fact]
    public void Legacy_credential_without_kid_needs_renewal()
    {
        var legacy = Jwt("{\"alg\":\"HS256\"}", "{\"executorId\":\"x\"}");
        Assert.False(JwtInfo.HasKid(legacy));
        Assert.True(JwtInfo.NeedsRenewal(legacy, Now));
    }

    [Fact]
    public void New_credential_renews_after_half_of_its_lifetime()
    {
        var key = NewKey(Now.AddDays(-10), Now.AddDays(20));
        Assert.True(JwtInfo.HasKid(key));
        Assert.False(JwtInfo.NeedsRenewal(key, Now));
        Assert.True(JwtInfo.NeedsRenewal(key, Now.AddDays(5)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nao-e-jwt")]
    public void Nothing_to_renew_without_a_credential(string? token) => Assert.False(JwtInfo.NeedsRenewal(token, Now));

    [Fact]
    public void Reads_expiry() => Assert.Equal(Now.AddDays(30), JwtInfo.Expires(NewKey(Now, Now.AddDays(30))));

    [Theory]
    [InlineData("https://api.softhouse.app.br/api/v1", "https://api.softhouse.app.br/mcp")]
    [InlineData("https://api.softhouse.app.br/api/v1/", "https://api.softhouse.app.br/mcp")]
    [InlineData("http://localhost:5083/api/v1.0", "http://localhost:5083/mcp")]
    [InlineData("http://localhost:5083", "http://localhost:5083/mcp")]
    public void Mcp_url_from_api_base(string apiBase, string expected) => Assert.Equal(expected, ClaudeMcpKey.McpUrl(apiBase));

    [Fact]
    public void Mcp_key_due_when_missing_or_past_half_life()
    {
        var config = new AgentConfig();
        Assert.True(ClaudeMcpKey.Due(config, Now));
        config.McpKeyId = Guid.NewGuid();
        config.McpKeyIssuedAt = Now.AddDays(-5);
        config.McpKeyExpiresAt = Now.AddDays(25);
        Assert.False(ClaudeMcpKey.Due(config, Now));
        Assert.True(ClaudeMcpKey.Due(config, Now.AddDays(11)));
        config.McpKeyIssuedAt = DateTimeOffset.MinValue; // cadastro no Claude Code falhou → tenta de novo
        Assert.True(ClaudeMcpKey.Due(config, Now));
    }

    [Fact]
    public void Cached_user_token_valid_until_five_minutes_before_expiry()
    {
        var home = Path.Combine(Path.GetTempPath(), "prmake-0130-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", home);
        try
        {
            Assert.Null(UserTokens.Cached(Now));
            var expires = Now.AddMinutes(30);
            File.WriteAllText(UserTokens.CacheFile, JsonSerializer.Serialize(new AccessTokenResponse { Token = "t", ExpiresAt = expires },
                AgentJson.Default.AccessTokenResponse));
            Assert.Equal("t", UserTokens.Cached(Now)?.Token);
            Assert.Null(UserTokens.Cached(expires.AddMinutes(-4)));
            File.WriteAllText(UserTokens.CacheFile, "{quebrado");
            Assert.Null(UserTokens.Cached(Now));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PRMAKE_AGENT_HOME", null);
            Directory.Delete(home, recursive: true);
        }
    }
}
