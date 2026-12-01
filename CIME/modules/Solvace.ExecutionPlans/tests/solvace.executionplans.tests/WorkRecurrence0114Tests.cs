using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;
using solvace.executionplans.domain.Responses;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// 0114: item de trabalho recorrente (Mesa de gestão, Ferramentas, criação à mão) — a cada N minutos/horas/dias/semanas/
/// meses; entre as execuções o item fica "recorrente" (nem concluído, nem pendente), cada execução vira uma linha do
/// histórico e dá para cancelar só a próxima ou encerrar a recorrência.
/// </summary>
public class WorkRecurrence0114Tests
{
    // 2026-12-01 (terça) 14:00 em Brasília.
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-01T17:00:00Z");
    private static readonly Guid Alex = Guid.NewGuid();

    private static DateTimeOffset Br(string local) => DateTimeOffset.Parse(local + "-03:00").ToUniversalTime();

    private static WorkItem Loose(params string[] titles)
    {
        var tasks = titles.Select(t => new WorkTaskInput { Title = t, Kind = "devops-query" }).ToList();
        var item = new WorkItem("E12", "task", "Relatório de bugs", null, WorkItemOrigin.User, null, null, tasks, Alex, "Alex", Now);
        typeof(WorkItem).GetProperty(nameof(WorkItem.Number))!.SetValue(item, 3000L);
        var n = 3000L;
        foreach (var t in item.OrderedTasks)
            typeof(WorkItemTask).GetProperty(nameof(WorkItemTask.Number))!.SetValue(t, ++n);
        return item;
    }

    private static WorkItem Daily(DateTimeOffset first, int? maxRuns = null, params string[] titles)
    {
        var item = Loose(titles.Length == 0 ? ["Consultar", "Relatório"] : titles);
        item.SetRecurrence(new WorkRecurrence("day", 1, maxRuns: maxRuns), first, "Alex", Alex, Now);
        return item;
    }

    private static void CompleteAll(WorkItem item, DateTimeOffset at)
    {
        foreach (var t in item.OrderedTasks.ToList())
        {
            item.ApplyTaskAction(t.Number, WorkTaskAction.Start, null, null, null, "claude", at);
            item.ApplyTaskAction(t.Number, WorkTaskAction.Complete, $"feito {t.Title}", null, null, "claude", at);
        }
    }

    // ---------------------------------------------------------------- regra

    [Fact]
    public void Minutes_and_hours_step_from_the_anchor_without_drift()
    {
        var anchor = Br("2026-12-01T14:10");
        var every15 = new WorkRecurrence("minute", 15);
        Assert.Equal(anchor, every15.First(anchor));
        Assert.Equal(Br("2026-12-01T14:25"), every15.NextAfter(anchor, anchor));
        Assert.Equal(Br("2026-12-01T16:10"), every15.NextAfter(anchor, Br("2026-12-01T16:03")));
        var every2h = new WorkRecurrence("horas", 2);
        Assert.Equal(Br("2026-12-02T00:10"), every2h.NextAfter(anchor, Br("2026-12-01T22:10")));
    }

    [Fact]
    public void Less_than_five_minutes_is_refused()
    {
        Assert.Contains("5 minutos", Assert.Throws<DomainException>(() => new WorkRecurrence("minute", 1)).Message);
        Assert.Throws<DomainException>(() => new WorkRecurrence("fortnight", 1));
        Assert.Throws<DomainException>(() => new WorkRecurrence("day", 0));
    }

    [Fact]
    public void Daily_keeps_the_brasilia_time()
    {
        var anchor = Br("2026-12-02T08:00");
        var daily = new WorkRecurrence("day", 1);
        Assert.Equal(Br("2026-12-03T08:00"), daily.NextAfter(anchor, anchor));
        Assert.Equal(Br("2026-12-10T08:00"), daily.NextAfter(anchor, Br("2026-12-09T09:00")));
        Assert.Equal(Br("2026-12-09T08:00"), daily.NextAfter(anchor, Br("2026-12-09T07:59")));
        Assert.Equal("Todo dia às 08:00", daily.Describe(anchor));
    }

