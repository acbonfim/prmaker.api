using Microsoft.AspNetCore.Mvc;
using solvace.ai.application.Contract;
using solvace.ai.application.Services;

namespace solvace.prform.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
public class AIController : ControllerBase
{
    private readonly IAIService _aiService;

    public AIController(IAIService aiService)
    {
        _aiService = aiService;
    }

    [HttpPost("generate")]
    [Consumes("application/json", "text/plain")]
    public async Task<IActionResult> Generate([FromBody] string prompt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return BadRequest(new { error = "Prompt não pode ser vazio" });
        }

        solvace.ai.domain.Responses.AIGenerateResponse? result;
        try
        {
            result = await _aiService.GenerateContentAsync(prompt, cancellationToken);
        }
        catch (InvalidOperationException e)
        {
            // 0078: IA não configurada ("Plugin 'AI Configurations' não encontrado") — mensagem para a tela, não 500.
            return BadRequest(new { error = e.Message });
        }

        if (result == null)
        {
            return StatusCode(500, new { error = "Erro desconhecido ao gerar conteúdo" });
        }

        if (!string.IsNullOrEmpty(result.Error))
        {
            // 0111: executor indisponível / sem resposta a tempo — 409 com o código para a tela oferecer ligar o executor ou
            // configurar uma chave (e repetir a ação depois).
            if (!string.IsNullOrEmpty(result.ErrorCode))
                return Conflict(new { error = result.Error, code = result.ErrorCode, provider = result.Provider });
            return StatusCode(500, new { error = result.Error, provider = result.Provider });
        }

        return Ok(result);
    }

    /// <summary>
    /// 0111: para onde vão as ações de IA da tela desta pessoa — modo (auto | provider | executor), caminho escolhido, se há
    /// chave do provedor e o executor (máquina pronta ou o porquê). Sem segredo.
    /// </summary>
    [HttpGet("runner")]
    public async Task<IActionResult> Runner([FromServices] AIRunnerResolver runner, [FromServices] IAIExecutorRunner executor,
        CancellationToken cancellationToken)
    {
        var d = await runner.ResolveAsync(cancellationToken);
        // Com chave no modo automático a decisão não olha o executor; a tela mostra mesmo assim (pode trocar).
        if (d.Executor is null && Guid.TryParse(User.FindFirst("ExternalId")?.Value, out var userId) && userId != Guid.Empty)
            d = d with { Executor = await executor.GetStatusAsync(userId, cancellationToken) };
        return Ok(new
        {
            mode = d.Mode,
            route = d.IsExecutor ? AIRunner.Executor : AIRunner.Provider,
            provider = d.Provider,
            hasProviderKey = d.HasProviderKey,
            hasExecutor = d.Executor?.HasExecutor ?? false,
            executorOnline = d.Executor?.Online ?? false,
            executorName = d.Executor?.WorkerName,
            executorReason = d.Executor is { Online: false } e ? e.Reason : null
        });
    }
}

