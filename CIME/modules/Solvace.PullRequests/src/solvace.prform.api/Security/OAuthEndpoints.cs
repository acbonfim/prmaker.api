using System.Text.Json;
using Cime.BuildingBlocks.Security.AccessKeys;
using Microsoft.AspNetCore.Mvc;

namespace solvace.prform.Security;

/// <summary>
/// 0131: rotas do OAuth do MCP (fora do <c>/api</c>, anônimas — o que protege é o PKCE, o retorno só em localhost e o
/// consentimento logado) + as duas da tela de consentimento (logadas, só com a chave da sessão do navegador).
/// </summary>
public static class OAuthEndpoints
{
    public static string Issuer(HttpRequest request, IConfiguration configuration)
    {
        var configured = configuration["OAuth:Issuer"];
        if (!string.IsNullOrWhiteSpace(configured)) return configured.Trim().TrimEnd('/');
        var host = request.Host.Value ?? "localhost";
        var scheme = host.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || host.StartsWith("127.0.0.1", StringComparison.Ordinal)
            ? request.Scheme : "https";
        return $"{scheme}://{host}";
    }

    private static string FrontUrl(IConfiguration configuration) =>
        (configuration["OAuth:FrontUrl"] is { Length: > 0 } f ? f : configuration["GitHub:OAuth:FrontUrl"] ?? "https://app.softhouse.app.br")
            .Trim().TrimEnd('/');

