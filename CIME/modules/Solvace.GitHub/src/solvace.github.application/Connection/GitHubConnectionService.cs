using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using solvace.github.domain.Options;
using solvace.github.domain.Responses;
using solvace.prform.application.Security;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;

namespace solvace.github.application.Connection;

/// <summary>
/// 0108: conectar o GitHub em três caminhos — (A) "Conectar com GitHub" pelo app OAuth (o client secret só no servidor; o
/// token expira e o servidor renova com o refresh token, uma renovação por vez por usuário), (B) o token do gh da máquina
/// entregue pelo executor direto à API e (C) token colado (como sempre). Todos gravam o token no campo <c>Token</c> da
/// integração pessoal — quem usa o token não muda — e as chaves internas dizem como ele foi obtido.
/// </summary>
public interface IGitHubConnectionService
{
    Task<GitHubOAuthStatusResponse> GetOAuthStatusAsync(CancellationToken cancellationToken);
    Task<GitHubOAuthStartResponse> StartOAuthAsync(Guid user, string? returnPath, CancellationToken cancellationToken);
    /// <summary>Callback anônimo: confere a assinatura do <c>state</c> e devolve a URL do front (com o código) para onde redirecionar.</summary>
    string CallbackRedirect(string? code, string? state, string? error);
    Task<GitHubConnectionResponse> CompleteOAuthAsync(Guid user, string code, string state, CancellationToken cancellationToken);
    /// <summary>Caminho B (e qualquer token entregue pelo servidor): valida no GitHub e grava com o método informado.</summary>
    Task<GitHubConnectionResponse> ConnectWithTokenAsync(Guid user, string token, string method, CancellationToken cancellationToken);
    /// <summary>Confere o token atual (login e acesso à organização) e registra o resultado — também para quem colou o token.</summary>
    Task<GitHubConnectionResponse> CheckAsync(Guid user, CancellationToken cancellationToken);
    Task DisconnectAsync(Guid user, CancellationToken cancellationToken);
    /// <summary>Token a usar agora: renova antes de vencer (OAuth). <c>Renewable</c> = dá para pedir outro num 401.</summary>
    Task<(string Token, bool Renewable)> ResolveTokenAsync(Guid user, string currentToken, CancellationToken cancellationToken);
    /// <summary>O GitHub respondeu 401 com <paramref name="staleToken"/>: renova já (null = não deu).</summary>
    Task<string?> ForceRefreshAsync(Guid user, string staleToken, CancellationToken cancellationToken);
}

