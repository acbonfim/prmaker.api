using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.governance.application;
using solvace.governance.domain;
using solvace.governance.domain.Entities;
using solvace.governance.domain.Skills;
using solvace.prform.Governance;
using solvace.prform.Skills;

namespace solvace.prform.Controllers;

/// <summary>
/// 0112: skills na Governança — cada skill na versão vigente (deploy + ajustes), o texto por seção e os ajustes sem deploy.
/// Ler vale para qualquer pessoa autenticada (as skills já são de todos); gravar, voltar revisão e desligar é de admin.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/Governance/skills")]
[Authorize]
public partial class GovernanceSkillsController(SkillsService skills, IGovernanceSkillOverridesApplication overrides,
    SkillsGovernanceService governance) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok((await skills.StatesAsync(ct)).Select(s => new
        {
            s.Info.Name, s.Info.Description, version = s.Info.Version, s.BaseVersion, s.Overrides, s.ChangedAt, s.ChangedBy,
            missing = s.Missing.Count, s.Info.FileCount, s.Info.Size, files = skills.MarkdownFiles(s.Info.Name)
        }));

    /// <summary>Um arquivo .md da skill (padrão SKILL.md): vigente, do deploy, seções (principais marcadas) e os ajustes dele.</summary>
    [HttpGet("{name}")]
    public async Task<IActionResult> Get(string name, [FromQuery] string? file, CancellationToken ct)
    {
        var state = await skills.StateAsync(name, ct);
        var view = await skills.FileAsync(name, file, ct);
        if (state is null || view is null) return NotFound(new { error = $"Skill '{name}' ou arquivo '{file ?? "SKILL.md"}' não encontrado." });
        return Ok(new
        {
            skill = state.Info.Name, state.Info.Description, version = state.Info.Version, state.BaseVersion, file = view.File,
            files = skills.MarkdownFiles(state.Info.Name), effective = view.Effective, @base = view.Base,
            sections = Sections(view.Effective, view.Base),
            overrides = view.Overrides.Select(SkillsGovernanceService.View), missing = view.Missing
        });
    }

    /// <summary>Todos os ajustes (também os desligados), para o histórico.</summary>
    [HttpGet("overrides")]
    public async Task<IActionResult> Overrides([FromQuery] string? skill, CancellationToken ct) =>
        Ok((await overrides.ListAsync(ct)).Where(o => string.IsNullOrWhiteSpace(skill) || o.AppliesTo(skill))
            .OrderByDescending(o => o.UpdatedAt).Select(SkillsGovernanceService.View));

    /// <summary>Prévia: o texto da seção (ou do arquivo) como fica com o ajuste, sem gravar.</summary>
    [HttpPost("preview")]
    [Authorize(Roles = "admin")]
    public Task<IActionResult> Preview([FromBody] SkillOverrideInput input, CancellationToken ct) =>
        Guarded(async () => Ok(await PreviewAsync(skills, input, ct)));

    [HttpPost("overrides")]
    [Authorize(Roles = "admin")]
    public Task<IActionResult> Save([FromBody] SkillOverrideInput input, CancellationToken ct) =>
        Guarded(async () =>
        {
            var o = await governance.SaveAsync(input with { Origin = SkillOverrideOrigin.Screen }, GovernanceCaller.From(HttpContext).Actor, ct);
            return Ok(new { @override = SkillsGovernanceService.View(o), version = await VersionAsync(o, ct) });
        });

    public sealed record RestoreRequest(int Revision, string? Reason);

    [HttpPost("overrides/{id:long}/restore")]
    [Authorize(Roles = "admin")]
    public Task<IActionResult> Restore(long id, [FromBody] RestoreRequest request, CancellationToken ct) =>
        Guarded(async () => await governance.RestoreAsync(id, request.Revision, request.Reason, SkillOverrideOrigin.Screen,
            GovernanceCaller.From(HttpContext).Actor, ct) is { } o ? Ok(SkillsGovernanceService.View(o)) : NotFound());

    public sealed record ReasonRequest(string? Reason);

    [HttpPost("overrides/{id:long}/disable")]
    [Authorize(Roles = "admin")]
    public Task<IActionResult> Disable(long id, [FromBody] ReasonRequest? request, CancellationToken ct) =>
        Guarded(async () => await governance.DisableAsync(id, request?.Reason, SkillOverrideOrigin.Screen,
            GovernanceCaller.From(HttpContext).Actor, ct) is { } o ? Ok(SkillsGovernanceService.View(o)) : NotFound());

    /// <summary>Prévia compartilhada com o MCP: arquivo vigente de cada skill com o ajuste novo no lugar do atual do mesmo lugar.</summary>
    public static async Task<object> PreviewAsync(SkillsService skills, SkillOverrideInput input, CancellationToken ct)
    {
        var data = new SkillOverrideData { Skills = input.Skills, File = input.File, Heading = input.Heading, Mode = input.Mode, Text = input.Text };
        if (skills.Validate(data) is { } error) throw new DomainException(error);
        var probe = new GovernanceSkillOverride(data, null, SkillOverrideOrigin.Screen, "prévia", DateTimeOffset.UtcNow);
        var result = new List<object>();
        foreach (var skill in probe.Skills)
        {
            var view = (await skills.FileAsync(skill, probe.File, ct))!;
            var keep = view.Overrides.Where(o => o.Id != input.Id && !o.SamePlace(data)).Select(o => o.Patch).ToList();
            var heading = probe.Mode == SkillOverrideMode.Add ? probe.Heading : skills.CanonicalHeading(skill, probe.File, probe.Heading) ?? probe.Heading;
            var after = SkillMarkdown.Apply(view.Base, [.. keep, new SkillPatch(0, probe.Mode, heading, probe.Text, 0)]).Text;
            var section = SkillMarkdown.Find(after, heading);
            var beforeSection = SkillMarkdown.Find(view.Effective, heading);
            result.Add(new
            {
                skill, file = probe.File, heading,
                before = beforeSection is null ? null : SkillMarkdown.Body(view.Effective, beforeSection),
                after = section is null ? null : SkillMarkdown.Body(after, section)
            });
        }
        return result;
    }

    private async Task<string?> VersionAsync(GovernanceSkillOverride o, CancellationToken ct) =>
        (await skills.StateAsync(o.Skills[0], ct))?.Info.Version;

    /// <summary>Seções do texto vigente; "principal" = regras que valem sempre/não mudam, governança e padrões.</summary>
    private static IEnumerable<object> Sections(string effective, string @base)
    {
        var baseHeadings = SkillMarkdown.Sections(@base).Select(s => s.Heading).ToHashSet(StringComparer.Ordinal);
        return SkillMarkdown.Sections(effective).Select(s => new
        {
            heading = s.Heading, level = s.Level, line = s.Line, main = MainPattern().IsMatch(GovernanceLesson.Fold(s.Heading)),
            fromGovernance = !baseHeadings.Contains(s.Heading), size = s.End - s.BodyStart
        });
    }

    [GeneratedRegex(@"regras|governanca|padroes|nao mudam|valem sempre|economia de tokens|autonomia")]
    private static partial Regex MainPattern();

    private async Task<IActionResult> Guarded(Func<Task<IActionResult>> body)
    {
        try
        {
            return await body();
        }
        catch (SkillOverrideConflictException e)
        {
            return Conflict(new { error = e.Message, current = SkillsGovernanceService.View(e.Current) });
        }
        catch (DomainException e)
        {
            return BadRequest(new { error = e.Message });
        }
    }
}
