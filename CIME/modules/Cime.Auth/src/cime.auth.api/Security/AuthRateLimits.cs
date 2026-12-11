namespace cliqx.auth.api.Security;

/// <summary>0130: limite de tentativas nas rotas anônimas sensíveis (por IP).</summary>
public static class AuthRateLimits
{
    public const string Sensitive = "sensitive";
    public const int SensitivePerWindow = 20;
    /// <summary>Login: mais folgado (escritório inteiro atrás de um IP só).</summary>
    public const string Login = "login";
    public const int LoginPerWindow = 60;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
}
