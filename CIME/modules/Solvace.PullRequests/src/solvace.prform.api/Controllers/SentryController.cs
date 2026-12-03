using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.prform.domain.Entities;
using solvace.prform.Sentry;

namespace solvace.prform.Controllers;

/// <summary>
/// 0118: Sentry para os scripts das skills e testes (o Claude usa o MCP <c>prmake_sentry_*</c>) — o mesmo serviço, com o token
/// pessoal de quem chama. Só leitura; resposta em markdown. Sem o token: 403 PERSONAL_INTEGRATION_REQUIRED (filtro global).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class SentryController(SentryService sentry) : ControllerBase
{
    /// <summary>Integração pronta? Organização, projetos visíveis e o mapa de ambientes.</summary>
    [HttpGet("status")]
    public Task<IActionResult> Status(CancellationToken ct) => Text(() => sentry.StatusAsync(ct));

    [HttpGet("issues")]
    public Task<IActionResult> Issues([FromQuery] string? module, [FromQuery] string? project, [FromQuery] string? environment,
        [FromQuery] string? query, [FromQuery] string? from, [FromQuery] string? to, [FromQuery] string? sort, [FromQuery] int? limit,
        CancellationToken ct) =>
        Text(() => sentry.IssuesAsync(new SentryIssueQuery(module, project, environment, query, Date(from), Date(to), sort, limit), ct));

    [HttpGet("issues/{issue}")]
    public Task<IActionResult> Issue(string issue, [FromQuery] string? environment, [FromQuery] string? eventId, [FromQuery] int? breadcrumbs,
        CancellationToken ct) =>
        Text(() => sentry.IssueAsync(issue, environment, ct, eventId, breadcrumbs));

    [HttpGet("issues/{issue}/events")]
    public Task<IActionResult> Events(string issue, [FromQuery] string? query, [FromQuery] string? environment, [FromQuery] string? from,
        [FromQuery] string? to, [FromQuery] int? limit, CancellationToken ct) =>
        Text(() => sentry.EventsAsync(issue, query, environment, Date(from), Date(to), limit, ct));

    private async Task<IActionResult> Text(Func<Task<string>> body)
    {
        try
        {
            return Content(await body(), "text/markdown; charset=utf-8");
        }
        catch (SentryNotFoundException e)
        {
            return NotFound(new { message = e.Message });
        }
        catch (DomainException e)
        {
            return BadRequest(new { message = e.Message });
        }
    }

    private static DateTimeOffset? Date(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null
        : DateTimeOffset.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d
        : throw new DomainException("Data inválida: use ISO (ex.: 2026-12-03T14:00:00Z).");
}
