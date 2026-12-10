using System.Text.Json;
using solvace.executionplans.application;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// 0123: Mako, o assistente pessoal — chave da conversa (uma por pessoa, não é card), roteador de modelo sem IA, agenda das
/// tarefas (Brasília), feed vivo (prioridade, volta para a frente, resolvido, dispensado), catálogo por perfil e o pacote de
/// contexto enxuto (memórias escolhidas).
/// </summary>
public class Mako0123Tests
{
    // 2026-12-10 (quinta) 10:00 em Brasília.
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-10T13:00:00Z");
    private static readonly Guid Alex = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static DateTimeOffset Br(string local) => DateTimeOffset.Parse(local + "-03:00").ToUniversalTime();

    // ── Chave ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Key_is_one_per_person_and_not_a_card()
    {
        var key = MakoKey.Of(Alex);
        Assert.Equal("MAKO-0f8fad5bd9cb469fa16570867728950e", key);
        Assert.True(MakoKey.TryParse("#mako-0F8FAD5BD9CB469FA16570867728950E", out var owner));
        Assert.Equal(Alex, owner);
        Assert.Equal(key, MakoKey.Normalize("mako-0F8FAD5BD9CB469FA16570867728950E"));
        Assert.Equal(key, CaseChat.NormalizeCard("mako-0F8FAD5BD9CB469FA16570867728950E"));
        Assert.False(OwnerKey.IsCard(key));
        Assert.True(OwnerKey.IsCard("78123"));
        Assert.False(MakoKey.Is("MAKO-123"));
        Assert.False(MakoKey.Is("E123"));
        Assert.True(MakoKey.IsOwner(key, Alex));
        Assert.False(MakoKey.IsOwner(key, Guid.NewGuid()));
    }

    [Fact]
    public void Executor_loads_the_mako_skill_in_the_system_prompt() =>
        Assert.Equal("mako", ExecutionQueueApplication.SpecialistSkillOf(MakoKey.Of(Alex)));

    // ── Roteador ─────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("oi Mako, bom dia!", false, false, MakoRouter.Light)]
    [InlineData("valeu", false, false, MakoRouter.Light)]
    [InlineData("agenda para amanhã às 8h abrir os PRs da release", false, false, MakoRouter.Standard)]
    [InlineData("quais cards estão comigo?", false, false, MakoRouter.Standard)]
    [InlineData("o que diz a regra do kaizen?", true, false, MakoRouter.Standard)]
    [InlineData("monte um relatório dos meus bugs da semana", false, false, MakoRouter.Heavy)]
    [InlineData("investigue por que o SLA estourou", false, false, MakoRouter.Heavy)]
    [InlineData("qualquer coisa", false, true, MakoRouter.Deep)]
    public void Router_picks_the_cheapest_level_that_fits(string text, bool files, bool deep, string expected) =>
        Assert.Equal(expected, MakoRouter.Route(text, deep, files));

    [Fact]
    public void Router_voice_and_long_text()
    {
        Assert.Equal(MakoRouter.Standard, MakoRouter.Route("oi", false, voice: true));
        Assert.Equal(MakoRouter.Heavy, MakoRouter.Route(new string('a', 1300), false));
        Assert.Equal(("haiku", "low"), MakoRouter.Defaults(MakoRouter.Light));
        Assert.Equal(("opus", "high"), MakoRouter.Defaults(MakoRouter.Deep));
    }

    [Fact]
    public void Request_keeps_the_heaviest_route()
    {
        var r = new ExecutionRequest(MakoKey.Of(Alex), ExecutionRequestKind.Specialist, ExecutionRequestSource.Case, Alex, "Alex", Alex, "Alex",
            null, null, null, null, false, Now);
        r.SetRoute(MakoRouter.Heavy, Now);
        r.SetRoute(MakoRouter.Light, Now);
        Assert.Equal(MakoRouter.Heavy, r.Route);
        r.SetRoute(MakoRouter.Deep, Now);
        Assert.Equal(MakoRouter.Deep, r.Route);
    }

