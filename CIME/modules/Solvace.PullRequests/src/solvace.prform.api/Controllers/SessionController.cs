using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.prform.Session;

namespace solvace.prform.Controllers;

/// <summary>0125: configurações da sessão para o front (qualquer pessoa logada) — inatividade e oferta da biometria.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class SessionController(ISessionSettings settings) : ControllerBase
{
    [HttpGet("settings")]
    public async Task<ActionResult<SessionSettingsResponse>> Settings(CancellationToken ct) => Ok(await settings.GetAsync(ct));
}
