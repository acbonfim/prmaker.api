using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cime.BuildingBlocks.Security.AccessKeys;
using Microsoft.EntityFrameworkCore;
using solvace.prform.application.Security;
using solvace.prform.domain.Entities.Security;
using solvace.prform.Infra.Contexts;

namespace solvace.prform.Security;

/// <summary>
/// 0131: o PRMake como servidor de autorização (OAuth 2.1 + PKCE) do próprio MCP — o Claude Code entra pelo navegador e a
/// pessoa clica em <b>Permitir</b>; nenhuma chave fica em arquivo.
/// <list type="bullet">
/// <item>Pedido de autorização e código são bilhetes assinados (sem tabela): pedido vale 10 min, código 60 s.</item>
/// <item>A autorização é uma linha em <c>auth.AccessKeys</c> (tipo <c>claude</c>, <c>Id</c> = nonce do código: código
/// reusado bate na chave primária). O acesso é JWT do chaveiro (1 h, <c>jti</c> = a linha) conferido no registro como as
/// outras chaves — revogar a linha derruba acesso e renovação.</item>
/// <item>Renovação = <c>&lt;id&gt;.&lt;geração&gt;.&lt;hmac&gt;</c> (recalculável, nada guardado): cada uso troca a geração; a
/// anterior ainda vale 2 min (dois processos do Claude Code renovando juntos recebem a mesma nova); mais velha que isso =
/// reuso → a autorização inteira é revogada.</item>
/// </list>
/// </summary>
public sealed class ClaudeOAuth(AuthenticationContext db, AccessKeyTokens tokens, AccessKeyRegistry registry,
    IConfiguration configuration, TimeProvider time, ILogger<ClaudeOAuth> logger)
{
    public const string ClaudeClientId = "prmake-claude-code";
    public const string ClaudeClientName = "Claude Code";
    public static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan AccessLifetime = TimeSpan.FromHours(1);
    public static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(30);
    public static readonly TimeSpan RefreshGrace = TimeSpan.FromMinutes(2);
    public static readonly IReadOnlyList<string> DefaultScopes = [AccessKeyScopes.Skills];

    /// <summary>Pedido de autorização (vai para a tela de consentimento).</summary>
    public sealed record AuthorizeTicket(string C, string N, string R, string H, string? S, List<string> P, long E, string X);

    /// <summary>Código de autorização: cliente, retorno, desafio PKCE, permissões, claims da pessoa, validade, nonce (= id).</summary>
    public sealed record CodeTicket(string C, string R, string H, List<string> P, List<string[]> U, long E, Guid X);

    /// <summary>Cliente registrado dinamicamente (client_id assinado; sem tabela).</summary>
    public sealed record ClientTicket(string N, List<string> R);

    public sealed record ConsentView(string ClientName, string RedirectHost, IReadOnlyList<string> Scopes, DateTimeOffset ExpiresAt);

    public sealed record TokenResult(string AccessToken, int ExpiresIn, string RefreshToken, string Scope);

    public sealed class OAuthError(string error, string description) : Exception(description)
    {
        public string Error { get; } = error;
    }

    private string Secret => configuration["Auth:Secret"] ?? string.Empty;
    private byte[] Key(string label) => SignedTicket.DeriveKey(Secret, "oauth-" + label);

    // ── clientes ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Retorno permitido: só loopback por http (o Claude Code escuta numa porta local), com caminho, sem fragmento.</summary>
    public static bool IsLoopbackRedirect(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttp && string.IsNullOrEmpty(u.Fragment)
        && (u.Host == "localhost" || u.Host == "127.0.0.1" || u.Host == "[::1]") && u.Port > 0;

    /// <summary>Nome do cliente se o client_id e o retorno valem; null = recusado (não redireciona para lugar nenhum).</summary>
    public string? ClientName(string? clientId, string? redirectUri)
    {
        if (!IsLoopbackRedirect(redirectUri)) return null;
        if (clientId == ClaudeClientId) return ClaudeClientName;
        if (clientId is not null && clientId.StartsWith("dcr.", StringComparison.Ordinal)
            && SignedTicket.Read<ClientTicket>(Key("client"), clientId[4..]) is { } c
            && c.R.Contains(redirectUri!, StringComparer.Ordinal))
            return string.IsNullOrWhiteSpace(c.N) ? ClaudeClientName : c.N;
        return null;
    }

    /// <summary>Registro dinâmico (RFC 7591) só para retornos loopback.</summary>
    public string Register(string? clientName, IReadOnlyList<string>? redirectUris)
    {
        var uris = (redirectUris ?? []).Where(u => !string.IsNullOrWhiteSpace(u)).Distinct().Take(10).ToList();
        if (uris.Count == 0 || !uris.All(IsLoopbackRedirect))
            throw new OAuthError("invalid_redirect_uri", "Só retornos em localhost (http) são aceitos.");
        var name = string.IsNullOrWhiteSpace(clientName) ? ClaudeClientName : clientName.Trim()[..Math.Min(80, clientName.Trim().Length)];
        return "dcr." + SignedTicket.Create(Key("client"), new ClientTicket(name, uris));
    }

    // ── authorize → consentimento → código ───────────────────────────────────────────────────────

    public string CreateRequest(string clientId, string clientName, string redirectUri, string codeChallenge, string? state,
        IEnumerable<string>? scopes) =>
        SignedTicket.Create(Key("request"), new AuthorizeTicket(clientId, clientName, redirectUri, codeChallenge, state,
            SuggestedScopes(scopes).ToList(), time.GetUtcNow().Add(RequestLifetime).ToUnixTimeSeconds(), SignedTicket.NewNonce()));

    /// <summary>
    /// O que a tela já traz marcado. O Claude Code pede tudo o que o servidor anuncia ("full skills read base") — isso não é
    /// escolha de ninguém: pedido genérico (mais de uma permissão, ou "full") sugere só Skills e executor; a pessoa marca mais
    /// na tela se quiser. Pedido de uma permissão específica (read, base, skills) vem marcado como pedido.
    /// </summary>
    public static IReadOnlyList<string> SuggestedScopes(IEnumerable<string>? requested)
    {
        var list = (requested ?? []).SelectMany(s => (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(s => s.Trim().ToLowerInvariant()).Where(AccessKeyScopes.IsValid).Distinct().ToList();
        return list.Count == 1 && list[0] != AccessKeyScopes.Full ? list : DefaultScopes;
    }

    public AuthorizeTicket ReadRequest(string? req) =>
        SignedTicket.Read<AuthorizeTicket>(Key("request"), req) is { } t && t.E >= time.GetUtcNow().ToUnixTimeSeconds()
            ? t
            : throw new OAuthError("expired", "Este pedido de acesso expirou. Volte ao Claude Code (ou ao PRMake) e peça de novo.");

    public ConsentView View(string? req)
    {
        var t = ReadRequest(req);
        return new ConsentView(t.N, new Uri(t.R).Authority, t.P, DateTimeOffset.FromUnixTimeSeconds(t.E));
    }

    /// <summary>Permitir/Negar: devolve para onde o navegador vai (o retorno do Claude Code com o código ou o erro).</summary>
    public string Decide(string? req, bool approve, IEnumerable<string>? scopes, ClaimsPrincipal user)
    {
        var t = ReadRequest(req);
        if (!approve) return Redirect(t.R, ("error", "access_denied"), ("state", t.S));
        var chosen = NormalizeScopes(scopes is null || !scopes.Any() ? t.P : scopes);
        var claims = user.Claims.Where(c => !AccessKeyTokens.ControlClaims.Contains(c.Type) && !AccessKeyIssuer.OwnerSkip.Contains(c.Type))
            .Select(c => new[] { c.Type, c.Value }).ToList();
        var code = SignedTicket.Create(Key("code"), new CodeTicket(t.C, t.R, t.H, chosen.ToList(), claims,
            time.GetUtcNow().Add(CodeLifetime).ToUnixTimeSeconds(), Guid.NewGuid()));
        return Redirect(t.R, ("code", code), ("state", t.S));
    }

    // ── token ────────────────────────────────────────────────────────────────────────────────────

    public async Task<TokenResult> ExchangeCodeAsync(string? code, string? clientId, string? redirectUri, string? verifier,
        string? userAgent, CancellationToken ct)
    {
        var t = SignedTicket.Read<CodeTicket>(Key("code"), code)
            ?? throw new OAuthError("invalid_grant", "Código inválido.");
        if (t.E < time.GetUtcNow().ToUnixTimeSeconds()) throw new OAuthError("invalid_grant", "Código vencido.");
        if (!string.Equals(t.C, clientId, StringComparison.Ordinal)) throw new OAuthError("invalid_grant", "Código de outro cliente.");
        if (!string.Equals(t.R, redirectUri, StringComparison.Ordinal)) throw new OAuthError("invalid_grant", "Retorno diferente do pedido.");
        if (string.IsNullOrEmpty(verifier) || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(Challenge(verifier)), Encoding.ASCII.GetBytes(t.H)))
            throw new OAuthError("invalid_grant", "PKCE não confere.");

        var claims = t.U.Where(p => p.Length == 2).Select(p => new Claim(p[0], p[1])).ToList();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims));
        var now = time.GetUtcNow();
        var row = new AccessKeyRecord
        {
            Id = t.X,
            UserId = int.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : 0,
            UserExternalId = Guid.TryParse(principal.FindFirst("ExternalId")?.Value, out var ext) ? ext : Guid.Empty,
            UserName = principal.FindFirst(ClaimTypes.Name)?.Value ?? string.Empty,
            Kind = AccessKeyKinds.Claude,
            Name = ClaudeClientName,
            Scopes = string.Join(' ', t.P),
            CreatedAt = now,
            ExpiresAt = now.Add(RefreshLifetime),
            Machine = MachineOf(userAgent),
            ClientId = t.C.Length <= 1000 ? t.C : t.C[..1000],
            RefreshGeneration = 1,
            RefreshedAt = now,
            ClaimsJson = JsonSerializer.Serialize(t.U)
        };
        db.AccessKeys.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Mesmo código trocado duas vezes: a chave primária é o nonce do código.
            db.ChangeTracker.Clear();
            throw new OAuthError("invalid_grant", "Código já usado.");
        }
        return Issue(row, claims, now);
    }

    public async Task<TokenResult> RefreshAsync(string? refreshToken, string? clientId, CancellationToken ct)
    {
        var (id, generation) = ParseRefresh(refreshToken) ?? throw new OAuthError("invalid_grant", "Renovação inválida.");
        var row = await db.AccessKeys.FirstOrDefaultAsync(k => k.Id == id && k.Kind == AccessKeyKinds.Claude, ct)
            ?? throw new OAuthError("invalid_grant", "Autorização não encontrada.");
        var now = time.GetUtcNow();
        if (row.RevokedAt is not null || row.ExpiresAt <= now) throw new OAuthError("invalid_grant", "Autorização revogada ou vencida.");
        if (!string.Equals(row.ClientId, clientId, StringComparison.Ordinal)) throw new OAuthError("invalid_grant", "Renovação de outro cliente.");

        if (generation == row.RefreshGeneration)
        {
            row.RefreshGeneration++;
            row.RefreshedAt = now;
            row.ExpiresAt = now.Add(RefreshLifetime);
            await db.SaveChangesAsync(ct);
        }
        else if (!(generation == row.RefreshGeneration - 1 && row.RefreshedAt is { } at && now - at <= RefreshGrace))
        {
            // Renovação velha usada de novo: alguém copiou — derruba a autorização inteira.
            row.RevokedAt = now;
            row.RevokedBy = "PRMake";
            row.RevokeReason = "Renovação reutilizada (possível cópia) — autorize de novo";
            await db.SaveChangesAsync(ct);
            registry.Forget(row.Id);
            logger.LogWarning("Renovação reutilizada na autorização {KeyId} de {User}: revogada", row.Id, row.UserName);
            throw new OAuthError("invalid_grant", "Renovação reutilizada.");
        }
        var claims = (JsonSerializer.Deserialize<List<string[]>>(row.ClaimsJson ?? "[]") ?? [])
            .Where(p => p.Length == 2).Select(p => new Claim(p[0], p[1])).ToList();
        return Issue(row, claims, now);
    }

    /// <summary>RFC 7009: renovação ou acesso — revoga a autorização; token desconhecido também responde ok.</summary>
    public async Task RevokeAsync(string? token, CancellationToken ct)
    {
        Guid? id = ParseRefresh(token)?.Id;
        if (id is null && token is not null)
        {
            try { id = Guid.TryParse(new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(token).Id, out var j) ? j : null; }
            catch (Exception) { id = null; }
        }
        if (id is not { } keyId) return;
        var now = time.GetUtcNow();
        await db.AccessKeys.Where(k => k.Id == keyId && k.Kind == AccessKeyKinds.Claude && k.RevokedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(k => k.RevokedAt, now).SetProperty(k => k.RevokedBy, "Claude Code")
                .SetProperty(k => k.RevokeReason, "Desconectado no Claude Code"), ct);
        registry.Forget(keyId);
    }

    private TokenResult Issue(AccessKeyRecord row, IReadOnlyList<Claim> claims, DateTimeOffset now)
    {
        var scopes = row.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var access = tokens.Create(claims, AccessKeyKinds.Claude, row.Id, now.Add(AccessLifetime), scopes);
        return new TokenResult(access, (int)AccessLifetime.TotalSeconds, Refresh(row.Id, row.RefreshGeneration), string.Join(' ', scopes));
    }

    // ── auxiliares ───────────────────────────────────────────────────────────────────────────────

    public string Refresh(Guid id, int generation)
    {
        var body = $"{id:N}.{generation}";
        return body + "." + B64(HMACSHA256.HashData(Key("refresh"), Encoding.ASCII.GetBytes(body)));
    }

    public (Guid Id, int Generation)? ParseRefresh(string? token)
    {
        var parts = token?.Split('.');
        if (parts is not { Length: 3 } || !Guid.TryParseExact(parts[0], "N", out var id) || !int.TryParse(parts[1], out var gen))
            return null;
        var expected = Refresh(id, gen);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(token!)) ? (id, gen) : null;
    }

    public static string Challenge(string verifier) => B64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    /// <summary>Permissões pedidas (só as conhecidas); nada pedido = Skills e executor.</summary>
    public static IReadOnlyList<string> NormalizeScopes(IEnumerable<string>? scopes)
    {
        var list = AccessKeyScopes.Normalize((scopes ?? []).SelectMany(s => (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        return list.Count == 0 ? DefaultScopes : list;
    }

    public static string Redirect(string uri, params (string Key, string? Value)[] query)
    {
        var sep = uri.Contains('?') ? '&' : '?';
        var q = string.Join('&', query.Where(p => p.Value is not null).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}"));
        return q.Length == 0 ? uri : uri + sep + q;
    }

    /// <summary>"Claude Code · macOS" pelo navegador do Claude Code (o User-Agent da troca do código).</summary>
    public static string? MachineOf(string? userAgent)
    {
        var ua = userAgent ?? "";
        var os = ua.Contains("darwin", StringComparison.OrdinalIgnoreCase) || ua.Contains("Mac", StringComparison.Ordinal) ? "macOS"
            : ua.Contains("win", StringComparison.OrdinalIgnoreCase) ? "Windows"
            : ua.Contains("linux", StringComparison.OrdinalIgnoreCase) ? "Linux" : null;
        return os;
    }

    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