    // ── Agenda ───────────────────────────────────────────────────────────────────────────────────

    private static MakoTask Task(string kind, MakoSchedule schedule, string? template = null)
    {
        var t = new MakoTask(Alex, "Alex", template, Now);
        t.Define("Tarefa", "Fazer algo", kind, schedule, null, true, Now);
        return t;
    }

    [Fact]
    public void Once_task_runs_at_the_time_and_turns_off()
    {
        var t = Task(MakoValues.TaskKind.Once, new MakoSchedule { At = Br("2026-12-11T08:00:00") });
        Assert.Equal(Br("2026-12-11T08:00:00"), t.NextRunAt);
        Assert.False(t.IsDue(Now));
        Assert.True(t.IsDue(Br("2026-12-11T08:00:00")));
        t.Started(Guid.NewGuid(), Br("2026-12-11T08:00:00"));
        Assert.False(t.Enabled);
        Assert.Null(t.NextRunAt);
    }

    [Fact]
    public void Once_task_in_the_past_is_refused()
    {
        var t = new MakoTask(Alex, "Alex", null, Now);
        Assert.Throws<DomainException>(() =>
            t.Define("x", "y", MakoValues.TaskKind.Once, new MakoSchedule { At = Br("2026-12-09T08:00:00") }, null, true, Now));
    }

    [Fact]
    public void Weekdays_skip_the_weekend_in_brasilia()
    {
        // Sexta 18:30 → próxima é segunda 08:30.
        var friday = Br("2026-12-11T18:30:00");
        var t = new MakoTask(Alex, "Alex", null, friday);
        t.Define("Resumo", "x", MakoValues.TaskKind.Recurring, new MakoSchedule { Every = MakoValues.Every.Weekdays, Time = "08:30" }, null, true, friday);
        Assert.Equal(Br("2026-12-14T08:30:00"), t.NextRunAt);
    }

    [Fact]
    public void Daily_today_if_still_ahead_and_advances_after_running()
    {
        var t = Task(MakoValues.TaskKind.Recurring, new MakoSchedule { Every = MakoValues.Every.Daily, Time = "17:30" });
        Assert.Equal(Br("2026-12-10T17:30:00"), t.NextRunAt);
        t.Started(Guid.NewGuid(), Br("2026-12-10T17:30:00"));
        Assert.Equal(Br("2026-12-11T17:30:00"), t.NextRunAt);
        Assert.True(t.Enabled);
    }

    [Fact]
    public void Weekly_and_skip_next()
    {
        // Segunda (1) e quarta (3) às 08:00; hoje é quinta → próxima segunda.
        var t = Task(MakoValues.TaskKind.Recurring, new MakoSchedule { Every = MakoValues.Every.Weekly, Time = "8h", Weekdays = "3,1" });
        Assert.Equal("1,3", t.Weekdays);
        Assert.Equal("08:00", t.Time);
        Assert.Equal(Br("2026-12-14T08:00:00"), t.NextRunAt);
        t.Skip(Now);
        Assert.Equal(Br("2026-12-16T08:00:00"), t.NextRunAt);
    }

    [Fact]
    public void Every_n_hours_from_the_last_run()
    {
        var t = Task(MakoValues.TaskKind.Monitor, new MakoSchedule { Every = MakoValues.Every.Hours, Hours = 2 }, MakoCatalog.WaitsTemplate);
        Assert.Equal(Now.AddHours(2), t.NextRunAt);
        t.Started(null, Now.AddHours(2));
        Assert.Equal(Now.AddHours(4), t.NextRunAt);
        Assert.Throws<DomainException>(() =>
            t.Define("x", "y", MakoValues.TaskKind.Monitor, new MakoSchedule { Every = MakoValues.Every.Hours, Hours = 0 }, null, true, Now));
    }

