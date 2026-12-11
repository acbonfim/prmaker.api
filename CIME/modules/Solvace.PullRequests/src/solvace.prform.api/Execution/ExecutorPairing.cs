using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cime.BuildingBlocks.Security.AccessKeys;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;
using solvace.executionplans.infra.Contexts;
using solvace.prform.Security;
using solvace.prform.Skills;

namespace solvace.prform.Execution;

/// <summary>
/// 0132: máquina nova conectada pelo navegador. O instalador (<c>/install.sh</c>, sem chave nenhuma) baixa o executor, que
/// pede o pareamento e abre a tela do PRMake com o código; a pessoa logada clica em <b>Permitir</b> e o executor recebe a
/// credencial (tipo <c>executor</c>, 0130) uma única vez. Nada sensível passa pelo terminal nem fica no histórico.
/// </summary>
public sealed class ExecutorPairingService(ExecutionPlanContext db, IExecutionQueueApplication queue, AccessKeyIssuer keys,
    ExecutorTokenIssuer legacyIssuer, TimeProvider time, ILogger<ExecutorPairingService> logger)
{
    public sealed record Started(Guid PairingId, string DeviceSecret, string UserCode, DateTimeOffset ExpiresAt);

    public sealed record PollResult(string Status, object? Worker = null, string? Token = null);

    public async Task<Started> StartAsync(string? host, string? name, string? os, string? arch, string? agentVersion, string? ip,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new DomainException("Informe o nome da máquina.");
        var now = time.GetUtcNow();
        await db.Pairings.Where(p => p.CreatedAt < now.AddDays(-1)).ExecuteDeleteAsync(ct);
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        for (var attempt = 0; ; attempt++)
        {
            var pairing = new ExecutionPairing(ExecutionPairing.NewUserCode(), Hash(secret), host, name, os, arch, agentVersion, ip, now);
            db.Pairings.Add(pairing);
            try
            {
                await db.SaveChangesAsync(ct);
                return new Started(pairing.Id, secret, pairing.UserCode, pairing.ExpiresAt);
            }
            catch (DbUpdateException) when (attempt < 3)
            {
                db.ChangeTracker.Clear(); // código repetido (raríssimo): sorteia outro
            }
        }
    }

    /// <summary>O que a tela mostra para a pessoa conferir (qualquer pessoa logada que tenha o código).</summary>
    public async Task<object> ViewAsync(string? userCode, CancellationToken ct)
    {
        var pairing = await FindByCodeAsync(userCode, ct);
        var now = time.GetUtcNow();
        return new
        {
            userCode = pairing.UserCode, host = pairing.Host, name = pairing.Name, os = pairing.Os, arch = pairing.Arch,
            agentVersion = pairing.AgentVersion, createdAt = pairing.CreatedAt, expiresAt = pairing.ExpiresAt,
            status = pairing.EffectiveStatus(now)
        };
    }

    /// <summary>Permitir (registra a máquina para quem permitiu) ou Negar.</summary>
    public async Task<object> DecideAsync(string? userCode, bool approve, ClaimsPrincipal user, ExecutionActor actor, CancellationToken ct)
    {
        var pairing = await FindByCodeAsync(userCode, ct);
        var now = time.GetUtcNow();
        var userId = actor.UserId ?? throw new DomainException("Seu usuário não tem identificação no PRMake — entre de novo.");
        if (!approve)
        {
            pairing.Deny(userId, actor.Name, now);
            await db.SaveChangesAsync(ct);
            return new { status = pairing.Status };
        }
        var (worker, _) = await queue.RegisterWorkerAsync(new RegisterExecutionWorkerRequest
        {
            Host = pairing.Host, Name = pairing.Name, Os = pairing.Os, AgentVersion = pairing.AgentVersion
        }, actor, ct);
        var claims = user.Claims.Where(c => !AccessKeyTokens.ControlClaims.Contains(c.Type) && !AccessKeyIssuer.OwnerSkip.Contains(c.Type))
            .Select(c => new[] { c.Type, c.Value }).ToList();
        pairing.Approve(userId, actor.Name, JsonSerializer.Serialize(claims), worker.Id, now);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Máquina {Host} conectada por {User} (executor {WorkerId})", pairing.Host, actor.Name, worker.Id);
        return new { status = pairing.Status, workerId = worker.Id };
    }

    /// <summary>O executor pergunta (com o segredo do aparelho): pendente, negado/vencido/usado, ou a credencial (uma vez só).</summary>
    public async Task<PollResult> PollAsync(Guid pairingId, string? deviceSecret, CancellationToken ct)
    {
        var pairing = await db.Pairings.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pairingId, ct);
        if (pairing is null || string.IsNullOrEmpty(deviceSecret)
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(deviceSecret)), Encoding.ASCII.GetBytes(pairing.DeviceSecretHash)))
            return new PollResult("not_found");
        var status = pairing.EffectiveStatus(time.GetUtcNow());
        if (status != ExecutionPairingStatus.Approved) return new PollResult(status);

        // Uma vez só: quem marcar "used" primeiro leva a credencial.
        var claimed = await db.Pairings.Where(p => p.Id == pairingId && p.Status == ExecutionPairingStatus.Approved)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, ExecutionPairingStatus.Used).SetProperty(p => p.ClaimsJson, (string?)null), ct);
        if (claimed == 0) return new PollResult(ExecutionPairingStatus.Used);

        var claims = (JsonSerializer.Deserialize<List<string[]>>(pairing.ClaimsJson ?? "[]") ?? [])
            .Where(p => p.Length == 2).Select(p => new Claim(p[0], p[1])).ToList();
        var owner = new ClaimsPrincipal(new ClaimsIdentity(claims, "pairing"));
        var worker = await db.Workers.AsNoTracking().FirstAsync(w => w.Id == pairing.WorkerId, ct);
        string token;
        try
        {
            token = (await keys.IssueExecutorAsync(owner, worker.Id, worker.CredentialId, worker.Name, ct)).Token;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Registro de chaves indisponível no pareamento — credencial antiga para {WorkerId}", worker.Id);
            token = legacyIssuer.Issue(owner, worker.Id, worker.CredentialId);
        }
        return new PollResult(ExecutionPairingStatus.Approved, await queue.GetWorkerAsync(worker.Id, ct), token);
    }

    private async Task<ExecutionPairing> FindByCodeAsync(string? userCode, CancellationToken ct)
    {
        var code = ExecutionPairing.NormalizeUserCode(userCode)
            ?? throw new DomainException("Código inválido. Confira o código que apareceu no terminal.");
        return await db.Pairings.FirstOrDefaultAsync(p => p.UserCode == code, ct)
            ?? throw new DomainException("Código não encontrado. Rode o instalador de novo na máquina.");
    }

    public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}

