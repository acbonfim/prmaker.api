using solvace.governance.application.Contracts;
using solvace.governance.domain;
using solvace.governance.domain.Entities;

namespace solvace.governance.application;

public sealed record SkillOverrideInput
{
    /// <summary>Ajuste existente (A&lt;n&gt;) a mudar; sem ele, o do mesmo lugar (skill/arquivo/título) ou um novo.</summary>
    public long? Id { get; init; }
    public List<string>? Skills { get; init; }
    public string? File { get; init; }
    public string? Heading { get; init; }
    public string? Mode { get; init; }
    public string? Text { get; init; }
    public string? Reason { get; init; }
    /// <summary>Revisão que a tela leu: diferente da atual = alguém mudou antes (conflito).</summary>
    public int? ExpectedRevision { get; init; }
    public string Origin { get; init; } = SkillOverrideOrigin.Screen;
}

/// <summary>Outra pessoa mudou o ajuste depois que a tela leu.</summary>
public sealed class SkillOverrideConflictException(GovernanceSkillOverride current)
    : Exception($"O ajuste A{current.Id} mudou (revisão {current.Revision}, por {current.UpdatedBy}) depois que você abriu — recarregue e refaça.")
{
    public GovernanceSkillOverride Current { get; } = current;
}

public interface IGovernanceSkillOverridesApplication
{
    Task<List<GovernanceSkillOverride>> ListAsync(CancellationToken ct = default);
    Task<GovernanceSkillOverride?> GetAsync(long id, CancellationToken ct = default);
    Task<GovernanceSkillOverride> SaveAsync(SkillOverrideInput input, GovernanceActor actor, CancellationToken ct = default);
    Task<GovernanceSkillOverride?> RestoreAsync(long id, int revision, string? reason, string origin, GovernanceActor actor, CancellationToken ct = default);
    Task<GovernanceSkillOverride?> DisableAsync(long id, string? reason, string origin, GovernanceActor actor, CancellationToken ct = default);
}

/// <summary>
/// 0112: ajustes das skills sem deploy. Gravar, voltar a uma revisão e desligar viram evento da governança (quem, antes/depois),
/// como regras, padrões e lições. Conferir se a seção existe na skill é do host (é ele que tem os arquivos).
/// </summary>
public class GovernanceSkillOverridesApplication(
    IGovernanceRepository repository,
    IGovernanceEventSink sink,
    TimeProvider clock) : IGovernanceSkillOverridesApplication
{
    public Task<List<GovernanceSkillOverride>> ListAsync(CancellationToken ct = default) => repository.GetSkillOverridesAsync(ct);

    public Task<GovernanceSkillOverride?> GetAsync(long id, CancellationToken ct = default) => repository.GetSkillOverrideAsync(id, ct);

    public async Task<GovernanceSkillOverride> SaveAsync(SkillOverrideInput input, GovernanceActor actor, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var data = new SkillOverrideData { Skills = input.Skills, File = input.File, Heading = input.Heading, Mode = input.Mode, Text = input.Text };
        GovernanceSkillOverride? item;
        if (input.Id is { } id)
        {
            item = await repository.GetSkillOverrideAsync(id, ct) ?? throw new DomainException($"Ajuste A{id} não encontrado.");
            // O lugar (arquivo/título) é a identidade do ajuste: mudar de lugar é outro ajuste.
            data = data with
            {
                File = item.File, Heading = item.Heading,
                Skills = item.Mode == SkillOverrideMode.Add ? input.Skills ?? item.Skills : item.Skills
            };
        }
        else
            item = (await repository.GetSkillOverridesAsync(ct)).FirstOrDefault(o => o.SamePlace(data));

        if (item is not null && input.ExpectedRevision is { } expected && expected != item.Revision)
            throw new SkillOverrideConflictException(item);

        if (item is null)
        {
            item = new GovernanceSkillOverride(data, input.Reason, input.Origin, actor.Name, now);
            repository.AddSkillOverride(item);
            await repository.SaveChangesAsync(ct);
            Changed(actor, "skill-override-create", $"Ajuste A{item.Id} ({item.Mode}) em {Place(item)}", null, item);
            return item;
        }

        var before = Snap(item);
        item.Update(data with { Mode = data.Mode ?? item.Mode }, input.Reason, input.Origin, actor.Name, now);
        await repository.SaveChangesAsync(ct);
        Changed(actor, "skill-override-update", $"Ajuste A{item.Id} revisão {item.Revision} em {Place(item)}", before, item);
        return item;
    }

    public async Task<GovernanceSkillOverride?> RestoreAsync(long id, int revision, string? reason, string origin, GovernanceActor actor,
        CancellationToken ct = default)
    {
        var item = await repository.GetSkillOverrideAsync(id, ct);
        if (item is null) return null;
        var before = Snap(item);
        item.Restore(revision, reason, origin, actor.Name, clock.GetUtcNow());
        await repository.SaveChangesAsync(ct);
        Changed(actor, "skill-override-restore", $"Ajuste A{item.Id} voltou à revisão {revision} (agora {item.Revision}) em {Place(item)}", before, item);
        return item;
    }

    public async Task<GovernanceSkillOverride?> DisableAsync(long id, string? reason, string origin, GovernanceActor actor, CancellationToken ct = default)
    {
        var item = await repository.GetSkillOverrideAsync(id, ct);
        if (item is null) return null;
        var before = Snap(item);
        item.Disable(reason, origin, actor.Name, clock.GetUtcNow());
        await repository.SaveChangesAsync(ct);
        Changed(actor, "skill-override-disable", $"Ajuste A{item.Id} desligado em {Place(item)}", before, item);
        return item;
    }

    public static string Place(GovernanceSkillOverride o) =>
        $"{string.Join(", ", o.Skills)} › {o.File} › \"{o.Heading}\"";

    private static object Snap(GovernanceSkillOverride o) => new { o.Mode, o.Status, o.Revision, o.Skills, Text = Cut(o.Text, 4000) };

    private static string Cut(string v, int max) => v.Length <= max ? v : v[..max] + "…";

    private void Changed(GovernanceActor actor, string action, string summary, object? before, GovernanceSkillOverride after) =>
        sink.Enqueue(new GovernanceEventData
        {
            StartedAt = clock.GetUtcNow(),
            DurationMs = 0,
            UserId = actor.UserId,
            UserName = actor.Name,
            Role = actor.Roles.FirstOrDefault(),
            Source = GovernanceSource.IsValid(actor.Source) ? actor.Source : GovernanceSource.Screen,
            Action = action,
            Category = "governance",
            Outcome = GovernanceOutcome.Ok,
            Detail = $"{summary}\nmotivo: {after.Reason ?? "-"}\nantes: {(before is null ? "-" : System.Text.Json.JsonSerializer.Serialize(before))}\n" +
                     $"depois: {System.Text.Json.JsonSerializer.Serialize(Snap(after))}"
        });
}
