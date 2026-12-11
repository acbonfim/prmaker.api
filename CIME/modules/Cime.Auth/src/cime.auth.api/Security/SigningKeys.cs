using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace cliqx.auth.api.Security;

/// <summary>
/// 0130: chaveiro de assinatura — mesma regra de <c>Cime.BuildingBlocks.Security.AccessKeys.SigningKeyRing</c> (a auth não
/// referencia o BuildingBlocks; os testes dos dois lados conferem o mesmo vetor):
/// <c>Auth:SigningKeys</c> = <c>[{Kid, Secret}]</c> + <c>Auth:ActiveKid</c>; sem configuração, <c>k1</c> derivada do
/// <c>Auth:Secret</c>. Token sem <c>kid</c> = antigo, assinado com o <c>Auth:Secret</c> cru.
/// </summary>
public static class SigningKeys
{
    public const string Algorithm = SecurityAlgorithms.HmacSha512;
    public const string DerivedKid = "k1";
    private const int MinLength = 64;

    private static Dictionary<string, SymmetricSecurityKey> _keys = new(StringComparer.Ordinal);

    public static string ActiveKid { get; private set; } = DerivedKid;
    public static SymmetricSecurityKey? LegacyKey { get; private set; }

    public static void Configure(IConfiguration configuration)
    {
        var section = configuration.GetSection("Auth");
        var configured = section.GetSection("SigningKeys").GetChildren()
            .Select(c => (Kid: c["Kid"] ?? string.Empty, Secret: c["Secret"] ?? string.Empty))
            .ToList();
        Configure(configured, section["ActiveKid"], section["Secret"]);
    }

    public static void Configure(IReadOnlyList<(string Kid, string Secret)> configured, string? activeKid, string? legacySecret)
    {
        var keys = new Dictionary<string, SymmetricSecurityKey>(StringComparer.Ordinal);
        foreach (var (kid, secret) in configured)
        {
            if (string.IsNullOrWhiteSpace(kid) || secret is null || secret.Length < MinLength)
                throw new InvalidOperationException($"Auth:SigningKeys: cada chave precisa de Kid e Secret com {MinLength}+ caracteres.");
            keys[kid] = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(secret)) { KeyId = kid };
        }
        SymmetricSecurityKey? legacy = null;
        if (!string.IsNullOrEmpty(legacySecret))
        {
            legacy = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(legacySecret));
            if (keys.Count == 0)
                keys[DerivedKid] = new SymmetricSecurityKey(Derive(legacySecret, DerivedKid)) { KeyId = DerivedKid };
        }
        if (keys.Count == 0) throw new InvalidOperationException("Configure Auth:Secret ou Auth:SigningKeys.");
        var active = !string.IsNullOrWhiteSpace(activeKid) ? activeKid : configured.Count > 0 ? configured[^1].Kid : DerivedKid;
        if (!keys.ContainsKey(active))
            throw new InvalidOperationException($"Auth:ActiveKid '{active}' não está em Auth:SigningKeys.");
        _keys = keys;
        LegacyKey = legacy;
        ActiveKid = active;
    }

    public static SymmetricSecurityKey Active => _keys[ActiveKid];

    public static SigningCredentials ActiveCredentials => new(Active, Algorithm);

    public static SymmetricSecurityKey? Find(string? kid) => kid is not null && _keys.TryGetValue(kid, out var k) ? k : null;

    /// <summary>Chave para validar: pelo <c>kid</c> do cabeçalho ou, sem <c>kid</c>, a antiga.</summary>
    public static IEnumerable<SecurityKey> Resolve(string? kid) =>
        string.IsNullOrEmpty(kid)
            ? (LegacyKey is null ? [] : [LegacyKey])
            : (Find(kid) is { } key ? [key] : []);

    public static byte[] Derive(string secret, string kid) =>
        HMACSHA512.HashData(Encoding.ASCII.GetBytes(secret), Encoding.UTF8.GetBytes("prmake:signing:" + kid));

    /// <summary>Chave interna entre serviços (0130): a API principal manda em <c>X-Internal-Key</c> nas rotas internas.</summary>
    public static string InternalKey(string secret) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.ASCII.GetBytes(secret), Encoding.UTF8.GetBytes("prmake:internal-key"))).ToLowerInvariant();
}

/// <summary>
/// 0130: monta a chave de acesso (JWT) — mesmo formato de <c>AccessKeyTokens</c> do BuildingBlocks: claims da pessoa +
/// <c>tokenType=x-api-key</c>, <c>kk</c> (tipo), <c>ks</c> (permissões), <c>jti</c>, <c>iat</c>, <c>exp</c>, <c>kid</c>.
/// </summary>
public static class AccessKeyTokenWriter
{
    public static string Write(IEnumerable<Claim> userClaims, string kind, Guid id, DateTimeOffset expiresAt, IEnumerable<string> scopes)
    {
        var claims = userClaims.Select(c => new Claim(c.Type, c.Value)).ToList();
        claims.Add(new Claim("tokenType", "x-api-key"));
        claims.Add(new Claim("kk", kind));
        var scopeText = string.Join(' ', scopes);
        if (scopeText.Length > 0) claims.Add(new Claim("ks", scopeText));
        claims.Add(new Claim(JwtRegisteredClaimNames.Jti, id.ToString()));
        var now = DateTimeOffset.UtcNow;
        claims.Add(new Claim(JwtRegisteredClaimNames.Iat, now.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64));
        var token = new JwtSecurityToken(claims: claims, notBefore: now.UtcDateTime.AddSeconds(-5),
            expires: expiresAt.UtcDateTime, signingCredentials: SigningKeys.ActiveCredentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
