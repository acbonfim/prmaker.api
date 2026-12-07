using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.prform.domain.Entities;
using solvace.prform.Teams;

namespace solvace.prform.Controllers;

/// <summary>
/// 0122: grupos do Teams (qualquer pessoa cria e lê; editar/remover = quem criou ou admin), modelos de mensagem, prévia,
/// envio na hora e histórico. Sem <c>all</c>, as listas trazem só o que pode ser escolhido (grupo ativo e com URL; modelo ativo).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class TeamsGroupsController : ControllerBase
{
    private readonly TeamsGroupService _teams;
    private readonly solvace.timeline.application.Contracts.IUserRepository _users;

    public TeamsGroupsController(TeamsGroupService teams, solvace.timeline.application.Contracts.IUserRepository users)
    {
        _teams = teams;
        _users = users;
    }

    [HttpGet]
    public Task<IActionResult> List([FromQuery] bool all, CancellationToken ct) =>
        Run(async actor => Ok(await _teams.ListGroupsAsync(all, actor, ct)), ct);

    [HttpGet("{id:int}")]
    public Task<IActionResult> Get([FromRoute] int id, CancellationToken ct) =>
        Run(async actor => Ok(await _teams.GetGroupAsync(id, actor, ct)), ct);

    [HttpPost]
    public Task<IActionResult> Create([FromBody] TeamsGroupRequest request, CancellationToken ct) =>
        Run(async actor => StatusCode(StatusCodes.Status201Created, await _teams.CreateGroupAsync(request, actor, ct)), ct);

    [HttpPut("{id:int}")]
    public Task<IActionResult> Update([FromRoute] int id, [FromBody] TeamsGroupRequest request, CancellationToken ct) =>
        Run(async actor => Ok(await _teams.UpdateGroupAsync(id, request, actor, ct)), ct);

    /// <summary>409 com <c>blockers</c> quando há mensagem agendada/não enviada para o grupo ou ele é o grupo do envio automático.</summary>
    [HttpDelete("{id:int}")]
    public Task<IActionResult> Delete([FromRoute] int id, CancellationToken ct) =>
        Run(async actor =>
        {
            await _teams.DeleteGroupAsync(id, actor, ct);
            return NoContent();
        }, ct);

    [HttpPost("{id:int}/test")]
    public Task<IActionResult> Test([FromRoute] int id, CancellationToken ct) =>
        Run(async actor => Ok(await _teams.TestGroupAsync(id, actor, ct)), ct);

    [HttpGet("templates")]
    public Task<IActionResult> Templates([FromQuery] bool all, [FromQuery] int? groupId, CancellationToken ct) =>
        Run(async actor => Ok(await _teams.ListTemplatesAsync(all, groupId, actor, ct)), ct);

    [HttpPost("templates")]
    public Task<IActionResult> CreateTemplate([FromBody] TeamsTemplateRequest request, CancellationToken ct) =>
        Run(async actor => StatusCode(StatusCodes.Status201Created, await _teams.CreateTemplateAsync(request, actor, ct)), ct);

    [HttpPut("templates/{id:int}")]
    public Task<IActionResult> UpdateTemplate([FromRoute] int id, [FromBody] TeamsTemplateRequest request, CancellationToken ct) =>
        Run(async actor => Ok(await _teams.UpdateTemplateAsync(id, request, actor, ct)), ct);

    [HttpDelete("templates/{id:int}")]
    public Task<IActionResult> DeleteTemplate([FromRoute] int id, CancellationToken ct) =>
        Run(async actor =>
        {
            await _teams.DeleteTemplateAsync(id, actor, ct);
            return NoContent();
        }, ct);

    [HttpGet("variables")]
    public IActionResult Variables() => Ok(TeamsGroupService.Variables());

    [HttpPost("preview")]
    public Task<IActionResult> Preview([FromBody] TeamsPreviewRequest request, CancellationToken ct) =>
        Run(async actor => Ok(await _teams.PreviewAsync(request, actor, ct)), ct);

    [HttpPost("send")]
    public Task<IActionResult> Send([FromBody] TeamsSendRequest request, CancellationToken ct) =>
        Run(async actor => Ok(await _teams.SendNowAsync(request, actor, ct)), ct);

    [HttpGet("log")]
    public Task<IActionResult> Log([FromQuery] int? groupId, [FromQuery] string? card, [FromQuery] int take, CancellationToken ct) =>
        Run(async _ => Ok(await _teams.LogAsync(groupId, card, take <= 0 ? 50 : take, ct)), ct);

    private async Task<IActionResult> Run(Func<TeamsActor, Task<IActionResult>> action, CancellationToken ct)
    {
        try
        {
            return await action(await ActorAsync(ct));
        }
        catch (TeamsGroupInUseException e)
        {
            return Conflict(new
            {
                error = e.Message,
                blockers = e.Blockers.Select(b => new
                {
                    card = b.CardNumber, itemNumber = b.ItemNumber, taskNumber = b.TaskNumber, title = b.Title, status = b.Status,
                    scheduledAt = b.ScheduledAt, recurring = b.Recurring,
                }),
            });
        }
        catch (TeamsForbiddenException e)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = e.Message });
        }
        catch (KeyNotFoundException e)
        {
            return NotFound(new { error = e.Message });
        }
        catch (DomainException e)
        {
            return BadRequest(new { error = e.Message });
        }
    }

    private async Task<TeamsActor> ActorAsync(CancellationToken ct)
    {
        Guid? id = Guid.TryParse(User.FindFirst("ExternalId")?.Value, out var g) && g != Guid.Empty ? g : null;
        string? name = id is { } u ? await _users.GetFullNameAsync(u, ct) : null;
        if (string.IsNullOrWhiteSpace(name))
            name = User.FindFirst(ClaimTypes.Name)?.Value ?? User.Identity?.Name ?? "Alguém";
        return new TeamsActor(id, name, User.IsInRole("admin"));
    }
}
