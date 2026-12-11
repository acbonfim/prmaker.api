using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.github.application.Contract;
using solvace.prform.Execution;
using solvace.prform.Mako;

namespace solvace.prform.Controllers;

/// <summary>
/// 0133: caixa de PRs da barra do topo — os PRs abertos do time (inclusive os abertos direto no GitHub) com os filtros do Mako
/// (monitor "PRs para revisar": autores, repositórios), e as ações de quem revisa: aprovar, mesclar e ligar/desligar o auto-merge.
/// Tudo com a integração do GitHub de quem clica (o GitHub aplica a proteção da branch e as permissões); nunca pelo token do Mako,
/// do especialista ou do executor.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class PrInboxController(PrInbox inbox, MakoApplication mako, IGitHubService github, solvace.timeline.application.Contracts.IUserRepository users)
    : ExecutionControllerBase(users)
{
    [HttpGet]
    public Task<ActionResult<PrInboxResponse>> List([FromQuery] bool reviews = true, CancellationToken ct = default) =>
        Run<PrInboxResponse>(async () =>
        {
            var me = RequireUserId();
            var box = await inbox.ListAsync(me, await mako.PrOptionsAsync(me, ct), reviews, ct);
            await mako.SetGitHubLoginAsync(me, box.Viewer, ct);
            return Ok(box);
        });

    /// <summary>Repositórios do time (os que tiveram PR pelo PRMake nos últimos 90 dias) — para escolher o filtro.</summary>
    [HttpGet("repos")]
    public Task<ActionResult<List<string>>> Repos(CancellationToken ct) =>
        Run<List<string>>(async () => Ok(await inbox.TeamReposAsync(ct)));

    [HttpPost("approve")]
    public Task<ActionResult<MakoPrActionResponse>> Approve([FromBody] PrInboxActionRequest request, CancellationToken ct) =>
        Run<MakoPrActionResponse>(async () =>
        {
            var me = PersonOnly(request);
            var url = await github.ApprovePullRequestAsync(request.Repository, request.Number, request.Comment, ct);
            await DoneAsync(me, request, ct);
            return Ok(new MakoPrActionResponse(true, url, null));
        });

    [HttpPost("merge")]
    public Task<ActionResult<MakoPrActionResponse>> Merge([FromBody] PrInboxActionRequest request, CancellationToken ct) =>
        Run<MakoPrActionResponse>(async () =>
        {
            var me = PersonOnly(request);
            var sha = await github.MergePullRequestAsync(request.Repository, request.Number, request.Method, ct);
            await DoneAsync(me, request, ct);
            return Ok(new MakoPrActionResponse(true, null, sha));
        });

    [HttpPost("auto-merge")]
    public Task<ActionResult<MakoPrActionResponse>> AutoMerge([FromBody] PrInboxActionRequest request, CancellationToken ct) =>
        Run<MakoPrActionResponse>(async () =>
        {
            var me = PersonOnly(request);
            try { await github.SetAutoMergeAsync(request.Repository, request.Number, request.Enabled ?? true, request.Method, ct); }
            catch (InvalidOperationException e) { throw new DomainException(e.Message); }
            await mako.NotifyPrsAsync(me, ct);
            return Ok(new MakoPrActionResponse(true, null, null));
        });

    /// <summary>Clique de uma pessoa (nunca o token do Mako/especialista nem a credencial do executor) e PR informado.</summary>
    private Guid PersonOnly(PrInboxActionRequest request)
    {
        if (CaseClaims.RequestOf(User) is not null || ExecutorClaims.WorkerIdOf(User) is not null)
            throw new ExecutionForbiddenException("Aprovar, mesclar e auto-merge são só pelo clique de uma pessoa no PRMake.");
        if (string.IsNullOrWhiteSpace(request.Repository) || request.Number <= 0) throw new DomainException("Informe o repositório e o número do PR.");
        return RequireUserId();
    }

    /// <summary>A pessoa já agiu: o aviso do PR sai do feed dela (as duas assinaturas: do PRMake e do GitHub).</summary>
    private async Task DoneAsync(Guid me, PrInboxActionRequest request, CancellationToken ct)
    {
        if (request.PrId is { } id) await mako.DismissSignatureAsync(me, $"pr:{id}", ct);
        await mako.DismissSignatureAsync(me, PrInbox.GitHubSignature(request.Repository, request.Number), ct);
        await mako.NotifyPrsAsync(me, ct);
    }
}

public sealed class PrInboxActionRequest
{
    public string Repository { get; set; } = string.Empty;
    public int Number { get; set; }
    public int? PrId { get; set; }
    public string? Comment { get; set; }
    /// <summary>merge | squash | rebase.</summary>
    public string? Method { get; set; }
    /// <summary>Auto-merge: ligar (padrão) ou desligar.</summary>
    public bool? Enabled { get; set; }
}
