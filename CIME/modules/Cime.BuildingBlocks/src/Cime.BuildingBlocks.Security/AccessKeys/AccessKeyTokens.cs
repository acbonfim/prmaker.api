using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace Cime.BuildingBlocks.Security.AccessKeys;

/// <summary>
/// 0130: monta a chave (JWT) — claims de quem é dono (sem as de controle de outra chave) + tipo, permissões, jti, validade,
/// assinada com a chave ativa do chaveiro (<c>kid</c> no cabeçalho).
/// </summary>
public sealed class AccessKeyTokens(SigningKeyRing ring, TimeProvider time)
{
    /// <summary>Claims de controle que nunca são copiadas de uma chave para outra.</summary>
    public static readonly IReadOnlySet<string> ControlClaims = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        JwtRegisteredClaimNames.Jti, JwtRegisteredClaimNames.Exp, JwtRegisteredClaimNames.Nbf, JwtRegisteredClaimNames.Iat,
        JwtRegisteredClaimNames.Aud, JwtRegisteredClaimNames.Iss, AccessKeyClaims.Kind, AccessKeyClaims.Scopes,
        AccessKeyClaims.TokenType
    };

    public string Create(IEnumerable<Claim> ownerClaims, string kind, Guid id, DateTimeOffset expiresAt,
        IEnumerable<string>? scopes = null, IEnumerable<string>? alsoSkip = null)
    {
        if (!AccessKeyKinds.All.Contains(kind)) throw new ArgumentException($"Tipo de chave desconhecido: {kind}", nameof(kind));
        var skip = new HashSet<string>(ControlClaims, StringComparer.OrdinalIgnoreCase);
        foreach (var s in alsoSkip ?? []) skip.Add(s);

        var claims = ownerClaims.Where(c => !skip.Contains(c.Type)).Select(c => new Claim(c.Type, c.Value)).ToList();
        claims.Add(new Claim(AccessKeyClaims.TokenType, AccessKeyClaims.TokenTypeValue));
        claims.Add(new Claim(AccessKeyClaims.Kind, kind));
        var scopeList = AccessKeyScopes.Normalize(scopes);
        if (scopeList.Count > 0) claims.Add(new Claim(AccessKeyClaims.Scopes, string.Join(' ', scopeList)));
        claims.Add(new Claim(JwtRegisteredClaimNames.Jti, id.ToString()));
        var now = time.GetUtcNow();
        claims.Add(new Claim(JwtRegisteredClaimNames.Iat, now.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64));

        var token = new JwtSecurityToken(claims: claims, notBefore: now.UtcDateTime.AddSeconds(-5),
            expires: expiresAt.UtcDateTime, signingCredentials: ring.ActiveCredentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>Hash (hex) para registrar chave antiga sem guardar a chave.</summary>
    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}
