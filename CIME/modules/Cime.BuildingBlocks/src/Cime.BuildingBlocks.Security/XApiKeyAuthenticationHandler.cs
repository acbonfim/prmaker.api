using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Cime.BuildingBlocks.Security.AccessKeys;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Newtonsoft.Json;

namespace Cime.BuildingBlocks.Security
{
    public class XApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        private readonly SigningKeyRing _ring;
        // 0130: a auth fecha "usuário ativo" e "acesso a serviço" para quem não manda este cabeçalho.
        private readonly string? _internalKey;
        private readonly string? _issuer;
        private readonly string _urlAuth;
        private readonly string[] _servicesAllowed;
        private readonly bool _verifyOnlineUserServices;
        private readonly string _realTimeHubPath;
        private readonly TimeSpan _userActiveCacheTime;

        [Obsolete]
        public XApiKeyAuthenticationHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder,
            ISystemClock clock,
            IConfiguration configuration)
            : base(options, logger, encoder, clock)
        {
            var authSection = configuration.GetSection("Auth");
            _ring = SigningKeyRing.FromConfiguration(configuration);
            _internalKey = string.IsNullOrEmpty(authSection["Secret"]) ? null : InternalKey(authSection["Secret"]!);
            _issuer = configuration["OAuth:Issuer"];
            _urlAuth = authSection["UrlBase"]!;
            var servicesAllowed = authSection.GetSection("ServicesAllowed").Get<string[]>();
            _servicesAllowed = servicesAllowed ?? Array.Empty<string>();

            _verifyOnlineUserServices = Convert.ToBoolean(authSection["VerifyOnlineUserServices"]!);
            _userActiveCacheTime = TimeSpan.FromSeconds(int.TryParse(authSection["UserActiveCacheSeconds"], out var seconds) ? Math.Max(0, seconds) : 120);

            // Caminho do hub de tempo real: o SignalR autentica o esquema padrão no negotiate,
            // então este handler precisa ignorar o hub (a autorização do WS é feita pelo
            // RealTimeApiKeyMiddleware). Mantém consistência com o RealTime:HubPath do appsettings.
            _realTimeHubPath = configuration.GetSection("RealTime")["HubPath"] ?? "/ws";
        }

        private const string RejectionKey = "xapikey.rejection";

        /// <summary>
        /// A recusa é escrita aqui (no desafio da autorização), nunca durante a autenticação: escrever a resposta dentro do
        /// AuthenticateAsync deixava o RequestTimingMiddleware estourar ("response has already started") e o corpo do 401 chegava
        /// cortado (0131 — o Claude Code lê esse 401 para achar o login).
        /// </summary>
        protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            if (Response.HasStarted) return;
            var (status, error, message) = Context.Items.TryGetValue(RejectionKey, out var r) && r is ValueTuple<int, string, string> t
                ? t
                : (401, "missing", "Informe a chave de acesso (cabeçalho x-api-key).");
            Response.StatusCode = status;
            if (status == 401)
            {
                // 0131: no MCP o 401 diz onde está o servidor de autorização (o Claude Code abre o login no navegador).
                var metadata = Request.Path.StartsWithSegments("/mcp")
                    ? $", resource_metadata=\"{PublicBase()}/.well-known/oauth-protected-resource/mcp\""
                    : string.Empty;
                Response.Headers.WWWAuthenticate = error == "missing"
                    ? $"Bearer realm=\"PRMake\"{metadata}"
                    : $"Bearer error=\"invalid_token\", error_description=\"{error}\"{metadata}";
            }
            Response.ContentType = "application/json; charset=utf-8";
            await Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(new { error, message }));
        }


        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Path.ToString().Equals("/"))
                return AuthenticateResult.NoResult();

            if (Request.Path.ToString().StartsWith("/swagger"))
                return AuthenticateResult.NoResult();

            // Hub de tempo real (SignalR): autorização feita pelo RealTimeApiKeyMiddleware.
            if (Request.Path.StartsWithSegments(_realTimeHubPath))
                return AuthenticateResult.NoResult();

            if(Request.Method == "OPTIONS")
                return AuthenticateResult.NoResult();

            // Respeita [AllowAnonymous]: endpoints marcados como públicos não exigem x-api-key.
            // Sem isto, este handler grava 401 direto na Response e o [AllowAnonymous] do
            // controller não tem efeito (ex.: link público do handover).
            if (Context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() != null)
                return AuthenticateResult.NoResult();

            // 0131: o Claude Code manda o acesso do OAuth em "Authorization: Bearer" (só vale chave nova, com kid; o token da
            // web que o navegador também manda nesse cabeçalho é recusado adiante pelo tipo). x-api-key tem prioridade.
            string? apiKey = Request.Headers.TryGetValue("x-api-key", out var apiKeyValues) && !string.IsNullOrWhiteSpace(apiKeyValues)
                ? apiKeyValues.ToString().Trim()
                : BearerOf(Request);
            if (string.IsNullOrEmpty(apiKey))
                return await Reject(401, "missing", "Informe a chave de acesso (cabeçalho x-api-key).");

            // 0130: chave nova (kid no cabeçalho) = chaveiro + validade + registro; sem kid = chave antiga (Auth:Secret cru),
            // aceita até a data de corte e com o uso registrado.
            JwtSecurityToken raw;
            try
            {
                raw = new JwtSecurityTokenHandler().ReadJwtToken(apiKey);
            }
            catch (Exception)
            {
                return await Reject(401, "invalid", "Chave de acesso inválida.");
            }

            var kid = raw.Header.Kid;
            var legacy = string.IsNullOrEmpty(kid);
            if (legacy && !Request.Headers.ContainsKey("x-api-key"))
                return await Reject(401, "invalid", "Chave de acesso inválida.");
            var signingKey = legacy ? _ring.LegacyKey : _ring.Find(kid);
            if (signingKey is null)
                return await Reject(401, legacy ? "legacy_disabled" : "invalid",
                    legacy ? LegacyDisabledMessage : "Chave de acesso inválida.");

            var tokenHandler = new JwtSecurityTokenHandler();
            var tokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = signingKey,
                ValidateIssuer = false,
                ValidateAudience = false,
                ValidateLifetime = !legacy,
                ClockSkew = TimeSpan.FromSeconds(60),
                ValidateActor = true
            };

            try
            {
                var principal = tokenHandler.ValidateToken(apiKey, tokenValidationParameters, out _);
                var identity = new ClaimsIdentity(principal.Claims, Scheme.Name);

                var usernameClaim = principal.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Name);
                var userId = principal.Claims.FirstOrDefault(c => c.Type == ClaimTypes.NameIdentifier);
                var tokenType = principal.Claims.FirstOrDefault(c => c.Type == "tokenType");

                if (tokenType is null || tokenType.Value != AccessKeyClaims.TokenTypeValue)
                    return await Reject(401, "invalid", "Este tipo de chave não acessa a API.");

                var registry = Context.RequestServices.GetService<IAccessKeyRegistry>();
                var origin = AccessKeyOrigin.Of(Request);
                if (legacy)
                {
                    var rejected = await CheckLegacy(registry, apiKey, principal, origin);
                    if (rejected is not null) return rejected;
                }
                else
                {
                    var rejected = await CheckRegistered(registry, principal, origin);
                    if (rejected is not null) return rejected;
                }

                if (!_verifyOnlineUserServices)
                {
                    var services = principal.Claims.Where(x => x.Type == "Services");

                    if (!await IsUserInService(services))
                    {
                        return await Reject(403, "service", "Seu usuário não tem acesso ao PRMake.");
                    }
                }
                else
                {
                    if (!await HasAccessToServices(Convert.ToInt32(userId.Value)))
                    {
                        return await Reject(403, "service", "Seu usuário não tem acesso ao PRMake.");
                    }
                }

                if (usernameClaim != null)
                {
                    var username = usernameClaim.Value;

                    if (!await IsUserActive(username))
                    {
                        return await Reject(403, "inactive", "Seu usuário está desativado.");
                    }
                }

                var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);

                return AuthenticateResult.Success(ticket);
            }
            catch (SecurityTokenExpiredException)
            {
                return await Reject(401, "expired", "Esta chave de acesso venceu. Gere outra em Minhas chaves.");
            }
            catch (SecurityTokenException)
            {
                return await Reject(401, "invalid", "Chave de acesso inválida.");
            }
            catch (ArgumentException)
            {
                return await Reject(401, "invalid", "Chave de acesso inválida.");
            }


        }

        public const string LegacyDisabledMessage =
            "Esta chave foi desativada. Entre no PRMake e gere uma nova (Minhas chaves) ou atualize esta máquina.";

        /// <summary>Chave antiga: recusada depois da data de corte; antes, aceita e com o uso registrado.</summary>
        private async Task<AuthenticateResult?> CheckLegacy(IAccessKeyRegistry? registry, string apiKey, ClaimsPrincipal principal, string origin)
        {
            if (registry is null) return null;
            var until = await registry.LegacyKeysUntilAsync(Context.RequestAborted);
            if (until is { } cut && DateTimeOffset.UtcNow >= cut)
                return await Reject(401, "legacy_disabled", LegacyDisabledMessage);

            var kind = principal.HasClaim(c => c.Type == "executorId") ? "executor"
                : principal.HasClaim(c => c.Type == "caseRequest") ? "case"
                : principal.HasClaim(c => c.Type == "baseAskRequest") ? "base"
                : "api-key";
            var userName = principal.FindFirst(ClaimTypes.Name)?.Value;
            Guid? externalId = Guid.TryParse(principal.FindFirst("ExternalId")?.Value, out var ext) ? ext : null;
            await registry.RecordLegacyUseAsync(new LegacyKeyUse(AccessKeyTokens.Hash(apiKey), kind, origin, userName, externalId,
                AccessKeyOrigin.ClientIp(Context), Request.Headers.UserAgent.ToString()), Context.RequestAborted);
            return null;
        }

        /// <summary>Chave nova: tipo conhecido e, se for do registro, existente, não revogada e no prazo.</summary>
        private async Task<AuthenticateResult?> CheckRegistered(IAccessKeyRegistry? registry, ClaimsPrincipal principal, string origin)
        {
            var kind = AccessKeyClaims.KindOf(principal);
            if (kind is null || !AccessKeyKinds.All.Contains(kind))
                return await Reject(401, "invalid", "Chave de acesso inválida.");
            if (!AccessKeyKinds.Registered.Contains(kind)) return null;

            var id = AccessKeyClaims.IdOf(principal);
            if (id is null) return await Reject(401, "invalid", "Chave de acesso inválida.");
            if (registry is null) return await Reject(503, "unavailable", "Não consegui conferir a chave agora. Tente de novo em instantes.");

            AccessKeyState? state;
            try
            {
                state = await registry.FindAsync(id.Value, Context.RequestAborted);
            }
            catch (AccessKeyRegistryUnavailableException)
            {
                return await Reject(503, "unavailable", "Não consegui conferir a chave agora. Tente de novo em instantes.");
            }
            if (state is null) return await Reject(401, "revoked", "Esta chave não existe mais. Gere outra em Minhas chaves.");
            if (state.RevokedAt is not null) return await Reject(401, "revoked", "Esta chave foi revogada.");
            if (state.ExpiresAt <= DateTimeOffset.UtcNow) return await Reject(401, "expired", "Esta chave de acesso venceu. Gere outra em Minhas chaves.");

            await registry.TouchAsync(id.Value, origin, AccessKeyOrigin.ClientIp(Context), Context.RequestAborted);
            return null;
        }

        /// <summary>Recusa com JSON <c>{error, message}</c> (escrita no desafio) — o front e o executor leem o motivo.</summary>
        private Task<AuthenticateResult> Reject(int status, string error, string message)
        {
            Context.Items[RejectionKey] = (status, error, message);
            return Task.FromResult(AuthenticateResult.Fail(error));
        }

        /// <summary>Token do cabeçalho Authorization: Bearer (null sem ele).</summary>
        private static string? BearerOf(HttpRequest request)
        {
            var value = request.Headers.Authorization.ToString();
            return value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && value.Length > 7 ? value[7..].Trim() : null;
        }

        /// <summary>Endereço público da API (OAuth:Issuer, ou o host da requisição com https fora do localhost).</summary>
        private string PublicBase()
        {
            if (!string.IsNullOrWhiteSpace(_issuer)) return _issuer!.Trim().TrimEnd('/');
            var host = Request.Host.Value ?? "localhost";
            var scheme = host.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || host.StartsWith("127.0.0.1", StringComparison.Ordinal)
                ? Request.Scheme : "https";
            return $"{scheme}://{host}";
        }

        public const string InternalKeyHeader = "X-Internal-Key";

        /// <summary>Chave interna entre serviços — mesma derivação de <c>cime.auth.api/Security/SigningKeys.InternalKey</c>.</summary>
        public static string InternalKey(string secret) =>
            Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(Encoding.ASCII.GetBytes(secret),
                Encoding.UTF8.GetBytes("prmake:internal-key"))).ToLowerInvariant();

        private async Task<bool> IsUserInService(IEnumerable<Claim> services)
        {
            if (services.Count() == 0)
                return false;

            if (services.Any(x => _servicesAllowed.Contains(x.Value)))
                return true;

            return false;
        }

        // HttpClient único e reutilizável (evita exaustão de sockets / tempestade de
        // handshakes TLS que causava "Connection reset by peer" sob carga — ex.: tráfego
        // do WebSocket). NUNCA usar 'new HttpClient()' por requisição.
        private static readonly HttpClient _http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
                MaxConnectionsPerServer = 20,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                // Força HTTP/1.1 para evitar negociações ALPN/h2 que alguns hosts
                // compartilhados resetam durante o handshake.
                EnableMultipleHttp2Connections = false
            };

            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(15),
                DefaultRequestVersion = HttpVersion.Version11,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
            };

            return client;
        }

        // Retenta falhas transitórias (reset de conexão/timeout) com backoff curto.
        private static async Task<HttpResponseMessage> SendWithRetryAsync(Func<Task<HttpResponseMessage>> send, int maxAttempts = 3)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await send().ConfigureAwait(false);
                }
                catch (Exception) when (attempt < maxAttempts)
                {
                    await Task.Delay(150 * attempt).ConfigureAwait(false);
                }
            }
        }

        private async Task<bool> HasAccessToServices(int userId)
        {
            try
            {
                var urlBase = $"{_urlAuth}/Service/HasAccessToServices?userId={userId}";
                var payload = JsonConvert.SerializeObject(_servicesAllowed);

                using var response = await SendWithRetryAsync(() =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Post, urlBase)
                    {
                        Content = new StringContent(payload, Encoding.UTF8, "application/json")
                    };
                    if (_internalKey is not null) request.Headers.Add(InternalKeyHeader, _internalKey);
                    return _http.SendAsync(request);
                }).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                    throw new Exception($"Erro na requisição. Código de status: {response.StatusCode}");

                var responseContent = (await response.Content.ReadAsStringAsync().ConfigureAwait(false))
                    .AsTypedReturn<RetornoDto<object>>();

                return (bool)responseContent.Object;
            }
            catch (System.Exception e)
            {
                throw new Exception("Erro ao processar a requisição.", e);
            }
        }

        // 0070: "usuário ativo" em cache por instância — antes era uma chamada HTTP ao cime-auth em TODA requisição
        // (o cime-auth também dorme: somava ida e volta + cold start dele a cada rota). Ativo vale por
        // Auth:UserActiveCacheSeconds (padrão 120 s); inativo, por 15 s. Desativar um usuário passa a valer em até esse tempo.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool Active, DateTime Until)> _activeCache =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan InactiveCacheTime = TimeSpan.FromSeconds(15);

        private async Task<bool> IsUserActive(string username)
        {
            var now = DateTime.UtcNow;
            if (_userActiveCacheTime > TimeSpan.Zero && _activeCache.TryGetValue(username, out var cached) && cached.Until > now)
                return cached.Active;
            var active = await FetchUserActive(username);
            if (_userActiveCacheTime > TimeSpan.Zero)
            {
                if (_activeCache.Count > 5000) _activeCache.Clear();
                _activeCache[username] = (active, now + (active ? _userActiveCacheTime : InactiveCacheTime));
            }
            return active;
        }

        private async Task<bool> FetchUserActive(string username)
        {
            try
            {
                var urlBase = $"{_urlAuth}/user/is-user-active?username={Uri.EscapeDataString(username)}";

                using var response = await SendWithRetryAsync(() =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Get, urlBase);
                    if (_internalKey is not null) request.Headers.Add(InternalKeyHeader, _internalKey);
                    return _http.SendAsync(request);
                }).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                    throw new Exception($"Erro na requisição. Código de status: {response.StatusCode}");

                var responseContent = (await response.Content.ReadAsStringAsync().ConfigureAwait(false))
                    .AsTypedReturn<RetornoDto<object>>();

                return (bool)responseContent.Object;
            }
            catch (System.Exception e)
            {
                throw new Exception("Erro ao processar a requisição.", e);
            }
        }
    }


}
