using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.azure.application.Contract;
using solvace.azure.domain.Options;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Extensions;
using solvace.prform.Knowledge;
using solvace.prform.Skills;

namespace solvace.prform.Controllers;

/// <summary>
/// Skills do Claude Code do PRMake (feature 0024): catálogo, pacotes, ferramenta de atualização e
/// instalador de um comando. Exige a api-key (nada público).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class SkillsController(SkillsCatalog catalog, IConfiguration configuration) : ControllerBase
{
    /// <summary>
    /// Skills publicadas (nome, descrição, versão) e a versão da ferramenta de atualização. 0112: versão vigente — a do
    /// deploy com os ajustes da governança (muda quando um ajuste muda; o SessionStart instala a nova).
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<object>> List([FromServices] SkillsService skills, CancellationToken ct) =>
        Ok(new { toolVersion = catalog.ToolVersion, skills = await skills.ListAsync(ct) });

    /// <summary>Pacote .zip de uma skill (sem .venv). 0112: já com os ajustes da governança nos .md.</summary>
    [HttpGet("{name}/package")]
    public async Task<ActionResult> Package([FromRoute] string name, [FromServices] SkillsService skills, CancellationToken ct)
    {
        if (await skills.PackageAsync(name, ct) is not { } package)
            return NotFound(new { error = $"Skill '{name}' não encontrada." });
        var canonical = catalog.Info(name)!.Name;
        return File(package.Zip, "application/zip", $"{canonical}-{package.Version}.zip");
    }

    /// <summary>Ferramenta prmake-skills.sh (install/update/status).</summary>
    [HttpGet("tool")]
    public ContentResult Tool() => Content(catalog.Tool(ApiBase()), "text/x-shellscript; charset=utf-8");

    /// <summary>0098: hook de governança do Claude Code (prmake-governance.py), instalado pelo prmake-skills.sh.</summary>
    [HttpGet("tool/governance")]
    public ContentResult GovernanceTool() => Content(catalog.GovernanceScript(ApiBase()), "text/x-python; charset=utf-8");

    /// <summary>Instalador: curl -fsSL -H "x-api-key: …" …/Skills/install.sh | PRMAKE_TOKEN=… bash</summary>
    [HttpGet("install.sh")]
    public ContentResult Install() => Content(catalog.Installer(ApiBase()), "text/x-shellscript; charset=utf-8");

    /// <summary>
    /// Instalador do Windows (0035), no PowerShell:
    /// $env:PRMAKE_TOKEN='…'; irm -Headers @{'x-api-key'=$env:PRMAKE_TOKEN} …/Skills/install.ps1 | iex
    /// </summary>
    [HttpGet("install.ps1")]
    public ContentResult InstallPowerShell() => Content(catalog.InstallerPowerShell(ApiBase()), "text/plain; charset=utf-8");

    /// <summary>
    /// Configuração que as skills seguem (feature 0030), efetiva para o usuário: "Skills Configurations"
    /// (fluxo de branches, padrões), prompts do "AI Configurations" e nomes dos campos do DevOps. Valores
    /// JSON voltam como objeto; o resto como texto. Parte indisponível vem vazia (a skill avisa).
    /// </summary>
    [HttpGet("config")]
    public async Task<ActionResult<object>> Config([FromServices] SkillsConfigService configService, CancellationToken cancellationToken)
    {
        var c = await configService.BuildAsync(cancellationToken);
        return Ok(new
        {
            available = c.Available,
            settings = c.Settings,
            knowledge = c.Knowledge,
            prompts = new { bug = c.Prompts.Bug, userStory = c.Prompts.UserStory, summary = c.Prompts.Summary },
            fields = c.Fields
        });
    }

    /// <summary>
    /// 0109: "Meus acessos" — ambientes (<c>ValidationEnvironments</c>) e servidores de banco conhecidos
    /// (<c>DatabaseServers</c> + bancos dos ambientes + corporativo + referência da engenharia reversa) para a tela oferecer
    /// numa lista (aceita valor livre). Sem segredo: as senhas ficam só na máquina de cada pessoa (o executor grava).
    /// </summary>
    [HttpGet("accesses")]
    public async Task<ActionResult<object>> Accesses([FromServices] IPluginConfigurationResolver resolver, CancellationToken cancellationToken)
    {
        IDictionary<string, string>? values = null;
        try
        {
            var skills = await resolver.GetEffectiveConfigurationAsync(SkillsConfigurationKeys.PluginName, cancellationToken);
            values = string.IsNullOrWhiteSpace(skills?.Options) ? null : skills.Options.JsonToListOfDictionaries().FirstOrDefault();
        }
        catch (Exception e) when (e is InvalidOperationException or PersonalIntegrationRequiredException)
        {
            // sem a configuração: os padrões do código
        }
        string? V(string key) => values is not null && values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        var catalog = AccessCatalog.Build(V(SkillsConfigurationKeys.ValidationEnvironments), V(SkillsConfigurationKeys.DatabaseServers),
            V(SkillsConfigurationKeys.ReverseEngineeringReferenceDatabase));
        return Ok(new
        {
            environments = catalog.Environments.Select(e => new { key = e.Key, label = e.Label, url = e.Url, user = e.User, readOnly = e.ReadOnly, kind = e.Kind }),
            databases = catalog.Databases.Select(d => new { alias = d.Alias, label = d.Label, hosts = d.Hosts, source = d.Source }),
            plantAdminPattern = catalog.PlantAdminPattern
        });
    }

    /// <summary>
    /// 0085: "Regras do PRMake" calculadas para o card — fluxo pela área, branch principal, nome de branch por destino
    /// (BranchSuffixByTarget: release-version → hotfix/77434-rv), PRs do fluxo por tipo de repositório, padrões e regras
    /// fixas. <c>Accept: text/markdown</c> (ou <c>?format=md</c>) devolve só o markdown; senão JSON com o markdown e os
    /// dados calculados. <c>?repository=</c> calcula as branches/destinos do fluxo para esse repositório (sem ele, o do card).
    /// </summary>
    [HttpGet("rules")]
    public async Task<ActionResult> Rules([FromQuery] string? card, [FromQuery] string? format, [FromQuery] string? repository,
        [FromQuery] string? skill, [FromServices] SkillsRulesService rules, [FromServices] WorkItemToolsService tools,
        [FromServices] solvace.prform.Execution.DeskProfileService profile, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(SkillsRulesService.NormalizeCard(card)))
            return BadRequest(new { error = "Informe o card (?card=)." });
        var r = await rules.GetAsync(card!, cancellationToken);
        var cardRepositories = await tools.CardRepositoriesAsync(r.Card, cancellationToken);
        var markdown = SkillsRulesService.Markdown(r, await tools.RepositoryPlansAsync(r, cancellationToken))
                       + await rules.GovernanceMarkdownAsync(cancellationToken)
                       + await rules.StandardsMarkdownAsync(r.Card, cardRepositories, cancellationToken)
                       // 0106: lições aprendidas (?skill= filtra) e sinais de erro abertos do card.
                       + await rules.LessonsMarkdownAsync(skill, r.Card, SkillsRulesService.RulesLessons, cancellationToken);
        // 0099 (ajustes 2): no épico, o perfil de quem pede (persona PO/gestor de problemas ou dev).
        if (SkillsRulesService.IsEpic(r))
            markdown += await profile.MarkdownAsync(User, cancellationToken);
        var wantsText = string.Equals(format, "md", StringComparison.OrdinalIgnoreCase) || string.Equals(format, "markdown", StringComparison.OrdinalIgnoreCase)
                        || Request.Headers.Accept.Any(a => a?.Contains("text/markdown", StringComparison.OrdinalIgnoreCase) == true);
        if (wantsText)
            return Content(markdown, "text/markdown; charset=utf-8");
        // Repositório em tratamento: o informado; senão o do card (PRs, plano) ou o padrão. As branches sugeridas seguem o tipo dele.
        var repo = string.IsNullOrWhiteSpace(repository) ? cardRepositories.FirstOrDefault() ?? r.DefaultRepository : repository.Trim();
        var plan = SkillsRulesService.PlanForRepository(r, repo);
        return Ok(new
        {
            card = r.Card,
            markdown,
            workItemType = r.WorkItemType,
            isUserStory = r.IsUserStory,
            areaPath = r.AreaPath,
            flow = r.Flow,
            mainBranch = r.MainBranch,
            branchesByTarget = r.Suffixes.ToDictionary(s => s.Key, s => BranchRules.BranchFor(r.MainBranch, s.Key, r.Suffixes)),
            flowTargets = r.FlowTargets(),
            repository = plan.Repository,
            repositories = cardRepositories,
            repoKind = plan.Kind,
            repoBase = plan.Base,
            // Só os destinos do fluxo deste tipo de repositório (revamp-backend não tem QA); vazio = repositório fora do BranchStrategy.
            repositoryTargets = plan.Targets.Select(t => new { target = t.Target, branch = t.Branch }),
            cardError = r.CardError
        });
    }

    /// <summary>URL pública da API para os scripts (Skills:ApiBase; senão o host da requisição, https fora do localhost).</summary>
    private string ApiBase()
    {
        var configured = configuration["Skills:ApiBase"];
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.TrimEnd('/');
        var host = Request.Host.Host;
        var scheme = host is "localhost" or "127.0.0.1" ? Request.Scheme : "https";
        return $"{scheme}://{Request.Host}/api/v1";
    }
}
