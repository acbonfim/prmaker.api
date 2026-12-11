using System.Text.Json;
using solvace.github.application.Services;
using solvace.prform.Mako;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0133: caixa de PRs — card pelo nome da branch/título, revisões (a última de cada pessoa), assinatura e repositórios do vigia.</summary>
public class PrInbox0133Tests
{
    [Theory]
    [InlineData("hotfix/78123", null, "78123")]
    [InlineData("bugfix/78123-ajuste", null, "78123")]
    [InlineData("feature/79001", null, "79001")]
    [InlineData("refs/heads/fix/80284", null, "80284")]
    [InlineData("main", "AB#77988 corrige a tela", "77988")]
    [InlineData("chore/deps", "Atualiza pacotes", null)]
    public void Card_comes_from_branch_or_title(string branch, string? title, string? card) =>
        Assert.Equal(card, PrInbox.CardOf(branch, title));

    [Fact]
    public void Last_review_of_each_person_wins()
    {
        using var doc = JsonDocument.Parse("""
            [
              {"user":{"login":"ana"},"state":"CHANGES_REQUESTED"},
              {"user":{"login":"ana"},"state":"APPROVED"},
              {"user":{"login":"bia"},"state":"APPROVED"},
              {"user":{"login":"bia"},"state":"COMMENTED"},
              {"user":{"login":"caio"},"state":"COMMENTED"},
              {"user":{"login":"dan"},"state":"CHANGES_REQUESTED"}
            ]
            """);
        var s = GitHubService.SummarizeReviews(doc.RootElement, "bia");
        Assert.Equal(["ana", "bia"], s.ApprovedBy);
        Assert.Equal(["dan"], s.ChangesRequestedBy);
        Assert.Equal(["caio"], s.CommentedBy);
        Assert.Equal("APPROVED", s.Mine);
        Assert.Equal("COMMENTED", GitHubService.SummarizeReviews(doc.RootElement, "caio").Mine);
        Assert.Null(GitHubService.SummarizeReviews(doc.RootElement, "eva").Mine);
    }

    [Fact]
    public void Prmake_pr_keeps_the_old_signature()
    {
        Assert.Equal("pr:42", new PrInboxItem { Repository = "electradv/x", Number = 7, PrId = 42 }.Signature);
        Assert.Equal("gh:prmaker.api#7", new PrInboxItem { Repository = "acbonfim/PRMaker.api", Number = 7 }.Signature);
    }

    [Fact]
    public void Watch_repositories_are_qualified_with_the_owner()
    {
        Assert.Equal(["electradv/edv-solvace-api", "acbonfim/prmaker.api"],
            MakoWatch.Qualify(["edv-solvace-api", "acbonfim/prmaker.api", "EDV-solvace-api", " "], "electradv"));
        Assert.Equal(["acbonfim/prmaker.api"], MakoWatch.Qualify(["edv-solvace-api", "acbonfim/prmaker.api"], null));
    }

    [Fact]
    public void Auto_merge_errors_are_explained()
    {
        Assert.Contains("já pode ser mesclado", GitHubService.AutoMergeMessage("Pull request Pull request is in clean status"));
        Assert.Contains("Allow auto-merge", GitHubService.AutoMergeMessage("Pull request Auto merge is not allowed for this repository"));
    }

    [Fact]
    public void Wake_principal_carries_the_person()
    {
        var id = Guid.NewGuid();
        var p = MakoWatch.Principal(id, "Alex", ["admin", "support"]);
        Assert.Equal(id.ToString(), p.FindFirst("ExternalId")?.Value);
        Assert.True(p.IsInRole("admin"));
        Assert.True(p.Identity!.IsAuthenticated);
        Assert.False(MakoWatch.Principal(Guid.Empty, "x", []).Identity!.IsAuthenticated);
    }
}
