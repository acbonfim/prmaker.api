using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cime.BuildingBlocks.Security.AccessKeys;
using ModelContextProtocol.Server;
using solvace.prform.Execution;

namespace solvace.prform.Security;

/// <summary>
/// 0130: o que cada permissão da chave libera. Sem permissão (chave antiga) ou <c>full</c>: tudo o que o papel da pessoa
/// já permite. As outras só restringem:
/// <list type="bullet">
/// <item><c>skills</c>: tudo, menos gravar em administração/configurações (plugins, configurações, integrações pessoais,
/// governança — os eventos dos hooks da governança continuam liberados).</item>
/// <item><c>read</c>: só leitura — GET/HEAD e, no MCP, a lista de ferramentas e as marcadas como somente leitura.</item>
/// <item><c>base</c>: só a Base Solvace — GET da engenharia reversa/Knowledge e, no MCP, as ferramentas da Base.</item>
/// </list>
/// Várias permissões somam (vale se alguma liberar).
/// </summary>
public sealed partial class AccessKeyScopeMiddleware(RequestDelegate next)
{
    [GeneratedRegex(@"^/api/v[\d.]+/(PluginConfiguration|PluginSettings|UserIntegration|Governance(?!/hooks))(/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex AdminWrites();

    [GeneratedRegex(@"^/api/v[\d.]+/(ReverseEngineering|Knowledge|BaseSolvace)(/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex BaseReads();

    private static readonly Lazy<IReadOnlySet<string>> ReadOnlyTools = new(FindReadOnlyTools);

    public async Task InvokeAsync(HttpContext context)
    {
        var scopes = context.User.Identity?.IsAuthenticated == true ? AccessKeyClaims.ScopesOf(context.User) : [];
        if (scopes.Count == 0 || scopes.Contains(AccessKeyScopes.Full))
        {
            await next(context);
            return;
        }

        var path = context.Request.Path.Value ?? string.Empty;
        var method = context.Request.Method;
        string? tool = null;
        var isMcp = context.Request.Path.StartsWithSegments("/mcp");
        if (isMcp && HttpMethods.IsPost(method))
            (_, tool) = await McpCallAsync(context);

        if (scopes.Any(scope => Allows(scope, method, path, isMcp, tool)))
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "scope",
            message = "Esta chave não tem permissão para isso. Crie outra em Minhas chaves com a permissão necessária."
        });
    }

    /// <summary>Regra de cada permissão (pura). <paramref name="tool"/> = ferramenta do <c>tools/call</c> (null = outro método do MCP).</summary>
    public static bool Allows(string scope, string method, string path, bool isMcp, string? tool) => scope switch
    {
        AccessKeyScopes.Full => true,
        AccessKeyScopes.Skills => IsRead(method) || !AdminWrites().IsMatch(path),
        AccessKeyScopes.Read => isMcp ? tool is null || ReadOnlyTools.Value.Contains(tool) : IsRead(method),
        AccessKeyScopes.Base => isMcp ? tool is null || BaseAskClaims.Tools.Contains(tool) : IsRead(method) && BaseReads().IsMatch(path),
        _ => false
    };

    private static bool IsRead(string method) => HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

    /// <summary>Método e ferramenta do JSON-RPC do MCP (o corpo volta para o endpoint ler).</summary>
    private static async Task<(string? Method, string? Tool)> McpCallAsync(HttpContext context)
    {
        context.Request.EnableBuffering();
        try
        {
            using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var root = doc.RootElement;
            var rpcMethod = root.TryGetProperty("method", out var m) ? m.GetString() : null;
            string? tool = null;
            if (rpcMethod == "tools/call" && root.TryGetProperty("params", out var p) && p.TryGetProperty("name", out var n))
                tool = n.GetString() ?? string.Empty;
            return (rpcMethod, tool);
        }
        catch (JsonException)
        {
            return (null, null);
        }
        finally
        {
            context.Request.Body.Position = 0;
        }
    }

    /// <summary>Ferramentas marcadas <c>ReadOnly = true</c> em qualquer classe de ferramentas do MCP deste assembly.</summary>
    private static IReadOnlySet<string> FindReadOnlyTools() =>
        typeof(AccessKeyScopeMiddleware).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>())
            .Where(a => a is { ReadOnly: true } && !string.IsNullOrEmpty(a.Name))
            .Select(a => a!.Name!)
            .ToHashSet(StringComparer.Ordinal);
}
