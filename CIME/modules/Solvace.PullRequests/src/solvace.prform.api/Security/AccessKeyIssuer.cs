using System.Security.Claims;
using Cime.BuildingBlocks.Security.AccessKeys;
using Microsoft.EntityFrameworkCore;
using solvace.prform.domain.Entities.Security;
using solvace.prform.Execution;
using solvace.prform.Infra.Contexts;

namespace solvace.prform.Security;

/// <summary>Chave emitida (o token só sai aqui).</summary>
public sealed record IssuedKey(Guid Id, string Token, DateTimeOffset ExpiresAt);

/// <summary>
/// 0130: chaves que a API emite — executor, execução (<c>job</c>, para as skills) e a do Claude Code da máquina — todas
/// registradas em <c>auth.AccessKeys</c> com validade; revogar o executor revoga as dele. As claims vêm de quem pede (o dono),
/// sem as de controle nem as do executor/caso (a chave de execução não pode cair nas restrições da credencial do executor).
/// </summary>
public sealed class AccessKeyIssuer(AuthenticationContext db, AccessKeyTokens tokens, AccessKeyRegistry registry,
    TimeProvider time, ILogger<AccessKeyIssuer> logger)
{
    public static readonly TimeSpan UserTokenLifetime = TimeSpan.FromHours(1);

    /// <summary>Claims de quem age que nunca passam para outra chave.</summary>
    public static readonly IReadOnlyList<string> OwnerSkip =
    [
        ExecutorClaims.WorkerId, ExecutorClaims.CredentialId, CaseClaims.Card, CaseClaims.Request, CaseClaims.RequestedById,
        CaseClaims.RequestedByName, CaseClaims.OwnerExternalId, CaseClaims.Chat, BaseAskClaims.Request, BaseAskClaims.Model
    ];

    /// <summary>Credencial do executor: <c>jti</c> = <paramref name="credentialId"/> (o mesmo que o executor guarda no banco).</summary>
    public async Task<IssuedKey> IssueExecutorAsync(ClaimsPrincipal owner, Guid workerId, Guid credentialId, string machine,
        CancellationToken ct)
    {
        var settings = await registry.SettingsAsync(ct) ?? new SecuritySettingsRecord();
        var expires = time.GetUtcNow().AddDays(settings.ExecutorKeyDays);
        var claims = OwnerClaims(owner).Append(new Claim(ExecutorClaims.WorkerId, workerId.ToString()))
            .Append(new Claim(ExecutorClaims.CredentialId, credentialId.ToString())).ToList();
        await SaveAsync(owner, credentialId, AccessKeyKinds.Executor, "Executor · " + machine, AccessKeyScopes.Skills, expires,
            workerId, null, machine, ct);
        return new IssuedKey(credentialId, tokens.Create(claims, AccessKeyKinds.Executor, credentialId, expires, [AccessKeyScopes.Skills]), expires);
    }

    /// <summary>Chave de execução (skills): de um pedido (até <c>JobKeyMaxHours</c>, revogada no fim) ou avulsa (1 h).</summary>
    public async Task<IssuedKey> IssueJobAsync(ClaimsPrincipal executor, Guid workerId, Guid? requestId, string? machine, CancellationToken ct)
    {
        var settings = await registry.SettingsAsync(ct) ?? new SecuritySettingsRecord();
        var now = time.GetUtcNow();
        var expires = requestId is null ? now.Add(UserTokenLifetime) : now.AddHours(settings.JobKeyMaxHours);
        var id = Guid.NewGuid();
        await SaveAsync(executor, id, AccessKeyKinds.Job, requestId is null ? "Skills nesta máquina" : "Execução de pedido",
            AccessKeyScopes.Skills, expires, workerId, requestId, machine, ct);
        return new IssuedKey(id, tokens.Create(OwnerClaims(executor), AccessKeyKinds.Job, id, expires, [AccessKeyScopes.Skills]), expires);
    }

    /// <summary>Chave do Claude Code da máquina (cabeçalho do MCP até a 0131); revoga a anterior.</summary>
    public async Task<IssuedKey> IssueClaudeKeyAsync(ClaimsPrincipal executor, Guid workerId, Guid? previousId, string machine,
        CancellationToken ct)
    {
        var settings = await registry.SettingsAsync(ct) ?? new SecuritySettingsRecord();
        var expires = time.GetUtcNow().AddDays(settings.ExecutorKeyDays);
        var id = Guid.NewGuid();
        await SaveAsync(executor, id, AccessKeyKinds.Personal, "Claude Code · " + machine, AccessKeyScopes.Skills, expires,
            workerId, null, machine, ct);
        if (previousId is { } prev)
            await RevokeWhereAsync(db.AccessKeys.Where(k => k.Id == prev && k.WorkerId == workerId), "Substituída por uma nova", "PRMake", ct);
        return new IssuedKey(id, tokens.Create(OwnerClaims(executor), AccessKeyKinds.Personal, id, expires, [AccessKeyScopes.Skills]), expires);
    }

    public Task<int> RevokeForWorkerAsync(Guid workerId, string actor, CancellationToken ct) =>
        RevokeWhereAsync(db.AccessKeys.Where(k => k.WorkerId == workerId), "Máquina revogada", actor, ct);

    public Task<int> RevokeForRequestAsync(Guid requestId, CancellationToken ct) =>
        RevokeWhereAsync(db.AccessKeys.Where(k => k.RequestId == requestId), "Pedido terminou", "PRMake", ct);

    /// <summary>Revoga uma chave específica (ex.: credencial antiga do executor depois da carência).</summary>
    public Task<int> RevokeAsync(Guid id, string reason, CancellationToken ct) =>
        RevokeWhereAsync(db.AccessKeys.Where(k => k.Id == id), reason, "PRMake", ct);

    private async Task<int> RevokeWhereAsync(IQueryable<AccessKeyRecord> query, string reason, string actor, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        try
        {
            var ids = await query.Where(k => k.RevokedAt == null).Select(k => k.Id).ToListAsync(ct);
            if (ids.Count == 0) return 0;
            var n = await db.AccessKeys.Where(k => ids.Contains(k.Id)).ExecuteUpdateAsync(u => u
                .SetProperty(k => k.RevokedAt, now).SetProperty(k => k.RevokedBy, actor).SetProperty(k => k.RevokeReason, reason), ct);
            foreach (var id in ids) registry.Forget(id);
            return n;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Não revoguei as chaves ({Reason})", reason);
            return 0;
        }
    }

    private async Task SaveAsync(ClaimsPrincipal owner, Guid id, string kind, string name, string scopes, DateTimeOffset expires,
        Guid? workerId, Guid? requestId, string? machine, CancellationToken ct)
    {
        db.AccessKeys.Add(new AccessKeyRecord
        {
            Id = id,
            UserId = int.TryParse(owner.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : 0,
            UserExternalId = Guid.TryParse(owner.FindFirst("ExternalId")?.Value, out var ext) ? ext : Guid.Empty,
            UserName = owner.FindFirst(ClaimTypes.Name)?.Value ?? string.Empty,
            Kind = kind,
            Name = Cut(name, 120)!,
            Scopes = scopes,
            CreatedAt = time.GetUtcNow(),
            ExpiresAt = expires,
            WorkerId = workerId,
            RequestId = requestId,
            Machine = Cut(machine, 200)
        });
        await db.SaveChangesAsync(ct);
    }

    private static IEnumerable<Claim> OwnerClaims(ClaimsPrincipal owner) =>
        owner.Claims.Where(c => !AccessKeyTokens.ControlClaims.Contains(c.Type) && !OwnerSkip.Contains(c.Type))
            .Select(c => new Claim(c.Type, c.Value));

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
