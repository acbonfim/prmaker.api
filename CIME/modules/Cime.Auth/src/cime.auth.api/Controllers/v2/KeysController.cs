using System.Security.Claims;
using cliqx.auth.api.Models.Identity;
using cliqx.auth.api.Services.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using ProAuth.Services.Application;

namespace cliqx.auth.api.Controllers.v2;

public sealed record CreateKeyDto(string? Name, List<string>? Scopes, int? Days);
public sealed record RevokeKeyDto(string? Reason);
public sealed record RevokeOthersDto(Guid? KeepId);
public sealed record SessionRevokeDto(string? ApiKey);

/// <summary>
/// 0130: Minhas chaves — listar, criar (com permissões e validade), revogar; admin vê todas, o uso das antigas e as
/// configurações de segurança. Login da web (Bearer).
/// </summary>
[ApiController]
[Route("api/v2/keys")]
public class KeysController(AccessKeyService keys, UserManager<User> users) : ControllerBase
{
    private bool IsAdmin => User.IsInRole("admin");
    private string ActorName => User.FindFirst(ClaimTypes.Name)?.Value ?? "";

    private async Task<User?> CurrentAsync()
    {
        var id = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return id is null ? null : await users.FindByIdAsync(id);
    }

    [HttpGet]
    public async Task<IActionResult> Mine()
    {
        var me = await CurrentAsync();
        if (me is null) return Unauthorized();
        return Ok(new { items = await keys.MineAsync(me.Id) });
    }

    [HttpGet("options")]
    public async Task<IActionResult> Options()
    {
        var s = await keys.SettingsAsync();
        var days = AccessKeyRules.DayOptions.Where(d => d <= s.PersonalKeyMaxDays).ToList();
        if (!days.Contains(s.PersonalKeyMaxDays)) days.Add(s.PersonalKeyMaxDays);
        return Ok(new
        {
            scopes = AccessKeyRules.ScopeOptions,
            dayOptions = days.Distinct().OrderBy(d => d),
            defaultDays = Math.Min(s.PersonalKeyDefaultDays, s.PersonalKeyMaxDays),
            maxDays = s.PersonalKeyMaxDays
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateKeyDto dto)
    {
        var me = await CurrentAsync();
        if (me is null || !me.Active) return Unauthorized();
        try
        {
            var (key, token) = await keys.CreatePersonalAsync(me, dto.Name, dto.Scopes, dto.Days, UserService.ClientIp(HttpContext));
            return Ok(new { key, token });
        }
        catch (ArgumentException e)
        {
            return BadRequest(new { message = e.Message });
        }
    }

    [HttpPost("{id:guid}/revoke")]
    public async Task<IActionResult> Revoke(Guid id, RevokeKeyDto? dto)
    {
        var me = await CurrentAsync();
        if (me is null) return Unauthorized();
        var key = await keys.RevokeAsync(id, me.Id, ActorName, IsAdmin, dto?.Reason);
        return key is null ? NotFound(new { message = "Chave não encontrada." }) : Ok(key);
    }

    [HttpPost("revoke-others")]
    public async Task<IActionResult> RevokeOthers(RevokeOthersDto? dto)
    {
        var me = await CurrentAsync();
        if (me is null) return Unauthorized();
        return Ok(new { revoked = await keys.RevokeOthersAsync(me.Id, dto?.KeepId, ActorName) });
    }

    /// <summary>"Sair" — a própria chave da sessão é a prova (pode ser chamado com o login da web já vencido).</summary>
    [AllowAnonymous]
    [HttpPost("session/revoke")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(cliqx.auth.api.Security.AuthRateLimits.Login)]
    public async Task<IActionResult> RevokeSession(SessionRevokeDto dto)
    {
        await keys.RevokeSessionByTokenAsync(dto?.ApiKey);
        return NoContent();
    }

    [HttpGet("legacy/mine")]
    public async Task<IActionResult> LegacyMine()
    {
        var me = await CurrentAsync();
        if (me is null) return Unauthorized();
        return Ok(new { items = await keys.LegacyMineAsync(me.ExternalId) });
    }

    [HttpGet("all")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> All([FromQuery] string? search, [FromQuery] string? kind, [FromQuery] string? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var (items, total) = await keys.AllAsync(search, kind, status, page, pageSize);
        return Ok(new { items, total });
    }

    [HttpGet("legacy")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> Legacy([FromQuery] int days = 14) => Ok(new { items = await keys.LegacyAsync(days) });

    [HttpGet("settings")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> GetSettings() => Ok(AccessKeyRules.ToDto(await keys.SettingsAsync()));

    [HttpPut("settings")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> PutSettings(SecuritySettingsDto dto) => Ok(await keys.SaveSettingsAsync(dto, ActorName));
}