public class GitHubConnectionService(
    IGitHubConnectionStore store,
    IHttpClientFactory httpClientFactory,
    IOptions<GitHubOptions> options,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<GitHubConnectionService> logger) : IGitHubConnectionService
{
    /// <summary>Renova quando faltar menos que isto (o access token do app vale 8 h).</summary>
    public static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);
    private const string StateLabel = "github-oauth-state";
    private const string UserAgent = "SolvacePRForm";

    private GitHubOAuthOptions OAuth => options.Value.OAuth;
    private string WebBase => (string.IsNullOrWhiteSpace(OAuth.WebBaseUrl) ? "https://github.com" : OAuth.WebBaseUrl.Trim()).TrimEnd('/');

    /// <summary>Payload do <c>state</c>: usuário, validade (unix), nonce e o caminho de volta no front.</summary>
    public sealed record OAuthState(Guid U, long E, string N, string R);

    // ── Caminho A: OAuth ────────────────────────────────────────────────────────────────────────────────

    public async Task<GitHubOAuthStatusResponse> GetOAuthStatusAsync(CancellationToken cancellationToken)
    {
        var settings = await store.GetSettingsAsync(null, cancellationToken);
        var reason = DisabledReason(settings);
        return new GitHubOAuthStatusResponse
        {
            Enabled = reason is null,
            Reason = reason,
            Organization = settings?.Owner is { Length: > 0 } owner ? owner : null,
            ApprovalUrl = settings?.ClientId is { } id ? ApprovalUrl(id) : null
        };
    }

    private string? DisabledReason(GitHubSettings? settings)
    {
        if (settings is null) return "Plugin \"Github Configurations\" não encontrado.";
        if (!settings.Personal || !settings.TokenIsUserField) return "O GitHub não é integração pessoal (o token é do administrador).";
        if (settings.ClientId is null) return "Client ID do app OAuth não configurado (OAuthClientId no plugin do GitHub).";
        if (string.IsNullOrWhiteSpace(OAuth.ClientSecret)) return "Client secret do app OAuth não configurado no servidor (GitHub:OAuth:ClientSecret).";
        if (string.IsNullOrWhiteSpace(OAuth.CallbackUrl) || string.IsNullOrWhiteSpace(OAuth.FrontUrl)) return "Callback/front do OAuth não configurados (GitHub:OAuth:CallbackUrl e FrontUrl).";
        return null;
    }

    public async Task<GitHubOAuthStartResponse> StartOAuthAsync(Guid user, string? returnPath, CancellationToken cancellationToken)
    {
        var settings = await store.GetSettingsAsync(user, cancellationToken);
        if (DisabledReason(settings) is { } reason)
            throw new DomainException($"\"Conectar com GitHub\" indisponível: {reason}");
        var state = SignedTicket.Create(StateKey(), new OAuthState(user, time.GetUtcNow().Add(StateLifetime).ToUnixTimeSeconds(),
            SignedTicket.NewNonce(), SafeReturnPath(returnPath)));
        var url = $"{WebBase}/login/oauth/authorize?client_id={Uri.EscapeDataString(settings!.ClientId!)}" +
                  $"&redirect_uri={Uri.EscapeDataString(OAuth.CallbackUrl.Trim())}&scope={Uri.EscapeDataString(settings.Scopes)}" +
                  $"&state={Uri.EscapeDataString(state)}&allow_signup=false";
        return new GitHubOAuthStartResponse { Url = url };
    }

    /// <summary>Só caminho relativo do próprio front (sem esquema, host, "//" ou "\") — nada de redirecionamento aberto.</summary>
    public static string SafeReturnPath(string? path)
    {
        var p = (path ?? string.Empty).Trim();
        if (p.Length == 0 || p.Length > 512 || !p.StartsWith('/') || p.StartsWith("//") || p.Contains('\\') || p.Contains("://")
            || p.Any(char.IsControl))
            return "/";
        return p;
    }

    public string CallbackRedirect(string? code, string? state, string? error)
    {
        var front = OAuth.FrontUrl.Trim().TrimEnd('/');
        var payload = ReadState(state);
        var path = payload?.R ?? "/";
        var sep = path.Contains('?') ? '&' : '?';
        // O código vai para o front, que conclui com a api-key de quem está logado (CompleteOAuthAsync confere que é a mesma
        // pessoa do state): quem receber um link de autorização de outra pessoa não grava o próprio GitHub na conta dela.
        if (payload is null)
            return $"{front}{path}{sep}ghOauthError=state";
        if (!string.IsNullOrWhiteSpace(error) || string.IsNullOrWhiteSpace(code))
            return $"{front}{path}{sep}ghOauthError={Uri.EscapeDataString(string.IsNullOrWhiteSpace(error) ? "code" : error.Trim())}";
        return $"{front}{path}{sep}ghOauthCode={Uri.EscapeDataString(code.Trim())}&ghOauthState={Uri.EscapeDataString(state!)}";
    }

    private OAuthState? ReadState(string? state) =>
        SignedTicket.Read<OAuthState>(StateKey(), state) is { } s && s.E >= time.GetUtcNow().ToUnixTimeSeconds() ? s : null;

    public async Task<GitHubConnectionResponse> CompleteOAuthAsync(Guid user, string code, string state, CancellationToken cancellationToken)
    {
        var payload = ReadState(state) ?? throw new DomainException("O link de autorização do GitHub expirou ou é inválido — clique em \"Conectar com GitHub\" de novo.");
        if (payload.U != user)
            throw new DomainException("Esta autorização do GitHub foi iniciada por outra pessoa — clique em \"Conectar com GitHub\" na sua conta.");
        var settings = await store.GetSettingsAsync(user, cancellationToken);
        if (DisabledReason(settings) is { } reason)
            throw new DomainException($"\"Conectar com GitHub\" indisponível: {reason}");

        var grant = await TokenRequestAsync(settings!, new Dictionary<string, string>
        {
            ["client_id"] = settings!.ClientId!,
            ["client_secret"] = OAuth.ClientSecret,
            ["code"] = code,
            ["redirect_uri"] = OAuth.CallbackUrl.Trim()
        }, cancellationToken);
        if (grant.Error is not null || grant.AccessToken is null)
            throw new DomainException($"O GitHub não aceitou a autorização ({grant.Error ?? "sem token"}) — tente de novo.");

        var login = await GetLoginAsync(settings.ApiBase, grant.AccessToken, cancellationToken)
                    ?? throw new DomainException("O GitHub não reconheceu o token recebido — tente de novo.");
        var now = time.GetUtcNow();
        var connection = new GitHubConnectionState
        {
            Token = grant.AccessToken,
            Method = GitHubMethods.OAuth,
            Account = login,
            ExpiresAt = grant.ExpiresIn is > 0 ? now.AddSeconds(grant.ExpiresIn.Value) : null,
            RefreshToken = grant.RefreshToken,
            RefreshExpiresAt = grant.RefreshExpiresIn is > 0 ? now.AddSeconds(grant.RefreshExpiresIn.Value) : null
        };
        await CheckAccessAsync(settings, connection, cancellationToken);
        await store.SaveAsync(user, connection, cancellationToken);
        return ToResponse(connection, settings);
    }

    // ── Caminho B (e C conferido) ───────────────────────────────────────────────────────────────────────

    public async Task<GitHubConnectionResponse> ConnectWithTokenAsync(Guid user, string token, string method, CancellationToken cancellationToken)
    {
        token = (token ?? string.Empty).Trim();
        if (token.Length is < 20 or > 400 || token.Any(char.IsWhiteSpace))
            throw new DomainException("Token do GitHub inválido.");
        if (method is not (GitHubMethods.Gh or GitHubMethods.Token))
            throw new DomainException("Método de conexão inválido.");
        var settings = await store.GetSettingsAsync(user, cancellationToken)
                       ?? throw new DomainException("Plugin \"Github Configurations\" não encontrado.");
        if (!settings.Personal || !settings.TokenIsUserField)
            throw new DomainException("O GitHub não é integração pessoal neste PRMake (o token é do administrador).");
        var login = await GetLoginAsync(settings.ApiBase, token, cancellationToken)
                    ?? throw new DomainException("O GitHub não aceitou este token (vencido ou revogado).");
        var connection = new GitHubConnectionState { Token = token, Method = method, Account = login };
        await CheckAccessAsync(settings, connection, cancellationToken);
        await store.SaveAsync(user, connection, cancellationToken);
        return ToResponse(connection, settings);
    }

    public async Task<GitHubConnectionResponse> CheckAsync(Guid user, CancellationToken cancellationToken)
    {
        var settings = await store.GetSettingsAsync(user, cancellationToken)
                       ?? throw new DomainException("Plugin \"Github Configurations\" não encontrado.");
        var connection = await store.ReadAsync(user, fresh: true, cancellationToken);
        if (string.IsNullOrEmpty(connection.Token))
            return ToResponse(connection, settings);
        var (token, _) = await ResolveTokenAsync(user, connection.Token, cancellationToken);
        if (token != connection.Token)
            connection = await store.ReadAsync(user, fresh: true, cancellationToken);
        var login = await GetLoginAsync(settings.ApiBase, connection.Token!, cancellationToken);
        if (login is null)
        {
            connection.Access = "none";
            connection.AccessMessage = "O GitHub não aceita mais o token salvo (vencido ou revogado) — conecte de novo.";
            connection.CheckedAt = time.GetUtcNow();
            if (connection.Recorded)
                await store.SaveAsync(user, connection, cancellationToken);
            var invalid = ToResponse(connection, settings);
            invalid.Connected = false;
            return invalid;
        }
        connection.Account = login;
        connection.Recorded = true; // token colado antes da 0108 passa a ter método "token" e login
        await CheckAccessAsync(settings, connection, cancellationToken);
        await store.SaveAsync(user, connection, cancellationToken);
        return ToResponse(connection, settings);
    }

    public async Task DisconnectAsync(Guid user, CancellationToken cancellationToken)
    {
        var connection = await store.ReadAsync(user, fresh: true, cancellationToken);
        var settings = await store.GetSettingsAsync(user, cancellationToken);
        // Só o OAuth é revogado no GitHub: o token do gh é o da máquina da pessoa (revogar deslogaria o gh dela) e o colado é dela.
        if (connection.Method == GitHubMethods.OAuth && settings?.ClientId is { } clientId && !string.IsNullOrWhiteSpace(OAuth.ClientSecret)
            && !string.IsNullOrEmpty(connection.Token))
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri(settings.ApiBase, $"applications/{Uri.EscapeDataString(clientId)}/grant"))
                {
                    Content = JsonContent(new Dictionary<string, string> { ["access_token"] = connection.Token })
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{clientId}:{OAuth.ClientSecret}")));
                Headers(request);
                using var response = await Http().SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
                    logger.LogWarning("GitHub: revogação da autorização do usuário {User} respondeu {Status}", user, (int)response.StatusCode);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                logger.LogWarning("GitHub: revogação da autorização do usuário {User} falhou: {Error}", user, e.Message);
            }
        }
        await store.ClearAsync(user, cancellationToken);
    }

    // ── Renovação ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Renovar já? Só token com validade que vence em menos de <see cref="RefreshMargin"/>.</summary>
    public static bool NeedsRefresh(DateTimeOffset? expiresAt, DateTimeOffset now) => expiresAt is { } e && e - now < RefreshMargin;

    public async Task<(string Token, bool Renewable)> ResolveTokenAsync(Guid user, string currentToken, CancellationToken cancellationToken)
    {
        var state = await store.ReadAsync(user, fresh: false, cancellationToken);
        if (state.Method != GitHubMethods.OAuth || state.RefreshToken is null)
            return (currentToken, false);
        if (!NeedsRefresh(state.ExpiresAt, time.GetUtcNow()) && state.Token == currentToken)
            return (currentToken, true);
        return (await RefreshLockedAsync(user, currentToken, force: false, cancellationToken) ?? currentToken, true);
    }

    public Task<string?> ForceRefreshAsync(Guid user, string staleToken, CancellationToken cancellationToken) =>
        RefreshLockedAsync(user, staleToken, force: true, cancellationToken);

    private Task<string?> RefreshLockedAsync(Guid user, string seenToken, bool force, CancellationToken cancellationToken) =>
        store.WithRefreshLockAsync<string?>(user, async () =>
        {
            // Relê do banco dentro do lock: outra instância (ou requisição) pode ter acabado de renovar.
            var latest = await store.ReadAsync(user, fresh: true, cancellationToken);
            var now = time.GetUtcNow();
            if (latest.Method != GitHubMethods.OAuth || latest.RefreshToken is null || string.IsNullOrEmpty(latest.Token))
                return latest.Token is { Length: > 0 } t && t != seenToken ? t : null;
            if (latest.Token != seenToken && !NeedsRefresh(latest.ExpiresAt, now))
                return latest.Token;
            if (!force && !NeedsRefresh(latest.ExpiresAt, now))
                return null;

            var settings = await store.GetSettingsAsync(user, cancellationToken);
            if (settings?.ClientId is null || string.IsNullOrWhiteSpace(OAuth.ClientSecret))
                return null; // servidor sem o secret agora: segue com o token atual até vencer
            TokenGrant grant;
            try
            {
                grant = await TokenRequestAsync(settings, new Dictionary<string, string>
                {
                    ["client_id"] = settings.ClientId,
                    ["client_secret"] = OAuth.ClientSecret,
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = latest.RefreshToken
                }, cancellationToken);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
            {
                logger.LogWarning("GitHub: renovação do token do usuário {User} falhou (transitório): {Error}", user, e.Message);
                return null;
            }

            if (grant.AccessToken is null)
            {
                if (!grant.Definitive)
                    return null;
                // Refresh vencido/revogado: a integração fica "reconecte" (sem token, a tela pede para conectar de novo).
                logger.LogWarning("GitHub: refresh token do usuário {User} recusado ({Error}) — integração marcada para reconectar", user, grant.Error);
                latest.Token = null;
                latest.RefreshToken = null;
                latest.ExpiresAt = null;
                latest.RefreshExpiresAt = null;
                latest.Status = "reconnect";
                await store.SaveAsync(user, latest, cancellationToken);
                throw new PersonalIntegrationRequiredException(new[] { GitHubPluginKeys.PluginName });
            }

            latest.Token = grant.AccessToken;
            latest.ExpiresAt = grant.ExpiresIn is > 0 ? now.AddSeconds(grant.ExpiresIn.Value) : null;
            if (grant.RefreshToken is not null)
            {
                latest.RefreshToken = grant.RefreshToken;
                latest.RefreshExpiresAt = grant.RefreshExpiresIn is > 0 ? now.AddSeconds(grant.RefreshExpiresIn.Value) : latest.RefreshExpiresAt;
            }
            latest.Status = "ok";
            await store.SaveAsync(user, latest, cancellationToken);
            return latest.Token;
        }, cancellationToken);

    // ── GitHub HTTP ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Resposta do <c>/login/oauth/access_token</c>. <c>Definitive</c> = erro do GitHub (não de rede).</summary>
    public sealed record TokenGrant(string? AccessToken, int? ExpiresIn, string? RefreshToken, int? RefreshExpiresIn, string? Error, bool Definitive);

    private async Task<TokenGrant> TokenRequestAsync(GitHubSettings settings, Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{WebBase}/login/oauth/access_token")
        {
            Content = new FormUrlEncodedContent(form)
        };
        Headers(request);
        using var response = await Http().SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if ((int)response.StatusCode >= 500)
            throw new HttpRequestException($"GitHub respondeu {(int)response.StatusCode}");
        try
        {
            return ParseGrant(body);
        }
        catch (JsonException)
        {
            // Página de erro em vez de JSON (proxy, GitHub fora): não é recusa do GitHub — não derruba a conexão.
            return new TokenGrant(null, null, null, null, $"resposta inesperada do GitHub ({(int)response.StatusCode})", false);
        }
    }

    public static TokenGrant ParseGrant(string body)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        var root = doc.RootElement;
        string? S(string k) => root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
        int? I(string k) => root.TryGetProperty(k, out var v) ? v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt32(out var n) => n,
            JsonValueKind.String when int.TryParse(v.GetString(), out var n) => n,
            _ => null
        } : null;
        if (S("error") is { } error)
            return new TokenGrant(null, null, null, null, error, true);
        return S("access_token") is { } token
            ? new TokenGrant(token, I("expires_in"), S("refresh_token"), I("refresh_token_expires_in"), null, true)
            : new TokenGrant(null, null, null, null, "sem access_token", true);
    }

    /// <summary>Login do dono do token (GET /user); null = o GitHub recusou o token.</summary>
    private async Task<string?> GetLoginAsync(Uri apiBase, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(apiBase, "user"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Headers(request);
        using var response = await Http().SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return null;
        if (!response.IsSuccessStatusCode)
            throw new DomainException($"O GitHub respondeu {(int)response.StatusCode} ao conferir o token — tente de novo.");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return doc.RootElement.TryGetProperty("login", out var l) ? l.GetString() : null;
    }

    /// <summary>
    /// O token alcança a organização configurada (Owner)? Repositório padrão configurado → GET /repos/{owner}/{repo}; senão
    /// GET /orgs/{owner}. O GitHub diz na mensagem quando a organização restringe apps OAuth ou exige SSO.
    /// </summary>
    private async Task CheckAccessAsync(GitHubSettings settings, GitHubConnectionState connection, CancellationToken cancellationToken)
    {
        connection.CheckedAt = time.GetUtcNow();
        connection.Organization = settings.Owner is { Length: > 0 } o ? o : null;
        if (connection.Organization is null)
        {
            (connection.Access, connection.AccessMessage) = ("unknown", null);
            return;
        }
        var path = settings.Repo is { Length: > 0 } repo && !repo.Contains('/')
            ? $"repos/{Uri.EscapeDataString(settings.Owner)}/{Uri.EscapeDataString(repo)}"
            : $"orgs/{Uri.EscapeDataString(settings.Owner)}";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(settings.ApiBase, path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.Token);
            Headers(request);
            using var response = await Http().SendAsync(request, cancellationToken);
            var body = response.IsSuccessStatusCode ? string.Empty : await response.Content.ReadAsStringAsync(cancellationToken);
            (connection.Access, connection.AccessMessage) = ClassifyAccess((int)response.StatusCode, body, settings.Owner, connection.Account, connection.Method);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            (connection.Access, connection.AccessMessage) = ("unknown", "Não foi possível conferir o acesso à organização agora.");
        }
    }

    /// <summary>Resposta do GitHub → acesso à organização (público para os testes).</summary>
    public static (string Access, string? Message) ClassifyAccess(int status, string body, string org, string? login, string method)
    {
        if (status is >= 200 and < 300)
            return ("ok", null);
        var text = body ?? string.Empty;
        if (text.Contains("OAuth App access restrictions", StringComparison.OrdinalIgnoreCase))
            return ("restricted", method == GitHubMethods.OAuth
                ? $"A organização {org} ainda não aprovou o app PRMake — peça a aprovação a um owner da organização ou use outro caminho (GitHub desta máquina ou token)."
                : $"A organização {org} restringe apps OAuth e não aprovou o app deste token — use outro caminho.");
        if (text.Contains("SAML", StringComparison.OrdinalIgnoreCase) || text.Contains("SSO", StringComparison.Ordinal))
            return ("sso", $"A organização {org} usa SSO: autorize o acesso (Configure SSO → Authorize em {org}) e confira de novo.");
        var who = string.IsNullOrEmpty(login) ? "Sua conta" : $"A conta @{login}";
        return ("none", $"{who} não enxerga os repositórios de {org} — confira se você é membro com acesso, ou peça ao administrador.");
    }

    private GitHubConnectionResponse ToResponse(GitHubConnectionState s, GitHubSettings? settings) => new()
    {
        Connected = !string.IsNullOrEmpty(s.Token),
        Method = s.Method,
        Login = s.Account,
        Organization = s.Organization ?? (settings?.Owner is { Length: > 0 } o ? o : null),
        Access = s.Access,
        AccessMessage = s.AccessMessage,
        ExpiresAt = s.ExpiresAt,
        ApprovalUrl = s.Method == GitHubMethods.OAuth && settings?.ClientId is { } id ? ApprovalUrl(id) : null
    };

    private string ApprovalUrl(string clientId) => $"{WebBase}/settings/connections/applications/{Uri.EscapeDataString(clientId)}";

    private byte[] StateKey() => SignedTicket.DeriveKey(configuration["Auth:Secret"], StateLabel);

    private HttpClient Http()
    {
        var http = httpClientFactory.CreateClient("github-connection");
        http.Timeout = TimeSpan.FromSeconds(20);
        return http;
    }

    private static void Headers(HttpRequestMessage request)
    {
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Accept.ParseAdd("application/json");
    }

    private static StringContent JsonContent(object value) =>
        new(JsonSerializer.Serialize(value), System.Text.Encoding.UTF8, "application/json");
}
