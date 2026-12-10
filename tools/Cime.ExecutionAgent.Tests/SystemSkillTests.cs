using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>Card 80284 (custo): a skill do pedido vai no prompt de sistema — só nome de skill válido, com reserva no prompt.</summary>
public class SystemSkillTests
{
    [Theory]
    [InlineData("especialista-do-caso", true)]
    [InlineData("executar-item-de-trabalho", true)]
    [InlineData("../etc", false)]
    [InlineData("Especialista", false)]
    [InlineData("a b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_plain_skill_names(string? name, bool ok) => Assert.Equal(ok, SystemSkill.ValidName(name));

    [Fact]
    public async Task Invalid_name_never_becomes_a_path()
    {
        Assert.Null(await SystemSkill.EnsureAsync("../../etc/passwd", CancellationToken.None));
    }

    [Fact]
    public void Without_the_file_the_prompt_says_to_read_it()
    {
        var text = SystemSkill.Fallback("especialista-do-caso");
        Assert.Contains("cat ~/.claude/skills/especialista-do-caso/SKILL.md", text);
        Assert.EndsWith(Path.Combine("especialista-do-caso", "SKILL.md"), SystemSkill.PathOf("especialista-do-caso"));
    }
}
