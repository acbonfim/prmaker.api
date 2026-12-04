using Cime.BuildingBlocks.RealTime;
using Microsoft.EntityFrameworkCore;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;
using solvace.executionplans.infra.Contexts;

namespace solvace.prform.Vpn;

/// <summary>0121: o executor da pessoa não está ligado (ou é de uma versão sem a VPN) — 409 com <c>code</c>.</summary>
public sealed class VpnExecutorUnavailableException(string message, string code) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class VpnStatusDto
{
    public bool Configured { get; init; }
    public string State { get; init; } = WorkerVpnState.Unknown;
    public string? Via { get; init; }
    public string? ViaName { get; init; }
    public string? Profile { get; init; }
    public string? Message { get; init; }
    public DateTimeOffset? ConnectedSince { get; init; }
    public DateTimeOffset? ReportedAt { get; init; }
}

public sealed class VpnPendingDto
{
    public string Action { get; init; } = string.Empty;
    public DateTimeOffset RequestedAt { get; init; }
    /// <summary>O executor já pegou (está fazendo).</summary>
    public bool Claimed { get; init; }
}

/// <summary>Uma máquina da pessoa com a VPN dela.</summary>
public sealed class VpnWorkerDto
{
    public Guid WorkerId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Os { get; init; }
    public bool Online { get; init; }
    public string? AgentVersion { get; init; }
    /// <summary>O executor desta máquina já sabe cuidar da VPN (versão ≥ <see cref="VpnService.MinAgentVersion"/>).</summary>
    public bool Supported { get; init; }
    public VpnStatusDto Vpn { get; init; } = new();
    public VpnPendingDto? Pending { get; init; }
}

public sealed class VpnCommandRequest
{
    public string? Code { get; set; }
}

public sealed class VpnClaimResponse
{
    public Guid Id { get; init; }
    public string Action { get; init; } = string.Empty;
    public string? Code { get; init; }
}

public sealed class VpnReportRequest
{
    public bool Configured { get; set; }
    public string State { get; set; } = WorkerVpnState.Unknown;
    public string? Via { get; set; }
    public string? ViaName { get; set; }
    public string? Profile { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset? ConnectedSince { get; set; }
    /// <summary>Pedido que o executor terminou com este estado.</summary>
    public Guid? CommandId { get; set; }
}

/// <summary>
/// 0121: VPN pela barra do topo. A API não toca na VPN: guarda o estado que cada executor informa e o pedido
/// conectar/desligar até o executor DA PRÓPRIA PESSOA pegar (regra 78723). O relay só leva o sinal (qualquer cliente
/// do hub entra em qualquer grupo): o código do autenticador sai daqui apenas pela credencial do executor.
/// </summary>
public class VpnService(ExecutionPlanContext db, IRealTimeNotifier realTime, ILogger<VpnService> logger)
{
    public static readonly Version MinAgentVersion = new(1, 14, 0);

    // ── Tela ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Máquinas da pessoa (sem as revogadas), a mais provável primeiro: online, com a VPN preparada, mais recente.</summary>
    public async Task<List<VpnWorkerDto>> ListAsync(Guid userId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var workers = await db.Workers.AsNoTracking()
            .Where(w => w.OwnerUserId == userId && w.Status != ExecutionWorkerStatus.Revoked)
            .ToListAsync(ct);
        if (workers.Count == 0) return [];
        var ids = workers.Select(w => w.Id).ToList();
        var vpns = await db.WorkerVpns.Where(v => ids.Contains(v.WorkerId)).ToListAsync(ct);

        // Pedido vencido: some agora (com o código), para a tela não ficar em "conectando…" para sempre.
        var expired = vpns.Where(v => v.ExpireCommand(now)).ToList();
        if (expired.Count > 0)
        {
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { /* o executor respondeu ao mesmo tempo */ }
        }

        var byWorker = vpns.ToDictionary(v => v.WorkerId);
        return workers
            .Select(w => ToDto(w, byWorker.GetValueOrDefault(w.Id), now))
            .OrderByDescending(d => d.Online)
            .ThenByDescending(d => d.Vpn.Configured || d.Vpn.State == WorkerVpnState.Connected)
            .ThenByDescending(d => d.Vpn.ReportedAt ?? DateTimeOffset.MinValue)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Conectar (com o código) ou desligar na máquina <paramref name="workerId"/> — só se for de quem pede.</summary>
    public async Task<VpnWorkerDto> RequestAsync(Guid userId, string userName, Guid workerId, string action, string? code, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var worker = await db.Workers.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workerId, ct);
        // Regra 78723: a máquina de outra pessoa não existe para quem pede.
        if (worker is null || worker.OwnerUserId != userId || worker.IsRevoked)
            throw new ExecutionPlanNotFoundException("Máquina não encontrada entre os seus executores.");
        if (!worker.IsOnline(now))
            throw new VpnExecutorUnavailableException(
                $"O executor de {worker.Name} está desligado. Ligue o computador (ou o executor) e tente de novo.", "NO_EXECUTOR");
        if (!IsSupported(worker.AgentVersion))
            throw new VpnExecutorUnavailableException(
                $"O executor de {worker.Name} ainda não sabe cuidar da VPN. Ele se atualiza sozinho em alguns minutos.", "OUTDATED_EXECUTOR");

        var vpn = await db.WorkerVpns.FirstOrDefaultAsync(v => v.WorkerId == workerId, ct);
        if (vpn is null)
        {
            vpn = new WorkerVpn(workerId, userId, now);
            db.WorkerVpns.Add(vpn);
        }
        if (action == WorkerVpnAction.Connect && vpn.State == WorkerVpnState.Connected && vpn.Via != WorkerVpnVia.Prmake)
            throw new solvace.executionplans.domain.Entities.DomainException("A VPN já está conectada nesta máquina.");
        if (action == WorkerVpnAction.Disconnect && vpn.State == WorkerVpnState.Connected && vpn.Via != WorkerVpnVia.Prmake)
            throw new solvace.executionplans.domain.Entities.DomainException(
                "Esta VPN foi ligada fora do PRMake — desligue pelo próprio aplicativo da VPN.");
        vpn.Request(action, code, userName, now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw new ExecutionPlanConcurrencyException(e);
        }

        await WakeAsync(userId, ct);
        await NotifyAsync(userId, ct);
        return ToDto(worker, vpn, now);
    }

