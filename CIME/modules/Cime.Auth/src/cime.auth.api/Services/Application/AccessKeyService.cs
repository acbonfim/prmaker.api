using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using cliqx.auth.api.Models;
using cliqx.auth.api.Models.Identity;
using cliqx.auth.api.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using ProSales.Repository.Contexts;

namespace cliqx.auth.api.Services.Application;

/// <summary>Chave como a tela vê (nunca o token).</summary>
public sealed record AccessKeyDto(Guid Id, string Kind, string Name, IReadOnlyList<string> Scopes, DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt, string? LastUsedIp, string? LastUsedOrigin, DateTimeOffset? RevokedAt,
    string? RevokedBy, string? RevokeReason, string Status, string? Machine, Guid? WorkerId, string? UserName = null,
    string? FullName = null)
{
    public static AccessKeyDto From(AccessKey k, DateTimeOffset now, string? fullName = null, bool withUser = false) => new(
        k.Id, k.Kind, k.Name, k.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries), k.CreatedAt, k.ExpiresAt,
        k.LastUsedAt, k.LastUsedIp, k.LastUsedOrigin, k.RevokedAt, k.RevokedBy, k.RevokeReason,
        AccessKeyRules.StatusOf(k, now), k.Machine, k.WorkerId, withUser ? k.UserName : null, withUser ? fullName : null);
}

public sealed record ScopeOption(string Id, string Label, string Description);

public sealed record LegacyUseDto(string? UserName, string? FullName, string Kind, string Origin, DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt, long Count, string? LastIp, string? UserAgent);

public sealed record SecuritySettingsDto(DateTimeOffset? LegacyKeysUntil, int SessionKeyHours, int PersonalKeyDefaultDays,
    int PersonalKeyMaxDays, int ExecutorKeyDays, int JobKeyMaxHours, DateTimeOffset? UpdatedAt = null, string? UpdatedBy = null);

/// <summary>Regras puras das chaves (testáveis sem banco).</summary>
public static class AccessKeyRules
{
    public const string Session = "session";
    public const string Personal = "personal";
    public const string Job = "job";
    public static readonly string[] Scopes = ["full", "skills", "read", "base"];
    // Até 1 ano (pedido de 2026-12-11): scripts e integrações que não dá para trocar todo mês.
    public static readonly int[] DayOptions = [7, 30, 90, 180, 365];

    public static readonly IReadOnlyList<ScopeOption> ScopeOptions =
    [
        new("full", "Tudo o que você faz na tela", "A chave pode fazer tudo o que você pode fazer no PRMake. Use só se precisar."),
        new("skills", "Skills e executor", "Plano de execução, cards, DevOps, Timeline, Base Solvace e as ferramentas do Claude. Sem administração nem configurações."),
        new("read", "Somente leitura", "Só consulta: não grava, não move card e não publica nada."),
        new("base", "Base Solvace", "Só busca e leitura da Base Solvace.")
    ];

    public static string StatusOf(AccessKey k, DateTimeOffset now) =>
        k.RevokedAt is not null ? "revoked" : k.ExpiresAt <= now ? "expired" : "active";

    /// <summary>Permissões válidas, sem repetir; <c>full</c> engole as outras. Vazio = erro (o passo é obrigatório).</summary>
    public static IReadOnlyList<string> NormalizeScopes(IEnumerable<string>? scopes)
    {
        var list = (scopes ?? []).Select(s => s?.Trim().ToLowerInvariant() ?? "").Where(s => Scopes.Contains(s)).Distinct().ToList();
        return list.Contains("full") ? ["full"] : list;
    }

    public static int ClampDays(int? days, SecuritySettings s) =>
        Math.Clamp(days is > 0 ? days.Value : s.PersonalKeyDefaultDays, 1, Math.Max(1, s.PersonalKeyMaxDays));

    public static SecuritySettings Sanitize(SecuritySettingsDto dto, SecuritySettings into)
    {
        into.LegacyKeysUntil = dto.LegacyKeysUntil;
        into.SessionKeyHours = Math.Clamp(dto.SessionKeyHours, 1, 72);
        into.PersonalKeyMaxDays = Math.Clamp(dto.PersonalKeyMaxDays, 1, 365);
        into.PersonalKeyDefaultDays = Math.Clamp(dto.PersonalKeyDefaultDays, 1, into.PersonalKeyMaxDays);
        into.ExecutorKeyDays = Math.Clamp(dto.ExecutorKeyDays, 1, 180);
        into.JobKeyMaxHours = Math.Clamp(dto.JobKeyMaxHours, 1, 24);
        return into;
    }

    public static SecuritySettingsDto ToDto(SecuritySettings s) => new(s.LegacyKeysUntil, s.SessionKeyHours,
        s.PersonalKeyDefaultDays, s.PersonalKeyMaxDays, s.ExecutorKeyDays, s.JobKeyMaxHours, s.UpdatedAt, s.UpdatedBy);
}

