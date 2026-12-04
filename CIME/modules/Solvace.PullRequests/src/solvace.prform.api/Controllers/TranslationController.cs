using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.prform.domain.Entities;
using solvace.prform.Translation;

namespace solvace.prform.Controllers;

/// <summary>
/// 0119: tradutor da barra do topo — texto → tradução, com a origem detectada. Não toca no banco nem em IA; resposta
/// repetida sai do cache.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class TranslationController(TranslationService translator) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(64 * 1024)]
    public async Task<IActionResult> Translate([FromBody] TranslateRequest request, CancellationToken ct)
    {
        try
        {
            return Ok(await translator.TranslateAsync(request, ct));
        }
        catch (DomainException e)
        {
            return BadRequest(new { message = e.Message });
        }
        catch (TranslationUnavailableException e)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = e.Message });
        }
    }
}
