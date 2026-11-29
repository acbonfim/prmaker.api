using System.Text.Json.Nodes;
using solvace.prform.infra.Migrations;
using solvace.prform.PluginSettings;
using solvace.prform.Skills;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0109: "Meus acessos" — ambientes e servidores de banco que a tela oferece (sem segredo), vindos da configuração.</summary>
public class Accesses0109Tests
{
    [Fact]
    public void Defaults_bring_the_validation_environments_and_the_known_database_aliases()
    {
        var c = AccessCatalog.Build(null, null, null);

        Assert.Contains(c.Environments, e => e.Key == "qa" && e.Url == "https://qa.solvacelabs.com/" && e.User == "admin@ewcm.com.br" && !e.ReadOnly);
        Assert.Contains(c.Environments, e => e.Key == "demo" && e.ReadOnly);
        var aliases = c.Databases.Select(d => d.Alias).ToList();
        // os da configuração primeiro, depois os bancos dos ambientes (sem repetir prod/prod1/corporate)
        Assert.Equal(["prod", "prod1", "prod3", "prod4", "corporate", "dev", "qa", "sandboxefeso"], aliases);
        Assert.Equal("config", c.Databases.Single(d => d.Alias == "prod1").Source);
        Assert.Equal("environment", c.Databases.Single(d => d.Alias == "qa").Source);
        Assert.Equal("admin{plant}@solvacelabs.com", c.PlantAdminPattern);
    }

    [Fact]
    public void Admin_configuration_wins_and_hosts_fill_the_screen()
    {
        const string servers = """[{"alias":"prod","label":"Produção A","hosts":"a.rds.example.com, b.rds.example.com"},{"alias":"novo","label":"Novo"},{"label":"sem alias"}]""";
        const string envs = """{"environments":[{"key":"x","label":"X","url":"https://x.solvacelabs.com/","database":{"host":"prodx","global":"G"}}],"plantAdminPattern":"adm{plant}@s.com"}""";
        const string reference = """{"environment":"DEMO","host":"prod","global":"DB_DEMO"}""";

        var c = AccessCatalog.Build(envs, servers, reference);

        Assert.Equal(["x"], c.Environments.Select(e => e.Key));
        Assert.Equal(["prod", "novo", "prodx"], c.Databases.Select(d => d.Alias));
        Assert.Equal(["a.rds.example.com", "b.rds.example.com"], c.Databases[0].Hosts);
        Assert.Equal("Produção A", c.Databases[0].Label);
        Assert.Equal("adm{plant}@s.com", c.PlantAdminPattern);
    }

    [Fact]
    public void Invalid_admin_json_falls_back_to_the_defaults()
    {
        var c = AccessCatalog.Build("não é json", "[nem isso", "{");
        Assert.Contains(c.Databases, d => d.Alias == "prod3");
        Assert.Contains(c.Environments, e => e.Key == "sandboxefeso");
    }

    [Fact]
    public void Seed_matches_the_code_and_is_cataloged()
    {
        Assert.Equal(AccessCatalog.DefaultDatabaseServersJson, SeedAccesses0109.DatabaseServers);
        Assert.Equal(5, JsonNode.Parse(SeedAccesses0109.DatabaseServers)!.AsArray().Count);
        var field = PluginSettingsCatalog.Fields.Single(f => f.Key == SkillsConfigurationKeys.DatabaseServers);
        Assert.Equal(SettingTypes.Table, field.Type);
        Assert.Equal(PluginSettingsCatalog.Skills, field.Plugin);
        Assert.DoesNotContain("password", SeedAccesses0109.DatabaseServers, StringComparison.OrdinalIgnoreCase);
    }
}
