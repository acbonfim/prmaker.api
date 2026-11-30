using solvace.governance.application;
using solvace.governance.application.Contracts;
using solvace.governance.domain;
using solvace.governance.domain.Entities;
using solvace.prform.Skills;

namespace solvace.prform.Governance;

/// <summary>
/// 0112: gravar ajustes das skills (tela e Especialista do PRMake pelo mesmo caminho) — confere contra a skill do deploy
/// (skill, arquivo, seção), guarda o título exato da seção, grava (revisão + evento da governança) e faz esta instância
/// servir a versão nova na hora (as outras em até 30 s).
/// </summary>
public class SkillsGovernanceService(IGovernanceSkillOverridesApplication overrides, SkillsService skills)
{
    public async Task<GovernanceSkillOverride> SaveAsync(SkillOverrideInput input, GovernanceActor actor, CancellationToken ct)
    {
        var current = input.Id is { } id ? await overrides.GetAsync(id, ct) ?? throw new DomainException($"Ajuste A{id} não encontrado.") : null;
        var data = new SkillOverrideData
        {
            Skills = current is null ? input.Skills : current.Mode == SkillOverrideMode.Add ? input.Skills ?? current.Skills : current.Skills,
            File = current?.File ?? input.File,
            Heading = current?.Heading ?? input.Heading,
            Mode = input.Mode ?? current?.Mode,
            Text = input.Text
        };
        if (skills.Validate(data) is { } error) throw new DomainException(error);
        var mode = (data.Mode ?? string.Empty).Trim().ToLowerInvariant();
        var heading = current is null && mode != SkillOverrideMode.Add
            ? skills.CanonicalHeading(GovernanceSkillOverride.NormalizeSkills(data.Skills)[0], data.File, data.Heading) ?? data.Heading
            : data.Heading;
        var saved = await overrides.SaveAsync(input with { Skills = data.Skills, File = data.File, Heading = heading, Mode = mode }, actor, ct);
        skills.Invalidate();
        return saved;
    }

    public async Task<GovernanceSkillOverride?> RestoreAsync(long id, int revision, string? reason, string origin, GovernanceActor actor, CancellationToken ct)
    {
        var item = await overrides.RestoreAsync(id, revision, reason, origin, actor, ct);
        skills.Invalidate();
        return item;
    }

    public async Task<GovernanceSkillOverride?> DisableAsync(long id, string? reason, string origin, GovernanceActor actor, CancellationToken ct)
    {
        var item = await overrides.DisableAsync(id, reason, origin, actor, ct);
        skills.Invalidate();
        return item;
    }

    public static object View(GovernanceSkillOverride o) => new
    {
        o.Id, o.Code, o.Skills, o.File, o.Heading, o.Mode, text = o.Text, o.Status, o.Revision, o.Reason, o.Origin, o.CreatedAt, o.CreatedBy,
        o.UpdatedAt, o.UpdatedBy,
        history = o.History.OrderByDescending(h => h.Revision)
            .Select(h => new { h.Revision, h.Mode, text = h.Text, h.Status, h.Skills, h.Reason, h.Origin, h.By, h.At })
    };
}
