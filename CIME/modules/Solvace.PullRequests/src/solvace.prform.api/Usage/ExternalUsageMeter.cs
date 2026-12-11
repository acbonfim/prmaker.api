using System.Diagnostics;
using System.Security.Claims;
using System.Text;
using Cime.BuildingBlocks.Security.AccessKeys;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using solvace.prform.domain.Entities.Usage;
using solvace.prform.Infra.Contexts;
using solvace.prform.Security;

namespace solvace.prform.Usage;

/// <summary>Uma chamada por fora da tela, já classificada.</summary>
public sealed record ExternalUsageCall(Guid UserExternalId, string UserName, string Channel, string KeyKind, string Area, int Status,
    long DurationMs, string? Path, string? UserAgent, string? Ip);

/// <summary>Chave da linha agregada (hora × pessoa × canal × tipo de chave × área).</summary>
public sealed record ExternalUsageKey(DateTimeOffset Hour, Guid UserExternalId, string Channel, string KeyKind, string Area);

/// <summary>O que uma instância somou para uma chave desde a última gravação.</summary>
public sealed class ExternalUsageBucket
{
    public string UserName { get; set; } = string.Empty;
    public int Requests { get; set; }
    public int Errors { get; set; }
    public long TotalMs { get; set; }
    public DateTimeOffset FirstAt { get; set; }
    public DateTimeOffset LastAt { get; set; }
    public string? LastPath { get; set; }
    public int? LastStatus { get; set; }
    public string? LastUserAgent { get; set; }
    public string? LastIp { get; set; }

    public void Add(ExternalUsageCall call, DateTimeOffset at)
    {
        if (Requests == 0) FirstAt = at;
        Requests++;
        if (call.Status >= 400) Errors++;
        TotalMs += Math.Max(0, call.DurationMs);
        LastAt = at;
        UserName = call.UserName;
        LastPath = Cut(call.Path, ExternalUsage.MaxPathLength);
        LastStatus = call.Status;
        LastUserAgent = Cut(call.UserAgent, ExternalUsage.MaxUserAgentLength) ?? LastUserAgent;
        LastIp = Cut(call.Ip, UsageSession.MaxIpLength) ?? LastIp;
    }

    private static string? Cut(string? value, int max) => UsageText.Cut(value, max);
}

/// <summary>
/// 0135: o que é uso "por fora" da tela e de onde veio. A tela usa a chave de sessão do navegador; tudo o resto — executor,
/// Claude pelo MCP, skills, scripts com chave pessoal — é por fora e não conta como online nem como último acesso.
/// </summary>
public static class ExternalUsageClassifier
{
    public const string Executor = "executor";
    public const string Mcp = "mcp";
    public const string Skills = "skills";
    public const string Api = "api";
    public const string LegacyKind = "legacy";

    /// <summary>Canal e tipo de chave; null = chamada da tela (chave de sessão ou antiga vinda do navegador).</summary>
    public static (string Channel, string KeyKind)? Classify(ClaimsPrincipal user, HttpRequest request)
    {
        var kind = AccessKeyClaims.KindOf(user) ?? LegacyKind;
        var isMcp = request.Path.StartsWithSegments("/mcp");
        var origin = AccessKeyOrigin.Of(request);
        if (!isMcp && kind is AccessKeyKinds.Session or LegacyKind && origin == AccessKeyOrigin.Browser) return null;

        var channel = isMcp || kind == AccessKeyKinds.Claude ? Mcp
            : kind is AccessKeyKinds.Executor or AccessKeyKinds.Job or AccessKeyKinds.Case or AccessKeyKinds.Base
              || origin == AccessKeyOrigin.Executor ? Executor
            : origin == AccessKeyOrigin.Skills ? Skills
            : Api;
        return (channel, kind.Length <= ExternalUsage.MaxKeyKindLength ? kind : kind[..ExternalUsage.MaxKeyKindLength]);
    }

    /// <summary>
    /// "ExecutionQueue/claim" (sem números, guids e códigos longos — a área, não o item), "mcp:prmake_plan" (ferramenta) ou
    /// "mcp:tools/list" (outro método do MCP).
    /// </summary>
    public static string AreaOf(string method, PathString path, string? mcpMethod, string? mcpTool)
    {
        if (path.StartsWithSegments("/mcp"))
            return Cut($"mcp:{(!string.IsNullOrEmpty(mcpTool) ? mcpTool : mcpMethod ?? method.ToLowerInvariant())}");

        var segments = (path.Value ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (segments.Count > 0 && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)) segments.RemoveAt(0);
        if (segments.Count > 0 && segments[0].Length > 1 && (segments[0][0] is 'v' or 'V') && char.IsDigit(segments[0][1])) segments.RemoveAt(0);
        var named = segments.Where(s => !IsIdentifier(s)).Take(2).ToList();
        return named.Count == 0 ? Cut(path.Value ?? "/") : Cut(string.Join('/', named));
    }

