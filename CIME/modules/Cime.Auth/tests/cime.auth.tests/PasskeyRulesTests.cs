using Xunit;
using cliqx.auth.api.Models;
using cliqx.auth.api.Services.Application;

namespace cime.auth.tests;

public class PasskeyRulesTests
{
    private static readonly PasskeySettings Settings = new()
    {
        ServerDomain = "softhouse.app.br",
        AllowedOrigins = new() { "https://app.softhouse.app.br", "http://localhost:4200/" }
    };

    [Theory]
    [InlineData("https://app.softhouse.app.br", false, true)]
    [InlineData("https://APP.softhouse.app.br/", false, true)]
    [InlineData("http://localhost:4200", false, true)]
    [InlineData("https://app.softhouse.app.br", true, false)] // dentro de iframe de outra origem
    [InlineData("https://evil.softhouse.app.br", false, false)]
    [InlineData("http://app.softhouse.app.br", false, false)]
    [InlineData("http://localhost:4201", false, false)]
    [InlineData("", false, false)]
    [InlineData(null, false, false)]
    public void Only_configured_front_origins_are_accepted(string? origin, bool crossOrigin, bool expected) =>
        Assert.Equal(expected, Settings.IsAllowedOrigin(origin, crossOrigin));

    [Fact]
    public void Challenge_is_usable_only_for_its_kind_user_and_time()
    {
        var now = new DateTime(2026, 12, 10, 12, 0, 0);
        var register = new PasskeyChallenge { Kind = PasskeyChallenge.KindRegister, UserId = 7, ExpiresAt = now.AddMinutes(1) };
        var login = new PasskeyChallenge { Kind = PasskeyChallenge.KindLogin, UserId = null, ExpiresAt = now.AddMinutes(1) };

        Assert.True(PasskeyChallengeRules.IsUsable(register, PasskeyChallenge.KindRegister, 7, now));
        Assert.False(PasskeyChallengeRules.IsUsable(register, PasskeyChallenge.KindRegister, 8, now)); // de outra pessoa
        Assert.False(PasskeyChallengeRules.IsUsable(register, PasskeyChallenge.KindLogin, null, now)); // tipo trocado
        Assert.False(PasskeyChallengeRules.IsUsable(register, PasskeyChallenge.KindRegister, 7, now.AddMinutes(2))); // vencido
        Assert.True(PasskeyChallengeRules.IsUsable(login, PasskeyChallenge.KindLogin, null, now));
        Assert.False(PasskeyChallengeRules.IsUsable(login, PasskeyChallenge.KindLogin, 7, now));
    }

    [Fact]
    public void Challenge_lives_five_minutes() =>
        Assert.Equal(TimeSpan.FromMinutes(5), PasskeyChallenge.Lifetime);

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("  MacBook · Chrome ", "MacBook · Chrome")]
    public void Name_is_trimmed_and_empty_means_none(string? name, string? expected) =>
        Assert.Equal(expected, PasskeyService.CleanName(name));

    [Fact]
    public void Name_is_capped() =>
        Assert.Equal(PasskeyService.MaxNameLength, PasskeyService.CleanName(new string('a', 200))!.Length);

    [Fact]
    public void Credential_id_round_trips_as_base64url()
    {
        var raw = new byte[] { 0xfb, 0xff, 0x00, 0x10, 0x3e, 0x3f };
        var encoded = PasskeyService.EncodeId(raw);
        Assert.DoesNotContain('+', encoded);
        Assert.DoesNotContain('/', encoded);
        Assert.DoesNotContain('=', encoded);
        Assert.Equal(raw, PasskeyService.DecodeId(encoded));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("não é base64!")]
    public void Invalid_credential_id_decodes_to_null(string? id) =>
        Assert.Null(PasskeyService.DecodeId(id));
}
