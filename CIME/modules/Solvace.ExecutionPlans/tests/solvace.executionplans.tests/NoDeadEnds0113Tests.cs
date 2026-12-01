using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// 0113, card 79229: o SRE recusou o script no chamado 2706; o especialista refez o script, pulou a etapa do chamado (#1260) e
/// criou outra (#1287) como etapa do Claude — a pessoa ficou sem como avisar que o chamado foi resolvido. Aqui: a etapa do
/// chamado é uma só e da pessoa, pular com substituta religa as dependentes, e toda espera tem saída.
/// </summary>
public class NoDeadEnds0113Tests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-01T14:00:00Z");

    private static ExecutionStepDefinition Def(string key, string kind = ExecutionStepKind.Task, string? executor = ExecutionExecutor.Claude, params string[] dependsOn) =>
        new() { Key = key, Title = key, Kind = kind, Executor = executor, DependsOn = [.. dependsOn] };

    /// <summary>O plano de correção do 79229: script → chamado (pessoa) → conferir → fechar.</summary>
    private static ExecutionPlan Plan79229()
    {
        var plan = new ExecutionPlan("79229", "analisar-bug", "Correção 79229", null, Guid.NewGuid(), "Alex", Now,
            ExecutionPhase.Correction, Guid.NewGuid());
        plan.UpsertSteps([
            Def("preparar-script-restaurar-rnc", ExecutionStepKind.Task),
            Def("chamado-restaurar-rnc", ExecutionStepKind.Ticket, ExecutionExecutor.User, "preparar-script-restaurar-rnc"),
            Def("validar-chamado-restaurar-rnc", ExecutionStepKind.Validation, ExecutionExecutor.Claude, "chamado-restaurar-rnc"),
            Def("fechar-card", ExecutionStepKind.Task, ExecutionExecutor.Claude, "validar-chamado-restaurar-rnc"),
        ], Now);
        plan.UpdateStep("preparar-script-restaurar-rnc", ExecutionStatus.Completed, null, null, null, null, null, "Claude", Now);
        return plan;
    }

    private static ExecutionStep Step(ExecutionPlan plan, string key) => plan.Steps.Single(s => s.Key == key);

    private static ExecutionLink Link(ExecutionPlan plan, string step, string kind, string status, int number = 1)
    {
        var url = kind == ExecutionLinkKind.Ticket ? $"https://solvace.freshservice.com/helpdesk/tickets/{number}" : $"https://github.com/acbonfim/api/pull/{number}";
        var link = new ExecutionLink(plan.Id, step, url, $"#{number}", kind, true, kind == ExecutionLinkKind.PullRequest ? number : null,
            kind == ExecutionLinkKind.PullRequest ? "api" : null, null, "Alex", Now);
        if (status != ExecutionLinkStatus.Open) link.ChangeStatus(status, "Alex", Now);
        return link;
    }

    [Fact]
    public void Second_ticket_step_is_refused_while_the_first_is_open()
    {
        var plan = Plan79229();

        var e = Assert.Throws<DomainException>(() => plan.AddStep(Def("pedido-devolver-o-script", ExecutionStepKind.Ticket, null), null, Now));
        Assert.Contains("chamado-restaurar-rnc", e.Message);
        Assert.Contains("prmake_step", e.Message);
    }

    [Fact]
    public void New_ticket_step_belongs_to_the_person_by_default()
    {
        var plan = Plan79229();
        plan.CancelStep("chamado-restaurar-rnc", "SRE recusou", "Alex", Now);

        var step = plan.AddStep(Def("pedido-devolver-o-script", ExecutionStepKind.Ticket, null), null, Now);

        Assert.Equal(ExecutionExecutor.User, step.Executor);
        Assert.Equal(ExecutionStepKind.Ticket, step.Kind);
    }

    [Fact]
    public void Skipping_with_a_replacement_rewires_the_dependents()
    {
        var plan = Plan79229();
        plan.AddStep(Def("pedido-devolver-o-script", ExecutionStepKind.Task, ExecutionExecutor.User), null, Now);
        // A conferência dependia só do chamado pulado: sem a substituta, ficaria pronta com o chamado novo ainda aberto.
        plan.UpdateStep("pedido-devolver-o-script", ExecutionStatus.Waiting, "Aguardando o chamado", null, null, null, null, "Plano", Now,
            ExecutionWaitingOn.External);
        plan.CancelStep("chamado-restaurar-rnc", "SRE recusou", "Alex", Now, replacedByKey: "pedido-devolver-o-script");

        Assert.Equal(["pedido-devolver-o-script"], Step(plan, "validar-chamado-restaurar-rnc").DependsOn);
        Assert.DoesNotContain(plan.ReadySteps(), s => s.Key == "validar-chamado-restaurar-rnc");
        Assert.Throws<DomainException>(() => plan.CancelStep("fechar-card", "x", "Alex", Now, replacedByKey: "fechar-card"));
    }

    [Fact]
    public void Reshape_fixes_executor_kind_and_dependencies_of_an_unfinished_step()
    {
        var plan = Plan79229();
        plan.AddStep(Def("pedido-devolver-o-script", ExecutionStepKind.Task, ExecutionExecutor.Claude), "validar-chamado-restaurar-rnc", Now);

        plan.ReshapeStep("pedido-devolver-o-script", ExecutionExecutor.User, ExecutionStepKind.Validation, ["preparar-script-restaurar-rnc"], Now);

        var step = Step(plan, "pedido-devolver-o-script");
        Assert.Equal((ExecutionExecutor.User, ExecutionStepKind.Validation), (step.Executor, step.Kind));
        Assert.Equal(["preparar-script-restaurar-rnc"], step.DependsOn);
        Assert.Throws<DomainException>(() => plan.ReshapeStep("pedido-devolver-o-script", null, null, ["nao-existe"], Now));
        // Depender de uma etapa que vem depois quebraria a ordem.
        Assert.Throws<DomainException>(() => plan.ReshapeStep("pedido-devolver-o-script", null, null, ["fechar-card"], Now));
        Assert.Equal(["preparar-script-restaurar-rnc"], Step(plan, "pedido-devolver-o-script").DependsOn);
        Assert.Throws<DomainException>(() => plan.ReshapeStep("preparar-script-restaurar-rnc", ExecutionExecutor.User, null, null, Now));
    }

    [Fact]
    public void Failed_step_can_be_retried_or_skipped()
    {
        var plan = Plan79229();
        plan.UpdateStep("chamado-restaurar-rnc", ExecutionStatus.Running, null, null, null, null, null, "Claude", Now);
        plan.ChangeStatus(ExecutionStatus.Failed, "sem acesso", null, "Claude", true, Now);
        Assert.Equal(ExecutionStatus.Failed, Step(plan, "chamado-restaurar-rnc").Status);

        plan.RetryStep("chamado-restaurar-rnc", "Alex", Now);
        Assert.Equal(ExecutionStatus.Pending, Step(plan, "chamado-restaurar-rnc").Status);
        Assert.Equal(ExecutionStatus.Running, plan.Status);

        plan.UpdateStep("chamado-restaurar-rnc", ExecutionStatus.Failed, "de novo", null, null, null, null, "Claude", Now);
        plan.CancelStep("chamado-restaurar-rnc", "não precisa mais", "Alex", Now);
        Assert.Equal(ExecutionStatus.Cancelled, Step(plan, "chamado-restaurar-rnc").Status);
        Assert.Throws<DomainException>(() => plan.RetryStep("chamado-restaurar-rnc", "Alex", Now));
    }

    [Fact]
    public void Already_resolved_works_on_external_waits_without_an_open_link_but_not_on_answers_or_open_tickets()
    {
        var plan = Plan79229();
        plan.SetStepWaiting("validar-chamado-restaurar-rnc", "sem motivo", ExecutionWaitingOn.External, "Claude", Now, true);
        plan.ResolveStepByUser("validar-chamado-restaurar-rnc", null, "Alex", Now);
        Assert.Equal(ExecutionStatus.Running, Step(plan, "validar-chamado-restaurar-rnc").Status);

        plan.SetStepWaiting("chamado-restaurar-rnc", "Aguardando o chamado #1", ExecutionWaitingOn.External, "Plano", Now, false);
        Assert.Contains("chamado", Assert.Throws<DomainException>(() =>
            plan.ResolveStepByUser("chamado-restaurar-rnc", null, "Alex", Now, hasOpenBlockingLink: true)).Message);

        plan.SetStepWaiting("fechar-card", "perguntas", ExecutionWaitingOn.Answer, "Claude", Now, true);
        Assert.Contains("perguntas", Assert.Throws<DomainException>(() => plan.ResolveStepByUser("fechar-card", null, "Alex", Now)).Message);
    }

    [Fact]
    public void Pull_requests_closed_without_merge_hand_the_wait_to_the_person()
    {
        var plan = new ExecutionPlan("79229", "analisar-bug", "Correção", null, Guid.NewGuid(), "Alex", Now, ExecutionPhase.Correction, Guid.NewGuid());
        plan.UpsertSteps([Def("pr-api", ExecutionStepKind.PullRequest)], Now);
        var open = Link(plan, "pr-api", ExecutionLinkKind.PullRequest, ExecutionLinkStatus.Open);
        plan.WaitForPullRequests("pr-api", [open], "PRMake", Now, false);
        Assert.Equal(ExecutionWaitingOn.External, Step(plan, "pr-api").WaitingOn);

        Assert.Null(plan.WaitAfterClosedPullRequests("pr-api", [open], "PRMake", Now));
        var closed = Link(plan, "pr-api", ExecutionLinkKind.PullRequest, ExecutionLinkStatus.Closed);
        var step = plan.WaitAfterClosedPullRequests("pr-api", [closed], "PRMake", Now);

        Assert.NotNull(step);
        Assert.Equal(ExecutionWaitingOn.User, step!.WaitingOn);
        Assert.Contains("sem merge", step.StatusReason);
        Assert.True(ExecutionPlan.CanResolveWait(step, hasOpenBlockingLink: false));
    }

    [Fact]
    public void Loose_item_cancel_with_replacement_rewires_dependents_and_failed_task_retries()
    {
        var item = new WorkItem("79229", "task", "Script", null, WorkItemOrigin.User, null, null,
            [new WorkTaskInput { Title = "Script", Kind = "sql-script" }, new WorkTaskInput { Title = "Chamado", Kind = "ticket", Executor = "user" },
             new WorkTaskInput { Title = "Conferir", Kind = "sql-query" }, new WorkTaskInput { Title = "Chamado novo", Kind = "ticket", Executor = "user" }],
            null, "Alex", Now);
        var tasks = item.OrderedTasks.ToList();
        var n = 10L;
        foreach (var t in tasks)
            typeof(WorkItemTask).GetProperty(nameof(WorkItemTask.Number))!.SetValue(t, ++n);
        typeof(WorkItemTask).GetProperty(nameof(WorkItemTask.DependsOn))!.SetValue(tasks[2], new List<long> { tasks[1].Number });

        item.ReplaceDependency(tasks[1].Number, tasks[3].Number, Now);
        Assert.Equal([tasks[3].Number], tasks[2].DependsOn);

        item.ApplyTaskAction(tasks[0].Number, WorkTaskAction.Start, null, null, null, "Claude", Now);
        item.ApplyTaskAction(tasks[0].Number, WorkTaskAction.Fail, "sem acesso", null, null, "Claude", Now);
        item.ApplyTaskAction(tasks[0].Number, WorkTaskAction.Retry, null, null, null, "Alex", Now);
        Assert.Equal(WorkTaskStatus.Pending, tasks[0].Status);
    }
}
