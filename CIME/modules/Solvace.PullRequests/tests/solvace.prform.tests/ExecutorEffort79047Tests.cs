using solvace.executionplans.application;
using solvace.executionplans.domain.Entities;
using solvace.prform.Controllers;
using solvace.prform.Skills;
using Xunit;

namespace solvace.prform.tests;

/// <summary>Card 79047: esforço por fase do executor (antes ia o padrão da máquina e a investigação parava cedo).</summary>
public class ExecutorEffort79047Tests
{
    [Fact]
    public void Analysis_and_work_items_think_hard_correction_medium()
    {
        Assert.Equal((SkillsConfigurationKeys.ExecutorAnalysisEffort, "high"), ExecutionQueueController.EffortKeyFor(ExecutionPhase.Analysis));
        Assert.Equal((SkillsConfigurationKeys.ExecutorWorkItemEffort, "high"), ExecutionQueueController.EffortKeyFor(ExecutionQueueApplication.WorkItemPhase));
        Assert.Equal((SkillsConfigurationKeys.ExecutorCorrectionEffort, "medium"), ExecutionQueueController.EffortKeyFor(ExecutionPhase.Correction));
        Assert.Equal((SkillsConfigurationKeys.ExecutorAnalysisEffort, "high"), ExecutionQueueController.EffortKeyFor(null));
    }
}
