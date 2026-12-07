using solvace.governance.domain.Flows;
using Xunit;

namespace solvace.governance.tests;

/// <summary>0122: nos fluxos com PR, o pedido de aprovação no Teams vem logo depois de cada PR (automático, do PRMake).</summary>
public class TeamsFlows0122Tests
{
    [Fact]
    public void Every_flow_with_pr_has_the_teams_approval_right_after_it()
    {
        var withPr = KnownFlows.All.Where(f => f.Stages.Any(s => s.Key == "pr-*")).ToList();
        Assert.Equal(5, withPr.Count);
        foreach (var flow in withPr)
        {
            var keys = flow.Stages.Select(s => s.Key).ToList();
            var approval = keys.IndexOf("aprovacao-teams-*");
            Assert.True(approval > 0, flow.Key);
            Assert.Equal("pr-*", keys[approval - 1]);
            var stage = flow.Stages[approval];
            Assert.Equal(FlowExecutor.Auto, stage.Executor);
            Assert.Equal("aprovacao-teams-*", flow.StageFor("aprovacao-teams-master")!.Key);
        }
    }

    [Fact]
    public void Other_teams_notices_are_a_known_detour_not_automatic()
    {
        foreach (var key in new[] { "bug-codigo-qa", "bug-script-chamado", "bug-nao-reproduz", "rca-documento" })
            Assert.Contains(KnownFlows.Find(key)!.Detours, d => d.When.Contains("Teams") && d.Then.Contains("teams-message"));
        Assert.DoesNotContain(KnownFlows.Find("bug-orientacao")!.Stages, s => s.Key.StartsWith("aprovacao-teams", StringComparison.Ordinal));
    }
}