    private static bool IsIdentifier(string segment) =>
        segment.All(char.IsDigit) || Guid.TryParse(segment, out _) || segment.Length >= 24
        || (segment.Any(char.IsDigit) && segment.Contains('-') && segment.Length >= 12);

    private static string Cut(string value) => value.Length <= ExternalUsage.MaxAreaLength ? value : value[..ExternalUsage.MaxAreaLength];
}

/// <summary>
/// 0135: soma o uso por fora em memória e grava agregado (uma linha por hora × pessoa × canal × chave × área) no máximo uma
/// vez por minuto por instância, sem a resposta esperar — nada de uma escrita por chamada (o banco fica em outra região).
/// O que faltar é gravado ao desligar. Banco fora do ar não atrapalha a chamada: a soma volta para a fila.
/// </summary>
public sealed class ExternalUsageMeter(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ExternalUsageMeter> logger) : IHostedService
{
    public static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(60);
    /// <summary>Teto de chaves pendentes (proteção de memória se o banco ficar fora do ar).</summary>
    public const int MaxPending = 5000;

    private readonly object _gate = new();
    private readonly SemaphoreSlim _db = new(1, 1);
    private readonly Dictionary<ExternalUsageKey, ExternalUsageBucket> _pending = new();
    private DateTimeOffset _lastFlush = DateTimeOffset.MinValue;
    private bool _flushing;

    public static DateTimeOffset HourOf(DateTimeOffset at)
    {
        var u = at.ToUniversalTime();
        return new DateTimeOffset(u.Year, u.Month, u.Day, u.Hour, 0, 0, TimeSpan.Zero);
    }

    public void Record(ExternalUsageCall call)
    {
        var now = clock.GetUtcNow();
        var key = new ExternalUsageKey(HourOf(now), call.UserExternalId, call.Channel, call.KeyKind, call.Area);
        lock (_gate)
        {
            if (!_pending.TryGetValue(key, out var bucket))
            {
                if (_pending.Count >= MaxPending) return;
                _pending[key] = bucket = new ExternalUsageBucket();
            }
            bucket.Add(call, now);
            if (_flushing || now - _lastFlush < FlushEvery) return;
            _flushing = true;
            _lastFlush = now;
        }
        _ = Task.Run(FlushInBackgroundAsync);
    }

    /// <summary>Pendentes (testes).</summary>
    public IReadOnlyDictionary<ExternalUsageKey, ExternalUsageBucket> Pending()
    {
        lock (_gate) return new Dictionary<ExternalUsageKey, ExternalUsageBucket>(_pending);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Instância desligando: grava o que falta.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _db.WaitAsync(cancellationToken);
        try { await FlushCoreAsync(cancellationToken); }
        finally { _db.Release(); }
    }

    /// <summary>Grava agora (testes e leitura da tela, para mostrar o que acabou de acontecer nesta instância).</summary>
    public async Task FlushAsync(CancellationToken ct)
    {
        await _db.WaitAsync(ct);
        try { await FlushCoreAsync(ct); }
        finally { _db.Release(); }
    }

    private async Task FlushInBackgroundAsync()
    {
        await _db.WaitAsync();
        try { await FlushCoreAsync(CancellationToken.None); }
        finally
        {
            _db.Release();
            lock (_gate) _flushing = false;
        }
    }

    /// <summary>Só com <see cref="_db"/>. Falhou → a soma volta para a fila e espera a próxima gravação.</summary>
    private async Task FlushCoreAsync(CancellationToken ct)
    {
        KeyValuePair<ExternalUsageKey, ExternalUsageBucket>[] batch;
        lock (_gate)
        {
            if (_pending.Count == 0) return;
            batch = [.. _pending];
            _pending.Clear();
        }
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IExternalUsageStore>();
            await store.AddAsync(batch, ct);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Não gravei o uso por fora ({Rows} linhas) — tento de novo depois", batch.Length);
            lock (_gate)
            {
                foreach (var (key, value) in batch)
                {
                    if (_pending.TryGetValue(key, out var current))
                    {
                        current.Requests += value.Requests;
                        current.Errors += value.Errors;
                        current.TotalMs += value.TotalMs;
                        if (value.FirstAt < current.FirstAt) current.FirstAt = value.FirstAt;
                    }
                    else if (_pending.Count < MaxPending) _pending[key] = value;
                }
            }
        }
    }
}

public interface IExternalUsageStore
{
    Task AddAsync(IReadOnlyList<KeyValuePair<ExternalUsageKey, ExternalUsageBucket>> rows, CancellationToken ct);
}

/// <summary>0135: <c>prform."ExternalUsage"</c> — soma sem ler antes (várias instâncias), em lotes de até 200 linhas.</summary>
public sealed class ExternalUsageStore(DefaultContext db) : IExternalUsageStore
{
    private const int RowsPerCommand = 200;

