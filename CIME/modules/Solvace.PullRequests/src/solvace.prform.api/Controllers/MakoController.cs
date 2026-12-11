using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;
using solvace.github.application.Contract;
using solvace.github.application.Services;
using solvace.prform.domain.Enums;
using solvace.prform.Execution;
using solvace.prform.Home;
using solvace.prform.Infra.Contexts;
using solvace.prform.Mako;

namespace solvace.prform.Controllers;

/// <summary>
/// 0123: Mako, o assistente pessoal — estado do botão, feed vivo, tarefas, sugestões, conectores, memória, permissões e
/// rastreamento. Tudo da própria pessoa (a conversa é <c>CaseChat/MAKO-&lt;id&gt;</c>, também só dela). Aprovar e mesclar PR
/// pelas ações rápidas: só pessoas (support/admin), nunca o token do Mako nem o do executor.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class MakoController(MakoApplication mako, IServiceProvider services, solvace.timeline.application.Contracts.IUserRepository users)
    : ExecutionControllerBase(users)
{
    private readonly solvace.timeline.application.Contracts.IUserRepository _users = users;

    [HttpGet("state")]
    public Task<ActionResult<MakoStateResponse>> State(CancellationToken ct) =>
        Run<MakoStateResponse>(async () => Ok(await mako.StateAsync(await ActorAsync(ct), ct)));

    /// <summary>
    /// Tique da tela (a cada ~2 min com o PRMake aberto): roda os monitores devidos da pessoa com as integrações dela (sem IA),
    /// libera as tarefas do executor que venceram (de todos — o mesmo tique dos executores) e devolve o estado do botão.
    /// </summary>
    [HttpPost("tick")]
    public Task<ActionResult<MakoStateResponse>> Tick([FromServices] ILogger<MakoController> logger, CancellationToken ct) =>
        Run<MakoStateResponse>(async () =>
        {
            var actor = await ActorAsync(ct);
            await mako.EnsureAsync(actor, ct);
            try
            {
                await mako.RunDueMonitorsAsync(actor, services.GetRequiredService<IMakoRadar>(), ct);
                await mako.ReleaseDueAsync(ct);
                // 0133: reunião que já passou sai do destaque (o vigia do relay faz o mesmo sem a tela aberta).
                await mako.ResolvePastRemindersAsync(actor.UserId, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "0123: tique do Mako falhou");
            }
            return Ok(await mako.StateAsync(actor, ct));
        });

    // ── Feed ─────────────────────────────────────────────────────────────────────────────────────

    [HttpGet("feed")]
    public Task<ActionResult<MakoFeedResponse>> Feed([FromQuery] int take = 40, [FromQuery] DateTimeOffset? before = null, [FromQuery] bool seen = true,
        CancellationToken ct = default) =>
        // seen=false: atualização em segundo plano (tempo real) — não zera as novidades do botão do Mako.
        Run<MakoFeedResponse>(async () => Ok(await mako.FeedAsync(await ActorAsync(ct), take, before, ct, seen)));

    /// <summary>Cards que a pessoa está tratando (os da Bancada dela), para o feed mostrar resumidos.</summary>
    [HttpGet("feed/cards")]
    public Task<ActionResult<IReadOnlyList<HomeCardResponse>>> FeedCards([FromServices] HomeCardsService home, [FromQuery] int take = 12, CancellationToken ct = default) =>
        Run<IReadOnlyList<HomeCardResponse>>(async () => Ok(await home.GetAsync(RequireUserId(), "workbench", Math.Clamp(take, 1, 30), ct)));

    [HttpPost("feed/{id:guid}/like")]
    public Task<ActionResult<MakoFeedItemResponse>> Like(Guid id, [FromBody] MakoLikeRequest request, CancellationToken ct) =>
        Run<MakoFeedItemResponse>(async () => Ok(await mako.LikeAsync(await ActorAsync(ct), id, request.Liked, ct)));

    [HttpPost("feed/read")]
    public Task<ActionResult<int>> Read([FromBody] MakoReadRequest? request, CancellationToken ct) =>
        Run<int>(async () => Ok(await mako.ReadAsync(await ActorAsync(ct), request?.Ids, ct)));

    [HttpPost("feed/{id:guid}/resolve")]
    public Task<ActionResult<MakoFeedItemResponse>> Resolve(Guid id, CancellationToken ct) =>
        Run<MakoFeedItemResponse>(async () => Ok(await mako.ResolveFeedAsync(RequireUserId(), id, ct)));

    [HttpDelete("feed/{id:guid}")]
    public Task<ActionResult> DeleteFeed(Guid id, CancellationToken ct) =>
        RunPlain(async () =>
        {
            await mako.DeleteFeedAsync(await ActorAsync(ct), id, ct);
            return NoContent();
        });

    // ── Tarefas ──────────────────────────────────────────────────────────────────────────────────

    [HttpGet("tasks")]
    public Task<ActionResult<List<MakoTaskResponse>>> Tasks(CancellationToken ct) =>
        Run<List<MakoTaskResponse>>(async () => Ok(await mako.TasksAsync(await ActorAsync(ct), ct)));

    [HttpPost("tasks")]
    public Task<ActionResult<MakoTaskResponse>> CreateTask([FromBody] MakoTaskInput input, CancellationToken ct) =>
        Run<MakoTaskResponse>(async () => Ok(await mako.SaveTaskAsync(await ActorAsync(ct), null, input, ct)));

    [HttpPut("tasks/{id:guid}")]
    public Task<ActionResult<MakoTaskResponse>> UpdateTask(Guid id, [FromBody] MakoTaskInput input, CancellationToken ct) =>
        Run<MakoTaskResponse>(async () => Ok(await mako.SaveTaskAsync(await ActorAsync(ct), id, input, ct)));

    [HttpPost("tasks/{id:guid}/enabled")]
    public Task<ActionResult<MakoTaskResponse>> Toggle(Guid id, [FromBody] MakoLikeRequest request, CancellationToken ct) =>
        Run<MakoTaskResponse>(async () => Ok(await mako.ToggleTaskAsync(await ActorAsync(ct), id, request.Liked, ct)));

    [HttpDelete("tasks/{id:guid}")]
    public Task<ActionResult> DeleteTask(Guid id, CancellationToken ct) =>
        RunPlain(async () =>
        {
            await mako.DeleteTaskAsync(await ActorAsync(ct), id, ct);
            return NoContent();
        });

    [HttpPost("tasks/{id:guid}/run")]
    public Task<ActionResult<MakoTaskRunResponse?>> RunTask(Guid id, CancellationToken ct) =>
        Run<MakoTaskRunResponse?>(async () => Ok(await mako.RunNowAsync(await ActorAsync(ct), id, services.GetRequiredService<IMakoRadar>(), ct)));

    [HttpPost("tasks/{id:guid}/skip")]
    public Task<ActionResult<MakoTaskResponse>> SkipTask(Guid id, CancellationToken ct) =>
        Run<MakoTaskResponse>(async () => Ok(await mako.SkipTaskAsync(await ActorAsync(ct), id, ct)));

    [HttpGet("runs")]
    public Task<ActionResult<List<MakoTaskRunResponse>>> Runs([FromQuery] Guid? taskId, [FromQuery] int take = 50, CancellationToken ct = default) =>
        Run<List<MakoTaskRunResponse>>(async () => Ok(await mako.RunsAsync(await ActorAsync(ct), taskId, take, ct)));

    // ── Sugestões ────────────────────────────────────────────────────────────────────────────────

    [HttpGet("suggestions")]
    public Task<ActionResult<MakoSuggestionsResponse>> Suggestions(CancellationToken ct) =>
        Run<MakoSuggestionsResponse>(async () => Ok(await mako.SuggestionsAsync(await ActorAsync(ct), ct)));

    [HttpPost("suggestions/templates/{key}")]
    public Task<ActionResult<MakoTaskResponse>> Activate(string key, CancellationToken ct) =>
        Run<MakoTaskResponse>(async () => Ok(await mako.ActivateTemplateAsync(await ActorAsync(ct), key, ct)));

    [HttpPost("suggestions/{id:guid}/accept")]
    public Task<ActionResult<MakoFeedItemResponse>> Accept(Guid id, CancellationToken ct) =>
        Run<MakoFeedItemResponse>(async () => Ok(await mako.DecideAsync(await ActorAsync(ct), id, true, ct)));

    [HttpPost("suggestions/{id:guid}/dismiss")]
    public Task<ActionResult<MakoFeedItemResponse>> Dismiss(Guid id, CancellationToken ct) =>
        Run<MakoFeedItemResponse>(async () => Ok(await mako.DecideAsync(await ActorAsync(ct), id, false, ct)));

    // ── Conectores, memória, permissões, rastreamento ────────────────────────────────────────────

    [HttpGet("connectors")]
    public Task<ActionResult<List<MakoConnectorResponse>>> Connectors(CancellationToken ct) =>
        Run<List<MakoConnectorResponse>>(async () => Ok(await mako.ConnectorsAsync(await ActorAsync(ct), ct)));

    [HttpPut("connectors/{key}")]
    public Task<ActionResult<List<MakoConnectorResponse>>> SetConnector(string key, [FromBody] MakoLikeRequest request, CancellationToken ct) =>
        Run<List<MakoConnectorResponse>>(async () => Ok(await mako.SetConnectorAsync(await ActorAsync(ct), key, request.Liked, ct)));

    /// <summary>0129: "Importar memória" — põe o pedido e o comando para a outra IA na conversa (sem IA). Devolve o nº da resposta.</summary>
    [HttpPost("memory/import")]
    public Task<ActionResult<object>> ImportMemory(CancellationToken ct) =>
        Run<object>(async () => Ok(new { number = await mako.StartMemoryImportAsync(await ActorAsync(ct), ct) }));

    [HttpGet("memory")]
    public Task<ActionResult<List<MakoMemoryResponse>>> Memory(CancellationToken ct) =>
        Run<List<MakoMemoryResponse>>(async () => Ok(await mako.MemoriesAsync(await ActorAsync(ct), ct)));

    [HttpPost("memory")]
    public Task<ActionResult<MakoMemoryResponse>> AddMemory([FromBody] MakoMemoryRequest request, CancellationToken ct) =>
        Run<MakoMemoryResponse>(async () => Ok(await mako.SaveMemoryAsync(RequireUserId(), null, request.Text, request.Kind, request.Pinned,
            MakoValues.MemorySource.Person, ct)));

    [HttpPut("memory/{id:guid}")]
    public Task<ActionResult<MakoMemoryResponse>> EditMemory(Guid id, [FromBody] MakoMemoryRequest request, CancellationToken ct) =>
        Run<MakoMemoryResponse>(async () => Ok(await mako.SaveMemoryAsync(RequireUserId(), id, request.Text, request.Kind, request.Pinned,
            MakoValues.MemorySource.Person, ct)));

    [HttpDelete("memory/{id:guid}")]
    public Task<ActionResult> DeleteMemory(Guid id, CancellationToken ct) =>
        RunPlain(async () =>
        {
            await mako.DeleteMemoryAsync(RequireUserId(), id, ct);
            return NoContent();
        });

    [HttpGet("permissions")]
    public Task<ActionResult<MakoPermissionsResponse>> Permissions(CancellationToken ct) =>
        Run<MakoPermissionsResponse>(async () => Ok(await mako.PermissionsAsync(RequireUserId(), ct)));

    /// <summary>O navegador/celular registra o estado das permissões dele (Permissions API) — a máquina do executor vem pelo Mako (MCP).</summary>
    [HttpPut("permissions")]
    public Task<ActionResult<MakoPermissionsResponse>> ReportPermissions([FromBody] MakoPermissionsRequest request, CancellationToken ct) =>
        Run<MakoPermissionsResponse>(async () => Ok(await mako.ReportPermissionsAsync(RequireUserId(), request.Device, request.Scope ?? MakoValues.PermissionScope.Browser,
            request.Label, (request.Permissions ?? []).Select(p => (p.Key, p.State)).ToList(), ct)));

    [HttpGet("tracking")]
    public Task<ActionResult<MakoTrackingResponse>> Tracking([FromServices] MakoHostContext host, [FromQuery] int days = 7, CancellationToken ct = default) =>
        Run<MakoTrackingResponse>(async () =>
        {
            var actor = await ActorAsync(ct);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, CardSituation.Brasilia).Date);
            return Ok(new MakoTrackingResponse
            {
                Tasks = await mako.TasksAsync(actor, ct),
                Runs = await mako.RunsAsync(actor, null, 50, ct),
                Days = await host.UsageDaysAsync(actor.UserId, today, days, ct)
            });
        });

    /// <summary>0124: opções da tarefa (PRs para revisar: de quem receber).</summary>
    [HttpPut("tasks/{id:guid}/options")]
    public Task<ActionResult<MakoTaskResponse>> TaskOptions(Guid id, [FromBody] MakoTaskOptions options, CancellationToken ct) =>
        Run<MakoTaskResponse>(async () => Ok(await mako.SetTaskOptionsAsync(await ActorAsync(ct), id, options, ct)));

    /// <summary>0124: quem abriu PRs pelo PRMake nos últimos 90 dias (para escolher de quem receber os PRs para revisar).</summary>
    [HttpGet("prs/authors")]
    public Task<ActionResult<List<MakoPrAuthor>>> PrAuthors([FromServices] DefaultContext db, CancellationToken ct) =>
        Run<List<MakoPrAuthor>>(async () =>
        {
            var me = RequireUserId();
            var since = DateTimeOffset.UtcNow.AddDays(-90);
            var rows = await db.PullRequestsGithub.AsNoTracking().Where(p => p.CreatedAt >= since && p.UserId != me && p.UserId != Guid.Empty)
                .GroupBy(p => p.UserId).Select(g => new { UserId = g.Key, Prs = g.Count(), LastAt = g.Max(p => p.CreatedAt) }).ToListAsync(ct);
            var list = new List<MakoPrAuthor>();
            foreach (var r in rows.OrderByDescending(r => r.LastAt))
                list.Add(new MakoPrAuthor(r.UserId, (await _users.GetFullNameAsync(r.UserId, ct)) ?? "Pessoa sem nome", r.Prs, r.LastAt));
            return Ok(list.OrderBy(a => a.Name).ToList());
        });

    // ── Consumo (0124) ───────────────────────────────────────────────────────────────────────────

    /// <summary>Quanto o Mako da pessoa gastou (aba Consumo da visão expandida).</summary>
    [HttpGet("usage")]
    public Task<ActionResult<MakoUsageResponse>> Usage([FromQuery] int days = 30, CancellationToken ct = default) =>
        Run<MakoUsageResponse>(async () => Ok(await mako.UsageAsync(RequireUserId(), days, ct)));

    /// <summary>Governança: o consumo do Mako de todo mundo, por pessoa.</summary>
    [HttpGet("usage/all")]
    [Authorize(Roles = "admin")]
    public Task<ActionResult<MakoUsageResponse>> UsageAll([FromQuery] int days = 30, CancellationToken ct = default) =>
        Run<MakoUsageResponse>(async () => Ok(await mako.UsageAsync(null, days, ct)));

    // ── PRs para revisar: aprovar e mesclar pelo clique da pessoa ────────────────────────────────

    [HttpPost("prs/{id:int}/approve")]
    [Authorize(Roles = "admin,support")]
    public Task<ActionResult<MakoPrActionResponse>> Approve(int id, [FromBody] MakoPrActionRequest? request, [FromServices] DefaultContext db,
        [FromServices] IGitHubService github, CancellationToken ct) =>
        Run<MakoPrActionResponse>(async () =>
        {
            var (pr, me) = await PersonPrAsync(id, db, ct);
            var url = await github.ApprovePullRequestAsync(pr.RepositoryId, pr.GithubPrNumber!.Value, request?.Comment, ct);
            await mako.DismissSignatureAsync(me, $"pr:{pr.Id}", ct);
            return Ok(new MakoPrActionResponse(true, url ?? pr.Url, null));
        });

    [HttpPost("prs/{id:int}/merge")]
    [Authorize(Roles = "admin,support")]
    public Task<ActionResult<MakoPrActionResponse>> Merge(int id, [FromBody] MakoPrActionRequest? request, [FromServices] DefaultContext db,
        [FromServices] IGitHubService github, CancellationToken ct) =>
        Run<MakoPrActionResponse>(async () =>
        {
            var (pr, me) = await PersonPrAsync(id, db, ct);
            var sha = await github.MergePullRequestAsync(pr.RepositoryId, pr.GithubPrNumber!.Value, request?.Method, ct);
            await mako.DismissSignatureAsync(me, $"pr:{pr.Id}", ct);
            return Ok(new MakoPrActionResponse(true, pr.Url, sha));
        });

    /// <summary>PR aberto pelo PRMake + quem clica é uma pessoa (nunca o token do Mako/especialista nem a credencial do executor).</summary>
    private async Task<(solvace.prform.domain.Entities.PullRequestGithub Pr, Guid Me)> PersonPrAsync(int id, DefaultContext db, CancellationToken ct)
    {
        if (CaseClaims.RequestOf(User) is not null || ExecutorClaims.WorkerIdOf(User) is not null)
            throw new ExecutionForbiddenException("Aprovar e mesclar é só pelo clique de uma pessoa no PRMake.");
        var me = RequireUserId();
        var pr = await db.PullRequestsGithub.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct)
                 ?? throw new ExecutionPlanNotFoundException("PR não encontrado no PRMake.");
        if (pr.GithubPrNumber is null || PullRequestGithubStatus.IsTerminal(pr.Status))
            throw new DomainException("Este PR não está aberto.");
        return (pr, me);
    }

    private async Task<MakoActor> ActorAsync(CancellationToken ct)
    {
        var id = RequireUserId();
        var name = await _users.GetFullNameAsync(id, ct) ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Usuário";
        return new MakoActor(id, name.Trim(), DeskRoles.Of(User));
    }
}

public sealed class MakoLikeRequest
{
    public bool Liked { get; set; }
}

public sealed class MakoReadRequest
{
    public List<Guid>? Ids { get; set; }
}

public sealed class MakoMemoryRequest
{
    public string? Text { get; set; }
    public string? Kind { get; set; }
    public bool? Pinned { get; set; }
}

public sealed class MakoPermissionsRequest
{
    public string Device { get; set; } = string.Empty;
    public string? Scope { get; set; }
    public string? Label { get; set; }
    public List<MakoPermissionItem>? Permissions { get; set; }
}

public sealed class MakoPermissionItem
{
    public string Key { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
}

public sealed class MakoPrActionRequest
{
    public string? Comment { get; set; }
    public string? Method { get; set; }
}

public sealed record MakoPrActionResponse(bool Ok, string? Url, string? Sha);
