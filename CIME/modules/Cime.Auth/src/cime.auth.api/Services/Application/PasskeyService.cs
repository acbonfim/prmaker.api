using System.Buffers.Text;
using cliqx.auth.api.Dtos;
using cliqx.auth.api.Models;
using cliqx.auth.api.Models.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ProAuth.Services.Contracts;
using ProSales.Repository.Contexts;

namespace cliqx.auth.api.Services.Application;

/// <summary>Configuração <c>Passkeys</c> (0125): domínio da passkey (RP ID) e as origens do front que podem usá-la.</summary>
public class PasskeySettings
{
    public const string Section = "Passkeys";

    /// <summary>RP ID — o domínio do front ou um domínio acima dele (ex.: <c>softhouse.app.br</c>).</summary>
    public string ServerDomain { get; set; } = "localhost";

    /// <summary>Origens exatas do front (esquema + host + porta), ex.: <c>https://app.softhouse.app.br</c>.</summary>
    public List<string> AllowedOrigins { get; set; } = new();

    public bool IsAllowedOrigin(string? origin, bool crossOrigin) =>
        !crossOrigin && !string.IsNullOrEmpty(origin)
        && AllowedOrigins.Any(o => string.Equals(o.TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
}

/// <summary>Resultado de uma operação de passkey: o que devolver ou o erro (status + mensagem para a pessoa).</summary>
public record PasskeyOutcome<T>(T? Value, int StatusCode = StatusCodes.Status200OK, string? Error = null)
{
    public bool Ok => Error is null;
    public static PasskeyOutcome<T> Fail(int status, string error) => new(default, status, error);
}

public record PasskeyChallengeDto(Guid ChallengeId, string OptionsJson);

public record PasskeyDto(string Id, string Name, DateTimeOffset CreatedAt, DateTime? LastUsedAt, string[] Transports);

/// <summary>
/// Entrar com biometria (0125) pelas passkeys do ASP.NET Identity. O <see cref="IPasskeyHandler{TUser}"/> faz a parte
/// criptográfica; o estado da cerimônia fica em <see cref="PasskeyChallenge"/> (uso único, 5 min), porque a auth não usa
/// cookie e o front é de outra origem. O login devolve a mesma resposta do login com senha.
/// </summary>
public class PasskeyService
{
    public const int MaxNameLength = 64;
    public const string UnknownPasskey = "Passkey não reconhecida";
    public const string ExpiredChallenge = "O pedido de biometria expirou. Tente de novo.";

    private readonly DefaultContext _context;
    private readonly UserManager<User> _userManager;
    private readonly IPasskeyHandler<User> _handler;
    private readonly IUserService _userService;
    private readonly IHttpContextAccessor _http;
    private readonly ILogger<PasskeyService> _logger;

    public PasskeyService(DefaultContext context, UserManager<User> userManager, IPasskeyHandler<User> handler,
        IUserService userService, IHttpContextAccessor http, ILogger<PasskeyService> logger)
    {
        _context = context;
        _userManager = userManager;
        _handler = handler;
        _userService = userService;
        _http = http;
        _logger = logger;
    }

    private HttpContext Http => _http.HttpContext ?? throw new InvalidOperationException("Sem HttpContext.");

    public async Task<PasskeyOutcome<PasskeyChallengeDto>> StartRegistrationAsync(int userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null || !user.Active)
            return PasskeyOutcome<PasskeyChallengeDto>.Fail(StatusCodes.Status404NotFound, "Usuario não encontrado");

        var entity = new PasskeyUserEntity
        {
            Id = await _userManager.GetUserIdAsync(user),
            Name = user.UserName ?? user.Email ?? userId.ToString(),
            DisplayName = string.IsNullOrWhiteSpace(user.FullName) ? user.UserName ?? "" : user.FullName
        };
        var options = await _handler.MakeCreationOptionsAsync(entity, Http);
        var id = await SaveChallengeAsync(PasskeyChallenge.KindRegister, user.Id, options.AttestationState);
        return new(new PasskeyChallengeDto(id, options.CreationOptionsJson));
    }

    public async Task<PasskeyOutcome<PasskeyDto>> FinishRegistrationAsync(int userId, Guid challengeId, string credentialJson, string? name)
    {
        var state = await ConsumeChallengeAsync(challengeId, PasskeyChallenge.KindRegister, userId);
        if (state is null)
            return PasskeyOutcome<PasskeyDto>.Fail(StatusCodes.Status400BadRequest, ExpiredChallenge);

        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null || !user.Active)
            return PasskeyOutcome<PasskeyDto>.Fail(StatusCodes.Status404NotFound, "Usuario não encontrado");

        var result = await _handler.PerformAttestationAsync(new PasskeyAttestationContext
        {
            HttpContext = Http,
            CredentialJson = credentialJson,
            AttestationState = state
        });
        if (!result.Succeeded || result.UserEntity.Id != await _userManager.GetUserIdAsync(user))
        {
            _logger.LogWarning(result.Failure, "Passkey recusada no cadastro de {UserName}", user.UserName);
            return PasskeyOutcome<PasskeyDto>.Fail(StatusCodes.Status400BadRequest,
                "Não consegui ativar a biometria neste aparelho. Tente de novo.");
        }

        var passkey = result.Passkey;
        passkey.Name = CleanName(name) ?? "Aparelho";
        var saved = await _userManager.AddOrUpdatePasskeyAsync(user, passkey);
        if (!saved.Succeeded)
        {
            _logger.LogWarning("Não gravei a passkey de {UserName}: {Errors}", user.UserName,
                string.Join("; ", saved.Errors.Select(e => e.Description)));
            return PasskeyOutcome<PasskeyDto>.Fail(StatusCodes.Status400BadRequest,
                "Não consegui ativar a biometria neste aparelho. Tente de novo.");
        }
        return new(ToDto(passkey, null));
    }

