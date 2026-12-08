using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;
using solvace.governance.domain.Flows;
using solvace.prform.Execution;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// Card 79912: correção com código no revamp-backend (só PR para development) foi direto para Test in Production. Código
/// passa pelo QA em todo repositório: Dev Test in QA → a pessoa valida → Ready for QA; o Claude não move para Test in Production.
/// </summary>
public class CodeAlwaysQa79912Tests
{
    [Fact]
    public void Flow_without_qa_branch_still_waits_for_the_person_in_qa()
    {
        var flow = KnownFlows.Find("bug-codigo-sem-qa")!;
        var keys = flow.Stages.Select(s => s.Key).ToList();

        Assert.True(keys.IndexOf("preparar-fechamento") < keys.IndexOf("validar-qa"));
        Assert.True(keys.IndexOf("validar-qa") < keys.IndexOf("fechar-card"));
        Assert.Equal(FlowExecutor.User, flow.Stages.Single(s => s.Key == "validar-qa").Executor);
        Assert.Equal("Ready for QA", flow.Stages.Single(s => s.Key == "fechar-card").DevopsState);
        Assert.DoesNotContain(flow.Stages, s => s.DevopsState == "Test in Production");
        Assert.Contains(flow.Detours, d => d.When.StartsWith("Validação em QA falhou", StringComparison.Ordinal));
    }

    [Fact]
    public void No_code_flow_ends_in_test_in_production()
    {
        foreach (var flow in KnownFlows.All.Where(f => f.Type == FlowType.Bug && f.Stages.Any(s => s.Kind == "code")))
            Assert.DoesNotContain(flow.Stages, s => s.DevopsState == "Test in Production");
    }

    private static ExecutionPlanResponse Plan(string stepKind, string stepStatus, string? prStatus = null) => new()
    {
        Steps = [new ExecutionStepResponse { Key = "s", Kind = stepKind, Status = stepStatus }],
        Links = prStatus is null ? [] : [new ExecutionLinkResponse { Kind = ExecutionLinkKind.PullRequest, Status = prStatus }]
    };

    [Fact]
    public void Card_with_code_is_detected()
    {
        Assert.True(CodeCardQa.HasCode([Plan(ExecutionStepKind.Code, ExecutionStatus.Completed)]));
        Assert.True(CodeCardQa.HasCode([Plan(ExecutionStepKind.PullRequest, ExecutionStatus.Running, ExecutionLinkStatus.Merged)]));
    }

    [Fact]
    public void Card_without_code_can_go_to_test_in_production()
    {
        Assert.False(CodeCardQa.HasCode([]));
        Assert.False(CodeCardQa.HasCode([Plan(ExecutionStepKind.Ticket, ExecutionStatus.Completed)]));
        Assert.False(CodeCardQa.HasCode([Plan(ExecutionStepKind.Code, ExecutionStatus.Cancelled, ExecutionLinkStatus.Closed)]));
    }
}
