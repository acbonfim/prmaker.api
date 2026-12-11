using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using solvace.github.application.Contract;
using solvace.github.application.Connection;
using solvace.github.application.Services;
using solvace.github.domain.Responses;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;
using solvace.prform.Skills;

namespace solvace.prform.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
public class GitHubController : ControllerBase
{
    private readonly IGitHubService _githubService;

    public GitHubController(IGitHubService githubService)
    {
        _githubService = githubService;
    }

    [HttpPost("pull-request")]
    [Consumes("text/plain", "text/markdown", "text/html", "application/json")]
    public async Task<IActionResult> CreatePullRequest(
    [FromQuery] string sourceBranch,
    [FromQuery] string targetBranch,
    [FromQuery] string title,
    [FromQuery] bool draft,
    CancellationToken cancellationToken,
    [FromQuery] string? repository = null)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(cancellationToken);
        var result = await _githubService.CreatePullRequestAsync(sourceBranch, targetBranch, title, draft, body, cancellationToken, repository);
        if (result == null)
            return BadRequest(new { error = "Erro ao criar o PR" });
        if (!string.IsNullOrEmpty(result.Error))
            return BadRequest(new { error = result.Error });
        return Ok(result);
    }

    /// <summary>
    /// Lista os repositórios (não arquivados) do owner configurado no plugin do GitHub. Cache de 10 min.
    /// </summary>
    [HttpGet("repositories")]
    public async Task<ActionResult<IReadOnlyList<RepositoryResponse>>> GetRepositories(CancellationToken cancellationToken)
    {
        var result = await _githubService.ListRepositoriesAsync(cancellationToken);
        return Ok(result);
    }

    [HttpGet("card-references/{cardNumber}")]
    public async Task<IActionResult> GetCardReferences(string cardNumber, int maxPerType, CancellationToken cancellationToken)
    {
        var result = await _githubService.GetCardReferencesAsync(cardNumber, maxPerType, cancellationToken);
        if (result.Error != null)
            return BadRequest(new { error = result.Error });
        return Ok(result);
    }

    [HttpGet("commit/{sha}/diff")]
    public async Task<IActionResult> GetCommitDiff(string sha, CancellationToken cancellationToken, [FromQuery] string? repository = null)
    {
        var result = await _githubService.GetCommitDiffAsync(sha, cancellationToken, repository);
        if (result.Error != null && !string.IsNullOrEmpty(result.Error))
            return BadRequest(new { error = result.Error });
        return Ok(result);
    }

    [HttpGet("compare")]
    public async Task<IActionResult> CompareRefs(string @base, string head, CancellationToken cancellationToken, [FromQuery] string? repository = null)
    {
        // 0123: "Ver diff" do PR no feed do Mako — o repositório do PR (sem ele, o padrão do plugin).
        var result = await _githubService.CompareRefsDiffAsync(@base, head, cancellationToken, repository);
        // 0133: Error começa como "" (não null) — a checagem por null devolvia 400 sempre e o "Ver diff" nunca abria.
        if (result is null || !string.IsNullOrEmpty(result.Error))
            return BadRequest(new { error = string.IsNullOrEmpty(result?.Error) ? "Não consegui abrir o diff agora." : result!.Error });
        return Ok(result);
    }

    /// <summary>
    /// Lista os 20 últimos commits de uma branch em um repositório
    /// </summary>
    [HttpGet("commits")]
    public async Task<ActionResult<List<BranchCommitResponse>>> GetBranchCommits(
        [FromQuery] string repository,
        [FromQuery] string branch,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(branch))
            return BadRequest(new { error = "Parâmetro 'branch' é obrigatório" });

        var result = await _githubService.GetBranchCommitsAsync(repository, branch, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// 0085 r3: branches do repositório para o autocomplete do editor de itens de trabalho (integração GitHub do usuário,
    /// cache de 60 s por repositório) — <c>[{name, protected, isDefault}]</c>. <paramref name="search"/> filtra por "contém"
    /// (sem diferenciar maiúsculas); ordem: a padrão, as bases do fluxo (Skills Configurations) e protegidas, as do card
    /// (<paramref name="card"/>: começam pela branch principal dele, ex. <c>hotfix/77434*</c>), o resto em ordem alfabética.
    /// </summary>
    [HttpGet("branches")]
    public async Task<ActionResult<IReadOnlyList<BranchInfoResponse>>> GetBranches(
        [FromQuery] string? repository,
        [FromQuery] string? search,
        [FromQuery] int? limit,
        [FromQuery] string? card,
        [FromServices] SkillsRulesService rules,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<BranchInfoResponse> branches;
        try
        {
            branches = await _githubService.ListBranchInfosAsync(repository ?? string.Empty, cancellationToken);
        }
        catch (Octokit.NotFoundException)
        {
            return NotFound(new { error = $"Repositório '{repository}' não encontrado ou sem acesso pela sua integração do GitHub" });
        }
        catch (InvalidOperationException e)
        {
            return Conflict(new { error = e.Message }); // token do GitHub não configurado
        }

        var settings = await rules.SettingsOnlyAsync(cancellationToken);
        string V(string key) => settings.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : string.Empty;
        var bases = SkillsRulesService.FlowBaseBranches(V(SkillsConfigurationKeys.BranchStrategy),
            BranchRules.ParseSuffixes(V(SkillsConfigurationKeys.BranchSuffixByTarget)));
        var number = SkillsRulesService.NormalizeCard(card);
        var isUs = number.Length > 0 && await rules.IsUserStoryAsync(number, cancellationToken) == true;
        var cardBranch = number.Length > 0
            ? BranchRules.MainBranch(BranchRules.PatternFor(isUs, V(SkillsConfigurationKeys.BranchNamePattern), V(SkillsConfigurationKeys.BranchNamePatternUserStory)), number)
            : null;

        return Ok(BranchSearch.Rank(branches, search, limit, bases, cardBranch, number));
    }
    // ── 0108: conectar o GitHub (A: app OAuth pela web; B: gh do executor em ExecutionWorker/github-token; C: token colado) ──

    /// <summary>"Conectar com GitHub" está ligado? (Client ID no plugin + client secret no ambiente + GitHub pessoal.)</summary>
    [HttpGet("oauth/status")]
    [Authorize]
    public async Task<ActionResult<GitHubOAuthStatusResponse>> OAuthStatus([FromServices] IGitHubConnectionService connections, CancellationToken cancellationToken) =>
        Ok(await connections.GetOAuthStatusAsync(cancellationToken));

    /// <summary>URL de autorização no GitHub com <c>state</c> assinado (usuário, 10 min, nonce, caminho de volta no front).</summary>
    [HttpGet("oauth/start")]
    [Authorize]
    public Task<IActionResult> OAuthStart([FromQuery] string? returnPath, [FromServices] IGitHubConnectionService connections,
        [FromServices] IPluginConfigurationResolver resolver, CancellationToken cancellationToken) =>
        ForUser(resolver, async user => Ok(await connections.StartOAuthAsync(user, returnPath, cancellationToken)));

    /// <summary>
    /// Callback do app OAuth (anônimo): confere o <c>state</c> e devolve a pessoa ao front com o código — quem conclui é
    /// o front, com a api-key de quem está logado (<c>oauth/complete</c>). O client secret nunca sai do servidor.
    /// </summary>
    [HttpGet("oauth/callback")]
    [AllowAnonymous]
    public IActionResult OAuthCallback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error,
        [FromServices] IGitHubConnectionService connections)
    {
        var target = connections.CallbackRedirect(code, state, error);
        if (!Uri.TryCreate(target, UriKind.Absolute, out _))
            return Content("<p>PRMake: o retorno do GitHub não está configurado neste servidor (GitHub:OAuth:FrontUrl). Volte ao PRMake e use outro caminho.</p>",
                "text/html; charset=utf-8");
        return Redirect(target);
    }

    /// <summary>Conclui o OAuth: confere que o <c>state</c> é de quem está logado, troca o código pelo token e grava.</summary>
    [HttpPost("oauth/complete")]
    [Authorize]
    public Task<IActionResult> OAuthComplete([FromBody] GitHubOAuthCompleteRequest request, [FromServices] IGitHubConnectionService connections,
        [FromServices] IPluginConfigurationResolver resolver, CancellationToken cancellationToken) =>
        ForUser(resolver, async user => Ok(await connections.CompleteOAuthAsync(user, request.Code ?? string.Empty, request.State ?? string.Empty, cancellationToken)));

    /// <summary>Confere o token atual (login + acesso à organização) e registra — também para quem colou o token.</summary>
    [HttpPost("connection/check")]
    [Authorize]
    public Task<IActionResult> CheckConnection([FromServices] IGitHubConnectionService connections, [FromServices] IPluginConfigurationResolver resolver,
        CancellationToken cancellationToken) =>
        ForUser(resolver, async user => Ok(await connections.CheckAsync(user, cancellationToken)));

    /// <summary>Desconecta: revoga a autorização do app OAuth no GitHub (só no caminho A) e limpa o token da integração.</summary>
    [HttpDelete("connection")]
    [Authorize]
    public Task<IActionResult> Disconnect([FromServices] IGitHubConnectionService connections, [FromServices] IPluginConfigurationResolver resolver,
        CancellationToken cancellationToken) =>
        ForUser(resolver, async user =>
        {
            await connections.DisconnectAsync(user, cancellationToken);
            return NoContent();
        });

    private async Task<IActionResult> ForUser(IPluginConfigurationResolver resolver, Func<Guid, Task<IActionResult>> action)
    {
        if (resolver.CurrentUserExternalId is not { } user)
            return Unauthorized(new { error = "Usuário não identificado" });
        try
        {
            return await action(user);
        }
        catch (DomainException e)
        {
            return BadRequest(new { error = e.Message });
        }
        catch (TimeoutException e)
        {
            return Conflict(new { error = e.Message });
        }
        catch (InvalidOperationException e)
        {
            // Chave de criptografia das integrações ausente no servidor: nada é gravado.
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = e.Message });
        }
    }
}

public sealed class GitHubOAuthCompleteRequest
{
    public string? Code { get; set; }
    public string? State { get; set; }
}
