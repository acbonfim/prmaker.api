using System.Text.Json;
using solvace.executionplans.domain.Entities;
using solvace.github.application.Services;
using solvace.github.domain.Responses;
using solvace.prform.Mako;
using Xunit;

namespace solvace.prform.tests;

/// <summary>Os botões da caixa de PRs seguem as regras do GitHub (proteção da branch, permissão, métodos, auto-merge).</summary>
public class PrInboxRulesTests
{
    private static PrInboxItem Pr(bool mine = false, bool draft = false, string? myReview = null, string? autoMerge = null) => new()
    {
        Repository = "electradv/edv-solvace", Number = 7, Target = "development", Mine = mine, Draft = draft, AutoMerge = autoMerge,
        Reviews = new PullRequestReviewSummary { Mine = myReview }
    };

    private static RepositoryMergeInfo Repo(string state, string? decision = null, string permission = "WRITE", bool? autoMerge = true,
        bool squash = true, bool merge = true, bool rebase = false, string? defaultMethod = null) => new()
    {
        AutoMergeAllowed = autoMerge, MergeCommitAllowed = merge, SquashMergeAllowed = squash, RebaseMergeAllowed = rebase,
        DefaultMethod = defaultMethod, ViewerPermission = permission,
        PullRequests = { [7] = new PullRequestMergeInfo { MergeState = state, ReviewDecision = decision } }
    };

    [Fact]
    public void Branch_that_requires_approval_blocks_merge_until_approved()
    {
        var r = PrInboxRules.Of(Pr(), Repo("BLOCKED", "REVIEW_REQUIRED"));
        Assert.False(r.Merge.Ok);
        Assert.Equal("A branch development exige aprovação antes do merge.", r.Merge.Why);
        Assert.True(r.Approve.Ok);
        Assert.True(r.AutoMerge.Ok);
        Assert.Equal(r.Merge.Why, r.Summary);
    }

    [Fact]
    public void Approved_and_clean_merges_and_auto_merge_is_not_needed()
    {
        var r = PrInboxRules.Of(Pr(myReview: "APPROVED"), Repo("CLEAN", "APPROVED"));
        Assert.True(r.Merge.Ok);
        Assert.False(r.Approve.Ok);
        Assert.False(r.AutoMerge.Ok);
        Assert.Equal("Pronto para mesclar", r.Summary);
    }

    [Fact]
    public void Branch_without_review_rule_merges_without_approval()
    {
        var r = PrInboxRules.Of(Pr(), Repo("CLEAN"));
        Assert.True(r.Merge.Ok);
        Assert.Null(r.ReviewDecision);
    }

    [Theory]
    [InlineData("DIRTY", null, "Conflitos com development")]
    [InlineData("BEHIND", "APPROVED", "desatualizada com development")]
    [InlineData("BLOCKED", "APPROVED", "checks obrigatórios")]
    [InlineData("BLOCKED", "CHANGES_REQUESTED", "pedido de mudanças")]
    [InlineData("UNKNOWN", "REVIEW_REQUIRED", "exige aprovação")]
    public void Blocked_states_explain_why(string state, string? decision, string why)
    {
        var r = PrInboxRules.Of(Pr(), Repo(state, decision));
        Assert.False(r.Merge.Ok);
        Assert.Contains(why, r.Merge.Why);
    }

    [Fact]
    public void Unknown_state_without_review_rule_lets_github_decide()
    {
        Assert.True(PrInboxRules.Of(Pr(), Repo("UNKNOWN")).Merge.Ok);
        Assert.True(PrInboxRules.Of(Pr(), null).Merge.Ok);
    }

    [Fact]
    public void Own_pr_cannot_be_approved_nor_changes_requested()
    {
        var r = PrInboxRules.Of(Pr(mine: true), Repo("BLOCKED", "REVIEW_REQUIRED"));
        Assert.False(r.Approve.Ok);
        Assert.False(r.RequestChanges.Ok);
        Assert.True(r.Comment.Ok);
        Assert.True(r.Close.Ok);
    }

