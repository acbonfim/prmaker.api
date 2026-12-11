using System.Collections.Concurrent;
using Cime.BuildingBlocks.Security.AccessKeys;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using solvace.prform.domain.Entities.Security;
using solvace.prform.Infra.Contexts;

namespace solvace.prform.Security;

/// <summary>
/// 0130: registro das chaves para o handler (tabela <c>auth.AccessKeys</c>, pelo <see cref="AuthenticationContext"/>).
/// Estado em cache por 30 s (revogar vale em até 30 s), último uso gravado no máximo a cada 5 min por chave e uso de chave
/// antiga agregado (no máx. 1 gravação por 10 min por hash+origem e instância). Tabela ausente (deploy em paralelo com a
/// auth) ou banco fora: chave nova recusada com 503, o resto só loga.
/// </summary>
public sealed class AccessKeyRegistry(AuthenticationContext db, IMemoryCache cache, ILogger<AccessKeyRegistry> logger)
    : IAccessKeyRegistry
{
    public static readonly TimeSpan StateCache = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan LegacyEvery = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan PolicyCache = TimeSpan.FromSeconds(60);

    private static readonly ConcurrentDictionary<Guid, DateTimeOffset> Touched = new();
    private static readonly ConcurrentDictionary<string, DateTimeOffset> LegacySeen = new();

    public async Task<AccessKeyState?> FindAsync(Guid id, CancellationToken ct)
    {
        var cacheKey = "akey:" + id;
        if (cache.TryGetValue(cacheKey, out AccessKeyState? cached)) return cached;
        AccessKeyState? state;
        try
        {
            state = await db.AccessKeys.AsNoTracking().Where(k => k.Id == id)
                .Select(k => new AccessKeyState(k.Id, k.Kind, k.ExpiresAt, k.RevokedAt))
                .FirstOrDefaultAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Registro de chaves indisponível ao conferir {KeyId}", id);
            throw new AccessKeyRegistryUnavailableException("Registro de chaves indisponível.", e);
        }
        cache.Set(cacheKey, state, StateCache);
        return state;
    }

    /// <summary>Tira a chave do cache (revogada agora pela própria API).</summary>
    public void Forget(Guid id) => cache.Remove("akey:" + id);

    public async Task TouchAsync(Guid id, string origin, string? ip, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (Touched.TryGetValue(id, out var last) && now - last < TouchEvery) return;
        Touched[id] = now;
        if (Touched.Count > 20_000) Touched.Clear();
        try
        {
            await db.AccessKeys.Where(k => k.Id == id).ExecuteUpdateAsync(u => u
                .SetProperty(k => k.LastUsedAt, now)
                .SetProperty(k => k.LastUsedOrigin, origin)
                .SetProperty(k => k.LastUsedIp, Cut(ip, 64)), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogDebug(e, "Não gravei o último uso da chave {KeyId}", id);
        }
    }

    public async Task RecordLegacyUseAsync(LegacyKeyUse use, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var seenKey = use.TokenHash + "|" + use.Origin;
        if (LegacySeen.TryGetValue(seenKey, out var last) && now - last < LegacyEvery) return;
        LegacySeen[seenKey] = now;
        if (LegacySeen.Count > 20_000) LegacySeen.Clear();
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO auth."LegacyKeyUsages" ("TokenHash", "Kind", "Origin", "UserName", "UserExternalId", "FirstSeenAt", "LastSeenAt", "Count", "LastIp", "UserAgent")
                VALUES ({use.TokenHash}, {use.Kind}, {use.Origin}, {Cut(use.UserName, 256)}, {use.UserExternalId}, {now}, {now}, 1, {Cut(use.Ip, 64)}, {Cut(use.UserAgent, 300)})
                ON CONFLICT ("TokenHash", "Origin") DO UPDATE SET "LastSeenAt" = EXCLUDED."LastSeenAt",
                    "Count" = auth."LegacyKeyUsages"."Count" + 1, "LastIp" = EXCLUDED."LastIp", "UserAgent" = EXCLUDED."UserAgent"
                """, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogDebug(e, "Não registrei o uso de chave antiga ({Origin})", use.Origin);
        }
    }

    public async Task<DateTimeOffset?> LegacyKeysUntilAsync(CancellationToken ct) => (await SettingsAsync(ct))?.LegacyKeysUntil;

    /// <summary>Configurações (cache 60 s); null se a tabela ainda não existe ou o banco falhou.</summary>
    public async Task<SecuritySettingsRecord?> SettingsAsync(CancellationToken ct)
    {
        if (cache.TryGetValue("akey:settings", out SecuritySettingsRecord? cached)) return cached;
        try
        {
            var row = await db.SecuritySettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct)
                ?? new SecuritySettingsRecord { Id = 1 };
            cache.Set("akey:settings", row, PolicyCache);
            return row;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogDebug(e, "Configurações de segurança indisponíveis");
            return null;
        }
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
