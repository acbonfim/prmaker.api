using System.Text.RegularExpressions;

namespace solvace.executionplans.domain.Entities;

/// <summary>0121: estado da VPN na máquina do executor. Compartilhado com o front (barra do topo) e com o executor.</summary>
public static class WorkerVpnState
{
    /// <summary>O executor ainda não informou (versão antiga ou acabou de ligar).</summary>
    public const string Unknown = "unknown";
    public const string Disconnected = "disconnected";
    public const string Connecting = "connecting";
    /// <summary>O OpenVPN pediu o código do autenticador (primeira conexão ou sessão vencida no servidor da VPN).</summary>
    public const string NeedsCode = "needs_code";
    public const string Connected = "connected";
    /// <summary>Senha/código recusados ou falha do motor — <see cref="WorkerVpn.Message"/> diz o quê.</summary>
    public const string Error = "error";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Unknown, Disconnected, Connecting, NeedsCode, Connected, Error };
}

/// <summary>0121: por onde a VPN está ligada.</summary>
public static class WorkerVpnVia
{
    /// <summary>O motor do PRMake nesta máquina (o único que o PRMake liga e desliga).</summary>
    public const string Prmake = "prmake";
    public const string OpenVpnConnect = "openvpn-connect";
    /// <summary>VPN nativa do sistema operacional (ou outro cliente que aparece como VPN do sistema).</summary>
    public const string System = "system";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Prmake, OpenVpnConnect, System };
}

public static class WorkerVpnAction
{
    public const string Connect = "connect";
    public const string Disconnect = "disconnect";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Connect, Disconnect };
}

/// <summary>Pedido que o executor pegou (o código sai do banco nesse momento).</summary>
public sealed record WorkerVpnClaim(Guid Id, string Action, string? Code);

/// <summary>
/// 0121: VPN de um executor (uma linha por máquina). O executor informa o estado (só quando muda ou a cada 5 min); a tela
/// pede conectar/desligar e o pedido fica aqui até o executor da própria pessoa pegar (regra 78723). O código do
/// autenticador só existe enquanto o pedido espera: apagado quando o executor pega ou quando o pedido vence
/// (<see cref="CommandTtl"/>) — vale 30 s no autenticador de qualquer forma.
/// </summary>
public partial class WorkerVpn
{
    public const int MaxMessageLength = 500;
    public static readonly TimeSpan CommandTtl = TimeSpan.FromMinutes(2);

    public Guid WorkerId { get; private set; }
    public Guid OwnerUserId { get; private set; }

    /// <summary>O motor do PRMake foi preparado nesta máquina (<c>prmake-agent vpn setup</c>).</summary>
    public bool Configured { get; private set; }
    public string State { get; private set; } = WorkerVpnState.Unknown;
    public string? Via { get; private set; }
    /// <summary>Nome da VPN conectada por fora (serviço do sistema) — para a tela dizer qual.</summary>
    public string? ViaName { get; private set; }
    /// <summary>Perfil do motor do PRMake (ex.: <c>alex.carlos@securityaccess.solvacelabs.com</c>).</summary>
    public string? Profile { get; private set; }
    public string? Message { get; private set; }
    public DateTimeOffset? ConnectedSince { get; private set; }
    public DateTimeOffset? ReportedAt { get; private set; }

