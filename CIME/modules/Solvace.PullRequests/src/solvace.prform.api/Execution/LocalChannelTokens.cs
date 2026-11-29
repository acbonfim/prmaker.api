using System.Text.RegularExpressions;
using solvace.prform.application.Security;

namespace solvace.prform.Execution;

/// <summary>
/// 0108: token curto do canal local tela ↔ executor (rotas <c>/local/*</c> do servidor do executor em 127.0.0.1).
/// <list type="number">
/// <item>A tela pede <c>POST ExecutionWorker/local-token {purpose}</c> com a api-key de quem está logado → token de 5 min
/// para UM propósito (ex.: <c>github</c>; a 0109 — Meus acessos — usa <c>credentials</c>).</item>
/// <item>A tela chama o executor desta máquina com o token no cabeçalho <c>X-PRMake-Local-Token</c>.</item>
/// <item>O executor confere na API (<c>POST ExecutionWorker/local-token/verify {token, purpose}</c>) com a credencial
/// DELE: só vale se o token for do dono do executor (regra 78723 — o executor age com as credenciais do dono) e do mesmo
/// propósito. Sem estado no servidor: o token é um <see cref="SignedTicket"/> assinado com chave derivada do Auth:Secret.</item>
/// </list>
/// </summary>
public partial class LocalChannelTokens(IConfiguration configuration, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private const string Label = "local-channel";

    /// <summary>Payload: usuário, propósito, validade (unix) e nonce.</summary>
    public sealed record LocalTicket(Guid U, string P, long E, string N);

    [GeneratedRegex("^[a-z][a-z0-9-]{1,31}$")]
    private static partial Regex PurposeRegex();

    public static bool IsValidPurpose(string? purpose) => purpose is not null && PurposeRegex().IsMatch(purpose);

    public (string Token, DateTimeOffset ExpiresAt) Issue(Guid user, string purpose)
    {
        if (!IsValidPurpose(purpose))
            throw new ArgumentException("Propósito inválido.", nameof(purpose));
        var expires = time.GetUtcNow().Add(Lifetime);
        return (SignedTicket.Create(Key(), new LocalTicket(user, purpose, expires.ToUnixTimeSeconds(), SignedTicket.NewNonce())), expires);
    }

    /// <summary>Token íntegro, no prazo e do propósito pedido; null = recusado.</summary>
    public LocalTicket? Validate(string? token, string? purpose) =>
        SignedTicket.Read<LocalTicket>(Key(), token) is { } t && t.E >= time.GetUtcNow().ToUnixTimeSeconds()
        && string.Equals(t.P, purpose, StringComparison.Ordinal) && t.U != Guid.Empty
            ? t
            : null;

    private byte[] Key() => SignedTicket.DeriveKey(configuration["Auth:Secret"], Label);
}
