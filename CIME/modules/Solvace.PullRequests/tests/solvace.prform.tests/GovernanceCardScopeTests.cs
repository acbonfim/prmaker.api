using System.Reflection;
using Microsoft.Extensions.Caching.Memory;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;
using solvace.governance.domain;
using solvace.prform.Governance;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// 2026-12-01: a governança vale só para os cards tratados pelo PRMake — o desenvolvimento do próprio PRMake no terminal
/// (sem card, ou com um card que o PRMake não trata) não é avaliado nem entra na trilha.
/// </summary>
public class GovernanceCardScopeTests
{
    private int _planQueries;

    private GovernanceCardScope Scope(params string[] tracked) => new(
        Stub<IExecutionPlanApplication>((m, a) =>
        {
            _planQueries++;
            return Task.FromResult(tracked.Contains((string)a![0]!)
                ? new List<ExecutionPlanSummaryResponse> { new() { CardNumber = (string)a[0]! } }
                : new List<ExecutionPlanSummaryResponse>());
        }),
        Stub<IWorkItemRepository>((m, a) => Task.FromResult(new List<WorkItem>())),
        new MemoryCache(new MemoryCacheOptions()));

    [Fact]
    public async Task Terminal_counts_only_for_cards_the_prmake_handles()
    {
        var scope = Scope("79218");
        Assert.True(await scope.InScopeAsync(GovernanceSource.Hook, 79218, default));
        Assert.False(await scope.InScopeAsync(GovernanceSource.Hook, null, default));    // sem card (ex.: master do PRMake)
        Assert.False(await scope.InScopeAsync(GovernanceSource.Hook, 113, default));     // feature/0113 do PRMake: card sem plano
    }

    [Fact]
    public async Task Sessions_opened_by_the_prmake_always_count()
    {
        var scope = Scope();
        Assert.True(await scope.InScopeAsync(GovernanceSource.Executor, null, default));
        Assert.True(await scope.InScopeAsync(GovernanceSource.Specialist, 113, default));
        Assert.True(await scope.InScopeAsync(GovernanceSource.Mcp, null, default));
        Assert.Equal(0, _planQueries);
    }

    [Fact]
    public async Task Card_lookup_is_cached()
    {
        var scope = Scope("79218");
        for (var i = 0; i < 5; i++) await scope.InScopeAsync(GovernanceSource.Hook, 79218, default);
        for (var i = 0; i < 5; i++) await scope.InScopeAsync(GovernanceSource.Hook, 113, default);
        Assert.Equal(2, _planQueries);
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, WorkItemTemplateRendererTests.StubProxy>();
        ((WorkItemTemplateRendererTests.StubProxy)(object)proxy).Handler = handler;
        return proxy;
    }
}
