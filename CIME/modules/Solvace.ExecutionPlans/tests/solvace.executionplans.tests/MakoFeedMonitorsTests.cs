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

    // ── Ler e resumir os avisos (2026-12-11) ─────────────────────────────────────────────────────────

    private static MakoTask DigestTask()
    {
        var t = MakoCatalog.Template(MakoCatalog.DigestTemplate)!;
        var task = new MakoTask(Guid.NewGuid(), "Alex", t.Key, Now);
        task.Define(t.Title, t.Instruction, t.Kind, new MakoSchedule { Every = t.Every, Hours = t.Hours }, t.Level, true, Now);
        return task;
    }

    [Fact]
    public void The_reader_has_no_clock_and_wakes_when_there_is_something_to_read()
    {
        var task = DigestTask();
        Assert.True(task.IsDigest);
        Assert.Null(task.NextRunAt);
        Assert.False(task.IsDue(Now.AddHours(5)));
        Assert.Equal("Quando chega um aviso de card ou PR", MakoScheduleText.Of(task));

        task.Wake(Now);
        Assert.True(task.IsDue(Now));
        task.Started(null, Now);
        Assert.Null(task.NextRunAt);
        task.Attach(Guid.NewGuid());
        task.Wake(Now.AddMinutes(1));
        Assert.Null(task.NextRunAt);
        task.Finished(MakoValues.RunStatus.Done, Now.AddMinutes(2));
        task.SetEnabled(false, Now.AddMinutes(2));
        task.Wake(Now.AddMinutes(3));
        Assert.Null(task.NextRunAt);
    }

    [Fact]
    public void Reader_is_on_by_default_for_every_profile()
    {
        Assert.Contains(MakoCatalog.DigestTemplate, MakoCatalog.DefaultTemplates(["user"]));
        Assert.Contains(MakoCatalog.DigestTemplate, MakoCatalog.DefaultTemplates(["gestor"]));
        Assert.Equal(MakoRouter.Light, MakoCatalog.Template(MakoCatalog.DigestTemplate)!.Level);
    }

    [Theory]
    [InlineData(MakoCatalog.MentionsTemplate, true)]
    [InlineData(MakoCatalog.UnassignedTemplate, true)]
    [InlineData(MakoCatalog.SlaTemplate, true)]
    [InlineData(MakoCatalog.PrReviewTemplate, true)]
    [InlineData(MakoCatalog.WaitsTemplate, false)]
    [InlineData(MakoCatalog.HoursTemplate, false)]
    public void Only_card_and_pr_notices_are_read(string template, bool expected) =>
        Assert.Equal(expected, MakoCatalog.Digestible(template));

    [Fact]
    public void Digest_is_asked_once_written_and_given_up_after_two_days()
    {
        var item = Item(Now);
        Assert.True(item.NeverDigested);
        Assert.False(item.DigestPending(Now));
        item.AskDigest(Now);
        Assert.True(item.DigestPending(Now.AddHours(1)));
        Assert.False(item.DigestPending(Now.AddDays(3)));
        Assert.False(item.NeverDigested);

        item.SetDigest("  **Aline pede prioridade.**  ", Now.AddHours(1));
        Assert.Equal("**Aline pede prioridade.**", item.Digest);
        Assert.False(item.DigestPending(Now.AddHours(1)));

        var unreadable = Item(Now);
        unreadable.AskDigest(Now);
        unreadable.SetDigest("", Now);
        Assert.Null(unreadable.Digest);
        Assert.False(unreadable.NeverDigested);
        Assert.Equal(MakoFeedItem.MaxDigestLength + 1, Truncated().Length);

        static string Truncated()
        {
            var i = Item(Now);
            i.SetDigest(new string('a', 3000), Now);
            return i.Digest!;
        }
    }

    [Fact]
    public void Feed_response_carries_the_digest()
    {
        var item = Item(Now);
        item.AskDigest(Now);
        Assert.True(MakoFeedItemResponse.From(item, Now).DigestPending);
        item.SetDigest("Resumo", Now);
        var r = MakoFeedItemResponse.From(item, Now);
        Assert.Equal("Resumo", r.Digest);
        Assert.False(r.DigestPending);
    }

    [Fact]
    public void Context_lists_the_notices_to_read()
    {
        var item = new MakoFeedItem(Guid.NewGuid(), MakoValues.FeedKind.Notice, "Te mencionaram no #79912: Gerdau", "Aline te mencionou há 2 h", Now,
            card: "79912", signature: "mention:79912");
        var sb = new System.Text.StringBuilder();
        MakoApplication.AppendDigestQueue(sb, [item]);
        var text = sb.ToString();
        Assert.Contains("## Avisos para ler", text);
        Assert.Contains($"id {item.Id}", text);
        Assert.Contains("card #79912", text);
        Assert.Contains("Aline te mencionou", text);
        var empty = new System.Text.StringBuilder();
        MakoApplication.AppendDigestQueue(empty, []);
        Assert.Contains("Nenhum aviso", empty.ToString());
    }
}
