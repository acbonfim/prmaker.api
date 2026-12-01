using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.governance.application;
using solvace.governance.domain;
using solvace.governance.domain.Entities;
using solvace.governance.domain.Flows;
using solvace.prform.Governance;

namespace solvace.prform.Controllers;

/// <summary>
/// 0113: fluxos conhecidos (Bug, US, RCA) na Governança → Ações inteligentes → Fluxos. Ler vale para qualquer pessoa
/// autenticada (as skills e a Bancada leem); personalizar, voltar ao padrão e voltar revisão é de admin.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/Governance/flows")]
[Authorize]
public class GovernanceFlowsController(IGovernanceFlowsApplication flows) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(new { flows = (await flows.ListAsync(ct)).Select(View) });

    [HttpGet("{key}")]
    public async Task<IActionResult> Get(string key, CancellationToken ct) =>
        await flows.GetAsync(key, ct) is { } s ? Ok(Detail(s)) : NotFound(new { error = $"Fluxo '{key}' não encontrado." });

    public sealed record SaveRequest(FlowDefinition? Flow, string? Reason, int? ExpectedRevision);

    [HttpPut("{key}")]
    [Authorize(Roles = "admin")]
    public Task<IActionResult> Save(string key, [FromBody] SaveRequest request, CancellationToken ct) =>
        Guarded(async () => Ok(View(await flows.SaveAsync(key, request.Flow ?? throw new DomainException("Envie o fluxo."), request.Reason,
            request.ExpectedRevision, SkillOverrideOrigin.Screen, GovernanceCaller.From(HttpContext).Actor, ct))));

    public sealed record ReasonRequest(string? Reason);

    [HttpPost("{key}/reset")]
    [Authorize(Roles = "admin")]
    public Task<IActionResult> Reset(string key, [FromBody] ReasonRequest? request, CancellationToken ct) =>
        Guarded(async () => await flows.ResetAsync(key, request?.Reason, SkillOverrideOrigin.Screen, GovernanceCaller.From(HttpContext).Actor, ct)
            is { } s ? Ok(View(s)) : NotFound(new { error = $"Fluxo '{key}' não encontrado." }));

    public sealed record RestoreRequest(int Revision, string? Reason);

    [HttpPost("{key}/restore")]
    [Authorize(Roles = "admin")]
    public Task<IActionResult> Restore(string key, [FromBody] RestoreRequest request, CancellationToken ct) =>
        Guarded(async () => await flows.RestoreAsync(key, request.Revision, request.Reason, SkillOverrideOrigin.Screen,
            GovernanceCaller.From(HttpContext).Actor, ct) is { } s ? Ok(View(s)) : NotFound(new { error = $"Fluxo '{key}' não personalizado." }));

    /// <summary>Visão do fluxo para a tela e o MCP (o contrato do front: <c>FlowView</c>).</summary>
    public static object View(FlowState s) => new
    {
        s.Flow.Key, s.Flow.Type, s.Flow.Title, s.Flow.When, s.Flow.Signals, s.Flow.Stages, s.Flow.Detours, s.Flow.Closing,
        source = s.Source, customized = s.Customized, status = s.Status, revision = s.Custom?.Revision,
        updatedAt = s.Custom?.UpdatedAt, updatedBy = s.Custom?.UpdatedBy, reason = s.Custom?.Reason,
    };

    public static object Detail(FlowState s) => new
    {
        s.Flow.Key, s.Flow.Type, s.Flow.Title, s.Flow.When, s.Flow.Signals, s.Flow.Stages, s.Flow.Detours, s.Flow.Closing,
        source = s.Source, customized = s.Customized, status = s.Status, revision = s.Custom?.Revision,
        updatedAt = s.Custom?.UpdatedAt, updatedBy = s.Custom?.UpdatedBy, reason = s.Custom?.Reason,
        history = (s.Custom?.History ?? []).OrderByDescending(h => h.Revision)
            .Select(h => new { h.Revision, h.At, h.By, h.Reason, h.Origin, h.Status }),
        @default = s.Default,
    };

    private async Task<IActionResult> Guarded(Func<Task<IActionResult>> body)
    {
        try
        {
            return await body();
        }
        catch (FlowConflictException e)
        {
            return Conflict(new { error = e.Message });
        }
        catch (DomainException e)
        {
            return BadRequest(new { error = e.Message });
        }
    }
}
