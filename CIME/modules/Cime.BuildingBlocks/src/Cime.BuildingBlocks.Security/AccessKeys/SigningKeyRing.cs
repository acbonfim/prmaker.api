using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Cime.BuildingBlocks.Security.AccessKeys;

/// <summary>
/// 0130: chaveiro de assinatura das chaves de acesso. Cada chave tem um <c>kid</c> (vai no cabeçalho do JWT); uma delas
/// assina as novas e todas validam. Trocar de segredo vira rotina: entra uma chave nova, a antiga só valida até sair da lista.
/// <list type="bullet">
/// <item><c>Auth:SigningKeys</c> = <c>[{Kid, Secret}]</c> e <c>Auth:ActiveKid</c> (opcional: padrão = a última da lista).</item>
/// <item>Sem configuração: <c>k1</c> derivada do <c>Auth:Secret</c> (HMAC-SHA512 com o rótulo <c>prmake:signing:k1</c>) —
/// nada novo para configurar no deploy e, ainda assim, diferente da chave crua que assina as chaves antigas.</item>
/// <item>Chave antiga (sem <c>kid</c>): assinada com o <c>Auth:Secret</c> cru — <see cref="LegacyKey"/>; some quando o
/// <c>Auth:Secret</c> sair da configuração.</item>
/// </list>
/// A Cime.Auth tem a mesma regra em <c>Security/SigningKeys.cs</c> (ela não referencia este projeto); os testes dos dois
/// lados conferem o mesmo vetor.
/// </summary>
public sealed class SigningKeyRing
{
    public const string Algorithm = SecurityAlgorithms.HmacSha512;
    public const string DerivedKid = "k1";
    private const int MinLength = 64;

    private readonly Dictionary<string, SymmetricSecurityKey> _keys;

    public string ActiveKid { get; }
    public SymmetricSecurityKey? LegacyKey { get; }

    public SigningKeyRing(IReadOnlyList<(string Kid, string Secret)> keys, string? activeKid, string? legacySecret)
    {
        _keys = new Dictionary<string, SymmetricSecurityKey>(StringComparer.Ordinal);
        foreach (var (kid, secret) in keys)
        {
            if (string.IsNullOrWhiteSpace(kid) || secret is null || secret.Length < MinLength)
                throw new InvalidOperationException($"Auth:SigningKeys: cada chave precisa de Kid e Secret com {MinLength}+ caracteres.");
            _keys[kid] = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(secret)) { KeyId = kid };
        }
        if (!string.IsNullOrEmpty(legacySecret))
        {
            LegacyKey = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(legacySecret));
            if (_keys.Count == 0)
                _keys[DerivedKid] = new SymmetricSecurityKey(Derive(legacySecret, DerivedKid)) { KeyId = DerivedKid };
        }
        if (_keys.Count == 0)
            throw new InvalidOperationException("Configure Auth:Secret ou Auth:SigningKeys.");
        ActiveKid = !string.IsNullOrWhiteSpace(activeKid) ? activeKid : keys.Count > 0 ? keys[^1].Kid : DerivedKid;
        if (!_keys.ContainsKey(ActiveKid))
            throw new InvalidOperationException($"Auth:ActiveKid '{ActiveKid}' não está em Auth:SigningKeys.");
    }

    public static SigningKeyRing FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection("Auth");
        var keys = section.GetSection("SigningKeys").GetChildren()
            .Select(c => (Kid: c["Kid"] ?? string.Empty, Secret: c["Secret"] ?? string.Empty))
            .ToList();
        return new SigningKeyRing(keys, section["ActiveKid"], section["Secret"]);
    }

    /// <summary>Chave que assina o que é emitido agora.</summary>
    public SymmetricSecurityKey Active => _keys[ActiveKid];

    public SigningCredentials ActiveCredentials => new(Active, Algorithm);

    /// <summary>Chave do <c>kid</c>; null = desconhecido (assinado com chave que saiu do chaveiro).</summary>
    public SymmetricSecurityKey? Find(string? kid) =>
        kid is not null && _keys.TryGetValue(kid, out var key) ? key : null;

    /// <summary>Material derivado (64 bytes) — mesmo resultado em <c>cime.auth.api/Security/SigningKeys.cs</c>.</summary>
    public static byte[] Derive(string secret, string kid) =>
        HMACSHA512.HashData(Encoding.ASCII.GetBytes(secret), Encoding.UTF8.GetBytes("prmake:signing:" + kid));
}
