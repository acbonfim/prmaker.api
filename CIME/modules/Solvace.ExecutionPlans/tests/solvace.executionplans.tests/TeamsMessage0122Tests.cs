using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// 0122: sub-tarefa <c>teams-message</c> executada pelo servidor (a vez dela, troca de grupo) e o pedido de aprovação automático
/// depois de cada PR (item avulso e etapa <c>aprovacao-teams-*</c> no plano de correção).
/// </summary>
public class TeamsMessage0122Tests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-07T15:00:00Z");
    private static readonly WorkItemTeamsApprovalRule.Settings On = new(true, 7, "Somente Dev - Sustain Team");

    private static WorkTaskInput T(string kind, string? title = null, Dictionary<string, string>? p = null) =>
        new() { Kind = kind, Title = title ?? kind, Params = p };

    private static string[] Kinds(IEnumerable<WorkTaskInput> tasks) => tasks.Select(t => t.Kind!).ToArray();

    private static WorkItem Loose(params WorkTaskInput[] tasks)
    {
        var item = new WorkItem("79300", "task", "Teams", null, WorkItemOrigin.User, null, null, tasks.ToList(), Guid.NewGuid(), "Alex", Now);
        typeof(WorkItem).GetProperty(nameof(WorkItem.Number))!.SetValue(item, 3000L);
        var n = 3000L;
        foreach (var t in item.OrderedTasks)
            typeof(WorkItemTask).GetProperty(nameof(WorkItemTask.Number))!.SetValue(t, ++n);
        return item;
    }

    private static Dictionary<string, string> Msg(string group = "7") => new() { ["group"] = group, ["message"] = "Oi" };

    // ---------------------------------------------------------------- regra do item avulso

    [Fact]
    public void Each_pr_gets_the_approval_right_after_it()
    {
        var result = WorkItemTeamsApprovalRule.Apply([T("branch"), T("pr", "PR para qa"), T("pr", "PR para master"), T("devops-state")], On);
        Assert.Equal(["branch", "pr", "teams-message", "pr", "teams-message", "devops-state"], Kinds(result));
        var approval = result[2];
        Assert.Equal("Pedir aprovação no Teams — PR para qa", approval.Title);
        Assert.Equal("pr-approval", approval.Params!["template"]);
        Assert.Equal("7", approval.Params["group"]);
        Assert.Equal("Somente Dev - Sustain Team", approval.Params["groupName"]);
    }

    [Fact]
    public void Rule_off_without_group_mirror_or_already_followed_keeps_the_list()
    {
        IReadOnlyList<WorkTaskInput> tasks = [T("pr")];
        Assert.Same(tasks, WorkItemTeamsApprovalRule.Apply(tasks, WorkItemTeamsApprovalRule.Settings.Off));
        Assert.Same(tasks, WorkItemTeamsApprovalRule.Apply(tasks, new(true, null, null)));
        Assert.Same(tasks, WorkItemTeamsApprovalRule.Apply(tasks, new(false, 7, "x")));
        IReadOnlyList<WorkTaskInput> mirror = [new() { Kind = "pr", Title = "PR", StepKey = "pr-master" }];
        Assert.Same(mirror, WorkItemTeamsApprovalRule.Apply(mirror, On));

        var once = WorkItemTeamsApprovalRule.Apply([T("pr")], On);
        Assert.Equal(["pr", "teams-message"], Kinds(WorkItemTeamsApprovalRule.Apply(once, On)));
    }

    [Fact]
    public void Full_item_does_not_overflow()
    {
        var full = Enumerable.Range(0, WorkItem.MaxTasks - 1).Select(_ => T("code")).Append(T("pr")).ToList();
        Assert.Equal(WorkItem.MaxTasks, WorkItemTeamsApprovalRule.Apply(full, On).Count);
        Assert.Equal(2, WorkItemTeamsApprovalRule.Apply([T("pr")], On, existingCount: WorkItem.MaxTasks - 2).Count);
        Assert.Single(WorkItemTeamsApprovalRule.Apply([T("pr")], On, existingCount: WorkItem.MaxTasks - 1));
    }

    // ---------------------------------------------------------------- plano de correção

    private static ExecutionStepDefinition Def(string key, string kind = ExecutionStepKind.Task, string? taskKind = null) =>
        new() { Key = key, Title = key, Kind = kind, TaskKind = taskKind };

    private static ExecutionPlan Correction(params ExecutionStepDefinition[] steps)
    {
        var plan = new ExecutionPlan("79300", "analisar-bug", "Correção 79300", null, Guid.NewGuid(), "Alex", Now,
            ExecutionPhase.Correction, Guid.NewGuid());
        plan.UpsertSteps(steps, Now);
        return plan;
    }

    private static string[] Keys(ExecutionPlan plan) => plan.Steps.OrderBy(s => s.Order).Select(s => s.Key).ToArray();

    [Fact]
    public void Plan_gets_one_approval_step_after_each_pr_step_and_keeps_it()
    {
        var plan = Correction(Def("corrigir-codigo", ExecutionStepKind.Code), Def("pr-qa", ExecutionStepKind.PullRequest),
            Def("pr-master", ExecutionStepKind.PullRequest), Def("fechar-card"));
        Assert.Equal(2, WorkItemTeamsApprovalRule.EnsurePlanSteps(plan, On, Now));
        Assert.Equal(["corrigir-codigo", "pr-qa", "aprovacao-teams-qa", "pr-master", "aprovacao-teams-master", "fechar-card"], Keys(plan));
        var step = plan.Steps.Single(s => s.Key == "aprovacao-teams-qa");
        Assert.Equal(WorkTaskKind.TeamsMessage, step.TaskKind);
        Assert.True(step.OrderPinned);
        Assert.Equal(WorkTaskKind.TeamsMessage, WorkTaskKind.FromStep(step.Kind, step.Executor, step.Key, step.Title));

        // Idempotente; a skill reenviando as etapas não a tira.
        Assert.Equal(0, WorkItemTeamsApprovalRule.EnsurePlanSteps(plan, On, Now));
        plan.UpsertSteps([Def("corrigir-codigo", ExecutionStepKind.Code), Def("pr-qa", ExecutionStepKind.PullRequest),
            Def("pr-master", ExecutionStepKind.PullRequest), Def("fechar-card")], Now);
        Assert.Contains("aprovacao-teams-qa", Keys(plan));
        Assert.Equal(0, WorkItemTeamsApprovalRule.EnsurePlanSteps(plan, On, Now));
    }

    [Fact]
    public void Plan_rule_off_analysis_plan_or_done_pr_get_nothing()
    {
        var plan = Correction(Def("pr-qa", ExecutionStepKind.PullRequest));
        Assert.Equal(0, WorkItemTeamsApprovalRule.EnsurePlanSteps(plan, WorkItemTeamsApprovalRule.Settings.Off, Now));

        var analysis = new ExecutionPlan("79300", "analisar-bug", "Análise", null, Guid.NewGuid(), "Alex", Now);
        analysis.UpsertSteps([Def("pr-qa", ExecutionStepKind.PullRequest)], Now);
        Assert.Equal(0, WorkItemTeamsApprovalRule.EnsurePlanSteps(analysis, On, Now));

        // PR já concluído antes da regra: não manda pedido atrasado.
        plan.UpdateStep("pr-qa", ExecutionStatus.Completed, "ok", null, null, null, null, "Alex", Now, fromExecutor: false);
        Assert.Equal(0, WorkItemTeamsApprovalRule.EnsurePlanSteps(plan, On, Now));
    }

    [Fact]
    public void Plan_already_running_gets_the_approval_step_when_the_pr_step_is_open()
    {
        // Card 79807: plano criado antes da regra, PR em andamento (aberto, esperando o merge) — ganha o pedido agora.
        var plan = Correction(Def("corrigir-codigo", ExecutionStepKind.Code), Def("pr-edv-solvace", ExecutionStepKind.PullRequest),
            Def("mapear-deploy-aws", taskKind: "aws-deploy-map"), Def("fechar-card"));
        plan.UpdateStep("corrigir-codigo", ExecutionStatus.Completed, "ok", null, null, null, null, "Claude", Now, fromExecutor: true);
        plan.UpdateStep("pr-edv-solvace", ExecutionStatus.Running, "PRs abertos", null, null, null, null, "Claude", Now, fromExecutor: true);
        Assert.True(WorkItemTeamsApprovalRule.NeedsPlanSteps(plan, On));
        Assert.False(WorkItemTeamsApprovalRule.NeedsPlanSteps(plan, WorkItemTeamsApprovalRule.Settings.Off));

        Assert.Equal(1, WorkItemTeamsApprovalRule.EnsurePlanSteps(plan, On, Now));
        Assert.Equal(["corrigir-codigo", "pr-edv-solvace", "aprovacao-teams-edv-solvace", "mapear-deploy-aws", "fechar-card"], Keys(plan));
        Assert.False(WorkItemTeamsApprovalRule.NeedsPlanSteps(plan, On));
        Assert.Equal(ExecutionStatus.Pending, plan.Steps.Single(s => s.Key == "aprovacao-teams-edv-solvace").Status);
    }

    [Fact]
    public void Step_key_comes_from_the_pr_key()
    {
        Assert.Equal("aprovacao-teams-master", WorkItemTeamsApprovalRule.StepKeyFor("pr-master"));
        Assert.Equal("aprovacao-teams-abrir-pr", WorkItemTeamsApprovalRule.StepKeyFor("abrir-pr"));
        Assert.True(WorkItemTeamsApprovalRule.StepKeyFor("pr-" + new string('x', 200)).Length <= 60);
    }

    // ---------------------------------------------------------------- a vez da sub-tarefa do servidor

    [Fact]
    public void Server_task_is_due_only_when_everything_before_it_left_the_queue()
    {
        var item = Loose(T("code"), T("teams-message", "Aviso", Msg()), T("devops-state"));
        Assert.Null(item.DueServerTask);
        item.ApplyTaskAction(3001, WorkTaskAction.Start, null, null, null, "Claude", Now);
        Assert.Null(item.DueServerTask);
        item.ApplyTaskAction(3001, WorkTaskAction.Complete, "feito", null, null, "Claude", Now);
        Assert.Equal(3002, item.DueServerTask?.Number);
        Assert.False(item.OnlyServerTasksLeft);

        item.ApplyTaskAction(3002, WorkTaskAction.Complete, "enviada", null, null, "PRMake", Now);
        Assert.Null(item.DueServerTask);
    }

    [Fact]
    public void First_message_is_due_right_away_and_only_messages_left_is_detected()
    {
        var item = Loose(T("teams-message", "Lembrete", Msg()));
        Assert.Equal(3001, item.DueServerTask?.Number);
        Assert.True(item.OnlyServerTasksLeft);
    }

    [Fact]
    public void Failed_or_held_message_is_not_due()
    {
        var item = Loose(T("teams-message", "Aviso", Msg()));
        item.ApplyTaskAction(3001, WorkTaskAction.Start, null, null, null, "PRMake", Now);
        item.ApplyTaskAction(3001, WorkTaskAction.Fail, "URL vencida", null, null, "PRMake", Now);
        Assert.Null(item.DueServerTask);
        Assert.True(item.OnlyServerTasksLeft);
    }

    [Fact]
    public void Approval_finds_the_pr_task_before_it()
    {
        var item = Loose(T("pr", "PR qa"), T("teams-message", "Aprovação", new() { ["template"] = "pr-approval" }), T("pr", "PR master"));
        var approval = item.Tasks.Single(t => t.Number == 3002);
        Assert.True(WorkItem.IsTeamsApproval(approval));
        Assert.Equal(3001, item.PullRequestTaskFor(approval)?.Number);
        Assert.False(WorkItem.IsTeamsApproval(item.Tasks.Single(t => t.Number == 3001)));
    }

    [Fact]
    public void Approval_goes_as_soon_as_its_pr_is_open_even_with_other_prs_waiting()
    {
        var approval = new Dictionary<string, string> { ["template"] = "pr-approval" };
        var item = Loose(T("pr", "PR qa"), T("teams-message", "Aprovação qa", approval), T("pr", "PR master"),
            T("teams-message", "Aprovação master", new(approval)));
        Assert.Null(item.DueServerTask);
        // Card 79807: a sub-tarefa do PR segue "em andamento" com o PR já aberto — o pedido já é da vez (a aplicação só
        // envia com o PR registrado; sem PR, espera).
        item.ApplyTaskAction(3001, WorkTaskAction.Start, null, null, null, "Claude", Now);
        Assert.Equal(3002, item.DueServerTask?.Number);
        item.ApplyTaskAction(3001, WorkTaskAction.Wait, "aguardando o merge", null, null, "Claude", Now);
        Assert.Equal(3002, item.DueServerTask?.Number);
        item.ApplyTaskAction(3002, WorkTaskAction.Start, null, null, null, "PRMake", Now);
        item.ApplyTaskAction(3002, WorkTaskAction.Complete, "enviado", null, null, "PRMake", Now);

        // O PR de master abre com o de qa ainda esperando o merge: o pedido dele vai igual.
        item.ApplyTaskAction(3003, WorkTaskAction.Start, null, null, null, "Claude", Now);
        item.ApplyTaskAction(3003, WorkTaskAction.Wait, "aguardando o merge", null, null, "Claude", Now);
        Assert.Equal(3004, item.DueServerTask?.Number);
    }

    // ---------------------------------------------------------------- troca de grupo

    [Fact]
    public void Group_changes_before_sending_and_after_a_failure_only()
    {
        var item = Loose(T("teams-message", "Aviso", Msg()), T("code"));
        item.SetTeamsParams(3001, new Dictionary<string, string?> { ["group"] = "9", ["groupName"] = "QA - Sustain", ["template"] = "" }, "Bia", Now);
        var task = item.Tasks.Single(t => t.Number == 3001);
        Assert.Equal("9", task.Params["group"]);
        Assert.Equal("QA - Sustain", task.Params["groupName"]);
        Assert.False(task.Params.ContainsKey("template"));
        Assert.Equal("Oi", task.Params["message"]);

        Assert.Throws<DomainException>(() => item.SetTeamsParams(3002, new Dictionary<string, string?> { ["group"] = "9" }, "Bia", Now));
        item.ApplyTaskAction(3001, WorkTaskAction.Start, null, null, null, "PRMake", Now);
        item.ApplyTaskAction(3001, WorkTaskAction.Complete, "enviada", null, null, "PRMake", Now);
        Assert.Throws<DomainException>(() => item.SetTeamsParams(3001, new Dictionary<string, string?> { ["group"] = "1" }, "Bia", Now));
    }

    [Fact]
    public void Kind_is_known_and_server_run()
    {
        Assert.Contains(WorkTaskKind.TeamsMessage, WorkTaskKind.Known);
        Assert.True(WorkTaskKind.IsServerRun("teams-message"));
        Assert.False(WorkTaskKind.IsServerRun("notify"));
    }
}
