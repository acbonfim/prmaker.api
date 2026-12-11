namespace cliqx.auth.api.Models;

/// <summary>
/// 0130: chave de acesso registrada (o <c>jti</c> do JWT). A API principal confere a cada uso (cache curto): revogada ou
/// vencida = recusada. Datas em <c>timestamptz</c> (UTC) porque a tabela é lida e gravada pelos dois serviços.
/// A API principal mapeia esta mesma tabela no <c>AuthenticationContext</c> — mudou aqui, muda lá.
/// </summary>
public class AccessKey
{
    public const int MaxNameLength = 120;

    public Guid Id { get; set; }
    public int UserId { get; set; }
    public Guid UserExternalId { get; set; }
    public string UserName { get; set; } = string.Empty;
    /// <summary>session | personal | executor | job | claude.</summary>
    public string Kind { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>Permissões separadas por espaço (full, skills, read, base).</summary>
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
    /// <summary>Executor dono da chave (executor, job, a chave do Claude Code da máquina) — revogar o executor revoga.</summary>
    public Guid? WorkerId { get; set; }
    /// <summary>Pedido do executor (chave <c>job</c>) — revogada quando o pedido termina.</summary>
    public Guid? RequestId { get; set; }
    /// <summary>Máquina (nome do executor ou do Claude Code).</summary>
    public string? Machine { get; set; }
    /// <summary>0131: autorização do Claude Code (OAuth) — cliente, geração da renovação (a anterior vale 2 min depois de
    /// trocar), quando renovou e as claims da pessoa no consentimento (para emitir o acesso sem outro login).</summary>
    public string? ClientId { get; set; }
    public int RefreshGeneration { get; set; }
    public DateTimeOffset? RefreshedAt { get; set; }
    public string? ClaimsJson { get; set; }
}

/// <summary>0130: uso de chave antiga (sem tipo), agregado por hash + origem — o painel diz quando dá para desligar.</summary>
public class LegacyKeyUsage
{
    public long Id { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    /// <summary>api-key | executor | case | base.</summary>
    public string Kind { get; set; } = string.Empty;
    /// <summary>navegador | executor | skills | mcp | script | outro.</summary>
    public string Origin { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public Guid? UserExternalId { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public long Count { get; set; }
    public string? LastIp { get; set; }
    public string? UserAgent { get; set; }
}

/// <summary>0130: configurações de segurança das chaves (uma linha só, Id = 1). Editadas pelo admin em Minhas chaves.</summary>
public class SecuritySettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;
    /// <summary>Depois desta data a chave antiga (sem tipo) para de funcionar. Null = sem corte.</summary>
    public DateTimeOffset? LegacyKeysUntil { get; set; }
    public int SessionKeyHours { get; set; } = 12;
    public int PersonalKeyDefaultDays { get; set; } = 30;
    public int PersonalKeyMaxDays { get; set; } = 365;
    public int ExecutorKeyDays { get; set; } = 30;
    public int JobKeyMaxHours { get; set; } = 6;
    public DateTimeOffset? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}
