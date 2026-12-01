using solvace.governance.domain.Flows;

namespace solvace.governance.domain.Entities;

/// <summary>Revisão de um fluxo personalizado (o histórico não se reescreve: voltar é revisão nova).</summary>
public sealed record FlowRevision
{
    public int Revision { get; init; }
    public string Json { get; init; } = string.Empty;
    public string Status { get; init; } = SkillOverrideStatus.Active;
    public string? Reason { get; init; }
    public string Origin { get; init; } = SkillOverrideOrigin.Screen;
    public string By { get; init; } = string.Empty;
    public DateTimeOffset At { get; init; }
}

/// <summary>
/// 0113: fluxo personalizado pela governança (sem deploy). Mesma chave de um fluxo padrão (<see cref="KnownFlows"/>) =
/// substitui o padrão enquanto estiver ativo; chave nova = fluxo criado pela governança. Desligar volta ao padrão (ou
/// some, se não há padrão). Toda mudança é revisão, com quem, quando, por quê e se foi pela tela ou pelo especialista.
/// </summary>
public class GovernanceFlow
{
    public const int MaxJson = 100_000;
    public const int MaxHistory = 50;

    public long Id { get; private set; }
    public string Key { get; private set; } = string.Empty;
    public string Json { get; private set; } = string.Empty;
    public string Status { get; private set; } = SkillOverrideStatus.Active;
    public int Revision { get; private set; } = 1;
    public string? Reason { get; private set; }
    public string Origin { get; private set; } = SkillOverrideOrigin.Screen;
    public DateTimeOffset CreatedAt { get; private set; }
    public string CreatedBy { get; private set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; private set; }
    public string UpdatedBy { get; private set; } = string.Empty;
    public List<FlowRevision> History { get; private set; } = [];

    protected GovernanceFlow() { }

    public GovernanceFlow(FlowDefinition flow, string? reason, string origin, string actor, DateTimeOffset now)
    {
        var normalized = flow.Normalized(flow.Key);
        Key = normalized.Key;
        SetJson(normalized);
        Reason = Clip(reason, GovernanceSkillOverride.MaxReason);
        Origin = SkillOverrideOrigin.IsValid(origin) ? origin : SkillOverrideOrigin.Screen;
        CreatedAt = UpdatedAt = now;
        CreatedBy = UpdatedBy = Clip(actor, 200) ?? "PRMake";
        Snapshot(now);
    }

    public bool IsActive => Status == SkillOverrideStatus.Active;

    public FlowDefinition Flow => FlowDefinition.FromJson(Json) with { Key = Key };

    /// <summary>Fluxo novo = revisão nova (volta a valer se estava desligado).</summary>
    public void Update(FlowDefinition flow, string? reason, string origin, string actor, DateTimeOffset now)
    {
        SetJson(flow.Normalized(Key));
        Status = SkillOverrideStatus.Active;
        Touch(reason, origin, actor, now);
    }

    /// <summary>Desliga a personalização: o padrão volta a valer (fluxo sem padrão some da lista ativa).</summary>
    public void Disable(string? reason, string origin, string actor, DateTimeOffset now)
    {
        if (Status == SkillOverrideStatus.Disabled) return;
        Status = SkillOverrideStatus.Disabled;
        Touch(reason ?? "Voltou ao padrão.", origin, actor, now);
    }

    public void Restore(int revision, string? reason, string origin, string actor, DateTimeOffset now)
    {
        var old = History.FirstOrDefault(h => h.Revision == revision)
                  ?? throw new DomainException($"A revisão {revision} do fluxo {Key} não existe (há {History.Count} no histórico).");
        Json = old.Json;
        Status = old.Status;
        Touch(reason ?? $"Voltou à revisão {revision}.", origin, actor, now);
    }

    private void SetJson(FlowDefinition normalized)
    {
        var json = normalized.ToJson();
        if (json.Length > MaxJson) throw new DomainException($"Fluxo grande demais ({json.Length} caracteres; o máximo é {MaxJson}).");
        Json = json;
    }

    private void Touch(string? reason, string origin, string actor, DateTimeOffset now)
    {
        Revision++;
        Reason = Clip(reason, GovernanceSkillOverride.MaxReason);
        Origin = SkillOverrideOrigin.IsValid(origin) ? origin : SkillOverrideOrigin.Screen;
        UpdatedAt = now;
        UpdatedBy = Clip(actor, 200) ?? "PRMake";
        Snapshot(now);
    }

    private void Snapshot(DateTimeOffset now)
    {
        History.Add(new FlowRevision { Revision = Revision, Json = Json, Status = Status, Reason = Reason, Origin = Origin, By = UpdatedBy, At = now });
        if (History.Count > MaxHistory) History = History.Skip(History.Count - MaxHistory).ToList();
    }

    private static string? Clip(string? value, int max)
    {
        var t = value?.Trim();
        return string.IsNullOrEmpty(t) ? null : t.Length <= max ? t : t[..max];
    }
}
