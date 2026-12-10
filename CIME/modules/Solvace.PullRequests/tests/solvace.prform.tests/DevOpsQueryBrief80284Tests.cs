using System.Text.Json;
using solvace.prform.Execution;
using Xunit;

namespace solvace.prform.tests;

/// <summary>Card 80284 (custo): a lista do prmake_devops_query leva texto longo sem HTML e cortado.</summary>
public class DevOpsQueryBrief80284Tests
{
    private static JsonElement Str(string s) => JsonDocument.Parse(JsonSerializer.Serialize(s)).RootElement.Clone();

    [Fact]
    public void Long_html_field_becomes_short_plain_text_and_short_fields_stay()
    {
        var repro = "<div><p>Solicito altera&ccedil;&atilde;o da GM-147</p><img src=\"data:image/png;base64," + new string('A', 5000) + "\"></div>"
                    + string.Concat(Enumerable.Repeat("<p>passo   do repro</p>", 80));
        var fields = new Dictionary<string, object?>
        {
            ["System.Title"] = Str("Gerdau - Cotia - MOC - GM-147"),
            ["Microsoft.VSTS.TCM.ReproSteps"] = Str(repro),
            ["System.Id"] = JsonDocument.Parse("80284").RootElement.Clone()
        };

        var brief = DevOpsMcpTools.Brief(fields);

        Assert.Equal(fields["System.Title"], brief["System.Title"]);
        Assert.Equal(fields["System.Id"], brief["System.Id"]);
        var text = Assert.IsType<string>(brief["Microsoft.VSTS.TCM.ReproSteps"]);
        Assert.StartsWith("Solicito alteração da GM-147 passo do repro", text);
        Assert.DoesNotContain("<", text);
        Assert.DoesNotContain("base64", text);
        Assert.EndsWith("(texto inteiro: prmake_devops_card_get)", text);
        Assert.True(text.Length < DevOpsMcpTools.QueryTextLimit + 60);
    }
}
