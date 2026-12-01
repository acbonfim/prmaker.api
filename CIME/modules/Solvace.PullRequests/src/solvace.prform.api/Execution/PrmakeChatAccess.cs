using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using solvace.executionplans.domain.Entities;

namespace solvace.prform.Execution;

/// <summary>
/// 0112: a conversa do Especialista do PRMake (<c>CaseChat/PRMAKE</c>) é dos administradores — ler e escrever. O token do
/// especialista dessa conversa passa (é emitido para a máquina do admin que pediu e carrega o papel dele).
/// </summary>
public sealed class PrmakeChatAccessFilter : IActionFilter
{
    public void OnActionExecuting(ActionExecutingContext context)
    {
        // 0116: vale para as conversas a mais (PRMAKE~2) também.
        if (!context.RouteData.Values.TryGetValue("card", out var value) || !PrmakeKey.Is(ChatKey.CaseOf(value?.ToString()))) return;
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
