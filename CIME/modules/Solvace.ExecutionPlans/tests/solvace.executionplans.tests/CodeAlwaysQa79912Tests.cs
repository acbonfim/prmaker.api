using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// Card 79912: revamp-backend só tem PR para development, mas a correção passa pelo QA — com todos os PRs mesclados o card
/// vai para Dev Test in QA (antes só o PR da branch de QA movia, e o card acabava em Test in Production).
/// </summary>
public class CodeAlwaysQa79912Tests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-08T19:00:00Z");
    private static readonly Guid PlanId = Guid.NewGuid();

    private static ExecutionLink Pr(int number, string target, string status)
    {
        var link = new ExecutionLink(PlanId, "pr-revamp-unsafecondition", $"https://github.com/electradv/revamp-UnsafeCondition/pull/{number}",
            $"#{number} revamp-UnsafeCondition → {target}", ExecutionLinkKind.PullRequest, false, number, "revamp-UnsafeCondition", target, "PRMake", Now);
        if (status != ExecutionLinkStatus.Open) link.ChangeStatus(status, "GitHub", Now.AddHours(1));
        return link;
    }

    [Fact]
    public void Development_only_pr_merged_puts_the_fix_in_qa()
    {
        var merged = Pr(536, "development", ExecutionLinkStatus.Merged);
        Assert.Same(merged, ExecutionPlanApplication.QaReadyPullRequest([merged], ExecutionQaSettings.Default));
    }

    [Fact]
    public void Development_only_pr_still_open_waits()
    {
        Assert.Null(ExecutionPlanApplication.QaReadyPullRequest([Pr(536, "development", ExecutionLinkStatus.Open)], ExecutionQaSettings.Default));
        Assert.Null(ExecutionPlanApplication.QaReadyPullRequest(
            [Pr(536, "development", ExecutionLinkStatus.Merged), Pr(537, "development", ExecutionLinkStatus.Open)], ExecutionQaSettings.Default));
    }

    [Fact]
    public void With_a_qa_pr_only_its_merge_counts()
    {
        var dev = Pr(10, "development", ExecutionLinkStatus.Merged);
        Assert.Null(ExecutionPlanApplication.QaReadyPullRequest([dev, Pr(11, "qa", ExecutionLinkStatus.Open)], ExecutionQaSettings.Default));
        var qa = Pr(11, "qa", ExecutionLinkStatus.Merged);
        Assert.Same(qa, ExecutionPlanApplication.QaReadyPullRequest([dev, qa], ExecutionQaSettings.Default));
    }

    [Fact]
    public void No_pr_no_move() =>
        Assert.Null(ExecutionPlanApplication.QaReadyPullRequest([], ExecutionQaSettings.Default));
}
