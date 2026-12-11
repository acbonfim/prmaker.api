using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using cliqx.auth.api.Models;
using cliqx.auth.api.Security;
using cliqx.auth.api.Services.Application;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace cime.auth.tests;

/// <summary>0130: chaveiro, formato da chave, regras das chaves e código de senha.</summary>
public class AccessKeys0130Tests
{
    // Mesmo segredo e vetor do teste da API principal (SigningKeyRingTests) — os dois lados derivam igual.
    public const string Secret = "0123456789abcdefghijklmnopqrstuvwxyz0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    [Fact]
    public void Derived_k1_matches_the_shared_vector()
    {
        Assert.Equal("3b38ddf27df508a60c5320e6eaa34a1b", Convert.ToHexString(SigningKeys.Derive(Secret, "k1"))[..32].ToLowerInvariant());
        Assert.Equal("e252412102a5bc434837126298e8d9e43394cb4c60b215038870cc1e7f9748a7", SigningKeys.InternalKey(Secret));
    }

    [Fact]
    public void Ring_without_configuration_signs_with_k1_and_keeps_the_legacy_key()
    {
        SigningKeys.Configure([], null, Secret);
        Assert.Equal("k1", SigningKeys.ActiveKid);
        Assert.NotNull(SigningKeys.LegacyKey);
        Assert.Single(SigningKeys.Resolve(null));
        Assert.Single(SigningKeys.Resolve("k1"));
        Assert.Empty(SigningKeys.Resolve("k9"));
    }

    [Fact]
    public void Configured_ring_uses_the_active_kid_and_rejects_short_secrets()
    {
        SigningKeys.Configure([("k2", Secret + "x"), ("k3", Secret + "y")], "k2", Secret);
        Assert.Equal("k2", SigningKeys.ActiveKid);
        Assert.Empty(SigningKeys.Resolve("k1")); // derivada só existe sem chaves configuradas
        Assert.Throws<InvalidOperationException>(() => SigningKeys.Configure([("k2", "curta")], null, Secret));
        Assert.Throws<InvalidOperationException>(() => SigningKeys.Configure([("k2", Secret + "x")], "k7", Secret));
        SigningKeys.Configure([], null, Secret);
    }

    [Fact]
    public void Written_key_has_kid_kind_scopes_jti_and_expiry()
    {
        SigningKeys.Configure([], null, Secret);
        var id = Guid.NewGuid();
        var exp = DateTimeOffset.UtcNow.AddHours(12);
        var token = AccessKeyTokenWriter.Write([new Claim(ClaimTypes.Name, "ana"), new Claim("ExternalId", Guid.NewGuid().ToString())],
            "session", id, exp, ["full"]);
        var principal = new JwtSecurityTokenHandler().ValidateToken(token, new TokenValidationParameters
        {
            IssuerSigningKeyResolver = (_, _, kid, _) => SigningKeys.Resolve(kid), ValidateIssuer = false, ValidateAudience = false
        }, out var validated);
        var jwt = (JwtSecurityToken)validated;
        Assert.Equal("k1", jwt.Header.Kid);
        Assert.Equal(id.ToString(), jwt.Id);
        Assert.Equal("session", principal.FindFirst("kk")?.Value);
        Assert.Equal("full", principal.FindFirst("ks")?.Value);
        Assert.Equal("x-api-key", principal.FindFirst("tokenType")?.Value);
        Assert.InRange(jwt.ValidTo, exp.UtcDateTime.AddSeconds(-2), exp.UtcDateTime.AddSeconds(2));
    }

    [Fact]
    public void Scopes_are_normalized_and_full_swallows_the_others()
    {
        Assert.Equal(["skills", "read"], AccessKeyRules.NormalizeScopes(["Skills", "read", "skills", "x"]));
        Assert.Equal(["full"], AccessKeyRules.NormalizeScopes(["read", "FULL"]));
        Assert.Empty(AccessKeyRules.NormalizeScopes(null));
    }

    [Fact]
    public void Days_and_settings_are_clamped()
    {
        var s = new SecuritySettings { PersonalKeyDefaultDays = 30, PersonalKeyMaxDays = 90 };
        Assert.Equal(30, AccessKeyRules.ClampDays(null, s));
        Assert.Equal(90, AccessKeyRules.ClampDays(400, s));
        Assert.Equal(7, AccessKeyRules.ClampDays(7, s));
        var sane = AccessKeyRules.Sanitize(new SecuritySettingsDto(null, 0, 500, 1000, 0, 100), new SecuritySettings());
        Assert.Equal(1, sane.SessionKeyHours);
        Assert.Equal(365, sane.PersonalKeyMaxDays);
        Assert.Equal(365, sane.PersonalKeyDefaultDays);
        Assert.Equal(1, sane.ExecutorKeyDays);
        Assert.Equal(24, sane.JobKeyMaxHours);
    }

    [Fact]
    public void Personal_keys_can_last_up_to_one_year_by_default()
    {
        var s = new SecuritySettings();
        Assert.Equal(365, s.PersonalKeyMaxDays);
        Assert.Equal(365, AccessKeyRules.ClampDays(365, s));
        Assert.Equal(365, AccessKeyRules.ClampDays(500, s));
        Assert.Contains(365, AccessKeyRules.DayOptions);
        Assert.Contains(180, AccessKeyRules.DayOptions);
    }

    [Fact]
    public void Status_follows_revocation_then_expiry()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal("active", AccessKeyRules.StatusOf(new AccessKey { ExpiresAt = now.AddMinutes(1) }, now));
        Assert.Equal("expired", AccessKeyRules.StatusOf(new AccessKey { ExpiresAt = now }, now));
        Assert.Equal("revoked", AccessKeyRules.StatusOf(new AccessKey { ExpiresAt = now.AddDays(1), RevokedAt = now }, now));
    }

    [Theory]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 Chrome/131.0 Safari/537.36", "Navegador · Chrome no macOS")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 Version/18.0 Mobile Safari/604.1", "Navegador · Safari no iPhone")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0 Safari/537.36 Edg/131.0", "Navegador · Edge no Windows")]
    [InlineData(null, "Navegador")]
    public void Session_name_comes_from_the_browser(string? ua, string expected) =>
        Assert.Equal(expected, AccessKeyService.SessionName(ua));

    [Fact]
    public void Password_code_is_8_digits_from_a_crypto_source_and_compared_safely()
    {
        var codes = Enumerable.Range(0, 50).Select(_ => PasswordService.NewCode()).ToList();
        Assert.All(codes, c => Assert.Matches("^SVC-\\d{8}$", c));
        Assert.True(codes.Distinct().Count() > 45);
        Assert.True(PasswordService.CodeMatches("SVC-12345678", " SVC-12345678 "));
        Assert.False(PasswordService.CodeMatches("SVC-12345678", "SVC-12345679"));
        Assert.False(PasswordService.CodeMatches(null, "SVC-1"));
    }
}
