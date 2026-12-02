using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using solvace.azure.application.Contract;
using solvace.azure.domain.Models;
using solvace.prform.Execution;
using solvace.prform.infra.Migrations;
using solvace.prform.Skills;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// 0117 (card 79155): fechamento do card tratado pelos itens — a ferramenta <c>fechamento-tratamento</c> (textos de TODOS os
/// itens, sem mover o card) e as pendências do fechamento lidas do DevOps para a sugestão "Fechar o card pelo PRMake?".
/// </summary>
public class HandlingClosing0117Tests
{
    private static JsonObject Template() => JsonNode.Parse(SeedHandlingClosing0117.NewTemplate)!.AsObject();

    [Fact]
    public void Template_closes_the_bug_from_the_whole_handling_without_moving_the_card()
    {
        var template = Template();
        Assert.Equal((CardHandlingClosing.TemplateKey, "closing"), ((string?)template["key"], (string?)template["type"]));
        Assert.True(WorkItemTemplateRenderer.Evaluate(template, new WorkItemTemplateContext { Card = "79155", Type = "bug" }).Applicable);
        Assert.False(WorkItemTemplateRenderer.Evaluate(template, new WorkItemTemplateContext { Card = "1", Type = "user-story" }).Applicable);
        foreach (var text in Strings(template))
            Assert.True(WorkItemTemplateRenderer.UnknownMarkers(text).Count == 0, $"marcador desconhecido em \"{text}\"");

        var tasks = template["tasks"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal(("research", "handling"), ((string?)tasks[0]["kind"], (string?)tasks[0]["params"]!["scope"]));
        Assert.Equal(("pr-text", "handling"), ((string?)tasks[1]["kind"], (string?)tasks[1]["params"]!["source"]));
        var actions = tasks.Where(t => (string?)t["kind"] == "devops-action").Select(t => (string?)t["params"]!["action"]).ToList();
        Assert.Equal(["rootcause", "classify", "summary", "zero-remaining"], actions);   // nenhuma move o card

        var rendered = WorkItemTemplateRenderer.Render(template, new WorkItemTemplateContext { Card = "79155", Type = "bug" }, new Dictionary<string, string>());
        Assert.Equal(6, rendered.Tasks.Count);
    }

    [Fact]
    public async Task Closing_pendencies_come_from_the_card_alerts()
    {
        var devOps = new ExecutionCardDevOps(null!, null!, Azure(new AzureCardAlerts { MissingRootCause = true, MissingBugType = true, RemainingNotZero = true }),
            new Microsoft.AspNetCore.Http.HttpContextAccessor(), NullLogger<ExecutionCardDevOps>.Instance);
        var p = await devOps.GetClosingPendenciesAsync("79155", default);
        Assert.NotNull(p);
        Assert.True(p!.IsBug);
        Assert.Equal(["root cause", "Bug Type", "Remaining zerado"], p.Missing);

        var done = new ExecutionCardDevOps(null!, null!, Azure(new AzureCardAlerts()), new Microsoft.AspNetCore.Http.HttpContextAccessor(),
            NullLogger<ExecutionCardDevOps>.Instance);
        Assert.Empty((await done.GetClosingPendenciesAsync("79155", default))!.Missing);
        Assert.Null(await done.GetClosingPendenciesAsync("E123", default));   // épico não é card do DevOps
    }

    private static IAzureService Azure(AzureCardAlerts alerts) => Stub<IAzureService>((m, _) => m.Name == nameof(IAzureService.GetCardFullAsync)
        ? Task.FromResult<AzureCardFullResponse?>(new AzureCardFullResponse
        {
            Id = 79155,
            Fields = new Dictionary<string, JsonElement>
            {
                ["System.WorkItemType"] = JsonSerializer.SerializeToElement("Bug"),
                ["System.State"] = JsonSerializer.SerializeToElement("Planning (done)"),
            },
            Alerts = alerts,
        })
        : null);

    private static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => [s],
        JsonObject o => o.SelectMany(p => Strings(p.Value)),
        JsonArray a => a.SelectMany(Strings),
        _ => [],
    };

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, WorkItemTemplateRendererTests.StubProxy>();
        ((WorkItemTemplateRendererTests.StubProxy)(object)proxy).Handler = handler;
        return proxy;
    }
}