    public Guid? CommandId { get; private set; }
    public string? CommandAction { get; private set; }
    public string? CommandCode { get; private set; }
    public DateTimeOffset? CommandRequestedAt { get; private set; }
    public string? CommandRequestedBy { get; private set; }
    public DateTimeOffset? CommandClaimedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }
    public uint RowVersion { get; private set; }

    protected WorkerVpn() { }

    public WorkerVpn(Guid workerId, Guid ownerUserId, DateTimeOffset now)
    {
        WorkerId = workerId;
        OwnerUserId = ownerUserId;
        UpdatedAt = now;
    }

    /// <summary>Pedido esperando o executor (ainda não pego e não vencido).</summary>
    public bool CommandWaiting(DateTimeOffset now) =>
        CommandId is not null && CommandClaimedAt is null && CommandRequestedAt is { } at && now - at <= CommandTtl;

    /// <summary>Pedido pego e ainda sem resposta do executor (a tela mostra "conectando…").</summary>
    public bool CommandRunning(DateTimeOffset now) =>
        CommandId is not null && CommandClaimedAt is { } at && now - at <= CommandTtl;

    /// <summary>Tela: conectar (com o código) ou desligar. Um pedido novo substitui o anterior.</summary>
    public Guid Request(string action, string? code, string requestedBy, DateTimeOffset now)
    {
        if (!WorkerVpnAction.All.Contains(action))
            throw new DomainException("Ação da VPN desconhecida.");
        string? clean = null;
        if (action == WorkerVpnAction.Connect)
        {
            clean = NormalizeCode(code)
                    ?? throw new DomainException("Informe o código do autenticador (6 dígitos).");
        }
        CommandId = Guid.NewGuid();
        CommandAction = action;
        CommandCode = clean;
        CommandRequestedAt = now;
        CommandRequestedBy = Clean(requestedBy, 200) ?? "Usuário";
        CommandClaimedAt = null;
        if (action == WorkerVpnAction.Connect && State != WorkerVpnState.Connected)
            Message = null;
        UpdatedAt = now;
        return CommandId.Value;
    }

    /// <summary>Executor pega o pedido: devolve a ação e o código e apaga o código daqui. Vencido = some sem ser entregue.</summary>
    public WorkerVpnClaim? Claim(DateTimeOffset now)
    {
        if (CommandId is null) return null;
        if (!CommandWaiting(now))
        {
            if (CommandClaimedAt is null) ClearCommand(now); // venceu sem executor
            return null;
        }
        var claim = new WorkerVpnClaim(CommandId.Value, CommandAction!, CommandCode);
        CommandCode = null;
        CommandClaimedAt = now;
        UpdatedAt = now;
        return claim;
    }

    /// <summary>
    /// O executor informa o estado. <paramref name="commandId"/> = o pedido que ele terminou (sai daqui). Conectada pelo
    /// PRMake sem <paramref name="since"/> conta a partir de agora (ou mantém o começo já conhecido).
    /// </summary>
    public void Report(bool configured, string state, string? via, string? viaName, string? profile, string? message,
        DateTimeOffset? since, Guid? commandId, DateTimeOffset now)
    {
        if (!WorkerVpnState.All.Contains(state))
            throw new DomainException($"Estado da VPN desconhecido: {state}.");
        var wasConnected = State == WorkerVpnState.Connected;
        Configured = configured;
        State = state;
        Via = state == WorkerVpnState.Connected && via is not null && WorkerVpnVia.All.Contains(via) ? via : null;
        ViaName = Via is null ? null : Clean(viaName, 200);
        Profile = Clean(profile, 200);
        Message = Clean(message, MaxMessageLength);
        // Ligada por fora: só a hora que o executor souber (a hora em que ele viu a VPN não é a hora em que ela ligou).
        ConnectedSince = state != WorkerVpnState.Connected ? null
            : since is { } s && s <= now ? s
            : Via != WorkerVpnVia.Prmake ? null
            : wasConnected && ConnectedSince is not null ? ConnectedSince
            : now;
        ReportedAt = now;
        if (commandId is { } done && done == CommandId)
            ClearCommand(now);
        UpdatedAt = now;
    }

    /// <summary>Pedido vencido (executor não pegou ou não respondeu): some, com o código.</summary>
    public bool ExpireCommand(DateTimeOffset now)
    {
        if (CommandId is null || CommandWaiting(now) || CommandRunning(now)) return false;
        var neverClaimed = CommandClaimedAt is null;
        ClearCommand(now);
        if (neverClaimed)
            Message = "O executor não pegou o pedido a tempo. Confira se ele está ligado e tente de novo com um código novo.";
        return true;
    }

    private void ClearCommand(DateTimeOffset now)
    {
        CommandId = null;
        CommandAction = null;
        CommandCode = null;
        CommandRequestedAt = null;
        CommandRequestedBy = null;
        CommandClaimedAt = null;
        UpdatedAt = now;
    }

    /// <summary>"123 456" / "123-456" → "123456"; aceita 6 a 8 dígitos (autenticadores comuns).</summary>
    public static string? NormalizeCode(string? code)
    {
        var digits = Separators().Replace(code ?? string.Empty, string.Empty);
        return digits.Length is >= 6 and <= 8 && digits.All(char.IsAsciiDigit) ? digits : null;
    }

    private static string? Clean(string? value, int max)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        return v.Length <= max ? v : v[..max];
    }

    [GeneratedRegex(@"[\s-]")]
    private static partial Regex Separators();
}