    /// <summary>
    /// Opções do login. Com o id da passkey guardada no aparelho, já pede aquela (e recusa se o servidor não a conhece
    /// mais — o front limpa a marca); sem id, o navegador oferece as passkeys descobertas deste domínio.
    /// </summary>
    public async Task<PasskeyOutcome<PasskeyChallengeDto>> StartLoginAsync(string? credentialId)
    {
        User? user = null;
        if (!string.IsNullOrWhiteSpace(credentialId))
        {
            var raw = DecodeId(credentialId);
            user = raw is null ? null : await _userManager.FindByPasskeyIdAsync(raw);
            if (user is null)
                return PasskeyOutcome<PasskeyChallengeDto>.Fail(StatusCodes.Status401Unauthorized, UnknownPasskey);
        }

        var options = await _handler.MakeRequestOptionsAsync(user!, Http);
        var id = await SaveChallengeAsync(PasskeyChallenge.KindLogin, null, options.AssertionState);
        return new(new PasskeyChallengeDto(id, options.RequestOptionsJson));
    }

    /// <summary>Confere a assinatura e entra. Resposta igual à do login com senha (<see cref="RetornoDto"/>).</summary>
    public async Task<RetornoDto> FinishLoginAsync(Guid challengeId, string credentialJson)
    {
        var state = await ConsumeChallengeAsync(challengeId, PasskeyChallenge.KindLogin, null);
        if (state is null)
            return new RetornoDto { Message = ExpiredChallenge, StatusCode = StatusCodes.Status400BadRequest };

        var result = await _handler.PerformAssertionAsync(new PasskeyAssertionContext
        {
            HttpContext = Http,
            CredentialJson = credentialJson,
            AssertionState = state
        });
        if (!result.Succeeded)
        {
            _logger.LogWarning(result.Failure, "Passkey recusada no login");
            await _userService.RecordPasskeyFailure(null, null);
            return new RetornoDto { Message = UnknownPasskey, StatusCode = StatusCodes.Status401Unauthorized };
        }

        var user = result.User;
        var passkeyId = EncodeId(result.Passkey.CredentialId);
        // Contador de assinaturas e flags de backup atualizados (o handler devolve a passkey já conferida).
        await _userManager.AddOrUpdatePasskeyAsync(user, result.Passkey);
        return await _userService.LoginWithPasskey(user, passkeyId);
    }

    public async Task<List<PasskeyDto>> ListAsync(int userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null) return new();

        var passkeys = await _userManager.GetPasskeysAsync(user);
        var ids = passkeys.Select(p => EncodeId(p.CredentialId)).ToList();
        var lastUses = await _context.LoginEvents
            .Where(e => e.Success && e.UserId == userId && e.PasskeyId != null && ids.Contains(e.PasskeyId))
            .GroupBy(e => e.PasskeyId!)
            .Select(g => new { g.Key, At = g.Max(e => e.At) })
            .ToDictionaryAsync(x => x.Key, x => (DateTime?)x.At);

