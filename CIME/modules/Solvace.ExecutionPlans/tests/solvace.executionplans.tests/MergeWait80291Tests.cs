using solvace.executionplans.domain;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// Card 80291: a etapa de PR termina com os PRs abertos, o pedido de aprovação no Teams sai e a espera do merge é uma etapa
/// própria (<c>aguardar-merge-*</c>) que o servidor conclui quando os PRs mesclam; e as perguntas obrigatórias de
/// <c>propor-solucoes</c>.
/// </summary>
public class MergeWait80291Tests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-11T16:00:00Z");
    private static readonly WorkItemTeamsApprovalRule.Settings TeamsOn = new(true, 7, "Somente Dev - Sustain Team");

    private static ExecutionStepDefinition Def(string key, string kind = ExecutionStepKind.Task, string? taskKind = null, params string[] dependsOn) =>
        new() { Key = key, Title = key, Kind = kind, TaskKind = taskKind, DependsOn = [.. dependsOn],
                Repository = kind == ExecutionStepKind.PullRequest ? "edv-solvace" : null };

    private static ExecutionPlan Correction(params ExecutionStepDefinition[] steps)
    {
        var plan = new ExecutionPlan("80291", "analisar-bug", "Correção 80291", null, Guid.NewGuid(), "Alex", Now,
            ExecutionPhase.Correction, Guid.NewGuid());
        plan.UpsertSteps(steps, Now);
        return plan;
    }

    /// <summary>O plano do card 80291 com as etapas automáticas (AWS, Teams, merge) como o servidor as põe.</summary>
    private static ExecutionPlan Plan80291()
    {
        var plan = Correction(Def("impacto-na-base"), Def("corrigir-edv-solvace", ExecutionStepKind.Code, null, "impacto-na-base"),
            Def("validar", ExecutionStepKind.Validation, null, "corrigir-edv-solvace"),
            Def("pr-edv-solvace", ExecutionStepKind.PullRequest, null, "validar"),
            Def("preparar-fechamento", taskKind: "devops-action", dependsOn: "pr-edv-solvace"),
            Def("validar-qa", ExecutionStepKind.Validation, null, "pr-edv-solvace", "preparar-fechamento"),
            Def("fechar-card", dependsOn: "validar-qa"));
        WorkItemAwsDeployRule.EnsurePlanStep(plan, Now);
        WorkItemTeamsApprovalRule.EnsurePlanSteps(plan, TeamsOn, Now);
        PlanMergeWaitRule.EnsurePlanSteps(plan, Now);
        return plan;
    }

    private static string[] Keys(ExecutionPlan plan) => plan.Steps.OrderBy(s => s.Order).Select(s => s.Key).ToArray();
    private static ExecutionStep Step(ExecutionPlan plan, string key) => plan.Steps.Single(s => s.Key == key);

    private static ExecutionLink Pr(ExecutionPlan plan, int number, string target, string status = ExecutionLinkStatus.Open, DateTimeOffset? at = null)
    {
        var link = new ExecutionLink(plan.Id, "pr-edv-solvace", $"https://github.com/electradv/edv-solvace/pull/{number}",
            $"#{number} edv-solvace → {target}", ExecutionLinkKind.PullRequest, false, number, "edv-solvace", target, "PRMake", at ?? Now);
        if (status != ExecutionLinkStatus.Open) link.ChangeStatus(status, "GitHub", (at ?? Now).AddHours(1));
        return link;
    }

    private static void Done(ExecutionPlan plan, params string[] keys)
    {
        foreach (var key in keys) plan.CompleteStep(key, "ok", "Claude", Now, true);
    }

    [Fact]
    public void Merge_wait_comes_after_the_pr_and_the_teams_approval_and_holds_what_follows()
    {
        var plan = Plan80291();
        Assert.Equal(["impacto-na-base", "corrigir-edv-solvace", "validar", "pr-edv-solvace", "aprovacao-teams-edv-solvace",
            "aguardar-merge-edv-solvace", "mapear-deploy-aws", "preparar-fechamento", "validar-qa", "fechar-card"], Keys(plan));
        var merge = Step(plan, "aguardar-merge-edv-solvace");
        Assert.Equal(WorkTaskKind.MergeWait, merge.TaskKind);
        Assert.Equal(["pr-edv-solvace"], merge.DependsOn);
        Assert.True(merge.OrderPinned);
        Assert.Equal(WorkTaskKind.MergeWait, WorkTaskKind.FromStep(merge.Kind, merge.Executor, merge.Key, merge.Title));
        Assert.True(WorkTaskKind.IsServerHandled(merge.TaskKind));

        // Idempotente, e o "preparar o fechamento" fica preso na espera do merge (não só no PR).
        Assert.Equal(0, PlanMergeWaitRule.EnsurePlanSteps(plan, Now));
        Assert.Contains("aguardar-merge-edv-solvace", plan.EffectiveDependsOn(Step(plan, "preparar-fechamento")));
    }

    [Fact]
    public void Two_pr_steps_wait_for_merge_after_both_prs_open()
    {
        var plan = Correction(Def("corrigir", ExecutionStepKind.Code), Def("pr-backend", ExecutionStepKind.PullRequest, null, "corrigir"),
            Def("pr-frontend", ExecutionStepKind.PullRequest, null, "corrigir"), Def("fechar-card", dependsOn: ["pr-backend", "pr-frontend"]));
        WorkItemTeamsApprovalRule.EnsurePlanSteps(plan, TeamsOn, Now);
        Assert.Equal(2, PlanMergeWaitRule.EnsurePlanSteps(plan, Now));
        Assert.Equal(["corrigir", "pr-backend", "aprovacao-teams-backend", "pr-frontend", "aprovacao-teams-frontend",
            "aguardar-merge-backend", "aguardar-merge-frontend", "fechar-card"], Keys(plan));
        // O PR do frontend não espera o merge do backend.
        Assert.DoesNotContain("aguardar-merge-backend", plan.EffectiveDependsOn(Step(plan, "pr-frontend")));
    }

    [Fact]
    public void Analysis_plan_and_finished_pr_get_no_merge_wait()
    {
        var analysis = new ExecutionPlan("80291", "analisar-bug", "Análise", null, Guid.NewGuid(), "Alex", Now);
        analysis.UpsertSteps([Def("pr-edv-solvace", ExecutionStepKind.PullRequest)], Now);
        Assert.Equal(0, PlanMergeWaitRule.EnsurePlanSteps(analysis, Now));

        var plan = Correction(Def("pr-edv-solvace", ExecutionStepKind.PullRequest), Def("fechar-card"));
        Done(plan, "pr-edv-solvace");
        Assert.False(PlanMergeWaitRule.NeedsPlanSteps(plan));
    }

    [Fact]
    public void Pr_step_with_the_claude_working_stays_until_he_finishes_then_idle_completes_it()
    {
        var plan = Plan80291();
        Done(plan, "impacto-na-base", "corrigir-edv-solvace", "validar");
        plan.UpdateStep("pr-edv-solvace", ExecutionStatus.Running, null, null, null, null, null, "Claude", Now);
        var dev = Pr(plan, 31597, "development");
        var qa = Pr(plan, 31598, "qa");

        // Tratamento rodando: o Claude ainda pode abrir o PR do outro destino.
        Assert.False(plan.ApplyMergeGate("pr-edv-solvace", [dev], [dev], prIdle: false, "PRMake", Now));
        Assert.Equal(ExecutionStatus.Running, Step(plan, "pr-edv-solvace").Status);

        // Sessão encerrou sem concluir (card 80291): o servidor conclui o PR e a espera do merge fica aguardando.
        Assert.True(plan.ApplyMergeGate("pr-edv-solvace", [dev, qa], [dev, qa], prIdle: true, "PRMake", Now));
        Assert.Equal(ExecutionStatus.Completed, Step(plan, "pr-edv-solvace").Status);
        var merge = Step(plan, "aguardar-merge-edv-solvace");
        Assert.Equal(ExecutionStatus.Waiting, merge.Status);
        Assert.Equal(ExecutionWaitingOn.External, merge.WaitingOn);
        Assert.Equal("Aguardando o merge de 2 PRs", merge.StatusReason);
        // Nada muda enquanto os PRs seguem abertos.
        Assert.False(plan.ApplyMergeGate("pr-edv-solvace", [dev, qa], [dev, qa], prIdle: true, "PRMake", Now));
    }

    [Fact]
    public void Merge_wait_completes_when_all_prs_merge_and_reopens_on_a_new_pr()
    {
        var plan = Plan80291();
        Done(plan, "impacto-na-base", "corrigir-edv-solvace", "validar", "pr-edv-solvace");
        var dev = Pr(plan, 31597, "development", ExecutionLinkStatus.Merged);
        var qa = Pr(plan, 31598, "qa");
        Assert.True(plan.ApplyMergeGate("pr-edv-solvace", [dev, qa], [dev, qa], prIdle: false, "PRMake", Now));
        Assert.Equal("Aguardando o merge do PR #31598 edv-solvace → qa", Step(plan, "aguardar-merge-edv-solvace").StatusReason);

        var qaMerged = Pr(plan, 31598, "qa", ExecutionLinkStatus.Merged);
        Assert.True(plan.ApplyMergeGate("pr-edv-solvace", [dev, qaMerged], [dev, qaMerged], prIdle: false, "PRMake", Now));
        var merge = Step(plan, "aguardar-merge-edv-solvace");
        Assert.Equal(ExecutionStatus.Completed, merge.Status);
        Assert.Equal("2 PRs mesclados", merge.StatusReason);

        // Card 79047: o mesclado voltou com ajuste num PR novo — a espera reabre (o PR continua concluído).
        var again = Pr(plan, 31650, "qa", at: merge.FinishedAt!.Value.AddMinutes(5));
        Assert.True(plan.ApplyMergeGate("pr-edv-solvace", [dev, qaMerged, again], [dev, qaMerged, again], prIdle: false, "PRMake", Now.AddHours(2)));
        Assert.Equal(ExecutionStatus.Waiting, Step(plan, "aguardar-merge-edv-solvace").Status);
        Assert.Equal(ExecutionStatus.Completed, Step(plan, "pr-edv-solvace").Status);
    }

    [Fact]
    public void Merge_wait_goes_to_the_person_when_every_pr_is_closed_without_merge()
    {
        var plan = Plan80291();
        Done(plan, "impacto-na-base", "corrigir-edv-solvace", "validar", "pr-edv-solvace");
        var closed = Pr(plan, 31597, "development", ExecutionLinkStatus.Closed);
        Assert.True(plan.ApplyMergeGate("pr-edv-solvace", [], [closed], prIdle: true, "PRMake", Now));
        var merge = Step(plan, "aguardar-merge-edv-solvace");
        Assert.Equal(ExecutionWaitingOn.User, merge.WaitingOn);
        Assert.StartsWith("O PR #31597 edv-solvace → development foi fechado sem merge", merge.StatusReason);
    }

    [Fact]
    public void Plan_without_merge_wait_keeps_the_old_rule()
    {
        var plan = Correction(Def("pr-edv-solvace", ExecutionStepKind.PullRequest), Def("fechar-card", dependsOn: "pr-edv-solvace"));
        var dev = Pr(plan, 31597, "development");
        Assert.False(plan.ApplyMergeGate("pr-edv-solvace", [dev], [dev], prIdle: true, "PRMake", Now));
        Assert.NotNull(plan.WaitForPullRequests("pr-edv-solvace", [dev], "PRMake", Now, false));
        Assert.Equal("Aguardando o merge do PR #31597 edv-solvace → development", Step(plan, "pr-edv-solvace").StatusReason);
    }

    [Fact]
    public void Claude_cannot_start_or_complete_the_merge_wait()
    {
        var plan = Plan80291();
        Done(plan, "impacto-na-base", "corrigir-edv-solvace", "validar", "pr-edv-solvace");
        var e = Assert.Throws<DomainException>(() =>
            plan.UpdateStep("aguardar-merge-edv-solvace", ExecutionStatus.Completed, null, null, null, null, null, "Claude", Now, fromExecutor: true));
        Assert.Contains("espera do merge", e.Message);
        // A pessoa (tela) pode concluir/pular.
        plan.UpdateStep("aguardar-merge-edv-solvace", ExecutionStatus.Completed, "mesclado fora", null, null, null, null, "Alex", Now, fromExecutor: false);
        Assert.Equal(ExecutionStatus.Completed, Step(plan, "aguardar-merge-edv-solvace").Status);
    }

    // ---------------------------------------------------------------- perguntas obrigatórias de propor-solucoes

    private static (string, IEnumerable<(string, string?)>) Q(string text, params string[] labels) =>
        (text, labels.Select(l => (l, (string?)null)));

    [Fact]
    public void Bug_solution_questions_need_items_and_classification()
    {
        var onlySolution = new[] { Q("Qual correção seguimos?", "Trocar para 302 (recomendada)", "Só orientar o cliente") };
        var missing = SolutionQuestionsRule.Missing("analisar-bug", onlySolution);
        Assert.Equal(2, missing.Count);
        Assert.Contains("itens de trabalho", missing[0]);
        Assert.Contains("classificação", missing[1]);
        Assert.Contains("ref.sh correcao 6", SolutionQuestionsRule.RefusalText(missing));

        var complete = onlySolution.Append(Q("Fechamento: posso mover para Ready for QA ao final? A classificação sugerida (Code) está certa?",
                "Sim, mover e classificar como Code", "Não mover"))
            .Append(Q("Como seguir com os itens de trabalho da correção?", "Criar os itens e iniciar agora", "Criar os itens sem iniciar",
                "Nao criar itens agora"));
        Assert.Empty(SolutionQuestionsRule.Missing("analisar-bug", complete));
    }

    [Fact]
    public void Us_solution_questions_need_only_the_items_question()
    {
        Assert.Single(SolutionQuestionsRule.Missing("analisar-us", [Q("Qual solução?", "Backend + frontend")]));
        Assert.Empty(SolutionQuestionsRule.Missing("analisar-us", [Q("Qual solução?", "Backend + frontend"),
            Q("Como seguir com os itens de trabalho da implementação?", "Criar os itens e iniciar agora")]));
    }
}
