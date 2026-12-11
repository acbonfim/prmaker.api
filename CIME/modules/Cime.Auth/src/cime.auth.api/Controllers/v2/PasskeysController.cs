using System.Security.Claims;
using cliqx.auth.api.Dtos;
using cliqx.auth.api.Services.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace cliqx.auth.api.Controllers.v2;

/// <summary>
/// Entrar com biometria (0125): passkeys (WebAuthn) — Touch ID, Face ID, digital, Windows Hello. Cadastro e gestão com o
/// Bearer da pessoa; login anônimo, com a mesma resposta do <c>v2/oauth/login</c>.
/// </summary>
[Route("api/v2/passkeys")]
[ApiController]
public class PasskeysController : ControllerBase
{
    // As credenciais do WebAuthn têm poucos KB; o limite corta corpo inflado antes de chegar à verificação.
    private const long MaxBody = 64 * 1024;

    private readonly PasskeyService _passkeys;

    public PasskeysController(PasskeyService passkeys)
    {
        _passkeys = passkeys;
    }

    [Authorize("Bearer")]
    [HttpPost("register/options")]
    public async Task<IActionResult> RegisterOptions()
    {
        var outcome = await _passkeys.StartRegistrationAsync(CurrentUserId());
        return outcome.Ok ? Ok(Success(ChallengeBody(outcome.Value!))) : Fail(outcome.StatusCode, outcome.Error!);
    }

    [Authorize("Bearer")]
    [HttpPost("register")]
    [RequestSizeLimit(MaxBody)]
    public async Task<IActionResult> Register(PasskeyRegisterDto dto)
    {
        var outcome = await _passkeys.FinishRegistrationAsync(CurrentUserId(), dto.ChallengeId,
            dto.Credential.ToString(Formatting.None), dto.Name);
        return outcome.Ok ? Ok(Success(outcome.Value!, "Biometria ativada")) : Fail(outcome.StatusCode, outcome.Error!);
    }

    [AllowAnonymous]
    [HttpPost("login/options")]
    public async Task<IActionResult> LoginOptions(PasskeyLoginOptionsDto? dto)
    {
        var outcome = await _passkeys.StartLoginAsync(dto?.CredentialId);
        return outcome.Ok ? Ok(Success(ChallengeBody(outcome.Value!))) : Fail(outcome.StatusCode, outcome.Error!);
    }

    [AllowAnonymous]
    [HttpPost("login")]
    [RequestSizeLimit(MaxBody)]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(cliqx.auth.api.Security.AuthRateLimits.Login)]
    public async Task<IActionResult> Login(PasskeyLoginDto dto)
    {
        var retorno = await _passkeys.FinishLoginAsync(dto.ChallengeId, dto.Credential.ToString(Formatting.None));
        return retorno.Success ? Ok(retorno) : StatusCode(retorno.StatusCode, retorno);
    }

    [Authorize("Bearer")]
    [HttpGet]
    public async Task<IActionResult> List() => Ok(Success(await _passkeys.ListAsync(CurrentUserId())));

    [Authorize("Bearer")]
    [HttpPut("{id}")]
    public async Task<IActionResult> Rename(string id, PasskeyRenameDto dto)
    {
        var outcome = await _passkeys.RenameAsync(CurrentUserId(), id, dto.Name);
        return outcome.Ok ? Ok(Success(outcome.Value!)) : Fail(outcome.StatusCode, outcome.Error!);
    }

    [Authorize("Bearer")]
    [HttpDelete("{id}")]
    public async Task<IActionResult> Remove(string id) =>
        await _passkeys.RemoveAsync(CurrentUserId(), id) ? NoContent() : Fail(StatusCodes.Status404NotFound, PasskeyService.UnknownPasskey);

    [Authorize("Bearer", Roles = "admin")]
    [HttpDelete("user/{externalId:guid}")]
    public async Task<IActionResult> RemoveAllOfUser(Guid externalId)
    {
        var removed = await _passkeys.RemoveAllAsync(externalId);
        return removed is null
            ? Fail(StatusCodes.Status404NotFound, "Usuario não encontrado")
            : Ok(Success(new { removed }, removed == 0 ? "O usuário não tinha biometria ativa" : "Biometria removida"));
    }

    private int CurrentUserId() => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // As opções vêm prontas em JSON (formato do WebAuthn); JObject mantém os nomes como estão.
    private static object ChallengeBody(PasskeyChallengeDto c) =>
        new { challengeId = c.ChallengeId, options = JObject.Parse(c.OptionsJson) };

    private static RetornoDto Success(object value, string message = "Ok") =>
        new() { Success = true, StatusCode = StatusCodes.Status200OK, Message = message, Object = value };

    private ObjectResult Fail(int status, string message) =>
        StatusCode(status, new RetornoDto { Success = false, StatusCode = status, Message = message });
}

public class PasskeyRegisterDto
{
    public Guid ChallengeId { get; set; }
    public JObject Credential { get; set; } = new();
    public string? Name { get; set; }
}

public class PasskeyLoginOptionsDto
{
    /// <summary>Passkey guardada no aparelho (base64url); vazio = o navegador oferece as que tiver.</summary>
    public string? CredentialId { get; set; }
}

public class PasskeyLoginDto
{
    public Guid ChallengeId { get; set; }
    public JObject Credential { get; set; } = new();
}

public class PasskeyRenameDto
{
    public string? Name { get; set; }
}
