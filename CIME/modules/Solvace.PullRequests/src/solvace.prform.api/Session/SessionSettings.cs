using System.Globalization;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Extensions;

namespace solvace.prform.Session;

/// <summary>
/// 0125: chaves do plugin "Session Configurations" (Configurações → Sessão e acesso) — tempo de inatividade até a sessão
/// encerrar, aviso antes do fim e a oferta de entrar com biometria. Valem para todos; ninguém tem valor pessoal.
/// </summary>
public static class SessionConfigurationKeys
{
    public const string PluginName = "Session Configurations";

    public const string IdleTimeoutMinutes = "IdleTimeoutMinutes";
    public const string IdleWarningSeconds = "IdleWarningSeconds";
    public const string PasskeyOfferEnabled = "PasskeyOfferEnabled";
}

/// <summary>Resposta do <c>GET Session/settings</c> (o front encerra a sessão parada e oferece a biometria).</summary>
public sealed record SessionSettingsResponse(int IdleTimeoutMinutes, int IdleWarningSeconds, bool PasskeyOfferEnabled)
{
    public const int DefaultIdleTimeoutMinutes = 10;
    public const int DefaultIdleWarningSeconds = 60;
    public const int MaxIdleTimeoutMinutes = 480;
    public const int MinIdleWarningSeconds = 15;
    public const int MaxIdleWarningSeconds = 300;

    public static SessionSettingsResponse Default { get; } = new(DefaultIdleTimeoutMinutes, DefaultIdleWarningSeconds, true);

    /// <summary>
    /// Valores do plugin → configuração válida: ausente ou texto = o padrão; fora dos limites = o limite (0 minutos =
    /// desligado). O aviso nunca passa do tempo todo (com 1 minuto, avisa a 30 s do fim). Público para teste.
    /// </summary>
    public static SessionSettingsResponse From(IDictionary<string, string>? values)
    {
        string? Get(string key) => values?.FirstOrDefault(kv => kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

        var minutes = Math.Clamp(ParseInt(Get(SessionConfigurationKeys.IdleTimeoutMinutes)) ?? DefaultIdleTimeoutMinutes, 0, MaxIdleTimeoutMinutes);
        var warning = Math.Clamp(ParseInt(Get(SessionConfigurationKeys.IdleWarningSeconds)) ?? DefaultIdleWarningSeconds, MinIdleWarningSeconds, MaxIdleWarningSeconds);
        if (minutes > 0) warning = Math.Min(warning, minutes * 60 / 2);
        var offer = bool.TryParse(Get(SessionConfigurationKeys.PasskeyOfferEnabled)?.Trim(), out var b) ? b : true;
        return new SessionSettingsResponse(minutes, warning, offer);
    }

    private static int? ParseInt(string? value) =>
        int.TryParse((value ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
}

public interface ISessionSettings
{
    Task<SessionSettingsResponse> GetAsync(CancellationToken ct);
}

/// <summary>
/// Lê do plugin pelo cache de plugins (em memória, recarregado quando as Configurações mudam); plugin ausente = o padrão.
/// </summary>
public sealed class PluginSessionSettings(IPluginConfigurationResolver resolver, ILogger<PluginSessionSettings> logger) : ISessionSettings
{
    public async Task<SessionSettingsResponse> GetAsync(CancellationToken ct)
    {
        try
        {
            var config = await resolver.GetEffectiveConfigurationAsync(SessionConfigurationKeys.PluginName, ct);
            var values = string.IsNullOrWhiteSpace(config.Options) ? null : config.Options.JsonToListOfDictionaries().FirstOrDefault();
            return SessionSettingsResponse.From(values);
        }
        catch (Exception e) when (e is InvalidOperationException or PersonalIntegrationRequiredException)
        {
            logger.LogWarning("Plugin {Plugin} indisponível: {Error} — sessão com os padrões.", SessionConfigurationKeys.PluginName, e.Message);
            return SessionSettingsResponse.Default;
        }
    }
}