    [Fact]
    public void Weekly_on_working_days_skips_the_weekend()
    {
        var weekdays = new WorkRecurrence("week", 1, [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday]);
        var anchor = Br("2026-12-04T08:00"); // sexta
        Assert.Equal(anchor, weekdays.First(anchor));
        Assert.Equal(Br("2026-12-07T08:00"), weekdays.NextAfter(anchor, anchor)); // segunda
        Assert.Equal("Todo dia útil às 08:00", weekdays.Describe(anchor));
        // Âncora num sábado: a primeira é a segunda seguinte.
        Assert.Equal(Br("2026-12-07T08:00"), weekdays.First(Br("2026-12-05T08:00")));
    }

    [Fact]
    public void Every_two_weeks_on_mondays_and_the_plain_weekly()
    {
        var anchor = Br("2026-12-07T09:30"); // segunda
        var biweekly = new WorkRecurrence("week", 2, [DayOfWeek.Monday]);
        Assert.Equal(Br("2026-12-21T09:30"), biweekly.NextAfter(anchor, anchor));
        var weekly = new WorkRecurrence("week", 1);
        Assert.Equal(Br("2026-12-14T09:30"), weekly.NextAfter(anchor, anchor));
        Assert.Equal("Toda seg às 09:30", weekly.Describe(anchor));
    }

    [Fact]
    public void Monthly_on_day_31_falls_on_the_last_day_and_comes_back()
    {
        var anchor = Br("2027-01-31T08:00");
        var monthly = new WorkRecurrence("month", 1);
        var feb = monthly.NextAfter(anchor, anchor);
        Assert.Equal(Br("2027-02-28T08:00"), feb);
        Assert.Equal(Br("2027-03-31T08:00"), monthly.NextAfter(anchor, feb));
        Assert.Equal("Todo mês no dia 31 às 08:00", monthly.Describe(anchor));
    }

