using solvace.prform.Execution;
using solvace.prform.PluginSettings;
using solvace.prform.Skills;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0110: o que o executor recebe para clonar sozinho (repositórios gerenciados) — sem segredo, vindo da configuração.</summary>
public class ManagedRepos0110Tests
{
    [Theory]
    [InlineData(null, new string[0])]
    [InlineData("", new string[0])]
    [InlineData("edv-solvace, revamp-auditoria", new[] { "edv-solvace", "revamp-auditoria" })]
    [InlineData("edv-solvace\nrevamp-auditoria;EDV-SOLVACE", new[] { "edv-solvace", "revamp-auditoria" })]
    [InlineData("""["edv-solvace", {"name":"electradv/revamp-x"}]""", new[] { "edv-solvace", "electradv/revamp-x" })]
    public void Prefetch_list_accepts_the_admin_formats_without_repeating(string? value, string[] expected) =>
        Assert.Equal(expected, ManagedRepositories.ParsePrefetch(value));

    [Theory]
    [InlineData("../etc")]
    [InlineData(".git")]
    [InlineData("a/b/c")]
    [InlineData("repo with space")]
    [InlineData("x..y")]
    [InlineData("-x/repo")]
    public void Names_that_could_escape_the_folder_are_refused(string name)
    {
        Assert.False(ManagedRepositories.IsValidName(name));
        Assert.Empty(ManagedRepositories.ParsePrefetch(name));
    }

    [Fact]
    public void Patterns_come_from_the_branch_strategy_object_or_text()
    {
        const string strategy = """{"repositories":[{"match":"edv-solvace","kind":"legacy"},{"match":"revamp-*","kind":"revamp"},{"kind":"x"},{"match":""}],"flows":{}}""";
        var patterns = ManagedRepositories.ParsePatterns(strategy);
        Assert.Equal(["edv-solvace", "revamp-*"], patterns.Select(p => p.Match));
        Assert.Equal("revamp", patterns[1].Kind);

        var asText = System.Text.Json.JsonSerializer.Serialize(strategy);
        Assert.Equal(2, ManagedRepositories.ParsePatterns(asText).Count);
        Assert.Empty(ManagedRepositories.ParsePatterns("não é json"));
        Assert.Empty(ManagedRepositories.ParsePatterns(null));
    }

    [Fact]
    public void Web_address_of_github_and_enterprise()
    {
        Assert.Equal("https://github.com", ManagedRepositories.WebBase(null));
        Assert.Equal("https://github.com", ManagedRepositories.WebBase(new Uri("https://api.github.com/")));
        Assert.Equal("https://ghe.example.com", ManagedRepositories.WebBase(new Uri("https://ghe.example.com/api/v3/")));
    }

    [Fact]
    public void Prefetch_key_is_cataloged_empty_and_read_by_the_executor()
    {
        var field = PluginSettingsCatalog.Fields.Single(f => f.Key == SkillsConfigurationKeys.ManagedRepositoriesPrefetch);
        Assert.Equal(PluginSettingsCatalog.Skills, field.Plugin);
        Assert.Equal("", field.Default);
        Assert.Contains(SettingReaders.Executor, field.ReadBy);
        Assert.Equal(SkillsConfigurationKeys.ManagedRepositoriesPrefetch, solvace.prform.infra.Migrations.SeedManagedRepos0110.Key);
    }
}
