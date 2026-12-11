namespace solvace.executionplans.domain.Entities;

public static class ExecutionPairingStatus
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Denied = "denied";
    public const string Used = "used";
}

/// <summary>
/// 0132: conexão de uma máquina nova pelo navegador (parecido com o login de TV/aparelho): o instalador pede o pareamento,
/// mostra o código no terminal e abre a tela do PRMake; a pessoa logada confere o código e clica em <b>Permitir</b>; o
/// executor (que pergunta com o segredo do aparelho) recebe a credencial uma única vez. Vale 15 min.
/// </summary>
public class ExecutionPairing
{
    public const int MaxNameLength = 200;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    public const string CodeAlphabet = "BCDFGHJKLMNPQRSTVWXZ23456789";

    public Guid Id { get; private set; }
    public string UserCode { get; private set; } = string.Empty;
    public string DeviceSecretHash { get; private set; } = string.Empty;
    public string Host { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string? Os { get; private set; }
    public string? Arch { get; private set; }
    public string? AgentVersion { get; private set; }
    public string? Ip { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public string Status { get; private set; } = ExecutionPairingStatus.Pending;
    public Guid? ApprovedBy { get; private set; }
    public string? ApprovedByName { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    /// <summary>Claims de quem permitiu (para emitir a credencial do executor na hora em que ele perguntar).</summary>
    public string? ClaimsJson { get; private set; }
    public Guid? WorkerId { get; private set; }

    private ExecutionPairing() { }

    public ExecutionPairing(string userCode, string deviceSecretHash, string host, string? name, string? os, string? arch,
        string? agentVersion, string? ip, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        UserCode = userCode;
        DeviceSecretHash = deviceSecretHash;
        Host = Cut(host, MaxNameLength) ?? throw new ArgumentException("Informe o nome da máquina.", nameof(host));
        Name = Cut(name, MaxNameLength) ?? Host;
        Os = Cut(os, 100);
        Arch = Cut(arch, 50);
        AgentVersion = Cut(agentVersion, 50);
        Ip = Cut(ip, 64);
        CreatedAt = now;
        ExpiresAt = now + Lifetime;
    }

    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt;

    /// <summary>Estado visto de fora (pendente vencido = expired).</summary>
    public string EffectiveStatus(DateTimeOffset now) =>
        Status == ExecutionPairingStatus.Pending && IsExpired(now) ? "expired" : Status;

    public void Approve(Guid userId, string userName, string claimsJson, Guid workerId, DateTimeOffset now)
    {
        EnsurePending(now);
        Status = ExecutionPairingStatus.Approved;
        ApprovedBy = userId;
        ApprovedByName = Cut(userName, 200);
        ClaimsJson = claimsJson;
        WorkerId = workerId;
        DecidedAt = now;
    }

    public void Deny(Guid userId, string userName, DateTimeOffset now)
    {
        EnsurePending(now);
        Status = ExecutionPairingStatus.Denied;
        ApprovedBy = userId;
        ApprovedByName = Cut(userName, 200);
        DecidedAt = now;
    }

    /// <summary>A credencial foi entregue (uma vez só); as claims saem do banco.</summary>
    public void MarkUsed()
    {
        Status = ExecutionPairingStatus.Used;
        ClaimsJson = null;
    }

    private void EnsurePending(DateTimeOffset now)
    {
        if (Status != ExecutionPairingStatus.Pending)
            throw new DomainException("Este pedido de conexão já foi respondido.");
        if (IsExpired(now))
            throw new DomainException("Este pedido de conexão expirou. Rode o instalador de novo na máquina.");
    }

    /// <summary>Código para conferir: 8 caracteres sem os que se confundem (0/O, 1/I…), no formato ABCD-2345.</summary>
    public static string NewUserCode()
    {
        Span<char> c = stackalloc char[8];
        for (var i = 0; i < c.Length; i++)
            c[i] = CodeAlphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
        return $"{c[..4]}-{c[4..]}";
    }

    /// <summary>Normaliza o que a pessoa digitou (minúsculas, sem hífen, espaços).</summary>
    public static string? NormalizeUserCode(string? typed)
    {
        var raw = new string((typed ?? "").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        return raw.Length == 8 && raw.All(ch => CodeAlphabet.Contains(ch)) ? $"{raw[..4]}-{raw[4..]}" : null;
    }

    private static string? Cut(string? value, int max)
    {
        var v = value?.Trim();
        return string.IsNullOrEmpty(v) ? null : v.Length <= max ? v : v[..max];
    }
}