    public async Task AddAsync(IReadOnlyList<KeyValuePair<ExternalUsageKey, ExternalUsageBucket>> rows, CancellationToken ct)
    {
        foreach (var chunk in rows.Chunk(RowsPerCommand))
        {
            var sql = new StringBuilder("""
                INSERT INTO prform."ExternalUsage" ("Hour", "UserExternalId", "UserName", "Channel", "KeyKind", "Area", "Requests",
                    "Errors", "TotalMs", "FirstAt", "LastAt", "LastPath", "LastStatus", "LastUserAgent", "LastIp") VALUES
                """);
            var parameters = new List<NpgsqlParameter>();
            for (var i = 0; i < chunk.Length; i++)
            {
                var (k, b) = (chunk[i].Key, chunk[i].Value);
                object?[] values = [k.Hour, k.UserExternalId, b.UserName, k.Channel, k.KeyKind, k.Area, b.Requests, b.Errors, b.TotalMs,
                    b.FirstAt, b.LastAt, b.LastPath, b.LastStatus, b.LastUserAgent, b.LastIp];
                sql.Append(i == 0 ? "\n(" : ",\n(");
                for (var j = 0; j < values.Length; j++)
                {
                    var name = $"p{i}_{j}";
                    sql.Append(j == 0 ? "@" : ", @").Append(name);
                    parameters.Add(new NpgsqlParameter(name, values[j] ?? DBNull.Value));
                }
                sql.Append(')');
            }
            sql.Append("""

                ON CONFLICT ("Hour", "UserExternalId", "Channel", "KeyKind", "Area") DO UPDATE SET
                    "Requests" = "ExternalUsage"."Requests" + EXCLUDED."Requests",
                    "Errors" = "ExternalUsage"."Errors" + EXCLUDED."Errors",
                    "TotalMs" = "ExternalUsage"."TotalMs" + EXCLUDED."TotalMs",
                    "FirstAt" = LEAST("ExternalUsage"."FirstAt", EXCLUDED."FirstAt"),
                    "UserName" = EXCLUDED."UserName",
                    "LastPath" = CASE WHEN EXCLUDED."LastAt" >= "ExternalUsage"."LastAt" THEN EXCLUDED."LastPath" ELSE "ExternalUsage"."LastPath" END,
                    "LastStatus" = CASE WHEN EXCLUDED."LastAt" >= "ExternalUsage"."LastAt" THEN EXCLUDED."LastStatus" ELSE "ExternalUsage"."LastStatus" END,
                    "LastUserAgent" = COALESCE(EXCLUDED."LastUserAgent", "ExternalUsage"."LastUserAgent"),
                    "LastIp" = COALESCE(EXCLUDED."LastIp", "ExternalUsage"."LastIp"),
                    "LastAt" = GREATEST("ExternalUsage"."LastAt", EXCLUDED."LastAt")
                """);
            await db.Database.ExecuteSqlRawAsync(sql.ToString(), parameters, ct);
        }
    }
}

/// <summary>
/// 0135: registra cada chamada autenticada por fora da tela (executor, MCP, skills, API) no <see cref="ExternalUsageMeter"/>.
/// As chamadas da tela passam direto (o navegador já relata o uso real pelos lotes e pela presença).
/// </summary>
public sealed class ExternalUsageMiddleware(RequestDelegate next, ExternalUsageMeter meter)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var classified = context.User.Identity?.IsAuthenticated == true ? ExternalUsageClassifier.Classify(context.User, context.Request) : null;
        if (classified is not { } c)
        {
            await next(context);
            return;
        }

        string? rpcMethod = null, tool = null;
        if (context.Request.Path.StartsWithSegments("/mcp") && HttpMethods.IsPost(context.Request.Method))
            (rpcMethod, tool) = await McpRequestInfo.ReadAsync(context);

        var started = Stopwatch.GetTimestamp();
        var failed = false;
        try
        {
            await next(context);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            try
            {
                var (id, name) = UserOf(context.User);
                var status = failed ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
                meter.Record(new ExternalUsageCall(id, name, c.Channel, c.KeyKind,
                    ExternalUsageClassifier.AreaOf(context.Request.Method, context.Request.Path, rpcMethod, tool), status,
                    (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, $"{context.Request.Method} {context.Request.Path}",
                    context.Request.Headers.UserAgent.ToString(), AccessKeyOrigin.ClientIp(context)));
            }
            catch
            {
                // Telemetria nunca derruba a chamada.
            }
        }
    }

    private static (Guid Id, string Name) UserOf(ClaimsPrincipal user)
    {
        var id = Guid.TryParse(user.FindFirst("ExternalId")?.Value, out var g) ? g : Guid.Empty;
        var name = user.FindFirst(ClaimTypes.Name)?.Value ?? user.FindFirst("name")?.Value ?? user.FindFirst("unique_name")?.Value;
        return (id, UsageText.Cut(name, UsageSession.MaxUserNameLength) ?? "desconhecido");
    }
}
