using solvace.executionplans.domain.Entities;
using solvace.prform.Mako;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// De quem receber os PRs para revisar: a escolha lista também quem abre PR direto no GitHub (pelo login) e o filtro passa o
/// PR da pessoa escolhida pelo id ou pelo login — antes só quem abriu PR pelo PRMake aparecia (4 nomes) e o resto não tinha
/// como ser escolhido.
/// </summary>
public class PrAuthorsTests
{
    private static readonly Guid Me = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Ana = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Bia = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset T = DateTimeOffset.Parse("2026-12-11T12:00:00Z");

    private static PrInboxItem Pr(string login, Guid? who = null, bool mine = false) =>
        new() { Author = login, AuthorName = login, AuthorUserId = who, CreatedAt = T, Mine = mine };

    [Fact]
    public void Authors_join_prmake_known_logins_and_open_prs_without_repeating()
    {
        var list = PrInbox.MergeAuthors(Me, "me-gh",
            [(Ana, 3, T.AddDays(-2)), (Me, 9, T)],
            new Dictionary<Guid, string> { [Ana] = "ana-gh", [Bia] = "bia-gh", [Me] = "me-gh" },
            [Pr("ana-gh", Ana), Pr("ana-gh", Ana), Pr("caio-gh"), Pr("caio-gh"), Pr("BIA-GH"), Pr("me-gh"), Pr("x", Me, mine: true)]);

        Assert.Equal(3, list.Count);
        var ana = Assert.Single(list, a => a.UserId == Ana);
        Assert.Equal(("ana-gh", 3, 2), (ana.Login, ana.Prs, ana.Open));
        Assert.Contains(list, a => a.UserId == Bia && a.Login == "bia-gh");
        var caio = Assert.Single(list, a => a.UserId is null);
        Assert.Equal(("caio-gh", 2), (caio.Login, caio.Open));
        Assert.DoesNotContain(list, a => a.UserId == Me || a.Login == "me-gh");
    }

    [Fact]
    public void Filter_accepts_by_person_or_by_github_login()
    {
        var opts = new MakoTaskOptions { PrAuthors = [Ana], PrAuthorLogins = ["@Caio-GH", " caio-gh "] }.Normalized();

        Assert.Equal(["Caio-GH"], opts.PrAuthorLogins);
        Assert.True(opts.AcceptsPrAuthor(Ana, "outro"));
        Assert.True(opts.AcceptsPrAuthor(null, "caio-gh"));
        Assert.False(opts.AcceptsPrAuthor(Bia, "bia-gh"));
        Assert.False(opts.AcceptsPrAuthor(null, "dan-gh"));
        Assert.Equal("2 autor(es) de PR", opts.Describe());
    }

    [Fact]
    public void No_author_chosen_lets_everyone_through()
    {
        var opts = new MakoTaskOptions { PrAuthors = [], PrAuthorLogins = [" "] }.Normalized();

        Assert.False(opts.HasPrAuthors);
        Assert.True(opts.IsEmpty);
        Assert.True(opts.AcceptsPrAuthor(null, "qualquer"));
    }
}