    [Fact]
    public void Monitor_remembers_what_it_already_saw()
    {
        var t = Task(MakoValues.TaskKind.Monitor, new MakoSchedule { Every = MakoValues.Every.Hours, Hours = 1 }, MakoCatalog.MentionsTemplate);
        Assert.True(t.MarkSeen("mention:1"));
        Assert.False(t.MarkSeen("mention:1"));
        Assert.True(t.MarkSeen("mention:2"));
    }

    [Theory]
    [InlineData(MakoValues.Every.Weekdays, "08:30", null, null, "Dias úteis às 08:30")]
    [InlineData(MakoValues.Every.Hours, null, null, 2, "A cada 2 horas")]
    [InlineData(MakoValues.Every.Weekly, "08:00", "1,5", null, "Toda seg, sex às 08:00")]
    public void Schedule_text(string every, string? time, string? weekdays, int? hours, string expected) =>
        Assert.Equal(expected, MakoScheduleText.Of(every, time, weekdays, hours));

    // ── Feed vivo ────────────────────────────────────────────────────────────────────────────────

    private static MakoFeedItem Item(int priority, string? signature = "pr:1") =>
        new(Alex, MakoValues.FeedKind.Notice, "PR para revisar", null, Now, "rate_review", signature: signature, priority: priority);

    [Fact]
    public void Urgent_comes_back_every_two_hours_and_is_unread_again()
    {
        var item = Item(MakoPriority.Urgent);
        item.MarkRead(Now);
        Assert.False(item.DueForBump(Now.AddHours(1)));
        Assert.True(item.DueForBump(Now.AddHours(2)));
        item.Bump(Now.AddHours(2));
        Assert.Null(item.ReadAt);
        Assert.Equal(1, item.Bumps);
        Assert.Equal(Now.AddHours(2), item.BumpedAt);
    }

    [Fact]
    public void Low_never_comes_back_and_normal_daily()
    {
        Assert.False(Item(MakoPriority.Low).DueForBump(Now.AddDays(10)));
        Assert.False(Item(MakoPriority.Normal).DueForBump(Now.AddHours(23)));
        Assert.True(Item(MakoPriority.Normal).DueForBump(Now.AddHours(24)));
    }

    [Fact]
    public void Highlight_is_what_is_new_and_matters_read_leaves_and_bump_brings_back()
    {
        var item = Item(MakoPriority.High);
        Assert.True(item.IsHighlight(Now));
        item.MarkRead(Now);
        Assert.False(item.IsHighlight(Now.AddMinutes(1)));   // já vi: sai do destaque (segue no feed)
        item.Bump(Now.AddHours(6));
        Assert.True(item.IsHighlight(Now.AddHours(6)));     // voltou para a frente: não lido, volta ao destaque
        item.Resolve(Now.AddHours(7));
        Assert.False(item.IsHighlight(Now.AddHours(7)));
        Assert.True(Item(MakoPriority.Normal).IsHighlight(Now));   // novidade normal (ex.: menção) também entra
        Assert.False(Item(MakoPriority.Low).IsHighlight(Now));
    }

    [Fact]
    public void Resolved_comes_back_at_once_but_dismissed_never()
    {
        var item = Item(MakoPriority.Normal);
        item.Resolve(Now);
        Assert.True(item.DueForBump(Now.AddMinutes(1)));
        item.Bump(Now.AddMinutes(1));
        Assert.Null(item.ResolvedAt);

        var gone = Item(MakoPriority.Urgent);
        gone.Dismiss(Now);
        Assert.False(gone.DueForBump(Now.AddDays(1)));
        Assert.NotNull(gone.ResolvedAt);
    }

