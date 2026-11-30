using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using solvace.executionplans.domain.Entities;
using solvace.governance.domain;
using DomainException = solvace.governance.domain.DomainException;
using solvace.governance.domain.Entities;
using solvace.governance.domain.Skills;
using solvace.prform.Controllers;
using solvace.prform.Governance;
using solvace.prform.PluginSettings;
using solvace.prform.Skills;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// 0112: skills vigentes (deploy + ajustes sem deploy), catálogo das ações inteligentes contra as skills e o catálogo 0086,
/// ferramentas desligadas e a conversa PRMAKE do Especialista do PRMake.
/// </summary>
public class Skills0112Tests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly Lazy<SkillsCatalog> Catalog = new(() => new SkillsCatalog(new ConfigurationBuilder().Build(), new TestEnvironment()));

    /// <summary>Serviço das skills do repositório com os ajustes informados (sem banco).</summary>
    public static SkillsService Service(params GovernanceSkillOverride[] active) => new(Catalog.Value, new FixedOverlay(active));

    private static long _ids = 1000;

    private static GovernanceSkillOverride Override(string mode, string heading, string text, string file = "SKILL.md", params string[] skills)
    {
        var o = new GovernanceSkillOverride(new SkillOverrideData { Skills = [.. skills], File = file, Heading = heading, Mode = mode, Text = text },
            "teste", SkillOverrideOrigin.Screen, "Alex", Now);
        typeof(GovernanceSkillOverride).GetProperty(nameof(GovernanceSkillOverride.Id))!.SetValue(o, Interlocked.Increment(ref _ids));
        return o;
    }

    [Fact]
    public async Task Without_overrides_version_and_package_are_the_deploy_ones()
    {
        var service = Service();
        var info = Catalog.Value.Info("analisar-bug")!;
        var state = await service.StateAsync("analisar-bug", default);
        Assert.Equal(info.Version, state!.Info.Version);
        Assert.Equal(0, state.Overrides);
        var package = await service.PackageAsync("analisar-bug", default);
        Assert.Equal(Catalog.Value.Package("analisar-bug"), package!.Value.Zip);
        Assert.Equal(string.Empty, await service.OrientationsMarkdownAsync("analisar-bug", default));
        // A skill nova da 0112 é publicada como as outras.
        Assert.NotNull(Catalog.Value.Info("especialista-do-prmake"));
    }

    [Fact]
    public async Task An_override_changes_the_version_and_ships_in_the_package_of_that_skill_only()
    {
        var append = Override(SkillOverrideMode.Append, "Regras que valem sempre", "- Situação atual sempre com a data do próximo passo.",
            skills: "analisar-bug");
        var shared = Override(SkillOverrideMode.Add, "Textos da discussion (governança)", "Sempre em 1ª pessoa, sem citar o PRMake.",
            skills: ["analisar-bug", "analisar-us"]);
        var service = Service(append, shared);

        var bug = (await service.StateAsync("analisar-bug", default))!;
        Assert.NotEqual(bug.BaseVersion, bug.Info.Version);
        Assert.Equal(2, bug.Overrides);
        Assert.Empty(bug.Missing);
        var validar = (await service.StateAsync("validar-ambiente", default))!;
        Assert.Equal(validar.BaseVersion, validar.Info.Version);

        var package = (await service.PackageAsync("analisar-bug", default))!.Value;
        Assert.Equal(bug.Info.Version, package.Version);
        var skillMd = ReadEntry(package.Zip, "SKILL.md");
        Assert.Contains("Situação atual sempre com a data do próximo passo.", skillMd);
        Assert.Contains($"ajuste A{append.Id} (revisão 1)", skillMd);
        Assert.Contains("## Textos da discussion (governança)", skillMd);
        // Os outros arquivos (scripts) saem iguais e o mesmo número de arquivos.
        Assert.Equal(ReadEntry(Catalog.Value.Package("analisar-bug")!, "scripts/prmake-plan.sh"), ReadEntry(package.Zip, "scripts/prmake-plan.sh"));

        var us = ReadEntry((await service.PackageAsync("analisar-us", default))!.Value.Zip, "SKILL.md");
        Assert.Contains("Sempre em 1ª pessoa", us);
        Assert.DoesNotContain("data do próximo passo", us);

        var rules = await service.OrientationsMarkdownAsync("analisar-bug", default);
        Assert.Contains($"versão vigente {bug.Info.Version}", rules);
        Assert.Contains($"A{append.Id} — acrescenta na seção \"Regras que valem sempre\"", rules);
        Assert.Contains("Sempre em 1ª pessoa", rules);

        // Revisão nova = versão nova (todos reinstalam).
        append.Update(new SkillOverrideData { Skills = ["analisar-bug"], Heading = append.Heading, Mode = "append", Text = "outro texto" }, null,
            SkillOverrideOrigin.Screen, "Alex", Now.AddMinutes(1));
        Assert.NotEqual(bug.Info.Version, (await service.StateAsync("analisar-bug", default))!.Info.Version);
    }

    [Fact]
    public void Validate_checks_skill_file_and_section_against_the_deploy()
    {
        var service = Service();
        Assert.Null(service.Validate(new SkillOverrideData { Skills = ["analisar-bug"], Heading = "Fluxo", Mode = "append", Text = "x" }));
        Assert.Null(service.Validate(new SkillOverrideData { Skills = ["analisar-bug"], File = "references/correcao.md", Heading = "8. Executar o plano de correcao", Mode = "replace", Text = "x" }));
        Assert.Contains("não existe", service.Validate(new SkillOverrideData { Skills = ["nao-existe"], Heading = "Fluxo", Mode = "append", Text = "x" }));
        Assert.Contains("não tem o arquivo", service.Validate(new SkillOverrideData { Skills = ["analisar-bug"], File = "references/x.md", Heading = "Fluxo", Mode = "append" }));
        Assert.Contains("A seção \"Fluxo inventado\" não existe", service.Validate(new SkillOverrideData { Skills = ["analisar-bug"], Heading = "Fluxo inventado", Mode = "append" }));
        Assert.Contains("título principal", service.Validate(new SkillOverrideData { Skills = ["analisar-bug"], Heading = "analisar-bug", Mode = "replace" }));
        // Orientação nova não precisa de seção existente.
        Assert.Null(service.Validate(new SkillOverrideData { Skills = ["analisar-bug", "analisar-us"], Heading = "Nova orientação", Mode = "add" }));
        Assert.Equal("Regras que valem sempre", service.CanonicalHeading("analisar-bug", null, "regras QUE valem sempre"));
    }

    [Fact]
    public async Task Preview_shows_the_section_before_and_after_without_saving()
    {
        var service = Service();
        var result = await GovernanceSkillsController.PreviewAsync(service, new solvace.governance.application.SkillOverrideInput
        {
            Skills = ["especialista-do-caso"], Heading = "Regras que nao mudam", Mode = "append", Text = "99. Regra nova da prévia."
        }, default);
        var json = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(result))!.AsArray()[0]!;
        Assert.DoesNotContain("Regra nova da prévia", json["before"]!.ToString());
        Assert.Contains("Regra nova da prévia", json["after"]!.ToString());
        await Assert.ThrowsAsync<DomainException>(() => GovernanceSkillsController.PreviewAsync(service,
            new solvace.governance.application.SkillOverrideInput { Skills = ["especialista-do-caso"], Heading = "Inexistente", Mode = "append", Text = "x" }, default));
    }

    // ── catálogo das ações inteligentes ─────────────────────────────────────────────────────

    [Fact]
    public void Every_section_and_reference_of_the_smart_actions_exists_in_the_skills()
    {
        var service = Service();
        foreach (var p in SmartActionsCatalog.Actions.SelectMany(a => a.Points).Where(p => p.Kind is SmartPointKind.Section or SmartPointKind.Ref))
        {
            var text = service.BaseText(p.Skill!, p.File);
            Assert.True(text is not null, $"{p.Id}: arquivo não existe");
            Assert.True(SkillMarkdown.Find(text!, p.Heading) is not null, $"{p.Id}: seção não existe");
        }
        foreach (var p in SmartActionsCatalog.Actions.SelectMany(a => a.Points).Where(p => p.Kind == SmartPointKind.Orientation))
            foreach (var s in p.Skills!)
                Assert.True(Catalog.Value.Info(s) is not null, $"{p.Id}: skill {s} não existe");
    }

    [Fact]
    public void Every_setting_of_the_smart_actions_is_in_the_settings_catalog_and_not_secret()
    {
        foreach (var p in SmartActionsCatalog.Actions.SelectMany(a => a.Points).Where(p => p.Kind == SmartPointKind.Setting))
        {
            var def = PluginSettingsCatalog.Fields.FirstOrDefault(f => f.Key == p.Key && string.Equals(f.Plugin.Name, p.Plugin, StringComparison.OrdinalIgnoreCase));
            Assert.True(def is not null, $"{p.Id}: chave fora do catálogo 0086");
            Assert.NotEqual(SettingTypes.Secret, def!.Type);
        }
        // Ids únicos por ação e chaves das ações únicas.
        Assert.Equal(SmartActionsCatalog.Actions.Count, SmartActionsCatalog.Actions.Select(a => a.Key).Distinct().Count());
        foreach (var a in SmartActionsCatalog.Actions)
        {
            Assert.Equal(a.Points.Count, a.Points.Select(p => p.Id).Distinct().Count());
            Assert.True(SmartActionsCatalog.Groups.ContainsKey(a.Group), a.Key);
        }
    }

    [Fact]
    public void Every_tool_and_kind_of_the_smart_actions_is_seeded()
    {
        var migrations = Path.Combine(TestEnvironment.RepoRoot, "CIME/modules/Solvace.PullRequests/src/solvace.prform.infra/Migrations");
        var seeds = string.Join("\n", Directory.GetFiles(migrations, "*.cs").Select(File.ReadAllText));
        foreach (var p in SmartActionsCatalog.Actions.SelectMany(a => a.Points))
        {
            // Modelo de ferramenta (o tipo de item também tem "key", seguido de "label").
            if (p.Kind == SmartPointKind.Tool)
                Assert.Matches(new System.Text.RegularExpressions.Regex($"\"key\":\\s*\"{System.Text.RegularExpressions.Regex.Escape(p.Tool!)}\",\\s*\"(?!label)"), seeds);
            if (p.Kind == SmartPointKind.Kind) Assert.Contains($"\"kind\": \"{p.TaskKind}\"", seeds);
        }
    }

    [Fact]
    public void Prompt_defaults_of_the_screen_are_in_the_settings_catalog()
    {
        var regenerate = PluginSettingsCatalog.Fields.Single(f => f.Key == solvace.azure.domain.Options.AIConfigurationKeys.TextRegenerateRules);
        Assert.Equal(SmartActionDefaults.TextRegenerateRules, regenerate.Default);
        Assert.Contains(SettingReaders.Front, regenerate.ReadBy);
        var handover = PluginSettingsCatalog.Fields.Single(f => f.Key == solvace.azure.domain.Options.AIConfigurationKeys.HandoverInstructions);
        Assert.StartsWith("Você é um assistente que preenche um formulário de PASSAGEM DE CONHECIMENTO", handover.Default);
        foreach (var key in new[] { SkillsConfigurationKeys.SpecialistCaseInstructions, SkillsConfigurationKeys.SpecialistDeskInstructions,
                     SkillsConfigurationKeys.SpecialistPrmakeInstructions, SkillsConfigurationKeys.BaseAskInstructions })
            Assert.Single(PluginSettingsCatalog.Fields, f => f.Key == key && f.Type == SettingTypes.Prompt);
    }

    // ── ferramentas ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_disabled_tool_is_recognized_and_templates_are_validated()
    {
        Assert.True(WorkItemToolsService.IsDisabled(JsonNode.Parse("""{"key":"x","disabled":true}""")!.AsObject()));
        Assert.True(WorkItemToolsService.IsDisabled(JsonNode.Parse("""{"key":"x","disabled":"true"}""")!.AsObject()));
        Assert.False(WorkItemToolsService.IsDisabled(JsonNode.Parse("""{"key":"x"}""")!.AsObject()));

        var kinds = new HashSet<string> { "branch", "manual" };
        SmartActionsService.ValidateTemplate(JsonNode.Parse("""{"key":"t","title":"T","tasks":[{"title":"a","kind":"branch"}]}""")!.AsObject(), kinds);
        Assert.Contains("sub-tarefa", Assert.Throws<DomainException>(() =>
            SmartActionsService.ValidateTemplate(JsonNode.Parse("""{"key":"t","title":"T","tasks":[]}""")!.AsObject(), kinds)).Message);
        Assert.Contains("'inventado' não existe", Assert.Throws<DomainException>(() =>
            SmartActionsService.ValidateTemplate(JsonNode.Parse("""{"key":"t","title":"T","tasks":[{"title":"a","kind":"inventado"}]}""")!.AsObject(), kinds)).Message);
        Assert.Throws<DomainException>(() =>
            SmartActionsService.ValidateTemplate(JsonNode.Parse("""{"key":"t","tasks":[{"title":"a","kind":"branch"}]}""")!.AsObject(), kinds));
    }

    // ── conversa PRMAKE ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_prmake_key_is_one_conversation_and_never_a_devops_card()
    {
        Assert.True(PrmakeKey.Is("prmake"));
        Assert.True(PrmakeKey.Is(" #PRMAKE "));
        Assert.False(PrmakeKey.Is("PRMAKE1"));
        Assert.Equal("PRMAKE", CaseChat.NormalizeCard("prmake"));
        Assert.Equal("PRMAKE", SkillsRulesService.NormalizeCard("#prmake"));
        Assert.False(OwnerKey.IsCard("PRMAKE"));
        Assert.False(OwnerKey.IsCard("E12"));
        Assert.True(OwnerKey.IsCard("78560"));
        Assert.Throws<InvalidOperationException>(() => solvace.prform.Execution.DevOpsActionRunner.EnsureCard("PRMAKE"));
    }

    [Fact]
    public void Each_specialist_gets_its_own_extra_instructions()
    {
        Assert.Equal(SkillsConfigurationKeys.SpecialistPrmakeInstructions, ExecutionQueueController.SpecialistInstructionsKey("PRMAKE"));
        Assert.Equal(SkillsConfigurationKeys.SpecialistDeskInstructions, ExecutionQueueController.SpecialistInstructionsKey("E12"));
        Assert.Equal(SkillsConfigurationKeys.SpecialistCaseInstructions, ExecutionQueueController.SpecialistInstructionsKey("78560"));
        Assert.Equal(string.Empty, ExecutionQueueController.InstructionsBlock("  "));
        var block = ExecutionQueueController.InstructionsBlock("Responda sempre com a data.");
        Assert.StartsWith("\n\nOrientacoes a mais da Governanca do PRMake", block);
        Assert.EndsWith("Responda sempre com a data.", block);
    }

    [Fact]
    public void Writing_governance_tools_act_as_the_requester_and_reading_ones_do_not()
    {
        foreach (var tool in solvace.prform.Execution.GovernanceConfigMcpTools.WriteTools)
        {
            Assert.Contains(tool, solvace.prform.Execution.CaseSpecialistMiddleware.ActingTools);
            Assert.True(solvace.prform.Execution.CaseSpecialistMiddleware.IsAllowed(tool));
        }
        Assert.DoesNotContain("prmake_gov_skills", solvace.prform.Execution.CaseSpecialistMiddleware.ActingTools);
    }

    // ── apoio ───────────────────────────────────────────────────────────────────────────────

    private static string ReadEntry(byte[] zip, string path)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        using var reader = new StreamReader(archive.GetEntry(path)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private sealed class FixedOverlay(IReadOnlyList<GovernanceSkillOverride> active) : ISkillOverlay
    {
        public Task<IReadOnlyList<GovernanceSkillOverride>> ActiveAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<GovernanceSkillOverride>>(active.Where(o => o.IsActive).ToList());

        public void Invalidate()
        {
        }
    }

    /// <summary>Raiz de conteúdo = pasta do teste: o catálogo sobe até achar <c>skills/_tooling</c> no repositório.</summary>
    private sealed class TestEnvironment : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
    {
        public static string RepoRoot
        {
            get
            {
                for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
                    if (Directory.Exists(Path.Combine(dir.FullName, "skills", "_tooling"))) return dir.FullName;
                throw new InvalidOperationException("Repositório não encontrado.");
            }
        }

        public string ApplicationName { get; set; } = "tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public string EnvironmentName { get; set; } = "Test";
        public string WebRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
