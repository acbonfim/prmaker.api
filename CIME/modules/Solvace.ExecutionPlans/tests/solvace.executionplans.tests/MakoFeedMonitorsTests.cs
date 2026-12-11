using solvace.executionplans.application;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;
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

    // ── Avisos antigos (2026-12-11): menção é acontecimento, não situação ─────────────────────────────

    private static MakoFeedItem Item(DateTimeOffset at, int priority = MakoPriority.High) =>
        new(Guid.NewGuid(), MakoValues.FeedKind.Notice, "Te mencionaram no #79912", null, at, signature: "mention:79912", priority: priority);

    [Fact]
    public void An_old_mention_does_not_come_back_when_someone_else_touches_the_card()
    {
        // Menção em 08/12, item no feed desde 10/12: a revisão "nova" (formato antigo → id do comentário) é mais velha que o item.
        var item = Item(Now);
        var f = new MakoFinding("mention:79912", "79912", "Gerdau", null, MakoPriority.High, Revision: "123",
            At: new DateTimeOffset(2026, 12, 8, 21, 59, 0, TimeSpan.Zero), Event: true);
        Assert.False(MakoApplication.ShouldBump(item, f, revised: true, Now.AddHours(13)));
    }

    [Fact]
    public void A_new_mention_in_the_same_card_comes_back_once()
    {
        var item = Item(Now);
        var f = new MakoFinding("mention:79912", "79912", "Gerdau", null, MakoPriority.High, Revision: "124", At: Now.AddHours(3), Event: true);
        Assert.True(MakoApplication.ShouldBump(item, f, revised: true, Now.AddHours(4)));
        Assert.False(MakoApplication.ShouldBump(item, f, revised: false, Now.AddHours(4)));
    }

    [Fact]
    public void An_event_never_comes_back_by_the_priority_clock_but_a_situation_does()
    {
        var item = Item(Now);
        var later = Now.AddDays(1);
        var mention = new MakoFinding("mention:79912", "79912", "Gerdau", null, MakoPriority.High, Event: true);
        var sla = new MakoFinding("sla:78560", "78560", "AZ", null, MakoPriority.High);
        Assert.True(item.DueForBump(later));
        Assert.False(MakoApplication.ShouldBump(item, mention, revised: false, later));
        Assert.True(MakoApplication.ShouldBump(item, sla, revised: false, later));
    }

    [Fact]
    public void A_resolved_event_reappears_without_coming_to_the_front()
    {
        var item = Item(Now);
        item.Resolve(Now.AddHours(1));
        var back = new MakoFinding("return:78560:1", "78560", "AZ", null, MakoPriority.High, Event: true);
        Assert.False(MakoApplication.ShouldBump(item, back, revised: false, Now.AddHours(2)));
        item.Reopen();
        Assert.Null(item.ResolvedAt);
        Assert.Equal(Now, item.BumpedAt);
    }

    [Theory]
    [InlineData("ASTRAZENECA; RETURN", true)]
    [InlineData("retorno", true)]
    [InlineData("RETURNED; GERDAU", false)]
    [InlineData("", false)]
    public void Return_tag_marks_the_card(string tags, bool expected) =>
        Assert.Equal(expected, MakoCatalog.IsReturn(tags.Split(';', StringSplitOptions.RemoveEmptyEntries)));

    [Fact]
    public void Mentions_query_reads_the_tags_and_the_window()
    {
        Assert.Contains($"@today - {MakoCatalog.MentionDays}", MakoCatalog.MonitorWiql(MakoCatalog.MentionsTemplate));
        Assert.Contains("System.Tags", MakoCatalog.MonitorFields);
    }

    [Fact]
    public void Return_finding_has_its_own_title()
    {
        var task = new MakoTask(Guid.NewGuid(), "Alex", MakoCatalog.SlaTemplate, Now);
        var (title, _) = MakoApplication.FindingTitle(task, new MakoFinding("return:78560:1", "78560", "AstraZeneca - Solvace keeps Loading", null));
        Assert.Equal("Card de retorno: #78560 AstraZeneca - Solvace keeps Loading", title);
        Assert.StartsWith("SLA em risco", MakoApplication.FindingTitle(task, new MakoFinding("sla:78560", "78560", "AZ", null)).Title);
    }
}