/// <summary>
/// 0130: chaves de acesso pela auth — a <c>session</c> do login/refresh, as <c>personal</c> criadas na tela, listar e revogar,
/// o painel das antigas e as configurações. Executor/job/Claude Code são emitidos pela API principal (mesma tabela).
/// </summary>
public class AccessKeyService(DefaultContext context, UserManager<User> users, ILogger<AccessKeyService> logger)
{
    private static DateTimeOffset _lastCleanup = DateTimeOffset.MinValue;

    /// <summary>Claims da chave: as de sempre (id, nome, ExternalId, serviços, papéis) — lidas do banco, nunca de outro token.</summary>
    public async Task<List<Claim>> ClaimsOfAsync(User user)
    {
        var roles = await users.GetRolesAsync(user);
        var services = await context.UserServices.Where(x => x.UserId == user.Id)
            .Select(x => x.Service.ExternalId).ToListAsync();
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.UserName ?? string.Empty),
            new("ExternalId", user.ExternalId.ToString())
        };
        claims.AddRange(services.Select(s => new Claim("Services", s)));
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return claims;
    }

    public async Task<SecuritySettings> SettingsAsync() =>
        await context.SecuritySettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == SecuritySettings.SingletonId)
        ?? new SecuritySettings();

    /// <summary>Chave da sessão da web (permissão full), registrada. Junto do login e de cada refresh.</summary>
    public async Task<(string Token, DateTimeOffset ExpiresAt)> IssueSessionAsync(User user, string? ip, string? userAgent)
    {
        var settings = await SettingsAsync();
        var now = DateTimeOffset.UtcNow;
        var key = new AccessKey
        {
            Id = Guid.NewGuid(), UserId = user.Id, UserExternalId = user.ExternalId, UserName = user.UserName ?? "",
            Kind = AccessKeyRules.Session, Name = SessionName(userAgent), Scopes = "full", CreatedAt = now,
            ExpiresAt = now.AddHours(settings.SessionKeyHours), CreatedIp = ip
        };
        context.AccessKeys.Add(key);
        await context.SaveChangesAsync();
        await CleanupAsync(now);
        return (AccessKeyTokenWriter.Write(await ClaimsOfAsync(user), key.Kind, key.Id, key.ExpiresAt, ["full"]), key.ExpiresAt);
    }

    /// <summary>Carência da chave da sessão anterior depois do refresh (o que está em voo não cai).</summary>
    public static readonly TimeSpan SessionReplaceGrace = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Refresh: a chave da sessão que o navegador usava (assinatura válida, mesma pessoa) passa a vencer em 5 min — assim
    /// cada navegador tem uma sessão ativa só, em vez de uma por hora.
    /// </summary>
    public async Task ShortenReplacedSessionAsync(string? apiKey, int userId)
    {
        if (ReadOwnSignedId(apiKey) is not { } id) return;
        var limit = DateTimeOffset.UtcNow.Add(SessionReplaceGrace);
        await context.AccessKeys
            .Where(k => k.Id == id && k.UserId == userId && k.Kind == AccessKeyRules.Session && k.RevokedAt == null && k.ExpiresAt > limit)
            .ExecuteUpdateAsync(u => u.SetProperty(k => k.ExpiresAt, limit));
    }

    public async Task<(AccessKeyDto Key, string Token)> CreatePersonalAsync(User user, string? name, IEnumerable<string>? scopes,
        int? days, string? ip)
    {
        var scopeList = AccessKeyRules.NormalizeScopes(scopes);
        if (scopeList.Count == 0) throw new ArgumentException("Escolha ao menos uma permissão.");
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) throw new ArgumentException("Dê um nome para a chave.");
        if (trimmed.Length > AccessKey.MaxNameLength) trimmed = trimmed[..AccessKey.MaxNameLength];
        var settings = await SettingsAsync();
        var now = DateTimeOffset.UtcNow;
        var key = new AccessKey
        {
            Id = Guid.NewGuid(), UserId = user.Id, UserExternalId = user.ExternalId, UserName = user.UserName ?? "",
            Kind = AccessKeyRules.Personal, Name = trimmed, Scopes = string.Join(' ', scopeList), CreatedAt = now,
            ExpiresAt = now.AddDays(AccessKeyRules.ClampDays(days, settings)), CreatedIp = ip
        };
        context.AccessKeys.Add(key);
        await context.SaveChangesAsync();
        var token = AccessKeyTokenWriter.Write(await ClaimsOfAsync(user), key.Kind, key.Id, key.ExpiresAt, scopeList);
        return (AccessKeyDto.From(key, now), token);
    }

    /// <summary>Minhas chaves: ativas + vencidas/revogadas dos últimos 30 dias, sem as de execução (job).</summary>
    public async Task<List<AccessKeyDto>> MineAsync(int userId)
    {
        var now = DateTimeOffset.UtcNow;
        var since = now.AddDays(-30);
        var keys = await context.AccessKeys.AsNoTracking()
            .Where(k => k.UserId == userId && k.Kind != AccessKeyRules.Job
                // Sessões da web só enquanto ativas (cada refresh troca a chave); as outras, também as dos últimos 30 dias.
                && (k.Kind == AccessKeyRules.Session
                    ? k.RevokedAt == null && k.ExpiresAt > now
                    : (k.RevokedAt == null && k.ExpiresAt > now) || k.CreatedAt >= since || (k.RevokedAt != null && k.RevokedAt >= since)
                      || (k.RevokedAt == null && k.ExpiresAt >= since)))
            .OrderByDescending(k => k.CreatedAt).Take(300).ToListAsync();
        return keys.Select(k => AccessKeyDto.From(k, now)).ToList();
    }

    /// <summary>Revoga (dono ou admin). Null = não encontrada ou de outra pessoa.</summary>
    public async Task<AccessKeyDto?> RevokeAsync(Guid id, int actorId, string actorName, bool isAdmin, string? reason)
    {
        var key = await context.AccessKeys.FirstOrDefaultAsync(k => k.Id == id);
        if (key is null || (key.UserId != actorId && !isAdmin)) return null;
        var now = DateTimeOffset.UtcNow;
        if (key.RevokedAt is null)
        {
            key.RevokedAt = now;
            key.RevokedBy = actorName;
            key.RevokeReason = Cut(string.IsNullOrWhiteSpace(reason) ? (key.UserId == actorId ? "Revogada por você" : "Revogada pelo admin") : reason.Trim(), 200);
            await context.SaveChangesAsync();
        }
        return AccessKeyDto.From(key, now);
    }

    /// <summary>Revoga todas as minhas chaves ativas menos <paramref name="keepId"/> (a sessão atual).</summary>
    public async Task<int> RevokeOthersAsync(int userId, Guid? keepId, string actorName)
    {
        var now = DateTimeOffset.UtcNow;
        return await context.AccessKeys
            .Where(k => k.UserId == userId && k.RevokedAt == null && k.ExpiresAt > now && (keepId == null || k.Id != keepId))
            .ExecuteUpdateAsync(u => u.SetProperty(k => k.RevokedAt, now).SetProperty(k => k.RevokedBy, actorName)
                .SetProperty(k => k.RevokeReason, "Revogada em \"Revogar todas as outras\""));
    }

    /// <summary>"Sair": a própria chave é a prova (assinatura válida, mesmo vencida) — revoga se for <c>session</c>.</summary>
    public async Task<bool> RevokeSessionByTokenAsync(string? apiKey)
    {
        if (ReadOwnSignedId(apiKey) is not { } id) return false;
        var now = DateTimeOffset.UtcNow;
        var n = await context.AccessKeys.Where(k => k.Id == id && k.Kind == AccessKeyRules.Session && k.RevokedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(k => k.RevokedAt, now).SetProperty(k => k.RevokedBy, k => k.UserName)
                .SetProperty(k => k.RevokeReason, "Saiu do PRMake"));
        return n > 0;
    }

    /// <summary>Id (jti) de uma chave nova com assinatura válida (mesmo vencida); null = não é nossa.</summary>
    private static Guid? ReadOwnSignedId(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return null;
        JwtSecurityToken raw;
        try { raw = new JwtSecurityTokenHandler().ReadJwtToken(apiKey.Trim()); }
        catch (Exception) { return null; }
        var key = SigningKeys.Find(raw.Header.Kid);
        if (key is null) return null;
        try
        {
            new JwtSecurityTokenHandler().ValidateToken(apiKey.Trim(), new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true, IssuerSigningKey = key, ValidateIssuer = false, ValidateAudience = false,
                ValidateLifetime = false
            }, out _);
        }
        catch (Exception) { return null; }
        return Guid.TryParse(raw.Id, out var id) ? id : null;
    }

    public async Task<List<LegacyUseDto>> LegacyMineAsync(Guid externalId, int days = 2)
    {
        var since = DateTimeOffset.UtcNow.AddDays(-days);
        return await context.LegacyKeyUsages.AsNoTracking()
            .Where(x => x.UserExternalId == externalId && x.LastSeenAt >= since && (x.Kind == "api-key" || x.Kind == "executor"))
            .OrderByDescending(x => x.LastSeenAt)
            .Select(x => new LegacyUseDto(null, null, x.Kind, x.Origin, x.FirstSeenAt, x.LastSeenAt, x.Count, null, x.UserAgent))
            .ToListAsync();
    }

    public async Task<(List<AccessKeyDto> Items, int Total)> AllAsync(string? search, string? kind, string? status, int page, int pageSize)
    {
        var now = DateTimeOffset.UtcNow;
        var q = context.AccessKeys.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(k => k.Kind == kind);
        else q = q.Where(k => k.Kind != AccessKeyRules.Job);
        q = status switch
        {
            "active" => q.Where(k => k.RevokedAt == null && k.ExpiresAt > now),
            "expired" => q.Where(k => k.RevokedAt == null && k.ExpiresAt <= now),
            "revoked" => q.Where(k => k.RevokedAt != null),
            _ => q
        };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            q = q.Where(k => k.UserName.ToLower().Contains(s) || k.Name.ToLower().Contains(s)
                || (k.Machine != null && k.Machine.ToLower().Contains(s)));
        }
        var total = await q.CountAsync();
        pageSize = Math.Clamp(pageSize, 1, 200);
        var keys = await q.OrderByDescending(k => k.CreatedAt).Skip(Math.Max(0, page - 1) * pageSize).Take(pageSize).ToListAsync();
        var names = await FullNamesAsync(keys.Select(k => k.UserId));
        return (keys.Select(k => AccessKeyDto.From(k, now, names.GetValueOrDefault(k.UserId), true)).ToList(), total);
    }

    public async Task<List<LegacyUseDto>> LegacyAsync(int days)
    {
        var since = DateTimeOffset.UtcNow.AddDays(-Math.Clamp(days, 1, 90));
        var rows = await context.LegacyKeyUsages.AsNoTracking().Where(x => x.LastSeenAt >= since)
            .OrderByDescending(x => x.LastSeenAt).Take(1000).ToListAsync();
        var ids = rows.Where(r => r.UserExternalId != null).Select(r => r.UserExternalId!.Value).Distinct().ToList();
        var names = await users.Users.Where(u => ids.Contains(u.ExternalId))
            .Select(u => new { u.ExternalId, u.FullName }).ToDictionaryAsync(u => u.ExternalId, u => u.FullName);
        return rows.Select(r => new LegacyUseDto(r.UserName, r.UserExternalId is { } e ? names.GetValueOrDefault(e) : null, r.Kind,
            r.Origin, r.FirstSeenAt, r.LastSeenAt, r.Count, r.LastIp, r.UserAgent)).ToList();
    }

    public async Task<SecuritySettingsDto> SaveSettingsAsync(SecuritySettingsDto dto, string actorName)
    {
        var row = await context.SecuritySettings.FirstOrDefaultAsync(x => x.Id == SecuritySettings.SingletonId);
        if (row is null)
        {
            row = new SecuritySettings();
            context.SecuritySettings.Add(row);
        }
        AccessKeyRules.Sanitize(dto, row);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.UpdatedBy = actorName;
        await context.SaveChangesAsync();
        return AccessKeyRules.ToDto(row);
    }

    private async Task<Dictionary<int, string?>> FullNamesAsync(IEnumerable<int> ids)
    {
        var list = ids.Distinct().ToList();
        return await users.Users.Where(u => list.Contains(u.Id)).Select(u => new { u.Id, u.FullName })
            .ToDictionaryAsync(u => u.Id, u => (string?)u.FullName);
    }

    /// <summary>Sessões e execuções vencidas há mais de 2 dias somem (no máximo uma limpeza por hora por instância).</summary>
    private async Task CleanupAsync(DateTimeOffset now)
    {
        if (now - _lastCleanup < TimeSpan.FromHours(1)) return;
        _lastCleanup = now;
        try
        {
            var limit = now.AddDays(-2);
            await context.AccessKeys.Where(k => (k.Kind == AccessKeyRules.Session || k.Kind == AccessKeyRules.Job) && k.ExpiresAt < limit)
                .ExecuteDeleteAsync();
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Limpeza das chaves vencidas falhou");
        }
    }

    /// <summary>Nome da sessão pelo navegador ("Navegador · Chrome no macOS").</summary>
    public static string SessionName(string? userAgent)
    {
        var ua = userAgent ?? "";
        var browser = ua.Contains("Edg/") ? "Edge" : ua.Contains("Chrome/") ? "Chrome" : ua.Contains("Firefox/") ? "Firefox"
            : ua.Contains("Safari/") ? "Safari" : null;
        var os = ua.Contains("iPhone") ? "iPhone" : ua.Contains("iPad") ? "iPad" : ua.Contains("Android") ? "Android"
            : ua.Contains("Mac OS X") ? "macOS" : ua.Contains("Windows") ? "Windows" : ua.Contains("Linux") ? "Linux" : null;
        return browser is null ? "Navegador" : os is null ? $"Navegador · {browser}" : $"Navegador · {browser} no {os}";
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
