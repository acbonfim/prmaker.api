using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;
using solvace.executionplans.domain.Responses;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// Card 79738: a conferência depois do job (#1433) foi agendada e logo depois posta "em espera" (externa) — o tique só solta a
/// pendente, a tela mostrava "aguardando/pausada" em vez do relógio e a Situação atual dizia "Nada aguardando; sigo".
/// </summary>
public class ScheduledStep79738Tests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-07T18:10:00Z");
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2026-12-08T13:00:00Z"); // 10:00 em Brasília

    private static ExecutionPlan Plan79738()
    {
        var plan = new ExecutionPlan("79738", "analisar-bug", "Correção", null, Guid.NewGuid(), "Alex", Now, ExecutionPhase.Correction, Guid.NewGuid());
        plan.UpsertSteps([
            new ExecutionStepDefinition { Key = "validar-configuracao", Title = "Conferir no banco de Lima que os erros saíram" },
            new ExecutionStepDefinition { Key = "validar-geracao-amanha", Title = "Conferir a geração normal de 08/12 (depois das 06:15) em Lima", DependsOn = ["validar-configuracao"] },
            new ExecutionStepDefinition { Key = "fechar-card", Title = "Fechamento", DependsOn = ["validar-geracao-amanha"] },
        ], Now);
        plan.CompleteStep("validar-configuracao", "ok", "claude", Now, true);
        plan.UpdateStep("validar-geracao-amanha", ExecutionStatus.Running, null, null, null, null, null, "claude", Now);
        return plan;
    }

    private static ExecutionStep Step(ExecutionPlan plan, string key) => plan.Steps.Single(s => s.Key == key);

    [Fact]
    public void Waiting_on_a_scheduled_step_keeps_it_pending_with_the_time()
    {
        var plan = Plan79738();
        plan.ScheduleStep("validar-geracao-amanha", At, "Alex Carlos", Guid.NewGuid(), Now);

        plan.UpdateStep("validar-geracao-amanha", ExecutionStatus.Waiting, "Aguardando a execução normal do job de 08/12 (06:15)",
            null, null, null, null, "claude", Now, ExecutionWaitingOn.External);
        plan.SetStepWaiting("validar-geracao-amanha", "Aguardando o job", ExecutionWaitingOn.External, "claude", Now, true);

        var step = Step(plan, "validar-geracao-amanha");
        Assert.Equal(ExecutionStatus.Pending, step.Status);
        Assert.Null(step.WaitingOn);
        Assert.True(step.Held);
        Assert.Equal(At, step.ScheduledAt);
        Assert.Equal("Aguardando o job", step.StatusReason);
    }

    [Fact]
    public void Scheduling_again_a_held_step_still_running_puts_it_back_to_pending()
    {
        var plan = Plan79738();
        plan.ScheduleStep("validar-geracao-amanha", At, "Alex Carlos", Guid.NewGuid(), Now);
        // Gravado antes da trava (como no 79738): pausada e em andamento ao mesmo tempo.
        Step(plan, "validar-geracao-amanha").GetType().GetMethod("ChangeStatus", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(Step(plan, "validar-geracao-amanha"), [ExecutionStatus.Waiting, "job", "claude", Now, ExecutionWaitingOn.External]);

        plan.ScheduleStep("validar-geracao-amanha", At, "Especialista", Guid.NewGuid(), Now);

        var step = Step(plan, "validar-geracao-amanha");
        Assert.Equal(ExecutionStatus.Pending, step.Status);
        Assert.True(step.Held);
        Assert.Equal(At, step.ScheduledAt);
    }

    [Fact]
    public void Situation_with_only_a_scheduled_step_says_when_instead_of_nothing_waiting()
    {
        var plan = Plan79738();
        plan.ScheduleStep("validar-geracao-amanha", At, "Alex Carlos", Guid.NewGuid(), Now);

        var s = CardSituation.Build(plan, [], [], [], _ => false, plan.CardNumber);

        Assert.Equal(CardSituationKind.Scheduled, s.Kind);
        Assert.Equal("Agendado", s.Title);
        Assert.Equal(At, s.ScheduledAt);
        Assert.StartsWith("**Agendado para 08/12 às 10:00: Conferir a geração normal de 08/12 (depois das 06:15) em Lima**", s.Markdown);
        Assert.DoesNotContain("Nada aguardando; sigo", s.Markdown);
        Assert.Contains("Em 08/12 às 10:00 faço: conferir a geração normal", s.Next);
        Assert.True(CardSituationKind.PostToDevOps(s, hasComment: false));
    }

    [Fact]
    public void Person_waiting_comes_first_and_the_schedule_is_also_in_progress()
    {
        var plan = Plan79738();
        plan.UpsertSteps([new ExecutionStepDefinition { Key = "configurar", Title = "Configurar a planta", Executor = ExecutionExecutor.User }], Now, replace: false);
        plan.UpdateStep("configurar", ExecutionStatus.Waiting, "Configure a planta", null, null, null, null, "claude", Now, ExecutionWaitingOn.User);
        plan.ScheduleStep("validar-geracao-amanha", At, "Alex Carlos", Guid.NewGuid(), Now);

        var s = CardSituation.Build(plan, [], [], [], _ => false, plan.CardNumber);

        Assert.Equal(CardSituationKind.User, s.Kind);
        Assert.Contains("Agendado", s.AlsoWaiting);
        Assert.Equal(["08/12 às 10:00 — Conferir a geração normal de 08/12 (depois das 06:15) em Lima"], s.Scheduled);
    }

    [Fact]
    public void Situation_by_items_shows_the_scheduled_task()
    {
        var item = new WorkItemResponse
        {
            Id = Guid.NewGuid(), Number = 1500, CardNumber = "79738", Type = WorkItemType.Data, Status = WorkItemStatus.Pending, Title = "Conferir o job",
            Origin = WorkItemOrigin.Specialist, CreatedBy = Guid.NewGuid(), CreatedByName = "Alex Carlos", CreatedAt = Now, UpdatedAt = Now,
            Tasks =
            [
                new WorkTaskResponse { Id = Guid.NewGuid(), Number = 1501, Order = 1, Kind = WorkTaskKind.SqlQuery, Status = WorkTaskStatus.Completed, Title = "Conferir hoje", Executor = ExecutionExecutor.Claude },
                new WorkTaskResponse { Id = Guid.NewGuid(), Number = 1502, Order = 2, Kind = WorkTaskKind.SqlQuery, Status = WorkTaskStatus.Pending, Title = "Conferir depois do job", Executor = ExecutionExecutor.Claude, Held = true, ScheduledAt = At },
            ],
        };

        var s = CardSituation.BuildFromItems("79738", [item]);

        Assert.Equal(CardSituationKind.Scheduled, s.Kind);
        Assert.Equal(At, s.ScheduledAt);
        Assert.StartsWith("**Agendado para 08/12 às 10:00: #1502 Conferir depois do job**", s.Markdown);
    }
}
