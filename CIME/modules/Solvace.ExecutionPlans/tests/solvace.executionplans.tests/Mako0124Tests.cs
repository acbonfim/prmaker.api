using solvace.executionplans.application;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>0124: ajustes do Mako — de quem receber os PRs para revisar, rascunho da resposta só em tempo real.</summary>
public class Mako0124Tests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-10T13:00:00Z");
    private static readonly Guid Alex = Guid.NewGuid();

    private static MakoTask PrTask()
    {
        var t = new MakoTask(Alex, "Alex", MakoCatalog.PrReviewTemplate, Now);
        t.Define("PRs para revisar", "x", MakoValues.TaskKind.Monitor, new MakoSchedule { Every = MakoValues.Every.Hours, Hours = 1 }, null, true, Now);
        return t;
    }

    [Fact]
    public void Pr_authors_filter_is_saved_without_repeats_and_empty_means_everyone()
    {
        var t = PrTask();
        Assert.Null(t.Options().PrAuthors);
        var bruno = Guid.NewGuid();
        t.SetOptions(new MakoTaskOptions { PrAuthors = [bruno, bruno, Guid.Empty] }, Now);
        Assert.Equal([bruno], t.Options().PrAuthors);
        t.SetOptions(new MakoTaskOptions { PrAuthors = [] }, Now);
        Assert.Null(t.OptionsJson);
        Assert.Null(t.Options().PrAuthors);
    }

    [Fact]
    public void Draft_is_a_realtime_action_and_has_a_cap()
    {
        Assert.Equal("draft", ExecutionPlanRealTimeEvents.CaseActions.Draft);
        Assert.Equal(20_000, ExecutionQueueApplication.MaxDraftLength);
    }
}
