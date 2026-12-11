using solvace.executionplans.application;
using solvace.executionplans.domain.Entities;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// 0133: vigia do relay — quando cada monitor roda (pela agenda, PRs mudaram, cards mudaram, tique da tela), lembrete de reunião
/// que já passou sai do destaque, papéis/login no perfil e a opção de repositórios do monitor de PRs.
/// </summary>
public class MakoWatch0133Tests
{
    private static readonly Guid Alex = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 14, 0, 0, TimeSpan.Zero);

    private static MakoTask Monitor(string template, DateTimeOffset lastRun)
    {
        var t = new MakoTask(Alex, "Alex", template, lastRun);
        t.Define("Monitor", "x", MakoValues.TaskKind.Monitor, new MakoSchedule { Every = MakoValues.Every.Hours, Hours = 4 }, null, true, lastRun);
        t.Started(null, lastRun);
        t.Finished(MakoValues.RunStatus.Quiet, lastRun);
        return t;
    }

    [Fact]
    public void Pr_monitor_runs_when_the_relay_saw_a_pr_change_and_not_on_card_changes()
    {
        var t = Monitor(MakoCatalog.PrReviewTemplate, Now.AddMinutes(-1));
        Assert.True(MakoApplication.ShouldRun(t, Now, new MakoWake(Prs: true, Cards: false)));
        Assert.False(MakoApplication.ShouldRun(t, Now, new MakoWake(Prs: false, Cards: true)));
        // Tique da tela: o intervalo do tempo real (2 min).
        Assert.False(MakoApplication.ShouldRun(t, Now, null));
        Assert.True(MakoApplication.ShouldRun(t, Now.AddMinutes(2), null));
        // Dois wakes no mesmo meio minuto não repetem a consulta.
        Assert.False(MakoApplication.ShouldRun(Monitor(MakoCatalog.PrReviewTemplate, Now.AddSeconds(-10)), Now, new MakoWake(true, false)));
    }

    [Fact]
    public void Card_event_monitors_run_on_card_changes_at_most_every_five_minutes()
    {
        var mentions = Monitor(MakoCatalog.MentionsTemplate, Now.AddMinutes(-6));
        Assert.True(MakoApplication.ShouldRun(mentions, Now, new MakoWake(false, true)));
        Assert.False(MakoApplication.ShouldRun(mentions, Now, new MakoWake(true, false)));
        Assert.False(MakoApplication.ShouldRun(Monitor(MakoCatalog.MentionsTemplate, Now.AddMinutes(-3)), Now, new MakoWake(false, true)));
        // SLA não é acontecimento de card: segue a agenda (4 h).
        Assert.False(MakoApplication.ShouldRun(Monitor(MakoCatalog.SlaTemplate, Now.AddMinutes(-6)), Now, new MakoWake(false, true)));
        Assert.True(MakoApplication.ShouldRun(Monitor(MakoCatalog.SlaTemplate, Now.AddHours(-5)), Now, new MakoWake(false, false)));
    }

    [Fact]
    public void Countdown_ends_at_the_end_or_one_hour_after_the_start()
    {
        Assert.Equal(DateTimeOffset.Parse("2026-12-11T15:30:00Z"),
            MakoApplication.CountdownEnd("""{"type":"countdown","at":"2026-12-11T14:30:00Z","title":"Retro"}"""));
        Assert.Equal(DateTimeOffset.Parse("2026-12-11T15:00:00Z"),
            MakoApplication.CountdownEnd("""{"type":"countdown","at":"2026-12-11T14:30:00Z","end":"2026-12-11T15:00:00Z"}"""));
        Assert.Null(MakoApplication.CountdownEnd("""{"type":"card","card":"1"}"""));
        Assert.Null(MakoApplication.CountdownEnd("não é json"));
        Assert.Null(MakoApplication.CountdownEnd(null));
    }

    [Fact]
    public void Profile_keeps_roles_and_github_login()
    {
        var p = new MakoProfile(Alex, "Alex", Now);
        Assert.True(p.SetRoles(["Support", "admin", " "], Now));
        Assert.Equal("admin,support", p.Roles);
        Assert.False(p.SetRoles(["admin", "support"], Now));
        Assert.Equal(["admin", "support"], p.RoleList());
        Assert.True(p.SetGitHubLogin(" acbonfim ", Now));
        Assert.False(p.SetGitHubLogin("acbonfim", Now));
        Assert.False(p.SetGitHubLogin(null, Now));
        Assert.Equal("acbonfim", p.GitHubLogin);
    }

    [Fact]
    public void Pr_monitor_keeps_the_chosen_repositories()
    {
        var o = new MakoTaskOptions { Repos = [" electradv/prmaker.api ", "electradv/prmaker.api", "", "edv-solvace-api"] }.Normalized();
        Assert.Equal(["electradv/prmaker.api", "edv-solvace-api"], o.Repos);
        Assert.False(o.IsEmpty);
        Assert.Contains("repositórios electradv/prmaker.api, edv-solvace-api", o.Describe());
        Assert.True(new MakoTaskOptions { Repos = [" "] }.Normalized().IsEmpty);
    }
}