    [Fact]
    public void Read_permission_cannot_merge_nor_close_others()
    {
        var r = PrInboxRules.Of(Pr(), Repo("CLEAN", permission: "READ"));
        Assert.False(r.Merge.Ok);
        Assert.False(r.Close.Ok);
        Assert.False(r.AutoMerge.Ok);
        Assert.True(r.Approve.Ok);
    }

    [Fact]
    public void Draft_blocks_approval_and_merge()
    {
        var r = PrInboxRules.Of(Pr(draft: true), Repo("DRAFT"));
        Assert.False(r.Approve.Ok);
        Assert.False(r.Merge.Ok);
        Assert.False(r.AutoMerge.Ok);
    }

    [Fact]
    public void Auto_merge_follows_repository_setting_and_can_always_be_turned_off()
    {
        Assert.Contains("Allow auto-merge", PrInboxRules.Of(Pr(), Repo("BLOCKED", "REVIEW_REQUIRED", autoMerge: false)).AutoMerge.Why);
        var on = PrInboxRules.Of(Pr(autoMerge: "squash"), Repo("BLOCKED", "REVIEW_REQUIRED"));
        Assert.True(on.AutoMerge.Ok);
        Assert.StartsWith("Auto-merge ligado", on.Summary);
    }

    [Fact]
    public void Methods_follow_repository_and_default_is_the_viewers_last()
    {
        var r = PrInboxRules.Of(Pr(), Repo("CLEAN", merge: false, squash: true, rebase: true, defaultMethod: "rebase"));
        Assert.Equal(["squash", "rebase"], r.Methods);
        Assert.Equal("rebase", r.Method);
        Assert.Equal("squash", PrInboxRules.Of(Pr(), Repo("CLEAN", merge: false, defaultMethod: "merge")).Method);
    }

    [Fact]
    public void Merge_info_is_parsed_from_graphql()
    {
        using var doc = JsonDocument.Parse("""
            { "autoMergeAllowed": true, "mergeCommitAllowed": false, "squashMergeAllowed": true, "rebaseMergeAllowed": false,
              "viewerDefaultMergeMethod": "SQUASH", "viewerPermission": "WRITE",
              "pullRequests": { "nodes": [ { "number": 7, "reviewDecision": "REVIEW_REQUIRED", "mergeStateStatus": "BLOCKED", "mergeable": "MERGEABLE" } ] } }
            """);
        var info = GitHubService.ParseMergeInfo(doc.RootElement);
        Assert.Equal("squash", info.DefaultMethod);
        Assert.False(info.MergeCommitAllowed);
        Assert.Equal("BLOCKED", info.PullRequests[7].MergeState);
        Assert.Equal("REVIEW_REQUIRED", info.PullRequests[7].ReviewDecision);
    }
}

/// <summary>Revisão de PR pelo Mako: botões fixos, o recomendado em destaque, PR obrigatório.</summary>
public class CaseChoicePrTests
{
    [Fact]
    public void Pr_choice_has_fixed_buttons_and_highlights_the_recommendation()
    {
        var c = CaseChoice.Create("single", null, [new CaseChoiceOption { Label = "ignorado" }], false, null,
            new CaseChoicePr { Repository = "electradv/edv-solvace", Number = 7, Recommend = "request_changes" });
        Assert.Equal(CaseChoiceMode.Buttons, c.Mode);
        Assert.Equal(["approve", "request-changes", "comment", "close", "none"], c.Options.Select(o => o.Id));
        var rec = Assert.Single(c.Options, o => o.Recommended);
        Assert.Equal("request-changes", rec.Id);
        Assert.Equal(CaseChoiceStyle.Primary, rec.Style);
        Assert.Equal("request-changes", c.Pr!.Recommend);
        Assert.Contains("#7", c.Question);
        Assert.True(CaseChoicePr.IsAction("approve"));
        Assert.False(CaseChoicePr.IsAction("none"));
    }

    [Fact]
    public void Pr_choice_requires_repository_and_number() =>
        Assert.Throws<DomainException>(() => CaseChoice.Create(null, null, null, false, null, new CaseChoicePr { Repository = "", Number = 0 }));
}
