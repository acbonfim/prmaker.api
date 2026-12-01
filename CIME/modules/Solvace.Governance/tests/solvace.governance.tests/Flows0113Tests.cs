using solvace.governance.application;
using solvace.governance.application.Contracts;
using solvace.governance.domain;
using solvace.governance.domain.Entities;
using solvace.governance.domain.Flows;
using Xunit;

namespace solvace.governance.tests;

/// <summary>0113: fluxos conhecidos (Bug, US, RCA) — o padrão é válido, a validação segura o fluxo e a personalização tem histórico.</summary>
public class Flows0113Tests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Every_known_flow_is_valid_and_keys_are_unique()
    {
        foreach (var f in KnownFlows.All)
        {
            var n = f.Normalized(f.Key);
            Assert.Equal(f.Key, n.Key);
            Assert.NotEmpty(n.Stages);
        }
        Assert.Equal(KnownFlows.All.Count, KnownFlows.All.Select(f => f.Key).Distinct().Count());
        Assert.All(FlowType.All, t => Assert.Contains(KnownFlows.All, f => f.Type == t));
    }

    [Fact]
    public void Ticket_flow_keeps_the_same_ticket_when_the_script_is_refused()
    {
        var flow = KnownFlows.Find("bug-script-chamado")!;
        var ticket = flow.StageFor("chamado-restaurar-rnc")!;
        Assert.Equal(("ticket", FlowExecutor.User), (ticket.Kind, ticket.Executor));
        Assert.Contains(flow.Detours, d => d.When.Contains("recusado") && d.Then.Contains("MESMA etapa do chamado"));
        Assert.Equal("validar-chamado-*", flow.StageFor("validar-chamado-restaurar-rnc")!.Key);
        Assert.Null(flow.StageFor("algo-que-nao-esta-no-fluxo"));
    }

    [Fact]
    public void Validation_refuses_bad_flows()
    {
        var ok = KnownFlows.Find("bug-configuracao")!;
        Assert.Throws<DomainException>(() => ok.Normalized("Chave Ruim"));
        Assert.Throws<DomainException>(() => (ok with { Type = "epico" }).Normalized(ok.Key));
        Assert.Throws<DomainException>(() => (ok with { Stages = [] }).Normalized(ok.Key));
        Assert.Throws<DomainException>(() => (ok with { Stages = [ok.Stages[0], ok.Stages[0]] }).Normalized(ok.Key));
        Assert.Throws<DomainException>(() => (ok with { Stages = [ok.Stages[0] with { Executor = "robo" }] }).Normalized(ok.Key));
        Assert.Throws<DomainException>(() => (ok with { Stages = [ok.Stages[0] with { Kind = "deploy" }] }).Normalized(ok.Key));
        Assert.Throws<DomainException>(() => (ok with { Detours = [new FlowDetour { When = "x", Then = "pode mesclar o PR direto" }] }).Normalized(ok.Key));
        var clean = (ok with { Title = "  Título  ", Stages = [ok.Stages[0] with { Key = " Configurar-* ", Executor = " USER " }] }).Normalized(ok.Key);
        Assert.Equal(("Título", "configurar-*", "user"), (clean.Title, clean.Stages[0].Key, clean.Stages[0].Executor));
    }

    [Fact]
    public void Customization_keeps_history_and_restores()
    {
        var known = KnownFlows.Find("bug-duplicado")!;
        var custom = new GovernanceFlow(known with { Title = "Duplicado (v2)" }, "pedido do time", SkillOverrideOrigin.Screen, "Alex", Now);
        custom.Update(known with { Title = "Duplicado (v3)" }, "ajuste", SkillOverrideOrigin.Specialist, "Alex", Now.AddMinutes(1));
        Assert.Equal((3 - 1, "Duplicado (v3)"), (custom.Revision, custom.Flow.Title));

        custom.Restore(1, null, SkillOverrideOrigin.Screen, "Alex", Now.AddMinutes(2));
        Assert.Equal(("Duplicado (v2)", 3), (custom.Flow.Title, custom.Revision));
        custom.Disable(null, SkillOverrideOrigin.Screen, "Alex", Now.AddMinutes(3));
        Assert.False(custom.IsActive);
        Assert.Equal([1, 2, 3, 4], custom.History.Select(h => h.Revision));
        Assert.Throws<DomainException>(() => custom.Restore(99, null, SkillOverrideOrigin.Screen, "Alex", Now));
    }

    [Fact]
    public async Task Effective_list_overlays_customizations_on_the_defaults()
    {
        var repo = new FakeRepository();
        var app = new GovernanceFlowsApplication(repo, new NullSink(), TimeProvider.System);
        var actor = new GovernanceActor(null, "Alex", ["admin"]);

        var all = await app.ListAsync();
        Assert.Equal(KnownFlows.All.Count, all.Count);
        Assert.Equal(FlowType.Bug, all[0].Flow.Type);
        Assert.Equal(FlowType.Rca, all[^1].Flow.Type);

        var known = KnownFlows.Find("bug-duplicado")!;
        var saved = await app.SaveAsync("bug-duplicado", known with { Title = "Duplicado — confirmar com o cliente" }, "pedido", null, SkillOverrideOrigin.Screen, actor);
        Assert.True(saved.Customized);
        Assert.Equal("Duplicado — confirmar com o cliente", (await app.GetAsync("bug-duplicado"))!.Flow.Title);
        await Assert.ThrowsAsync<FlowConflictException>(() =>
            app.SaveAsync("bug-duplicado", known, "outro", 99, SkillOverrideOrigin.Screen, actor));
        await Assert.ThrowsAsync<DomainException>(() => app.SaveAsync("bug-duplicado", known, " ", null, SkillOverrideOrigin.Screen, actor));
        await Assert.ThrowsAsync<DomainException>(() =>
            app.SaveAsync("bug-duplicado", known with { Type = FlowType.Us }, "tipo", null, SkillOverrideOrigin.Screen, actor));

        var reset = await app.ResetAsync("bug-duplicado", "volta", SkillOverrideOrigin.Screen, actor);
        Assert.False(reset!.Customized);
        Assert.Equal(known.Title, reset.Flow.Title);

        var created = await app.SaveAsync("us-integracao", known with { Key = "x", Type = FlowType.Us, Title = "US de integração" }, "novo", null,
            SkillOverrideOrigin.Specialist, actor);
        Assert.Equal(("custom", "us-integracao"), (created.Source, created.Flow.Key));
        Assert.Contains(await app.ListAsync(), s => s.Flow.Key == "us-integracao");
        var off = await app.ResetAsync("us-integracao", "não precisa", SkillOverrideOrigin.Screen, actor);
        Assert.Equal(SkillOverrideStatus.Disabled, off!.Status);
    }

    private sealed class NullSink : IGovernanceEventSink
    {
        public void Enqueue(GovernanceEventData data) { }
    }

    private sealed class FakeRepository : IGovernanceRepository
    {
        private readonly List<GovernanceFlow> _flows = [];
        private long _id;

        public Task<List<GovernanceFlow>> GetFlowsAsync(CancellationToken ct = default) => Task.FromResult(_flows.ToList());
        public Task<GovernanceFlow?> GetFlowAsync(string key, CancellationToken ct = default) => Task.FromResult(_flows.FirstOrDefault(f => f.Key == key));
        public void AddFlow(GovernanceFlow item)
        {
            typeof(GovernanceFlow).GetProperty(nameof(GovernanceFlow.Id))!.SetValue(item, ++_id);
            _flows.Add(item);
        }
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;

        // O resto do repositório não é usado pelos fluxos.
        private static NotSupportedException No() => new();
        public Task<List<GovernanceRule>> GetRulesAsync(CancellationToken ct = default) => throw No();
        public Task<GovernanceRule?> GetRuleAsync(Guid id, CancellationToken ct = default) => throw No();
        public Task<bool> RuleKeyExistsAsync(string key, CancellationToken ct = default) => throw No();
        public void AddRule(GovernanceRule rule) => throw No();
        public void RemoveRule(GovernanceRule rule) => throw No();
        public Task<List<GovernanceHook>> GetHooksAsync(CancellationToken ct = default) => throw No();
        public Task<GovernanceHook?> GetHookAsync(Guid id, CancellationToken ct = default) => throw No();
        public Task<bool> HookKeyExistsAsync(string key, CancellationToken ct = default) => throw No();
        public void AddHook(GovernanceHook hook) => throw No();
        public void RemoveHook(GovernanceHook hook) => throw No();
        public Task<GovernanceSettings> GetSettingsAsync(CancellationToken ct = default) => throw No();
        public Task<List<GovernanceStandard>> GetStandardsAsync(CancellationToken ct = default) => throw No();
        public Task<GovernanceStandard?> GetStandardAsync(Guid id, CancellationToken ct = default) => throw No();
        public void AddStandard(GovernanceStandard standard) => throw No();
        public void RemoveStandard(GovernanceStandard standard) => throw No();
        public Task<GovernanceStandardDraft?> GetDraftAsync(Guid id, CancellationToken ct = default) => throw No();
        public void AddDraft(GovernanceStandardDraft draft) => throw No();
        public Task<List<GovernanceLesson>> GetLessonsAsync(CancellationToken ct = default) => throw No();
        public Task<GovernanceLesson?> GetLessonAsync(long id, CancellationToken ct = default) => throw No();
        public void AddLesson(GovernanceLesson lesson) => throw No();
        public Task<List<GovernanceLessonSignal>> GetSignalsAsync(string? card, string? status, int take, CancellationToken ct = default) => throw No();
        public Task<GovernanceLessonSignal?> GetSignalAsync(long id, CancellationToken ct = default) => throw No();
        public Task<bool> SignalKeyExistsAsync(string key, CancellationToken ct = default) => throw No();
        public void AddSignal(GovernanceLessonSignal signal) => throw No();
        public Task<List<GovernanceSkillOverride>> GetSkillOverridesAsync(CancellationToken ct = default) => throw No();
        public Task<GovernanceSkillOverride?> GetSkillOverrideAsync(long id, CancellationToken ct = default) => throw No();
        public void AddSkillOverride(GovernanceSkillOverride item) => throw No();
        public void AddEvents(IEnumerable<GovernanceEvent> events) => throw No();
        public Task<(int Total, List<GovernanceEvent> Items)> QueryEventsAsync(GovernanceEventFilter filter, CancellationToken ct = default) => throw No();
        public Task<int> PurgeEventsAsync(DateTimeOffset before, CancellationToken ct = default) => throw No();
    }
}
