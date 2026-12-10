using solvace.prform.PluginSettings;
using solvace.prform.Session;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0125: configurações da sessão — padrões, limites e o mesmo padrão no catálogo.</summary>
public class SessionSettingsTests
{
    private static Dictionary<string, string> Values(string? minutes = null, string? warning = null, string? offer = null)
    {
        var d = new Dictionary<string, string>();
        if (minutes is not null) d[SessionConfigurationKeys.IdleTimeoutMinutes] = minutes;
        if (warning is not null) d[SessionConfigurationKeys.IdleWarningSeconds] = warning;
        if (offer is not null) d[SessionConfigurationKeys.PasskeyOfferEnabled] = offer;
        return d;
    }

    [Fact]
    public void Missing_plugin_or_keys_use_the_defaults()
    {
        Assert.Equal(new SessionSettingsResponse(10, 60, true), SessionSettingsResponse.From(null));
        Assert.Equal(new SessionSettingsResponse(10, 60, true), SessionSettingsResponse.From(Values()));
        Assert.Equal(SessionSettingsResponse.Default, SessionSettingsResponse.From(Values("abc", "", "talvez")));
    }

    [Fact]
    public void Values_are_read_case_insensitive_and_trimmed()
    {
        var values = new Dictionary<string, string> { ["idletimeoutminutes"] = " 25 ", ["IDLEWARNINGSECONDS"] = "90", ["PasskeyOfferEnabled"] = "False" };
        Assert.Equal(new SessionSettingsResponse(25, 90, false), SessionSettingsResponse.From(values));
    }

    [Theory]
    [InlineData("0", "60", 0, 60)]      // desligado: o aviso fica como está (não é usado)
    [InlineData("-5", "60", 0, 60)]
    [InlineData("9999", "60", 480, 60)]
    [InlineData("10", "5", 10, 15)]
    [InlineData("10", "9999", 10, 300)]
    [InlineData("1", "60", 1, 30)]      // aviso nunca passa da metade do tempo
    public void Out_of_range_values_are_clamped(string minutes, string warning, int expectedMinutes, int expectedWarning)
    {
        var s = SessionSettingsResponse.From(Values(minutes, warning));
        Assert.Equal(expectedMinutes, s.IdleTimeoutMinutes);
        Assert.Equal(expectedWarning, s.IdleWarningSeconds);
    }

    [Fact]
    public void Catalog_defaults_and_limits_match_the_code()
    {
        var fields = PluginSettingsCatalog.Fields.Where(f => f.Plugin == PluginSettingsCatalog.Session).ToDictionary(f => f.Key);
        Assert.Equal(3, fields.Count);
        Assert.All(fields.Values, f => Assert.Equal("sessao", f.Section));

        var minutes = fields[SessionConfigurationKeys.IdleTimeoutMinutes];
        Assert.Equal("10", minutes.Default);
        Assert.Equal(0m, minutes.Min);
        Assert.Equal((decimal)SessionSettingsResponse.MaxIdleTimeoutMinutes, minutes.Max);

        var warning = fields[SessionConfigurationKeys.IdleWarningSeconds];
        Assert.Equal("60", warning.Default);
        Assert.Equal((decimal)SessionSettingsResponse.MinIdleWarningSeconds, warning.Min);
        Assert.Equal((decimal)SessionSettingsResponse.MaxIdleWarningSeconds, warning.Max);

        Assert.Equal("true", fields[SessionConfigurationKeys.PasskeyOfferEnabled].Default);
    }
}
