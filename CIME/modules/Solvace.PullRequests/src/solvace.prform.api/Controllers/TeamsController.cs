using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.prform.application.Teams;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Requests;
using solvace.prform.domain.Responses;

namespace solvace.prform.Controllers;

/// <summary>
/// Pedido de aprovação de PR no Teams (feature 0007), pelo Workflow que cada usuário configura em
/// "Minhas integrações". Sem configuração: 403 PERSONAL_INTEGRATION_REQUIRED (feature 0002).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class TeamsController : ControllerBase
{
    private readonly ITeamsApprovalService _teams;
    private readonly solvace.timeline.application.Contracts.IUserRepository _users;
    private readonly solvace.prform.Teams.TeamsGroupService _groups;

    public TeamsController(ITeamsApprovalService teams, solvace.timeline.application.Contracts.IUserRepository users,
        solvace.prform.Teams.TeamsGroupService groups)
    {
        _teams = teams;
        _users = users;
        _groups = groups;
    }

    /// <summary>Se o botão "Pedir aprovação" pode ser usado (plugin existe e o usuário configurou).</summary>
    [HttpGet("status")]
    public async Task<ActionResult<TeamsStatusResponse>> Status(CancellationToken cancellationToken)
    {
        var status = await _teams.GetStatusAsync(cancellationToken);
        // 0122: com grupo do Teams escolhido nas Configurações, o botão não depende do Workflow pessoal.
        var (groupId, groupName, available) = await _groups.ApprovalStatusAsync(cancellationToken);
        status.ApprovalGroupId = groupId;
        status.ApprovalGroupName = groupName;
        status.GroupsAvailable = available;
        return Ok(status);
    }

    [HttpPost("approval")]
    public async Task<ActionResult<TeamsApprovalResponse>> RequestApproval(TeamsApprovalRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var author = await ResolveAuthorNameAsync(cancellationToken);
            // 0122: grupo do Teams (o escolhido ou o das Configurações); sem grupo, o Workflow pessoal (0007).
            Guid? userId = Guid.TryParse(User.FindFirst("ExternalId")?.Value, out var id) && id != Guid.Empty ? id : null;
            if (await _groups.RequestApprovalAsync(request.CardNumber, request.PullRequestGithubId, request.GroupId,
                    new solvace.prform.Teams.TeamsActor(userId, author, User.IsInRole("admin")), cancellationToken) is { } sent)
                return Ok(new TeamsApprovalResponse { Sent = sent.Sent, GroupName = sent.GroupName });
            return Ok(await _teams.RequestApprovalAsync(request, author, cancellationToken));
        }
        catch (DomainException e)
        {
            return BadRequest(new { error = e.Message });
        }
    }

    /// <summary>Nome de quem pede: o nome completo do usuário da api-key (ou o login, na falta dele).</summary>
    private async Task<string> ResolveAuthorNameAsync(CancellationToken cancellationToken)
    {
        if (Guid.TryParse(User.FindFirst("ExternalId")?.Value, out var id) && id != Guid.Empty)
        {
            var name = await _users.GetFullNameAsync(id, cancellationToken);
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }
        return User.FindFirst(ClaimTypes.Name)?.Value ?? User.Identity?.Name ?? string.Empty;
    }
}
