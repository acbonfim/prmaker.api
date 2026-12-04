using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.prform.Execution;
using solvace.prform.Vpn;

namespace solvace.prform.Controllers;

/// <summary>
/// 0121: VPN pela barra do topo — o estado da VPN nas máquinas da pessoa e o pedido conectar (com o código do
/// autenticador) / desligar, que só o executor da própria pessoa pega. Para todo usuário autenticado (com executor).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class VpnController(VpnService vpn, solvace.timeline.application.Contracts.IUserRepository users) : ExecutionControllerBase(users)
{
    /// <summary>Máquinas da pessoa com a VPN de cada uma (a mais provável primeiro). Lista vazia = sem executor.</summary>
    [HttpGet]
    public Task<ActionResult<List<VpnWorkerDto>>> List(CancellationToken ct) =>
        Guard<List<VpnWorkerDto>>(async () => Ok(await vpn.ListAsync(RequireScreenUser(), ct)));

    /// <summary>Conectar com o código do autenticador (<c>{ code }</c>, 6 a 8 dígitos).</summary>
    [HttpPost("{workerId:guid}/connect")]
    public Task<ActionResult<VpnWorkerDto>> Connect([FromRoute] Guid workerId, [FromBody] VpnCommandRequest request, CancellationToken ct) =>
        Guard<VpnWorkerDto>(async () =>
        {
            var user = RequireScreenUser();
            var actor = await GetActorAsync(ct);
            return Ok(await vpn.RequestAsync(user, actor.Name, workerId, WorkerVpnAction.Connect, request.Code, ct));
        });

    /// <summary>Desligar a VPN que o PRMake ligou.</summary>
    [HttpPost("{workerId:guid}/disconnect")]
    public Task<ActionResult<VpnWorkerDto>> Disconnect([FromRoute] Guid workerId, CancellationToken ct) =>
        Guard<VpnWorkerDto>(async () =>
        {
            var user = RequireScreenUser();
            var actor = await GetActorAsync(ct);
            return Ok(await vpn.RequestAsync(user, actor.Name, workerId, WorkerVpnAction.Disconnect, null, ct));
        });

    /// <summary>A tela pede com a api-key da pessoa — a credencial de um executor não conecta VPN de ninguém.</summary>
    private Guid RequireScreenUser()
    {
        if (ExecutorClaims.WorkerIdOf(User) is not null)
            throw new ExecutionForbiddenException("A VPN é pedida pela tela, com a api-key da pessoa — não pela credencial do executor.");
        return RequireUserId();
    }

    /// <summary>Erros como os da fila; executor desligado/antigo → 409 com <c>code</c> (<c>NO_EXECUTOR</c>, <c>OUTDATED_EXECUTOR</c>).</summary>
    private Task<ActionResult<T>> Guard<T>(Func<Task<ActionResult>> action) => Run<T>(async () =>
    {
        try
        {
            return await action();
        }
        catch (VpnExecutorUnavailableException e)
        {
            return Conflict(new { error = e.Message, code = e.Code });
        }
    });
}

/// <summary>
/// 0121: lado do executor (<c>prmake-agent</c>, laço da VPN): pega o pedido DESTA máquina (o código sai do banco aqui) e
/// informa o estado da VPN. Só a credencial do executor (o dono vem dela — regra 78723).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class VpnExecutorController(VpnService vpn, solvace.timeline.application.Contracts.IUserRepository users) : ExecutionControllerBase(users)
{
    /// <summary>Pedido para esta máquina (204 = nada): <c>{ id, action: connect|disconnect, code? }</c>.</summary>
    [HttpPost("next")]
    public Task<ActionResult<VpnClaimResponse>> Next(CancellationToken ct) =>
        Run<VpnClaimResponse>(async () =>
        {
            var claim = await vpn.NextAsync(RequireUserId(), RequireWorkerId(), ct);
            return claim is null ? NoContent() : Ok(claim);
        });

    /// <summary>Estado da VPN nesta máquina (e o pedido que terminou, se for o caso).</summary>
    [HttpPost("status")]
    public Task<ActionResult<VpnStatusDto>> Status([FromBody] VpnReportRequest request, CancellationToken ct) =>
        Run<VpnStatusDto>(async () => Ok(await vpn.ReportAsync(RequireUserId(), RequireWorkerId(), request, ct)));
}
