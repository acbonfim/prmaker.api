using Cime.BuildingBlocks.RealTime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.prform.Mako;

namespace solvace.prform.Controllers;

/// <summary>
/// 0133: o vigia do Mako na máquina do relay (MonsterASP). Só o relay chama (cabeçalho <c>X-Relay-Key</c>, a mesma chave do
/// POST /publish): pega a configuração (repositórios e tokens de leitura) e, quando viu mudança no GitHub/DevOps, acorda a API
/// para varrer os monitores de cada pessoa. O Cloud Run só acorda quando há novidade (e num batimento a cada 30 min).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[AllowAnonymous]
public class MakoWatchController(MakoWatch watch) : ControllerBase
{
    [HttpGet("config")]
    public async Task<ActionResult<MakoWatchConfig>> Config(CancellationToken ct)
    {
        if (!watch.Authorized(Request.Headers[RelayRealTimeNotifier.RelayKeyHeader].ToString())) return Unauthorized();
        return Ok(await watch.ConfigAsync(ct));
    }

    [HttpPost("wake")]
    public async Task<ActionResult<MakoWatchWakeResult>> Wake([FromBody] MakoWatchWakeRequest? request, CancellationToken ct)
    {
        if (!watch.Authorized(Request.Headers[RelayRealTimeNotifier.RelayKeyHeader].ToString())) return Unauthorized();
        return Ok(await watch.WakeAsync(request ?? new MakoWatchWakeRequest(), ct));
    }
}