    [Fact]
    public void Suggestion_is_decided_once()
    {
        var s = new MakoFeedItem(Alex, MakoValues.FeedKind.Suggestion, "Posso montar o resumo da sua semana", null, Now, priority: MakoPriority.High,
            action: "Monte o resumo da minha semana");
        Assert.Equal(MakoValues.SuggestionStatus.Open, s.Status);
        s.Decide(true, Now);
        Assert.Equal(MakoValues.SuggestionStatus.Accepted, s.Status);
        Assert.Throws<DomainException>(() => s.Decide(false, Now));
        Assert.Throws<DomainException>(() => Item(1).Decide(true, Now));
    }

    [Fact]
    public void Widget_must_be_an_object_and_small()
    {
        var widget = JsonSerializer.SerializeToElement(new { type = "countdown", at = "2026-12-13T00:00:00-03:00", title = "Fatura" });
        var item = new MakoFeedItem(Alex, MakoValues.FeedKind.Reminder, "Fatura", null, Now, widget: widget);
        Assert.Contains("countdown", item.WidgetJson);
        var big = JsonSerializer.SerializeToElement(new { type = "list", text = new string('x', MakoFeedItem.MaxWidgetLength) });
        Assert.Throws<DomainException>(() => new MakoFeedItem(Alex, MakoValues.FeedKind.Notice, "x", null, Now, widget: big));
    }

    [Fact]
    public void Monitor_titles_by_template()
    {
        var t = Task(MakoValues.TaskKind.Monitor, new MakoSchedule { Every = MakoValues.Every.Hours, Hours = 2 }, MakoCatalog.WaitsTemplate);
        var (title, icon) = MakoApplication.FindingTitle(t, new MakoFinding("wait:1", "79807", "aguardando o chamado", null));
        Assert.Equal("Você está travado aguardando o chamado — card 79807", title);
        Assert.Equal("pending_actions", icon);

        var w = Task(MakoValues.TaskKind.Monitor, new MakoSchedule { Every = MakoValues.Every.Hours, Hours = 1 }, MakoCatalog.WaitingTemplate);
        Assert.StartsWith("Responderam o #78794", MakoApplication.FindingTitle(w, new MakoFinding("waiting-reply:78794:1", "78794", "Erro no Kaizen", null)).Title);
        Assert.StartsWith("Aguardando o cliente: #78794", MakoApplication.FindingTitle(w, new MakoFinding("waiting:78794:1", "78794", "Erro no Kaizen", null)).Title);
    }

    // ── Catálogo e perfil ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Defaults_adapt_to_the_profile()
    {
        Assert.Equal(MakoCatalog.Dev, MakoCatalog.ProfileOf(["user"]));
        Assert.Equal(MakoCatalog.Management, MakoCatalog.ProfileOf(["management"]));
        Assert.Equal(MakoCatalog.Dev, MakoCatalog.ProfileOf(["user", "gestor"]));

        var dev = MakoCatalog.DefaultTemplates(["user"]);
        Assert.Contains(MakoCatalog.WaitingTemplate, dev);
        Assert.Contains(MakoCatalog.IdeasTemplate, dev);
        Assert.DoesNotContain(MakoCatalog.PrReviewTemplate, dev);

        var reviewer = MakoCatalog.DefaultTemplates(["support"]);
        Assert.Equal(MakoCatalog.PrReviewTemplate, reviewer[0]);

        var management = MakoCatalog.DefaultTemplates(["management"]);
        Assert.Contains(MakoCatalog.UnassignedTemplate, management);
        Assert.DoesNotContain(MakoCatalog.WaitingTemplate, management);
    }

