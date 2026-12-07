using Newtonsoft.Json.Linq;
using solvace.prform.application.Teams;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Entities.Teams;
using solvace.prform.PluginSettings;
using solvace.prform.Skills;
using solvace.prform.Teams;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// 0122: grupos do Teams (URL só de Workflow, disponível = ativo + URL, quem edita), modelos de mensagem, Adaptive Card do
/// envio e a configuração do envio automático (combobox de grupo).
/// </summary>
public class TeamsGroups0122Tests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-07T15:00:00Z");
    private const string Url = "https://prod-12.westus.logic.azure.com:443/workflows/abc/triggers/manual/paths/invoke?sig=SEGREDO123";
    private static readonly Guid Alex = Guid.NewGuid();

    [Fact]
    public void Group_is_available_only_active_and_with_a_workflow_url()
    {
        var group = new TeamsGroup("Somente Dev", "devs", null, true, null, Alex, "Alex", Now);
        Assert.False(group.IsConfigured);
        Assert.False(group.IsAvailable);

        group.Update("Somente Dev", "devs", Url, true, null, "Alex", Now);
        Assert.True(group.IsAvailable);
        group.Update("Somente Dev", "devs", null, false, null, "Alex", Now);
        Assert.Equal(Url, group.WebhookUrl); // vazio/null no PUT mantém a URL
        Assert.False(group.IsAvailable);
    }

    [Theory]
    [InlineData("http://prod-12.westus.logic.azure.com/x")]
    [InlineData("https://evil.example.com/hook")]
    [InlineData("https://127.0.0.1/hook")]
    [InlineData("não é url")]
    public void Group_refuses_urls_that_are_not_teams_workflows(string url) =>
        Assert.Throws<DomainException>(() => new TeamsGroup("G", null, url, true, null, Alex, "Alex", Now));

    [Fact]
    public void Webhook_is_masked_and_only_owner_admin_or_seeded_suggestion_edit()
    {
        var group = new TeamsGroup("G", null, Url, true, null, Alex, "Alex", Now);
        var masked = group.MaskedWebhook()!;
        Assert.DoesNotContain("SEGREDO", masked);
        Assert.StartsWith("https://prod-12.westus.logic.azure.com/", masked);
        Assert.True(group.CanEdit(Alex, false));
        Assert.False(group.CanEdit(Guid.NewGuid(), false));
        Assert.True(group.CanEdit(Guid.NewGuid(), true));

        var suggestion = new TeamsGroup("Sugestão", null, null, true, null, null, "PRMake (sugestão)", Now, suggested: true);
        Assert.True(suggestion.CanEdit(Guid.NewGuid(), false));
    }

    [Fact]
    public void Group_name_is_required_and_deleted_group_is_not_available()
    {
        Assert.Throws<DomainException>(() => new TeamsGroup("  ", null, null, true, null, Alex, "Alex", Now));
        var group = new TeamsGroup("G", null, Url, true, null, Alex, "Alex", Now);
        group.Delete("Alex", Now);
        Assert.False(group.IsAvailable);
    }

    [Fact]
    public void Template_needs_title_or_text_and_button_link()
    {
        Assert.Throws<DomainException>(() => new TeamsMessageTemplate("M", null, "", " ", null, null, null, true, null, Alex, "Alex", Now));
        Assert.Throws<DomainException>(() => new TeamsMessageTemplate("M", null, "T", "", "Abrir", null, null, true, null, Alex, "Alex", Now));
        Assert.Throws<DomainException>(() => new TeamsMessageTemplate("M", null, "T", "", "Abrir", "ftp://x", null, true, null, Alex, "Alex", Now));
        Assert.Throws<DomainException>(() => new TeamsMessageTemplate("M", null, "T", "", null, null, "Roxo", true, null, Alex, "Alex", Now));

        var template = new TeamsMessageTemplate("M", null, "T", "", "Abrir", "{cardUrl}", "good", true, [3, 3, 0], Alex, "Alex", Now);
        Assert.Equal("Good", template.TitleColor);
        Assert.Equal([3], template.GroupIds);
        Assert.True(template.AppliesTo(3));
        Assert.False(template.AppliesTo(4));
        Assert.True(new TeamsMessageTemplate("Livre", null, "{title}", "{message}", null, null, null, true, null, Alex, "Alex", Now).AppliesTo(4));
        Assert.True(template.ForgetGroup(3));
        Assert.True(template.AppliesTo(4));
    }

    [Fact]
    public void Card_is_an_adaptive_card_for_the_workflow()
    {
        var payload = JObject.Parse(TeamsGroupService.BuildCard("Pronto para QA — AB#79300", "O card **AB#79300**", "Accent", "Abrir o card", "https://app/x"));
        Assert.Equal("message", payload["type"]!.ToString());
        var content = payload["attachments"]![0]!["content"]!;
        Assert.Equal("AdaptiveCard", content["type"]!.ToString());
        Assert.Equal("Pronto para QA — AB#79300", content["body"]![0]!["text"]!.ToString());
        Assert.Equal("Accent", content["body"]![0]!["color"]!.ToString());
        Assert.Equal("https://app/x", content["actions"]![0]!["url"]!.ToString());

        var noButton = JObject.Parse(TeamsGroupService.BuildCard("", "Só texto", "Roxo", null, null));
        var body = noButton["attachments"]![0]!["content"]!;
        Assert.Single(body["body"]!);
        Assert.Null(body["actions"]);
    }

    [Fact]
    public void Unknown_variables_stay_and_known_ones_are_replaced() =>
        Assert.Equal("AB#79300 {nada}", TeamsGroupService.Render("AB#{card} {nada}", new Dictionary<string, string> { ["card"] = "79300" }));

    [Fact]
    public void Approval_group_setting_is_a_teams_group_combobox()
    {
        var field = PluginSettingsCatalog.Fields.Single(f => f.Key == TeamsConfigurationKeys.ApprovalGroupId);
        Assert.Equal(SettingTypes.TeamsGroup, field.Type);
        Assert.Equal("teams", field.Section);
        Assert.Null(PluginSettingsRules.Validate(field, "12"));
        Assert.NotNull(PluginSettingsRules.Validate(field, "abc"));
        Assert.NotNull(PluginSettingsRules.Validate(field, "0"));
        Assert.Equal("true", PluginSettingsCatalog.Fields.Single(f => f.Key == TeamsConfigurationKeys.ApprovalAutoEnabled).Default);
        // O layout do pedido de aprovação mora na seção Teams; a URL pessoal continua em Integrações.
        Assert.Equal("teams", PluginSettingsCatalog.Fields.Single(f => f.Key == TeamsConfigurationKeys.MessageTitle).Section);
        Assert.Equal("integracoes", PluginSettingsCatalog.Fields.Single(f => f.Key == TeamsConfigurationKeys.WebhookUrl).Section);
    }

    [Fact]
    public void Task_params_use_the_teams_pickers()
    {
        Assert.Equal(WorkItemParamInputs.TeamsGroup, WorkItemParamInputs.Default("teams-message", "group").Input);
        Assert.Equal(WorkItemParamInputs.TeamsTemplate, WorkItemParamInputs.Default("teams-message", "template").Input);
        Assert.Equal(WorkItemParamInputs.Textarea, WorkItemParamInputs.Default("teams-message", "message").Input);
        Assert.NotEqual(WorkItemParamInputs.TeamsGroup, WorkItemParamInputs.Default("comment", "group").Input);
    }

    [Fact]
    public void Seeded_kind_and_tools_are_valid_json()
    {
        var kind = JObject.Parse(solvace.prform.infra.Migrations.TeamsGroups0122.NewKind);
        Assert.Equal("teams-message", kind["kind"]!.ToString());
        Assert.Equal("teams-group", kind["params"]![0]!["input"]!.ToString());
        var tools = JArray.Parse(solvace.prform.infra.Migrations.TeamsGroups0122.NewTemplates);
        Assert.Equal(["mensagem-teams", "mensagem-teams-epico"], tools.Select(t => t["key"]!.ToString()));
        Assert.Equal("{ask:group}", tools[0]!["tasks"]![0]!["params"]!["group"]!.ToString());
        Assert.Equal("epic", tools[1]!["when"]!["type"]![0]!.ToString());
    }

    [Fact]
    public void Old_approval_validation_still_refuses_other_hosts() =>
        Assert.Throws<DomainException>(() => TeamsApprovalService.ValidateWebhookUrl("https://example.com/x"));
}
