using System.Security.Cryptography;
using System.Text;

namespace cliqx.auth.api.Security;

/// <summary>
/// 0130: rotas que só a API principal usa (usuário ativo, acesso a serviço) deixam de ser abertas — exigem o cabeçalho
/// <c>X-Internal-Key</c> = <see cref="SigningKeys.InternalKey"/>(Auth:Secret). Enquanto <c>Auth:RequireInternalKey</c> for
/// false (a primeira publicação: a API principal antiga ainda chama sem o cabeçalho), chamada sem cabeçalho passa; com
/// cabeçalho errado, nunca.
/// </summary>
public static class InternalCalls
{
    public const string Header = "X-Internal-Key";

    private static string _expected = string.Empty;
    private static bool _required;

    public static void Configure(IConfiguration configuration)
    {
        _expected = string.IsNullOrEmpty(Settings.Secret) ? string.Empty : SigningKeys.InternalKey(Settings.Secret);
        _required = bool.TryParse(configuration["Auth:RequireInternalKey"], out var r) && r;
    }

    public static bool Allowed(HttpContext http)
    {
        var given = http.Request.Headers[Header].ToString();
        if (string.IsNullOrEmpty(given)) return !_required;
        return _expected.Length > 0 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(_expected));
    }
}