    [Fact]
    public void Catalog_is_consistent()
    {
        Assert.Equal(MakoCatalog.Templates.Count, MakoCatalog.Templates.Select(t => t.Key).Distinct().Count());
        foreach (var t in MakoCatalog.Templates)
        {
            Assert.Contains(t.Kind, MakoValues.TaskKind.All);
            Assert.Contains(t.Level, MakoRouter.Levels);
            // Monitor do catálogo roda no servidor (sem IA): precisa de radar, lembrete ou consulta.
            if (t.Kind == MakoValues.TaskKind.Monitor)
                Assert.True(MakoCatalog.IsServerMonitor(t.Key), t.Key);
            Assert.True(t.Description.Length <= 300, t.Key);
        }
        foreach (var key in new[] { MakoCatalog.UnassignedTemplate, MakoCatalog.WaitingTemplate, MakoCatalog.StaleTemplate, MakoCatalog.MentionsTemplate })
            Assert.StartsWith("SELECT [System.Id] FROM WorkItems", MakoCatalog.MonitorWiql(key));
        Assert.Contains("@RecentMentions", MakoCatalog.MonitorWiql(MakoCatalog.MentionsTemplate));
        foreach (var c in MakoCatalog.Connectors)
            Assert.All(c.Needs, n => Assert.Equal(MakoValues.PermissionScope.Machine, MakoCatalog.Permission(n)!.Scope));
        Assert.True(MakoCatalog.IsRealtimeMonitor(MakoCatalog.PrReviewTemplate));
        Assert.True(MakoCatalog.ResolvesWhenGone(MakoCatalog.PrReviewTemplate));
        Assert.False(MakoCatalog.ResolvesWhenGone(MakoCatalog.MentionsTemplate));
    }

    [Fact]
    public void Device_permissions_by_scope()
    {
        var browser = new MakoDevicePermission(Alex, "chrome-mac", MakoValues.PermissionScope.Browser, Now);
        browser.Report("Chrome no Mac", [("microphone", "granted"), ("camera", "denied")], Now);
        Assert.Equal(MakoValues.PermissionState.Granted, browser.Permissions()["microphone"].State);
        var changedAt = browser.Permissions()["microphone"].ChangedAt;
        browser.Report(null, [("microphone", "granted")], Now.AddHours(1));
        Assert.Equal(changedAt, browser.Permissions()["microphone"].ChangedAt);
        // Permissão da máquina não entra no navegador (e vice-versa).
        Assert.Throws<DomainException>(() => browser.Report(null, [("calendar", "granted")], Now));
        Assert.Throws<DomainException>(() => browser.Report(null, [("microphone", "talvez")], Now));
    }

    // ── Contexto enxuto ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Context_takes_pinned_and_matching_memories_only()
    {
        var all = new List<MakoMemory>
        {
            new(Alex, "Prefere respostas em tópicos", MakoValues.MemoryKind.Preference, true, MakoValues.MemorySource.Person, Now),
            new(Alex, "Cuida do módulo Kaizen", MakoValues.MemoryKind.Responsibility, false, MakoValues.MemorySource.Mako, Now),
            new(Alex, "Daily às 10:30", MakoValues.MemoryKind.Routine, false, MakoValues.MemorySource.Mako, Now),
            new(Alex, "Time Sustain", MakoValues.MemoryKind.Fact, false, MakoValues.MemorySource.Mako, Now)
        };
        var picked = MakoApplication.PickMemories(all, "o que mudou no kaizen hoje?");
        Assert.Contains(picked, m => m.Text.StartsWith("Prefere"));
        Assert.Contains(picked, m => m.Text.Contains("Kaizen"));
        Assert.DoesNotContain(picked, m => m.Text.StartsWith("Time"));
    }

    [Fact]
    public void Welcome_is_by_profile()
    {
        var dev = MakoApplication.WelcomeText(new MakoActor(Alex, "Alex Carlos", ["user", "support"]));
        Assert.StartsWith("Oi, Alex! Eu sou o **Mako**", dev);
        Assert.Contains("Waiting for more information", dev);
        Assert.Contains("PRs abertos no PRMake para revisar", dev);
        var mgmt = MakoApplication.WelcomeText(new MakoActor(Alex, "Bia", ["management"]));
        Assert.Contains("sem dono", mgmt);
        Assert.DoesNotContain("PRs abertos", mgmt);
    }
}