    // ── Executor ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Pedido para ESTE executor (204 = nada). O código sai do banco aqui.</summary>
    public async Task<VpnClaimResponse?> NextAsync(Guid owner, Guid workerId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        await RequireOwnWorkerAsync(owner, workerId, ct);
        var vpn = await db.WorkerVpns.FirstOrDefaultAsync(v => v.WorkerId == workerId, ct);
        if (vpn?.CommandId is null) return null;
        var claim = vpn.Claim(now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return null; // a tela trocou o pedido agora: o próximo sinal traz o novo
        }
        if (claim is null)
        {
            await NotifyAsync(owner, ct); // venceu
            return null;
        }
        await NotifyAsync(owner, ct);
        return new VpnClaimResponse { Id = claim.Id, Action = claim.Action, Code = claim.Code };
    }

    public async Task<VpnStatusDto> ReportAsync(Guid owner, Guid workerId, VpnReportRequest request, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        await RequireOwnWorkerAsync(owner, workerId, ct);
        for (var attempt = 0; ; attempt++)
        {
            var vpn = await db.WorkerVpns.FirstOrDefaultAsync(v => v.WorkerId == workerId, ct);
            if (vpn is null)
            {
                vpn = new WorkerVpn(workerId, owner, now);
                db.WorkerVpns.Add(vpn);
            }
            vpn.Report(request.Configured, request.State, request.Via, request.ViaName, request.Profile, request.Message,
                request.ConnectedSince, request.CommandId, now);
            try
            {
                await db.SaveChangesAsync(ct);
                await NotifyAsync(owner, ct);
                return ToStatus(vpn);
            }
            catch (DbUpdateException) when (attempt < 2)
            {
                // A tela pediu ao mesmo tempo (ou a primeira linha nasceu em paralelo): relê e aplica de novo.
                db.ChangeTracker.Clear();
            }
        }
    }

    // ── Apoio ────────────────────────────────────────────────────────────────────────────────────

    public static bool IsSupported(string? agentVersion) =>
        Version.TryParse((agentVersion ?? string.Empty).Split('+', '-')[0], out var v) && v >= MinAgentVersion;

    private async Task RequireOwnWorkerAsync(Guid owner, Guid workerId, CancellationToken ct)
    {
        var ok = await db.Workers.AsNoTracking().AnyAsync(w => w.Id == workerId && w.OwnerUserId == owner, ct);
        if (!ok) throw new ExecutionForbiddenException("Esta credencial não é do dono deste executor.");
    }

    private static VpnWorkerDto ToDto(ExecutionWorker worker, WorkerVpn? vpn, DateTimeOffset now) => new()
    {
        WorkerId = worker.Id,
        Name = worker.Name,
        Os = worker.Os,
        Online = worker.IsOnline(now),
        AgentVersion = worker.AgentVersion,
        Supported = IsSupported(worker.AgentVersion),
        Vpn = vpn is null ? new VpnStatusDto() : ToStatus(vpn),
        Pending = vpn is not null && (vpn.CommandWaiting(now) || vpn.CommandRunning(now))
            ? new VpnPendingDto { Action = vpn.CommandAction!, RequestedAt = vpn.CommandRequestedAt!.Value, Claimed = vpn.CommandClaimedAt is not null }
            : null
    };

    private static VpnStatusDto ToStatus(WorkerVpn vpn) => new()
    {
        Configured = vpn.Configured,
        State = vpn.State,
        Via = vpn.Via,
        ViaName = vpn.ViaName,
        Profile = vpn.Profile,
        Message = vpn.Message,
        ConnectedSince = vpn.ConnectedSince,
        ReportedAt = vpn.ReportedAt
    };

    /// <summary>Acorda os executores da pessoa (o mesmo sinal da fila); o executor busca o pedido com a credencial dele.</summary>
    private async Task WakeAsync(Guid owner, CancellationToken ct)
    {
        try
        {
            await realTime.NotifyGroupAsync(ExecutionPlanRealTimeEvents.WorkerGroup(owner), ExecutionPlanRealTimeEvents.EventQueueReady, null, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "VPN: não consegui acordar os executores de {Owner}", owner);
        }
    }

    private async Task NotifyAsync(Guid owner, CancellationToken ct)
    {
        try
        {
            await realTime.NotifyGroupAsync(ExecutionPlanRealTimeEvents.PendingGroup, ExecutionPlanRealTimeEvents.EventVpnChanged,
                new { userId = owner }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "VPN: não consegui avisar a tela de {Owner}", owner);
        }
    }
}