    public static void MapOAuth(this WebApplication app)
    {
        object ProtectedResource(HttpRequest r, IConfiguration c)
        {
            var issuer = Issuer(r, c);
            return new
            {
                resource = issuer + "/mcp",
                authorization_servers = new[] { issuer },
                bearer_methods_supported = new[] { "header" },
                scopes_supported = AccessKeyScopes.All,
                resource_name = "PRMake"
            };
        }

        app.MapGet("/.well-known/oauth-protected-resource", (HttpRequest r, IConfiguration c) => Results.Json(ProtectedResource(r, c))).AllowAnonymous();
        app.MapGet("/.well-known/oauth-protected-resource/mcp", (HttpRequest r, IConfiguration c) => Results.Json(ProtectedResource(r, c))).AllowAnonymous();

        app.MapGet("/.well-known/oauth-authorization-server", (HttpRequest r, IConfiguration c) =>
        {
            var issuer = Issuer(r, c);
            return Results.Json(new
            {
                issuer,
                authorization_endpoint = issuer + "/oauth/authorize",
                token_endpoint = issuer + "/oauth/token",
                registration_endpoint = issuer + "/oauth/register",
                revocation_endpoint = issuer + "/oauth/revoke",
                response_types_supported = new[] { "code" },
                grant_types_supported = new[] { "authorization_code", "refresh_token" },
                code_challenge_methods_supported = new[] { "S256" },
                token_endpoint_auth_methods_supported = new[] { "none" },
                revocation_endpoint_auth_methods_supported = new[] { "none" },
                scopes_supported = AccessKeyScopes.All
            });
        }).AllowAnonymous();

        app.MapGet("/oauth/authorize", (HttpRequest r, IConfiguration c, ClaudeOAuth oauth) =>
        {
            var q = r.Query;
            string? clientId = q["client_id"], redirect = q["redirect_uri"], state = q["state"];
            var name = oauth.ClientName(clientId, redirect);
            // Cliente ou retorno inválido: nunca redireciona (senão viraria redirecionador aberto).
            if (name is null)
                return Results.Text("Pedido de acesso inválido: cliente ou endereço de retorno não reconhecido.", "text/plain; charset=utf-8", statusCode: 400);
            if (q["response_type"] != "code")
                return Results.Redirect(ClaudeOAuth.Redirect(redirect!, ("error", "unsupported_response_type"), ("state", state)));
            if (q["code_challenge_method"] != "S256" || string.IsNullOrWhiteSpace(q["code_challenge"]))
                return Results.Redirect(ClaudeOAuth.Redirect(redirect!, ("error", "invalid_request"),
                    ("error_description", "PKCE (S256) obrigatório"), ("state", state)));
            var req = oauth.CreateRequest(clientId!, name, redirect!, q["code_challenge"]!, state, ((string?)q["scope"])?.Split(' '));
            return Results.Redirect($"{FrontUrl(c)}/oauth/consent?req={Uri.EscapeDataString(req)}");
        }).AllowAnonymous();

        app.MapPost("/oauth/token", async (HttpRequest r, ClaudeOAuth oauth, CancellationToken ct) =>
        {
            var form = await ReadParamsAsync(r, ct);
            try
            {
                var grant = form.GetValueOrDefault("grant_type");
                var result = grant switch
                {
                    "authorization_code" => await oauth.ExchangeCodeAsync(form.GetValueOrDefault("code"), form.GetValueOrDefault("client_id"),
                        form.GetValueOrDefault("redirect_uri"), form.GetValueOrDefault("code_verifier"), r.Headers.UserAgent.ToString(), ct),
                    "refresh_token" => await oauth.RefreshAsync(form.GetValueOrDefault("refresh_token"), form.GetValueOrDefault("client_id"), ct),
                    _ => throw new ClaudeOAuth.OAuthError("unsupported_grant_type", "Tipo de concessão não suportado.")
                };
                r.HttpContext.Response.Headers.CacheControl = "no-store";
                return Results.Json(new
                {
                    access_token = result.AccessToken,
                    token_type = "Bearer",
                    expires_in = result.ExpiresIn,
                    refresh_token = result.RefreshToken,
                    scope = result.Scope
                });
            }
            catch (ClaudeOAuth.OAuthError e)
            {
                return Results.Json(new { error = e.Error, error_description = e.Message }, statusCode: 400);
            }
        }).AllowAnonymous().DisableAntiforgery();

        app.MapPost("/oauth/register", async (HttpRequest r, ClaudeOAuth oauth, CancellationToken ct) =>
        {
            try
            {
                using var doc = await JsonDocument.ParseAsync(r.Body, cancellationToken: ct);
                var root = doc.RootElement;
                var name = root.TryGetProperty("client_name", out var n) ? n.GetString() : null;
                var uris = root.TryGetProperty("redirect_uris", out var u) && u.ValueKind == JsonValueKind.Array
                    ? u.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
                var clientId = oauth.Register(name, uris);
                return Results.Json(new
                {
                    client_id = clientId,
                    client_name = name ?? ClaudeOAuth.ClaudeClientName,
                    redirect_uris = uris,
                    token_endpoint_auth_method = "none",
                    grant_types = new[] { "authorization_code", "refresh_token" },
                    response_types = new[] { "code" }
                }, statusCode: 201);
            }
            catch (ClaudeOAuth.OAuthError e)
            {
                return Results.Json(new { error = e.Error, error_description = e.Message }, statusCode: 400);
            }
            catch (JsonException)
            {
                return Results.Json(new { error = "invalid_client_metadata", error_description = "JSON inválido." }, statusCode: 400);
            }
        }).AllowAnonymous().DisableAntiforgery();

        app.MapPost("/oauth/revoke", async (HttpRequest r, ClaudeOAuth oauth, CancellationToken ct) =>
        {
            var form = await ReadParamsAsync(r, ct);
            await oauth.RevokeAsync(form.GetValueOrDefault("token"), ct);
            return Results.Ok();
        }).AllowAnonymous().DisableAntiforgery();

        // Tela de consentimento (logada): só a chave da sessão do navegador decide — chave de script/execução não autoriza ninguém.
        app.MapGet("/api/v1/OAuth/consent", (HttpContext http, [FromQuery] string? req, ClaudeOAuth oauth) =>
        {
            if (!FromBrowserSession(http)) return Forbidden();
            try
            {
                var view = oauth.View(req);
                return Results.Json(new { clientName = view.ClientName, redirectHost = view.RedirectHost, scopes = view.Scopes, expiresAt = view.ExpiresAt });
            }
            catch (ClaudeOAuth.OAuthError e)
            {
                return Results.Json(new { error = e.Error, message = e.Message }, statusCode: 400);
            }
        }).RequireAuthorization();

        app.MapPost("/api/v1/OAuth/consent", (HttpContext http, [FromBody] ConsentRequest body, ClaudeOAuth oauth) =>
        {
            if (!FromBrowserSession(http)) return Forbidden();
            try
            {
                return Results.Json(new { redirectUrl = oauth.Decide(body.Req, body.Approve, body.Scopes, http.User) });
            }
            catch (ClaudeOAuth.OAuthError e)
            {
                return Results.Json(new { error = e.Error, message = e.Message }, statusCode: 400);
            }
        }).RequireAuthorization();
    }

    public sealed record ConsentRequest(string? Req, bool Approve, List<string>? Scopes);

    /// <summary>Chave da sessão da web (ou a antiga do navegador, até todo mundo entrar de novo).</summary>
    public static bool FromBrowserSession(HttpContext http) =>
        AccessKeyClaims.KindOf(http.User) is null or AccessKeyKinds.Session
        && !http.User.HasClaim(c => c.Type is "executorId" or "caseRequest" or "baseAskRequest");

    private static IResult Forbidden() => Results.Json(new
    {
        error = "session_required",
        message = "Autorize pelo PRMake no navegador (entre com seu usuário)."
    }, statusCode: 403);

    /// <summary>Parâmetros do formulário (o padrão do OAuth) ou de JSON, para clientes que mandam assim.</summary>
    private static async Task<Dictionary<string, string?>> ReadParamsAsync(HttpRequest r, CancellationToken ct)
    {
        if (r.HasFormContentType)
        {
            var form = await r.ReadFormAsync(ct);
            return form.ToDictionary(k => k.Key, v => (string?)v.Value.ToString());
        }
        try
        {
            using var doc = await JsonDocument.ParseAsync(r.Body, cancellationToken: ct);
            return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name,
                p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.ToString());
        }
        catch (JsonException)
        {
            return new();
        }
    }
}