        return passkeys
            .Select(p => ToDto(p, lastUses.GetValueOrDefault(EncodeId(p.CredentialId))))
            .OrderByDescending(p => p.LastUsedAt ?? p.CreatedAt.DateTime)
            .ToList();
    }

    public async Task<PasskeyOutcome<PasskeyDto>> RenameAsync(int userId, string id, string? name)
    {
        var clean = CleanName(name);
        if (clean is null)
            return PasskeyOutcome<PasskeyDto>.Fail(StatusCodes.Status400BadRequest, "Informe um nome.");

        var (user, passkey) = await FindOwnAsync(userId, id);
        if (user is null || passkey is null)
            return PasskeyOutcome<PasskeyDto>.Fail(StatusCodes.Status404NotFound, UnknownPasskey);

        passkey.Name = clean;
        await _userManager.AddOrUpdatePasskeyAsync(user, passkey);
        return new(ToDto(passkey, null));
    }

    public async Task<bool> RemoveAsync(int userId, string id)
    {
        var (user, passkey) = await FindOwnAsync(userId, id);
        if (user is null || passkey is null) return false;
        return (await _userManager.RemovePasskeyAsync(user, passkey.CredentialId)).Succeeded;
    }

    /// <summary>Admin: remove todas as passkeys do usuário (aparelho perdido). Devolve quantas removeu; null = não existe.</summary>
    public async Task<int?> RemoveAllAsync(Guid externalId)
    {
        var user = await _userManager.Users.FirstOrDefaultAsync(u => u.ExternalId == externalId);
        if (user is null) return null;

        var removed = 0;
        foreach (var passkey in await _userManager.GetPasskeysAsync(user))
        {
            if ((await _userManager.RemovePasskeyAsync(user, passkey.CredentialId)).Succeeded) removed++;
        }
        return removed;
    }

    private async Task<(User? User, UserPasskeyInfo? Passkey)> FindOwnAsync(int userId, string id)
    {
        var raw = DecodeId(id);
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (raw is null || user is null) return (user, null);
        return (user, await _userManager.GetPasskeyAsync(user, raw));
    }

    private async Task<Guid> SaveChallengeAsync(string kind, int? userId, string? state)
    {
        var now = DateTime.Now;
        // Limpeza barata dos vencidos a cada desafio novo (índice em ExpiresAt).
        await _context.PasskeyChallenges.Where(c => c.ExpiresAt < now).ExecuteDeleteAsync();

        var challenge = new PasskeyChallenge
        {
            Kind = kind,
            UserId = userId,
            State = state ?? string.Empty,
            CreatedAt = now,
            ExpiresAt = now + PasskeyChallenge.Lifetime
        };
        _context.PasskeyChallenges.Add(challenge);
        await _context.SaveChangesAsync();
        return challenge.Id;
    }

    /// <summary>Lê e apaga o desafio (uso único): só quem apagou a linha usa o estado. Null = vencido, usado ou de outro.</summary>
    private async Task<string?> ConsumeChallengeAsync(Guid id, string kind, int? userId)
    {
        var challenge = await _context.PasskeyChallenges.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        if (challenge is null) return null;

        var deleted = await _context.PasskeyChallenges.Where(c => c.Id == id).ExecuteDeleteAsync();
        if (deleted == 0) return null;

        return PasskeyChallengeRules.IsUsable(challenge, kind, userId, DateTime.Now) ? challenge.State : null;
    }

    private static PasskeyDto ToDto(UserPasskeyInfo p, DateTime? lastUsedAt) =>
        new(EncodeId(p.CredentialId), p.Name ?? "Aparelho", p.CreatedAt, lastUsedAt, p.Transports ?? Array.Empty<string>());

    public static string? CleanName(string? name)
    {
        var v = name?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        return v.Length <= MaxNameLength ? v : v[..MaxNameLength];
    }

    public static string EncodeId(byte[] id) => Base64Url.EncodeToString(id);

    public static byte[]? DecodeId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        try { return Base64Url.DecodeFromChars(id.Trim()); }
        catch (FormatException) { return null; }
    }
}

/// <summary>Regras puras do desafio (testáveis sem banco).</summary>
public static class PasskeyChallengeRules
{
    public static bool IsUsable(PasskeyChallenge challenge, string kind, int? userId, DateTime now) =>
        challenge.Kind == kind && challenge.ExpiresAt >= now && challenge.UserId == userId;
}