/// <summary>0132: rotas anônimas do instalador e do pareamento + as da tela de Permitir.</summary>
public static class ExecutorPairingEndpoints
{
    public sealed record StartRequest(string? Host, string? Name, string? Os, string? Arch, string? AgentVersion);
    public sealed record PollRequest(Guid PairingId, string? DeviceSecret);
    public sealed record DecideRequest(bool Approve);

    private const int StartsPerWindow = 10;
    private static readonly TimeSpan StartWindow = TimeSpan.FromMinutes(10);

    private static string FrontUrl(IConfiguration c) =>
        (c["OAuth:FrontUrl"] is { Length: > 0 } f ? f : c["GitHub:OAuth:FrontUrl"] ?? "https://app.softhouse.app.br").Trim().TrimEnd('/');

    public static void MapExecutorPairing(this WebApplication app)
    {
        app.MapGet("/install.sh", (HttpRequest r, IConfiguration c, SkillsCatalog skills) =>
            Results.Text(skills.Bootstrap(OAuthEndpoints.Issuer(r, c)), "text/x-shellscript; charset=utf-8")).AllowAnonymous();
        app.MapGet("/install.ps1", (HttpRequest r, IConfiguration c, SkillsCatalog skills) =>
            Results.Text(skills.BootstrapPowerShell(OAuthEndpoints.Issuer(r, c)), "text/plain; charset=utf-8")).AllowAnonymous();

        app.MapGet("/agent", (ExecutionAgentCatalog agents) => Results.Json(new
        {
            version = agents.LatestVersion,
            rids = agents.Available(),
            sha256 = agents.Available().ToDictionary(r => r, r => agents.Sha256(r))
        })).AllowAnonymous();
        app.MapGet("/agent/{rid}", (string rid, HttpResponse response, ExecutionAgentCatalog agents) =>
        {
            var path = agents.BinaryPath(rid);
            if (path is null) return Results.NotFound(new { error = $"Executor para '{rid}' não publicado." });
            response.Headers["X-Agent-Version"] = agents.LatestVersion ?? string.Empty;
            response.Headers["X-Agent-Sha256"] = agents.Sha256(rid) ?? string.Empty;
            return Results.File(path, "application/octet-stream", Path.GetFileName(path));
        }).AllowAnonymous();

        app.MapPost("/pair/start", async (HttpContext http, [FromBody] StartRequest body, ExecutorPairingService pairing,
            IConfiguration c, IMemoryCache cache, CancellationToken ct) =>
        {
            var ip = AccessKeyOrigin.ClientIp(http) ?? "?";
            var count = cache.GetOrCreate("pair-start:" + ip, e => { e.AbsoluteExpirationRelativeToNow = StartWindow; return new int[1]; })!;
            if (Interlocked.Increment(ref count[0]) > StartsPerWindow)
                return Results.Json(new { error = "too_many", message = "Muitas tentativas desta rede. Espere alguns minutos." }, statusCode: 429);
            try
            {
                var started = await pairing.StartAsync(body.Host, body.Name, body.Os, body.Arch, body.AgentVersion, ip, ct);
                return Results.Json(new
                {
                    pairingId = started.PairingId,
                    deviceSecret = started.DeviceSecret,
                    userCode = started.UserCode,
                    verificationUrl = $"{FrontUrl(c)}/maquina/conectar?code={Uri.EscapeDataString(started.UserCode)}",
                    expiresIn = (int)(started.ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds,
                    interval = 3
                });
            }
            catch (DomainException e)
            {
                return Results.Json(new { error = "invalid", message = e.Message }, statusCode: 400);
            }
        }).AllowAnonymous();

        app.MapPost("/pair/poll", async (HttpRequest r, [FromBody] PollRequest body, ExecutorPairingService pairing, IConfiguration c,
            CancellationToken ct) =>
        {
            var result = await pairing.PollAsync(body.PairingId, body.DeviceSecret, ct);
            return result.Status switch
            {
                ExecutionPairingStatus.Pending => Results.Json(new { status = "pending" }, statusCode: 202),
                ExecutionPairingStatus.Approved => Results.Json(new
                {
                    status = "approved",
                    worker = result.Worker,
                    token = result.Token,
                    apiBase = OAuthEndpoints.Issuer(r, c) + "/api/v1",
                    liveViewOrigins = new[] { FrontUrl(c) }
                }),
                _ => Results.Json(new { status = result.Status }, statusCode: 410)
            };
        }).AllowAnonymous();

        // Tela (sessão do navegador): conferir e Permitir/Negar.
        app.MapGet("/api/v1/ExecutionWorker/pairing/{code}", async (HttpContext http, string code, ExecutorPairingService pairing, CancellationToken ct) =>
        {
            if (!OAuthEndpoints.FromBrowserSession(http)) return SessionRequired();
            try { return Results.Json(await pairing.ViewAsync(code, ct)); }
            catch (DomainException e) { return Results.Json(new { error = "not_found", message = e.Message }, statusCode: 404); }
        }).RequireAuthorization();

        app.MapPost("/api/v1/ExecutionWorker/pairing/{code}", async (HttpContext http, string code, [FromBody] DecideRequest body,
            ExecutorPairingService pairing, solvace.timeline.application.Contracts.IUserRepository users, CancellationToken ct) =>
        {
            if (!OAuthEndpoints.FromBrowserSession(http)) return SessionRequired();
            try
            {
                var actor = await ActorAsync(http.User, users, ct);
                return Results.Json(await pairing.DecideAsync(code, body.Approve, http.User, actor, ct));
            }
            catch (DomainException e) { return Results.Json(new { error = "invalid", message = e.Message }, statusCode: 400); }
        }).RequireAuthorization();
    }

    private static IResult SessionRequired() => Results.Json(new
    {
        error = "session_required",
        message = "Conecte a máquina pelo PRMake no navegador (entre com seu usuário)."
    }, statusCode: 403);

    /// <summary>Quem permitiu (mesma regra do <c>ExecutionControllerBase.GetActorAsync</c>).</summary>
    private static async Task<ExecutionActor> ActorAsync(ClaimsPrincipal user, solvace.timeline.application.Contracts.IUserRepository users,
        CancellationToken ct)
    {
        Guid? id = Guid.TryParse(user.FindFirst("ExternalId")?.Value, out var g) ? g : null;
        string? name = id is { } uid ? await users.GetFullNameAsync(uid, ct) : null;
        name ??= user.FindFirst(ClaimTypes.Name)?.Value;
        name = string.IsNullOrWhiteSpace(name) ? "Usuário" : name.Trim();
        return new ExecutionActor(id, name, false);
    }
}
