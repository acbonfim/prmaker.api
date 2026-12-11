namespace solvace.prform.domain.Entities.Security;

/// <summary>
/// 0130: chave de acesso registrada — tabela <c>auth.AccessKeys</c> da Cime.Auth (dona do schema e da migração). A API
/// confere a cada uso e grava as chaves do executor, das execuções e do Claude Code da máquina. Mesmo mapeamento de
/// <c>cime.auth.api/Models/AccessKey.cs</c>.
/// </summary>
public class AccessKeyRecord
{
    public Guid Id { get; set; }
    public int UserId { get; set; }
    public Guid UserExternalId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Scopes { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public string? CreatedIp { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public string? LastUsedIp { get; set; }
    public string? LastUsedOrigin { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevokedBy { get; set; }
    public string? RevokeReason { get; set; }
    public Guid? WorkerId { get; set; }
    public Guid? RequestId { get; set; }
    public string? Machine { get; set; }
    /// <summary>0131: autorização do Claude Code (OAuth) — cliente, geração da renovação (a anterior vale 2 min depois de
    /// trocar), quando renovou e as claims da pessoa no consentimento (para emitir o acesso sem outro login).</summary>
    public string? ClientId { get; set; }
    public int RefreshGeneration { get; set; }
    public DateTimeOffset? RefreshedAt { get; set; }
    public string? ClaimsJson { get; set; }
}

/// <summary>0130: uso de chave antiga — tabela <c>auth.LegacyKeyUsages</c> (gravada por upsert em SQL).</summary>
public class LegacyKeyUsageRecord
{
    public long Id { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Origin { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public Guid? UserExternalId { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public long Count { get; set; }
    public string? LastIp { get; set; }
    public string? UserAgent { get; set; }
}

/// <summary>0130: configurações de segurança das chaves — tabela <c>auth.SecuritySettings</c> (linha Id = 1).</summary>
public class SecuritySettingsRecord
{
    public int Id { get; set; }
    public DateTimeOffset? LegacyKeysUntil { get; set; }
    public int SessionKeyHours { get; set; } = 12;
    public int PersonalKeyDefaultDays { get; set; } = 30;
    public int PersonalKeyMaxDays { get; set; } = 365;
    public int ExecutorKeyDays { get; set; } = 30;
    public int JobKeyMaxHours { get; set; } = 6;
    public DateTimeOffset? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}