    [Fact]
    public void Rule_reads_days_until_and_aliases()
    {
        var rule = WorkRecurrence.From(new WorkRecurrenceInput { Unit = "semanal", Days = ["seg", "qua", "6"], Until = "2027-03-01T00:00" }, Now);
        Assert.Equal(WorkRecurrenceUnit.Week, rule.Unit);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Saturday], rule.Days);
        Assert.Equal(Br("2027-03-01T00:00"), rule.Until);
        Assert.Throws<DomainException>(() => WorkRecurrence.From(new WorkRecurrenceInput { Unit = "day", Until = "2026-11-01T00:00" }, Now));
    }

    // ---------------------------------------------------------------- item

    [Fact]
    public void Recurring_item_is_neither_pending_nor_completed()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first);
        Assert.Equal(WorkItemStatus.Recurring, item.Status);
        Assert.True(item.IsRecurring);
        Assert.Equal(first, item.ScheduledAt);
        Assert.True(item.Editable);
        Assert.NotNull(item.ScheduleBlock); // o agendamento comum não mexe: a recorrência manda
        Assert.Throws<DomainException>(() => item.ClearSchedule("Bia", null, Now));
        var response = WorkItemResponse.From(item);
        Assert.Equal("Todo dia às 08:00", response.Recurrence!.Label);
        Assert.Equal(first, response.Recurrence.NextAt);
    }

    [Fact]
    public void A_run_resets_the_tasks_records_history_and_goes_back_to_recurring()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first);
        var t1 = first.AddMinutes(1);
        item.BeginRun(WorkItemRunTrigger.Schedule, first, "Alex (agendado)", t1);
        Assert.Equal(Br("2026-12-03T08:00"), item.ScheduledAt); // próxima já marcada
        item.MarkQueued(Guid.NewGuid(), "Alex", t1);
        Assert.Equal(WorkItemStatus.Queued, item.Status);
        CompleteAll(item, t1.AddMinutes(3));

        Assert.Equal(WorkItemStatus.Recurring, item.Status);
        Assert.Null(item.CompletedAt);
        Assert.Null(item.ActiveRequestId);
        Assert.False(item.RunOpen);
        var run = Assert.Single(item.Runs);
        Assert.Equal(1, run.Sequence);
        Assert.Equal(WorkItemRunStatus.Completed, run.Status);
        Assert.Equal(first, run.ScheduledFor);
        Assert.Equal(2, run.Tasks.Count);
        Assert.Equal("feito Consultar", run.Tasks[0].Result);

        // Segunda execução: as sub-tarefas recomeçam limpas.
        var second = Br("2026-12-03T08:00");
        item.BeginRun(WorkItemRunTrigger.Schedule, second, "Alex (agendado)", second);
        Assert.All(item.Tasks, t => Assert.Equal(WorkTaskStatus.Pending, t.Status));
        Assert.All(item.Tasks, t => Assert.Null(t.Result));
        Assert.Equal(2, item.RecurrenceRunCount);
    }

    [Fact]
    public void Failed_run_shows_failed_and_the_next_one_still_runs()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first);
        item.BeginRun(WorkItemRunTrigger.Schedule, first, "Alex", first);
        var request = Guid.NewGuid();
        item.MarkQueued(request, "Alex", first);
        item.AttachRequest(request, ExecutionRequestStatus.Running, first);
        item.ApplyTaskAction(3001, WorkTaskAction.Start, null, null, null, "claude", first);
        item.ApplyTaskAction(3001, WorkTaskAction.Fail, "DevOps fora do ar", null, null, "claude", first);

        Assert.Equal(WorkItemStatus.Failed, item.Status);
        var run = Assert.Single(item.Runs);
        Assert.Equal(WorkItemRunStatus.Failed, run.Status);
        Assert.Contains("DevOps fora do ar", run.Summary);
        Assert.True(item.IsRecurring);
        Assert.Equal(Br("2026-12-03T08:00"), item.ScheduledAt);

        item.AttachRequest(request, ExecutionRequestStatus.Done, first.AddMinutes(1));
        var next = Br("2026-12-03T08:00");
        item.BeginRun(WorkItemRunTrigger.Schedule, next, "Alex", next);
        item.MarkQueued(Guid.NewGuid(), "Alex", next);
        CompleteAll(item, next.AddMinutes(2));
        Assert.Equal(WorkItemStatus.Recurring, item.Status);
        Assert.Equal(2, item.Runs.Count);
    }

    [Fact]
    public void Run_that_ends_without_finishing_is_a_failed_run()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first);
        item.BeginRun(WorkItemRunTrigger.Schedule, first, "Alex", first);
        var request = Guid.NewGuid();
        item.MarkQueued(request, "Alex", first);
        item.AttachRequest(request, ExecutionRequestStatus.Running, first);
        item.AttachRequest(request, ExecutionRequestStatus.Expired, first.AddMinutes(30));
        Assert.Equal(WorkItemStatus.Failed, item.Status);
        Assert.Equal(WorkItemRunStatus.Failed, Assert.Single(item.Runs).Status);
    }

    [Fact]
    public void Occurrence_while_the_previous_run_is_busy_is_skipped()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first);
        item.BeginRun(WorkItemRunTrigger.Schedule, first, "Alex", first);
        item.MarkQueued(Guid.NewGuid(), "Alex", first);
        var next = Br("2026-12-03T08:00");
        item.SkipOccurrence("a execução anterior ainda não terminou.", "Alex", next);
        var skipped = Assert.Single(item.Runs);
        Assert.Equal(WorkItemRunStatus.Skipped, skipped.Status);
        Assert.Equal(next, skipped.ScheduledFor);
        Assert.Equal(Br("2026-12-04T08:00"), item.ScheduledAt);
        Assert.True(item.RunOpen); // a execução anterior segue
    }

    [Fact]
    public void Person_cancels_only_the_next_run()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first);
        var at = item.SkipNext("Bia", "feriado", Now);
        Assert.Equal(first, at);
        Assert.Equal(Br("2026-12-03T08:00"), item.ScheduledAt);
        var row = Assert.Single(item.Runs);
        Assert.Equal(WorkItemRunStatus.Cancelled, row.Status);
        Assert.Contains("Bia", row.Summary);
        Assert.True(item.IsRecurring);
        Assert.Equal(WorkItemStatus.Recurring, item.Status);
    }

    [Fact]
    public void Stopping_closes_the_item_like_a_normal_one()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first);
        item.BeginRun(WorkItemRunTrigger.Schedule, first, "Alex", first);
        item.MarkQueued(Guid.NewGuid(), "Alex", first);
        CompleteAll(item, first.AddMinutes(2));
        item.StopRecurrence("Bia", null, first.AddHours(1));
        Assert.False(item.IsRecurring);
        Assert.Null(item.ScheduledAt);
        Assert.Equal(WorkItemStatus.Completed, item.Status);

        // Nunca rodou: volta a ser um item comum pendente.
        var fresh = Daily(first);
        fresh.StopRecurrence("Bia", "não precisa mais", Now);
        Assert.Equal(WorkItemStatus.Pending, fresh.Status);
        Assert.Throws<DomainException>(() => fresh.StopRecurrence("Bia", null, Now));
    }

    [Fact]
    public void Stopping_during_a_run_lets_it_finish_and_close()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first);
        item.BeginRun(WorkItemRunTrigger.Schedule, first, "Alex", first);
        item.MarkQueued(Guid.NewGuid(), "Alex", first);
        item.StopRecurrence("Bia", null, first.AddMinutes(1));
        CompleteAll(item, first.AddMinutes(2));
        Assert.Equal(WorkItemStatus.Completed, item.Status);
        Assert.Equal(WorkItemRunStatus.Completed, Assert.Single(item.Runs).Status);
    }

    [Fact]
    public void Max_runs_ends_the_recurrence_on_the_last_run()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first, maxRuns: 2);
        item.BeginRun(WorkItemRunTrigger.Schedule, first, "Alex", first);
        item.MarkQueued(Guid.NewGuid(), "Alex", first);
        CompleteAll(item, first.AddMinutes(1));
        Assert.Equal(WorkItemStatus.Recurring, item.Status);

        var second = Br("2026-12-03T08:00");
        item.BeginRun(WorkItemRunTrigger.Schedule, second, "Alex", second);
        Assert.False(item.IsRecurring); // era a última
        Assert.Null(item.ScheduledAt);
        item.MarkQueued(Guid.NewGuid(), "Alex", second);
        CompleteAll(item, second.AddMinutes(1));
        Assert.Equal(WorkItemStatus.Completed, item.Status);
        Assert.Equal(2, item.Runs.Count);
    }

    [Fact]
    public void Run_now_keeps_the_next_scheduled_time()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first);
        item.BeginRun(WorkItemRunTrigger.Manual, null, "Bia", Now);
        Assert.Equal(first, item.ScheduledAt);
        Assert.Throws<DomainException>(() => item.BeginRun(WorkItemRunTrigger.Manual, null, "Bia", Now));
    }

    [Fact]
    public void Run_that_could_not_be_queued_is_failed_and_the_next_stays()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first);
        item.BeginRun(WorkItemRunTrigger.Schedule, first, "Alex", first);
        item.AbortRun("você não tem executor ligado", "Alex", first);
        Assert.Equal(WorkItemStatus.Failed, item.Status);
        Assert.Contains("executor", Assert.Single(item.Runs).Summary);
        Assert.False(item.RunOpen);
        Assert.Equal(Br("2026-12-03T08:00"), item.ScheduledAt);
    }

    [Fact]
    public void Cancelling_the_item_ends_the_recurrence_and_the_run()
    {
        var first = Br("2026-12-02T08:00");
        var item = Daily(first);
        item.BeginRun(WorkItemRunTrigger.Schedule, first, "Alex", first);
        item.MarkQueued(Guid.NewGuid(), "Alex", first);
        item.Cancel("não precisa mais", "Bia", first.AddMinutes(1));
        Assert.Equal(WorkItemStatus.Cancelled, item.Status);
        Assert.False(item.IsRecurring);
        Assert.Equal(WorkItemRunStatus.Cancelled, Assert.Single(item.Runs).Status);
    }

    [Fact]
    public void Late_tick_does_not_replay_missed_occurrences()
    {
        var first = Br("2026-12-02T08:00");
        var item = new WorkItem("E12", "task", "Checar", null, WorkItemOrigin.User, null, null,
            [new WorkTaskInput { Title = "x", Kind = "task" }], Alex, "Alex", Now);
        item.SetRecurrence(new WorkRecurrence("hour", 1), first, "Alex", Alex, Now);
        // Executor desligado por 5 horas: a ocorrência das 08:00 roda às 13:05 e a próxima é 14:00, não 09:00.
        var late = Br("2026-12-02T13:05");
        item.BeginRun(WorkItemRunTrigger.Schedule, first, "Alex", late);
        Assert.Equal(Br("2026-12-02T14:00"), item.ScheduledAt);
    }

    [Fact]
    public void Plan_items_do_not_repeat()
    {
        var item = new WorkItem("78794", "fix", "Correção", null, WorkItemOrigin.Correction, null, Guid.NewGuid(),
            [new WorkTaskInput { Title = "x", Kind = "code", StepKey = "c1" }], Alex, "Alex", Now);
        Assert.Throws<DomainException>(() => item.SetRecurrence(new WorkRecurrence("day", 1), Br("2026-12-02T08:00"), "Alex", Alex, Now));
    }
}
