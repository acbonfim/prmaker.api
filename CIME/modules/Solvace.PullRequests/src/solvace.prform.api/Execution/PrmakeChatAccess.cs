using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using solvace.executionplans.domain.Entities;

namespace solvace.prform.Execution;

/// <summary>
/// 0123: a conversa do Mako (<c>CaseChat/MAKO-…</c>) é só da dona (ou do token do Mako daquela conversa).
/// 0112: a conversa do Especialista do PRMake (<c>CaseChat/PRMAKE</c>) é dos administradores — ler e escrever. O token do
/// especialista dessa conversa passa (é emitido para a máquina do admin que pediu e carrega o papel dele).
/// </summary>
public sealed class PrmakeChatAccessFilter : IActionFilter
{
    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (!context.RouteData.Values.TryGetValue("card", out var value)) return;
        // 0123: a conversa do Mako é só da dona — nem admin lê a de outra pessoa. O token do Mako da conversa passa.
        if (MakoKey.TryParse(value?.ToString(), out var owner))
        {
            var user = context.HttpContext.User;
            var self = Guid.TryParse(user.FindFirst("ExternalId")?.Value, out var me) && me == owner;
            var token = CaseClaims.ChatOf(user) is { } chat && MakoKey.TryParse(chat, out var tokenOwner) && tokenOwner == owner;
            if (self || token) return;
            context.Result = new ObjectResult(new { code = "mako_owner_only", error = "Esta conversa do Mako é de outra pessoa." })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return;
        }
        // 0116: vale para as conversas a mais (PRMAKE~2) também.
        if (!PrmakeKey.Is(ChatKey.CaseOf(value?.ToString()))) return;
        if (DeskRoles.Of(context.HttpContext.User).Contains(DeskRoles.Admin)) return;
        context.Result = new ObjectResult(new { code = "prmake_admin_only", error = "A conversa do Especialista do PRMake é só dos administradores." })
        {
            StatusCode = StatusCodes.Status403Forbidden
        };
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
    }
}
