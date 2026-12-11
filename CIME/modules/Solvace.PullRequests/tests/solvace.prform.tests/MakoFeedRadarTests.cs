using System.Text.Json;
using solvace.azure.application.Services;
using solvace.azure.domain.Models;
using solvace.prform.Mako;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// Feed do Mako (2026-12-11): a menção vale pela data do comentário que te chamou (não pela última mexida no card) e o bug de
/// retorno vira "Card de retorno" em vez de "SLA em risco".
/// </summary>
public class MakoFeedRadarTests
{
    private const string MeId = "11111111-2222-3333-4444-555555555555";
    private static readonly DevOpsPersonInfo Me = new("Alex Carlos", "alex.carlos@solvace.com", MeId, null);
    private static readonly DevOpsPersonInfo Aline = new("Aline Lisboa", "aline@solvace.com", "aaaaaaaa-0000-0000-0000-000000000000", null);

    private static DevOpsComment Comment(int id, string html, DevOpsPersonInfo author, int day) =>
        new(id, html, author, new DateTimeOffset(2026, 12, day, 12, 0, 0, TimeSpan.Zero), null, false);

    [Fact]
    public void Connection_data_gives_the_token_owner()
    {
        using var doc = JsonDocument.Parse($$$"""
            {"authenticatedUser":{"id":"{{{MeId.ToUpperInvariant()}}}","providerDisplayName":"Alex Carlos",
             "properties":{"Account":{"$type":"System.String","$value":"alex.carlos@solvace.com"} } } }
            """);
        var me = DevOpsDeskMapping.ParseConnectionUser(doc.RootElement)!;
        Assert.Equal(MeId, me.Id);
        Assert.Equal("Alex Carlos", me.DisplayName);
        Assert.Equal("alex.carlos@solvace.com", me.UniqueName);
        using var anon = JsonDocument.Parse("""{"authenticatedUser":{"id":"00000000-0000-0000-0000-000000000000"}}""");
        Assert.Null(DevOpsDeskMapping.ParseConnectionUser(anon.RootElement));
    }

    [Fact]
    public void The_mention_is_the_newest_comment_that_calls_me_not_the_newest_comment()
    {
        var comments = new[]
        {
            Comment(5, "<p>QA aprovado</p>", Aline, 9),
            Comment(4, $"<p>Oi <a href=\"#\" data-vss-mention=\"version:2.0,{MeId}\">@Alex Carlos</a></p>", Me, 8),
            Comment(3, $"<p>Por favor priorizem <a href=\"#\" data-vss-mention=\"version:2.0,{MeId}\">@Alex Carlos</a></p>", Aline, 8),
            Comment(2, "<p>@Amanda Gomes veja</p>", Aline, 7)
        };
        var c = MakoRadar.LastMention(comments, Me);
        Assert.Equal(3, c!.Id);
    }

    [Fact]
    public void Mention_by_name_counts_when_the_id_is_not_in_the_html()
    {
        Assert.True(MakoRadar.MentionsMe("<p>Pode ver, @alex carlos?</p>", Me));
        Assert.False(MakoRadar.MentionsMe("<p>@Amanda Gomes pode ver?</p>", Me));
        Assert.True(MakoRadar.MentionsMe("<a data-vss-mention=\"version:2.0,x\">@Amanda</a>", null));
        Assert.False(MakoRadar.MentionsMe("<p>sem menção</p>", null));
    }

    [Fact]
    public void Excerpt_shows_the_ask_around_the_mention()
    {
        var html = "<p>Hi Team,</p><p>" + new string('x', 300) + " Could you please review the video and prioritize this ticket?</p>" +
                   "<p>@Amanda Gomes @Alex Carlos @Liza Peixoto</p>";
        var excerpt = MakoRadar.MentionExcerpt(html, Me);
        Assert.Contains("@Alex Carlos", excerpt);
        Assert.Contains("prioritize this ticket", excerpt);
        Assert.StartsWith("…", excerpt);
        Assert.Equal("Oi @Alex Carlos", MakoRadar.MentionExcerpt("<p>Oi @Alex Carlos</p>", Me));
    }

    private static DevOpsCardDetail Card(DateTimeOffset stateChange, string column = "Ready for fix")
    {
        using var doc = JsonDocument.Parse($$$"""
            {"Microsoft.VSTS.Common.StateChangeDate":"{{{stateChange:O}}}","System.BoardColumn":"{{{column}}}",
             "System.ChangedBy":{"displayName":"Amanda Gomes","uniqueName":"amanda@solvace.com"}}
            """);
        return new DevOpsCardDetail
        {
            Id = 78560, Type = "Bug", Title = "Astrazeneca - Solvace keeps Loading", State = "Planning (done)",
            Tags = ["ASTRAZENECA", "RETURN"],
            Fields = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
        };
    }

    [Fact]
    public void Return_card_says_where_it_came_back_to_once_per_return()
    {
        var back = DateTimeOffset.UtcNow.AddHours(-4);
        var f = MakoRadar.ReturnFinding(Card(back))!;
        Assert.Equal($"return:78560:{back.ToUnixTimeSeconds()}", f.Signature);
        Assert.StartsWith("Voltou para Planning (done) · Ready for fix há 4 h por Amanda Gomes", f.Detail);
        Assert.True(f.Event);
        Assert.Equal(back.ToUnixTimeSeconds(), f.At!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public void Return_card_that_came_back_long_ago_is_not_news()
    {
        Assert.Null(MakoRadar.ReturnFinding(Card(DateTimeOffset.UtcNow.AddDays(-30))));
    }
}
