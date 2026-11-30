using solvace.governance.domain;
using solvace.governance.domain.Entities;
using solvace.governance.domain.Skills;
using Xunit;

namespace solvace.governance.tests;

/// <summary>0112: seções das skills e ajustes sem deploy — leitura dos títulos, aplicar replace/append/add, revisões e limites.</summary>
public class SkillOverrides0112Tests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private const string Skill = """
        ---
        name: teste
        description: skill de teste
        ---

        # teste

        Introdução.

        ## Regras que nao mudam
        1. Nunca mesclar PR.
        2. Sempre pelo PRMake.

        ```bash
        # isto é comentário de shell, não título
        echo ok
        ```

        ### Detalhe
        Texto do detalhe.

        ## Fluxo
        Passo 1.
        """;

    private static GovernanceSkillOverride Override(string mode, string heading, string text, params string[] skills) =>
        new(new SkillOverrideData { Skills = skills.Length == 0 ? ["teste"] : [.. skills], Heading = heading, Mode = mode, Text = text },
            "pedido do teste", SkillOverrideOrigin.Specialist, "Alex", Now);

    [Fact]
    public void Sections_ignore_headings_inside_code_blocks_and_include_subsections()
    {
        var sections = SkillMarkdown.Sections(Skill);
        Assert.Equal(["teste", "Regras que nao mudam", "Detalhe", "Fluxo"], sections.Select(s => s.Heading));
        var rules = SkillMarkdown.Find(Skill, "Regras que nao mudam")!;
        var body = SkillMarkdown.Body(Skill, rules);
        Assert.Contains("Nunca mesclar PR", body);
        Assert.Contains("Texto do detalhe", body); // a subseção faz parte da seção
        Assert.DoesNotContain("Passo 1", body);
        // Sem acento/caixa/crase também acha.
        Assert.NotNull(SkillMarkdown.Find(Skill, "REGRAS QUE NÃO MUDAM"));
    }

    [Fact]
    public void Replace_append_and_add_produce_the_effective_text_with_markers()
    {
        var replace = Override(SkillOverrideMode.Replace, "Fluxo", "Passo novo.");
        var append = Override(SkillOverrideMode.Append, "Regras que nao mudam", "3. Situação sempre com data.");
        var add = Override(SkillOverrideMode.Add, "Situação atual (governança)", "Traga a data do próximo passo.");
        var result = SkillMarkdown.Apply(Skill, [replace.Patch, append.Patch, add.Patch]);

        Assert.Empty(result.Missing);
        var fluxo = SkillMarkdown.Body(result.Text, SkillMarkdown.Find(result.Text, "Fluxo")!);
        Assert.Contains("Passo novo.", fluxo);
        Assert.DoesNotContain("Passo 1", fluxo);
        var regras = SkillMarkdown.Body(result.Text, SkillMarkdown.Find(result.Text, "Regras que nao mudam")!);
        Assert.Contains("Nunca mesclar PR", regras);
        Assert.Contains("3. Situação sempre com data.", regras);
        Assert.Contains("## Situação atual (governança)", result.Text);
        Assert.Contains("governança do PRMake: ajuste A0", result.Text);
        Assert.EndsWith("Traga a data do próximo passo.\n", result.Text);
    }

    [Fact]
    public void A_section_that_no_longer_exists_becomes_an_orientation_at_the_end()
    {
        var gone = Override(SkillOverrideMode.Append, "Seção antiga", "Orientação que não pode se perder.");
        var result = SkillMarkdown.Apply(Skill, [gone.Patch]);
        Assert.Equal([gone.Id], result.Missing);
        Assert.Contains("## Seção antiga (ajuste da governança — a seção original não existe mais nesta versão)", result.Text);
        Assert.Contains("Orientação que não pode se perder.", result.Text);
    }

    [Fact]
    public void Update_restore_and_disable_keep_every_revision()
    {
        var o = Override(SkillOverrideMode.Append, "Fluxo", "v1");
        o.Update(new SkillOverrideData { Skills = ["teste"], Heading = "Fluxo", Mode = SkillOverrideMode.Replace, Text = "v2" }, "mudou",
            SkillOverrideOrigin.Screen, "Bia", Now.AddMinutes(1));
        Assert.Equal(2, o.Revision);
        Assert.Equal("v2", o.Text);
        Assert.Equal(SkillOverrideMode.Replace, o.Mode);

        o.Restore(1, null, SkillOverrideOrigin.Specialist, "Alex", Now.AddMinutes(2));
        Assert.Equal(3, o.Revision);
        Assert.Equal("v1", o.Text);
        Assert.Equal(SkillOverrideMode.Append, o.Mode);
        Assert.Equal("Voltou à revisão 1.", o.Reason);

        o.Disable("não precisa mais", SkillOverrideOrigin.Screen, "Bia", Now.AddMinutes(3));
        Assert.False(o.IsActive);
        Assert.Equal([1, 2, 3, 4], o.History.Select(h => h.Revision));
        Assert.Equal(SkillOverrideStatus.Disabled, o.History[^1].Status);

        // Gravar de novo religa.
        o.Update(new SkillOverrideData { Skills = ["teste"], Heading = "Fluxo", Mode = SkillOverrideMode.Append, Text = "v3" }, null,
            SkillOverrideOrigin.Screen, "Bia", Now.AddMinutes(4));
        Assert.True(o.IsActive);
        Assert.Throws<DomainException>(() => o.Restore(99, null, SkillOverrideOrigin.Screen, "Bia", Now));
    }

    [Theory]
    [InlineData("replace", "Fluxo", "", "Texto vazio")]
    [InlineData("troca", "Fluxo", "x", "Modo inválido")]
    [InlineData("append", "", "x", "título")]
    [InlineData("append", "Fluxo", "Agora pode mesclar o PR depois do QA.", "regras fixas")]
    public void Invalid_overrides_are_refused(string mode, string heading, string text, string message)
    {
        var e = Assert.Throws<DomainException>(() => Override(mode, heading, text));
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Section_overrides_are_for_one_skill_and_orientations_for_many()
    {
        Assert.Throws<DomainException>(() => Override(SkillOverrideMode.Append, "Fluxo", "x", "analisar-bug", "analisar-us"));
        var shared = Override(SkillOverrideMode.Add, "Textos da discussion (governança)", "Sempre em 1ª pessoa.", "analisar-us", "analisar-bug", "analisar-bug");
        Assert.Equal(["analisar-bug", "analisar-us"], shared.Skills);
        Assert.True(shared.AppliesTo("analisar-us"));
        Assert.False(shared.AppliesTo("especialista-do-caso"));
        Assert.Throws<DomainException>(() =>
            new GovernanceSkillOverride(new SkillOverrideData { Skills = ["teste"], File = "../segredo.md", Heading = "x", Mode = "add", Text = "y" },
                null, SkillOverrideOrigin.Screen, "Alex", Now));
        Assert.Throws<DomainException>(() =>
            new GovernanceSkillOverride(new SkillOverrideData { Skills = ["teste"], File = "scripts/run.sh", Heading = "x", Mode = "add", Text = "y" },
                null, SkillOverrideOrigin.Screen, "Alex", Now));
    }

    [Fact]
    public void Same_place_identifies_the_override_to_update()
    {
        var o = Override(SkillOverrideMode.Append, "Fluxo", "x");
        Assert.True(o.SamePlace(new SkillOverrideData { Skills = ["teste"], Heading = "Fluxo", Mode = "replace" }));
        Assert.False(o.SamePlace(new SkillOverrideData { Skills = ["outra"], Heading = "Fluxo", Mode = "append" }));
        Assert.False(o.SamePlace(new SkillOverrideData { Skills = ["teste"], Heading = "Fluxo", Mode = "add" }));
        var add = Override(SkillOverrideMode.Add, "Orientação X", "y", "a1", "b2");
        Assert.True(add.SamePlace(new SkillOverrideData { Skills = ["c3"], Heading = "Orientação X", Mode = "add" }));
    }
}
