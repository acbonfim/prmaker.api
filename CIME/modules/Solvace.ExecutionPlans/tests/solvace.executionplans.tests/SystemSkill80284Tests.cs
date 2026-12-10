using Cime.BuildingBlocks.RealTime;
using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using Xunit;
using static solvace.executionplans.tests.BaseAsk0102Tests;

namespace solvace.executionplans.tests;

/// <summary>
/// Card 80284 (custo): executor novo recebe a skill no prompt de sistema (sem as voltas de ler o SKILL.md) e o especialista
/// carrega as ferramentas num ToolSearch só; executor antigo segue lendo o SKILL.md.
/// </summary>
public class SystemSkill80284Tests
{
    private static readonly Guid Alex = Guid.NewGuid();

    private static ExecutionWorker Machine(string agentVersion)
    {
        var w = new ExecutionWorker(Alex, "Alex Carlos", null, "mac-alex", "macOS", DateTimeOffset.UtcNow.AddDays(-1));
        w.Report(agentVersion, "2.1.289", null, null, null, DateTimeOffset.UtcNow);
        return w;
    }

    private static async Task<ExecutionClaimResponseLike> ClaimSpecialistAsync(string card, string agentVersion)
    {
        var worker = Machine(agentVersion);
        var queue = FakeQueue.Create(worker);
        var app = new ExecutionQueueApplication(queue.Repository, Fake<IExecutionPlanRepository>.Create(), Fake<IRealTimeNotifier>.Create());
        queue.Requests.Add(new ExecutionRequest(card, ExecutionRequestKind.Specialist, ExecutionRequestSource.Case, Alex, "Alex Carlos", Alex,
            "Alex Carlos", null, null, null, null, false, DateTimeOffset.UtcNow.AddSeconds(-5)));
        var claim = await app.NextAsync(worker.Id, CancellationToken.None);
        Assert.NotNull(claim);
        return new ExecutionClaimResponseLike(claim.SystemSkill, claim.FreshPrompt, claim.ResumePrompt);
    }

    private sealed record ExecutionClaimResponseLike(string? SystemSkill, string Fresh, string Resume);

    [Theory]
    [InlineData("80284", "especialista-do-caso")]
    [InlineData("E1093", "especialista-de-gestao")]
    [InlineData("PRMAKE", "especialista-do-prmake")]
    public async Task New_executor_gets_the_skill_in_the_system_prompt_and_no_cat(string card, string skill)
    {
        var claim = await ClaimSpecialistAsync(card, ExecutionQueueApplication.SystemSkillAgentVersion);

        Assert.Equal(skill, claim.SystemSkill);
        Assert.Contains("JA ESTAO no seu prompt de sistema", claim.Fresh);
        Assert.DoesNotContain($"cat ~/.claude/skills/{skill}/SKILL.md", claim.Fresh);
        Assert.DoesNotContain($"cat ~/.claude/skills/{skill}/SKILL.md", claim.Resume);
        Assert.Contains("UNICO ToolSearch", claim.Fresh);
        Assert.Contains("ja traz no fim as mensagens novas", claim.Fresh);
    }

    [Fact]
    public async Task Old_executor_keeps_reading_the_skill_file()
    {
        var claim = await ClaimSpecialistAsync("80284", "1.15.0");

        Assert.Null(claim.SystemSkill);
        Assert.Contains("cat ~/.claude/skills/especialista-do-caso/SKILL.md", claim.Fresh);
        Assert.DoesNotContain("JA ESTAO no seu prompt de sistema", claim.Fresh);
    }
}
