using solvace.governance.application.Contracts;
using solvace.governance.domain;
using solvace.governance.domain.Entities;
using solvace.governance.domain.Flows;

namespace solvace.governance.application;

/// <summary>Fluxo vigente: o padrão (<see cref="KnownFlows"/>) ou a personalização ativa da governança.</summary>
public sealed record FlowState(FlowDefinition Flow, FlowDefinition? Default, GovernanceFlow? Custom)
{
    /// <summary>default = existe no código; custom = criado pela governança.</summary>
    public string Source => Default is null ? "custom" : "default";
    public bool Customized => Custom is { IsActive: true } && Default is not null;
    public string Status => Default is null && Custom is { IsActive: false } ? SkillOverrideStatus.Disabled : SkillOverrideStatus.Active;
}

/// <summary>Outra pessoa mudou o fluxo depois que a tela leu.</summary>
public sealed class FlowConflictException(GovernanceFlow current)
    : Exception($"O fluxo {current.Key} mudou (revisão {current.Revision}, por {current.UpdatedBy}) depois que você abriu — recarregue e refaça.")
{
    public GovernanceFlow Current { get; } = current;
}

public interface IGovernanceFlowsApplication
{
    /// <summary>Todos os fluxos (os desligados sem padrão também, com status disabled), na ordem bug → us → rca.</summary>
    Task<List<FlowState>> ListAsync(CancellationToken ct = default);
    Task<FlowState?> GetAsync(string key, CancellationToken ct = default);
    Task<FlowState> SaveAsync(string key, FlowDefinition flow, string? reason, int? expectedRevision, string origin, GovernanceActor actor, CancellationToken ct = default);
    /// <summary>Volta ao padrão (desliga a personalização); fluxo só da governança fica desligado.</summary>
    Task<FlowState?> ResetAsync(string key, string? reason, string origin, GovernanceActor actor, CancellationToken ct = default);
    Task<FlowState?> RestoreAsync(string key, int revision, string? reason, string origin, GovernanceActor actor, CancellationToken ct = default);
}

/// <summary>
/// 0113: fluxos conhecidos (Bug, US, RCA) na governança — o padrão vem do código e a personalização fica no banco, com
/// histórico, sem deploy: as skills e o especialista leem o vigente (<c>prmake_flows</c>). Gravar, voltar e desligar viram
/// evento da governança, como os ajustes de skill.
/// </summary>
public class GovernanceFlowsApplication(IGovernanceRepository repository, IGovernanceEventSink sink, TimeProvider clock) : IGovernanceFlowsApplication
{
    public async Task<List<FlowState>> ListAsync(CancellationToken ct = default)
    {
        var custom = (await repository.GetFlowsAsync(ct)).ToDictionary(f => f.Key);
        var states = KnownFlows.All.Select(d => State(d, custom.GetValueOrDefault(d.Key))).ToList();
        states.AddRange(custom.Values.Where(c => KnownFlows.Find(c.Key) is null).Select(c => State(null, c)));
        return states.OrderBy(s => FlowTypeOrder(s.Flow.Type)).ThenBy(s => s.Default is null).ThenBy(s => IndexOf(s.Flow.Key)).ThenBy(s => s.Flow.Title).ToList();
    }

    public async Task<FlowState?> GetAsync(string key, CancellationToken ct = default)
    {
        var k = (key ?? string.Empty).Trim().ToLowerInvariant();
        var known = KnownFlows.Find(k);
        var custom = await repository.GetFlowAsync(k, ct);
        return known is null && custom is null ? null : State(known, custom);
    }

    public async Task<FlowState> SaveAsync(string key, FlowDefinition flow, string? reason, int? expectedRevision, string origin,
        GovernanceActor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(flow);
        var k = (key ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("Diga por que o fluxo muda (vai para o histórico).");
        var normalized = flow.Normalized(k);
        var known = KnownFlows.Find(k);
        if (known is not null && known.Type != normalized.Type)
            throw new DomainException($"O fluxo {k} é do tipo {FlowType.Label(known.Type)} — para outro tipo, crie um fluxo novo com outra chave.");
        var item = await repository.GetFlowAsync(k, ct);
        if (item is not null && expectedRevision is { } expected && expected != item.Revision)
            throw new FlowConflictException(item);

        var now = clock.GetUtcNow();
        if (item is null)
        {
            item = new GovernanceFlow(normalized, reason, origin, actor.Name, now);
            repository.AddFlow(item);
            await repository.SaveChangesAsync(ct);
            Changed(actor, known is null ? "flow-create" : "flow-customize", $"Fluxo {k} ({normalized.Title})", null, item);
        }
        else
        {
            var before = Snap(item);
            item.Update(normalized, reason, origin, actor.Name, now);
            await repository.SaveChangesAsync(ct);
            Changed(actor, "flow-update", $"Fluxo {k} revisão {item.Revision}", before, item);
        }
        return State(known, item);
    }

    public async Task<FlowState?> ResetAsync(string key, string? reason, string origin, GovernanceActor actor, CancellationToken ct = default)
    {
        var k = (key ?? string.Empty).Trim().ToLowerInvariant();
        var item = await repository.GetFlowAsync(k, ct);
        var known = KnownFlows.Find(k);
        if (item is null) return known is null ? null : State(known, null);
        var before = Snap(item);
        item.Disable(reason, origin, actor.Name, clock.GetUtcNow());
        await repository.SaveChangesAsync(ct);
        Changed(actor, "flow-reset", known is null ? $"Fluxo {k} desligado" : $"Fluxo {k} voltou ao padrão", before, item);
        return State(known, item);
    }

    public async Task<FlowState?> RestoreAsync(string key, int revision, string? reason, string origin, GovernanceActor actor, CancellationToken ct = default)
    {
        var k = (key ?? string.Empty).Trim().ToLowerInvariant();
        var item = await repository.GetFlowAsync(k, ct);
        if (item is null) return null;
        var before = Snap(item);
        item.Restore(revision, reason, origin, actor.Name, clock.GetUtcNow());
        await repository.SaveChangesAsync(ct);
        Changed(actor, "flow-restore", $"Fluxo {k} voltou à revisão {revision} (agora {item.Revision})", before, item);
        return State(KnownFlows.Find(k), item);
    }

    private static FlowState State(FlowDefinition? known, GovernanceFlow? custom) =>
        new(custom is { IsActive: true } ? custom.Flow : known ?? custom!.Flow, known, custom);

    private static int FlowTypeOrder(string type) => type switch { FlowType.Bug => 0, FlowType.Us => 1, FlowType.Rca => 2, _ => 3 };

    private static int IndexOf(string key)
    {
        for (var i = 0; i < KnownFlows.All.Count; i++)
            if (KnownFlows.All[i].Key == key) return i;
        return int.MaxValue;
    }

    private static object Snap(GovernanceFlow f) => new { f.Status, f.Revision, Json = f.Json.Length <= 4000 ? f.Json : f.Json[..4000] + "…" };

    private void Changed(GovernanceActor actor, string action, string summary, object? before, GovernanceFlow after) =>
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
