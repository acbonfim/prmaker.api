using System.Text.Json;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>
/// 0111: ação de IA da tela pelo executor — Claude sem ferramentas, sem MCP e sem os settings da pessoa; o prompt vai pela entrada
/// padrão (não na linha de comando); o texto final volta no fim do pedido, cortado no teto.
/// </summary>
[Collection("env")]
public class AiGenerate0111Tests
{
    [Fact]
    public void Generation_runs_without_tools_mcp_or_the_person_settings()
    {
        var args = JobRunner.AiGenerateArgs("/tmp/s.json");

        Assert.Equal("", args[args.IndexOf("--tools") + 1]);
        Assert.Equal("project", args[args.IndexOf("--setting-sources") + 1]);
        Assert.Equal("/tmp/s.json", args[args.IndexOf("--settings") + 1]);
        Assert.Contains("--strict-mcp-config", args);
        Assert.DoesNotContain("--mcp-config", args);
        Assert.Contains("--disable-slash-commands", args);
        Assert.DoesNotContain("--add-dir", args);
        Assert.Contains("SO com o resultado", args[args.IndexOf("--system-prompt") + 1]);
    }

    [Fact]
    public void Claim_is_recognized_as_an_ai_generation_in_the_base_lane()
    {
        const string json = """
            {"request":{"id":"6f1c2a52-6a0e-4b8e-9a51-0b7c2f1e9d10","cardNumber":"AI-0123456789AB","kind":"ai-generate"},
             "freshPrompt":"Gere a descrição do PR","resumePrompt":"Gere a descrição do PR","phase":"ai-generate","model":"sonnet","effort":"low"}
            """;

        var claim = JsonSerializer.Deserialize(json, AgentJson.Default.ClaimResponse)!;
        var job = new JobRunner(new AgentConfig(), null!, claim);

        Assert.True(job.IsAiGenerate);
        Assert.False(job.IsBaseAsk);
        Assert.False(job.IsSpecialist);
    }

    [Fact]
    public void Result_text_comes_from_the_result_event_and_is_capped()
    {
        using var ok = JsonDocument.Parse("""{"type":"result","subtype":"success","result":"## Descrição\nCorrige o filtro."}""");
        Assert.Equal("## Descrição\nCorrige o filtro.", JobRunner.ResultText(ok.RootElement.Clone()));

        using var empty = JsonDocument.Parse("""{"type":"result","subtype":"success","result":"  "}""");
        Assert.Null(JobRunner.ResultText(empty.RootElement.Clone()));
        Assert.Null(JobRunner.ResultText(null));

        var big = new string('x', 500_000);
        using var large = JsonDocument.Parse("{\"result\":\"" + big + "\"}");
        Assert.Equal(400_000, JobRunner.ResultText(large.RootElement.Clone())!.Length);
    }

    [Fact]
    public void Finish_sends_the_text_without_reflection()
    {
        var json = JsonSerializer.Serialize(new FinishRequest { Outcome = "done", ResultText = "texto" }, AgentJson.Default.FinishRequest);

        Assert.Contains("\"resultText\":\"texto\"", json);
    }
}
