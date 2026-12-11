using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Cime.BuildingBlocks.Security.AccessKeys;

/// <summary>0130: claims das chaves de acesso (além das de sempre: nameid, unique_name, ExternalId, Services, role, tokenType).</summary>
public static class AccessKeyClaims
{
    public const string Kind = "kk";
    // "scp" seria trocado pelo mapeamento de claims do JwtSecurityTokenHandler (vira o URI de "scope"); "ks" passa intacto.
    public const string Scopes = "ks";
    public const string TokenType = "tokenType";
    public const string TokenTypeValue = "x-api-key";

    public static string? KindOf(ClaimsPrincipal user) => user.FindFirst(Kind)?.Value;

    public static Guid? IdOf(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(JwtRegisteredClaimNames.Jti)?.Value, out var id) ? id : null;

    /// <summary>Permissões da chave; vazio = chave antiga (sem restrição de permissão, como sempre foi).</summary>
    public static IReadOnlyList<string> ScopesOf(ClaimsPrincipal user) =>
        (user.FindFirst(Scopes)?.Value ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Chave nova (com tipo) ou antiga (sem).</summary>
    public static bool IsLegacy(ClaimsPrincipal user) => string.IsNullOrEmpty(KindOf(user));
}

/// <summary>Tipos de chave. Os do registro são conferidos na tabela <c>auth.AccessKeys</c> a cada uso (cache curto).</summary>
public static class AccessKeyKinds
{
    public const string Session = "session";
    public const string Personal = "personal";
    public const string Executor = "executor";
    public const string Job = "job";
    public const string Claude = "claude";
    public const string Case = "case";
    public const string Base = "base";

    public static readonly IReadOnlySet<string> Registered =
        new HashSet<string>(StringComparer.Ordinal) { Session, Personal, Executor, Job, Claude };

    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal) { Session, Personal, Executor, Job, Claude, Case, Base };
}

/// <summary>Permissões (escolhidas ao criar a chave; nunca passam do papel da pessoa, que vai nas claims de sempre).</summary>
public static class AccessKeyScopes
{
    public const string Full = "full";
    public const string Skills = "skills";
    public const string Read = "read";
    public const string Base = "base";

    public static readonly IReadOnlyList<string> All = [Full, Skills, Read, Base];

    public static bool IsValid(string scope) => All.Contains(scope, StringComparer.Ordinal);

    /// <summary>Normaliza a lista pedida: só as conhecidas, sem repetir; <c>full</c> engole as outras.</summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string>? scopes)
    {
        var list = (scopes ?? []).Select(s => s?.Trim().ToLowerInvariant() ?? string.Empty)
            .Where(IsValid).Distinct(StringComparer.Ordinal).ToList();
        return list.Contains(Full) ? [Full] : list;
    }
}

/// <summary>De onde veio o uso (registro do último uso e das chaves antigas).</summary>
public static class AccessKeyOrigin
{
    public const string Browser = "navegador";
    public const string Executor = "executor";
    public const string Skills = "skills";
    public const string Mcp = "mcp";
    public const string Script = "script";
    public const string Other = "outro";

    public static string Of(HttpRequest request)
    {
        if (request.Path.StartsWithSegments("/mcp")) return Mcp;
        var client = request.Headers["X-Execution-Client"].ToString();
        if (client.Equals("agent", StringComparison.OrdinalIgnoreCase)) return Executor;
        if (client.Equals("skill", StringComparison.OrdinalIgnoreCase)) return Skills;
        var agent = request.Headers.UserAgent.ToString();
        if (agent.Contains("Mozilla", StringComparison.OrdinalIgnoreCase)) return Browser;
        if (agent.StartsWith("curl", StringComparison.OrdinalIgnoreCase) || agent.Contains("python", StringComparison.OrdinalIgnoreCase)
            || agent.Contains("PowerShell", StringComparison.OrdinalIgnoreCase)) return Script;
        return Other;
    }

    /// <summary>Último salto do X-Forwarded-For (o que o proxy do Cloud Run acrescentou) ou o endereço da conexão.</summary>
    public static string? ClientIp(HttpContext http)
    {
        var forwarded = http.Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrWhiteSpace(forwarded))
        {
            var last = forwarded.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            if (!string.IsNullOrEmpty(last)) return last;
        }
        var remote = http.Connection.RemoteIpAddress;
        return remote is null ? null : (remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote).ToString();
    }
}

/// <summary>Estado de uma chave no registro.</summary>
public sealed record AccessKeyState(Guid Id, string Kind, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt);

/// <summary>Uso de chave antiga (sem tipo), para o painel e para saber quando dá para desligar.</summary>
public sealed record LegacyKeyUse(string TokenHash, string Kind, string Origin, string? UserName, Guid? UserExternalId,
    string? Ip, string? UserAgent);

/// <summary>O registro não respondeu (banco fora, tabela ainda não criada no deploy).</summary>
public sealed class AccessKeyRegistryUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Registro das chaves (tabela <c>auth.AccessKeys</c>) e a política das antigas. Implementado pelo host (a API principal);
/// sem implementação registrada, chave nova de tipo registrado é recusada.
/// </summary>
public interface IAccessKeyRegistry
{
    /// <summary>Estado da chave (com cache curto); null = não existe. Lança <see cref="AccessKeyRegistryUnavailableException"/>.</summary>
    Task<AccessKeyState?> FindAsync(Guid id, CancellationToken ct);

    /// <summary>Último uso (com intervalo mínimo entre gravações). Nunca lança.</summary>
    Task TouchAsync(Guid id, string origin, string? ip, CancellationToken ct);

    /// <summary>Registra uso de chave antiga (agregado por hash + origem). Nunca lança.</summary>
    Task RecordLegacyUseAsync(LegacyKeyUse use, CancellationToken ct);

    /// <summary>Data de corte das chaves antigas (null = sem corte). Em falha, null (nunca trava ninguém por engano).</summary>
    Task<DateTimeOffset?> LegacyKeysUntilAsync(CancellationToken ct);
}
