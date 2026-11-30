using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.governance.application;
using solvace.governance.domain;
using solvace.governance.domain.Entities;
using solvace.prform.Governance;

namespace solvace.prform.Controllers;

/// <summary>
/// 0112: Ações inteligentes e ferramentas do especialista na Governança (admin) — o catálogo com o estado de cada ponto,
/// gravar um ponto (prompt, seção, orientação), uma ferramenta ou um tipo de sub-tarefa, e o histórico das mudanças.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/Governance")]
[Authorize(Roles = "admin")]
public class GovernanceSmartActionsController(SmartActionsService actions) : ControllerBase
{
    [HttpGet("smart-actions")]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await actions.ListAsync(ct));

    [HttpGet("smart-actions/{key}")]
    public async Task<IActionResult> Get(string key, CancellationToken ct) =>
        await actions.GetAsync(key, ct) is { } a ? Ok(a) : NotFound(new { error = $"Ação '{key}' não existe." });

    public sealed record PointSaveRequest(string Id, string? Value, string? Mode, List<string>? Skills, bool Reset, string? Expected,
        bool HasExpected, int? ExpectedRevision, string? Reason);

    /// <summary>Grava um ponto (o id vem no corpo: tem ":" e espaços).</summary>
    [HttpPut("smart-actions/points")]
    public Task<IActionResult> SavePoint([FromBody] PointSaveRequest r, CancellationToken ct) =>
        Guarded(async () => Ok(await actions.SavePointAsync(r.Id, new SmartPointSave
        {
            Value = r.Value, Mode = r.Mode, Skills = r.Skills, Reset = r.Reset, Expected = r.Expected, HasExpected = r.HasExpected,
            ExpectedRevision = r.ExpectedRevision, Reason = r.Reason
        }, GovernanceCaller.From(HttpContext).Actor, SkillOverrideOrigin.Screen, ct)));

    [HttpGet("tools")]
    public async Task<IActionResult> Tools(CancellationToken ct) => Ok(await actions.ToolsAsync(ct));

    public sealed record ToolSaveRequest(JsonObject Value, string? Reason);

    [HttpPut("tools/{key}")]
    public Task<IActionResult> SaveTool(string key, [FromBody] ToolSaveRequest r, CancellationToken ct) =>
        Guarded(async () => Ok(await actions.SaveToolAsync(key, r.Value, r.Reason, GovernanceCaller.From(HttpContext).Actor, ct)));

    public sealed record ToggleRequest(bool Disabled, string? Reason);

    [HttpPost("tools/{key}/disabled")]
    public Task<IActionResult> Toggle(string key, [FromBody] ToggleRequest r, CancellationToken ct) =>
        Guarded(async () => Ok(await actions.SetToolDisabledAsync(key, r.Disabled, r.Reason, GovernanceCaller.From(HttpContext).Actor, ct)));

    [HttpPut("tool-kinds/{kind}")]
    public Task<IActionResult> SaveKind(string kind, [FromBody] ToolSaveRequest r, CancellationToken ct) =>
        Guarded(async () => Ok(await actions.SaveKindAsync(kind, r.Value, r.Reason, GovernanceCaller.From(HttpContext).Actor, ct)));

    [HttpGet("config-history")]
    public async Task<IActionResult> History([FromQuery] int take = 100, CancellationToken ct = default) =>
        Ok(await actions.HistoryAsync(take, ct));

    private async Task<IActionResult> Guarded(Func<Task<IActionResult>> body)
    {
        try
        {
            return await body();
        }
        catch (SmartConflictException e)
        {
            return Conflict(new { error = e.Message, current = e.Current });
        }
        catch (SkillOverrideConflictException e)
        {
            return Conflict(new { error = e.Message, current = SkillsGovernanceService.View(e.Current) });
        }
        catch (DomainException e)
        {
            return BadRequest(new { error = e.Message });
        }
    }
}
