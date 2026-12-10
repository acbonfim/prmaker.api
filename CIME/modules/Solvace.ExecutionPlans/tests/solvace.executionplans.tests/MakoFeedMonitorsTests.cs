using solvace.executionplans.domain.Entities;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// Feed e monitores do Mako (2026-12-10): o monitor é estreitado por filtros (área, lane, coluna, tags) em vez de desligado, e
/// mexida nova num card em que te mencionaram é novidade (a revisão do achado muda).
/// </summary>
public class MakoFeedMonitorsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Monitor_filters_go_before_order_by_and_quotes_are_escaped()
    {
        var wiql = MakoCatalog.MonitorWiql(MakoCatalog.UnassignedTemplate, new MakoTaskOptions
        {
            AreaPath = "Solvace Product Improvement\\Product Development Team", BoardLane = "squad sustain", Tags = ["o'neil"]
        })!;
        var order = wiql.IndexOf(" ORDER BY ", StringComparison.Ordinal);
        Assert.True(order > 0);
        var where = wiql[..order];
        Assert.Contains("[System.AreaPath] UNDER 'Solvace Product Improvement\\Product Development Team'", where);
        Assert.Contains("[System.BoardLane] = 'squad sustain'", where);
        Assert.Contains("[System.Tags] CONTAINS 'o''neil'", where);
        Assert.Contains("[System.AssignedTo] = ''", where);
    }

    [Fact]
    public void Without_filters_the_wiql_is_the_same()
    {
        Assert.Equal(MakoCatalog.MonitorWiql(MakoCatalog.MentionsTemplate), MakoCatalog.MonitorWiql(MakoCatalog.MentionsTemplate, new MakoTaskOptions()));
        Assert.Equal(MakoCatalog.MonitorWiql(MakoCatalog.SlaTemplate), MakoCatalog.MonitorWiql(MakoCatalog.SlaTemplate, null));
    }

    [Fact]
    public void Options_are_normalized_and_described()
    {
        var o = new MakoTaskOptions { BoardLane = "  squad sustain ", AreaPath = " ", Tags = ["a", "A", " "] }.Normalized();
        Assert.Equal("squad sustain", o.BoardLane);
        Assert.Null(o.AreaPath);
        Assert.Equal(["a"], o.Tags);
        Assert.True(o.HasCardFilters);
        Assert.Equal("lane squad sustain · tags a", o.Describe());
        Assert.True(new MakoTaskOptions { Tags = [" "] }.Normalized().IsEmpty);
    }

    [Fact]
    public void Task_keeps_the_lane_filter()
    {
        var task = new MakoTask(Guid.NewGuid(), "Alex", MakoCatalog.UnassignedTemplate, Now);
        task.SetOptions(new MakoTaskOptions { BoardLane = "squad sustain" }, Now);
        Assert.Equal("squad sustain", task.Options().BoardLane);
        task.SetOptions(new MakoTaskOptions(), Now);
        Assert.Null(task.Options().BoardLane);
    }

    [Fact]
    public void A_new_revision_of_the_same_finding_is_news_once()
    {
        var task = new MakoTask(Guid.NewGuid(), "Alex", MakoCatalog.MentionsTemplate, Now);
        Assert.True(task.MarkSeen("mention:78560@100"));
        Assert.False(task.MarkSeen("mention:78560@100"));
        Assert.True(task.MarkSeen("mention:78560@200"));
    }
}
