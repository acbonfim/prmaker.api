using System.Text.Json;

namespace solvace.prform.Security;

/// <summary>Método e ferramenta do JSON-RPC de um POST /mcp, lidos uma vez por requisição (o corpo volta para o endpoint ler).</summary>
public static class McpRequestInfo
{
    private const string ItemKey = "prmake.mcp.call";

    public static async Task<(string? Method, string? Tool)> ReadAsync(HttpContext context)
    {
        if (context.Items.TryGetValue(ItemKey, out var cached) && cached is ValueTuple<string?, string?> hit) return hit;
        var result = await ParseAsync(context);
        context.Items[ItemKey] = result;
        return result;
    }

    private static async Task<(string? Method, string? Tool)> ParseAsync(HttpContext context)
    {
        context.Request.EnableBuffering();
        try
        {
            using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, null);
            var rpcMethod = root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
            string? tool = null;
            if (rpcMethod == "tools/call" && root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object
                && p.TryGetProperty("name", out var n))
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
}
