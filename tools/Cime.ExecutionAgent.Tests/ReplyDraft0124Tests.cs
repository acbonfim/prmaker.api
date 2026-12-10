using System.Text.Json;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>0124: o "digitando" — o texto do prmake_case_reply lido do JSON parcial do stream (--include-partial-messages).</summary>
public class ReplyDraft0124Tests
{
    private static JsonElement Ev(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static void Delta(ReplyDraft d, int index, string partial) =>
        d.OnStreamEvent(Ev($"{{\"type\":\"content_block_delta\",\"index\":{index},\"delta\":{{\"type\":\"input_json_delta\",\"partial_json\":{Quote(partial)}}}}}"));

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    [Theory]
    [InlineData("{\"card\":\"MAKO-1\",\"text\":\"Oi, Al", "Oi, Al")]
    [InlineData("{\"card\":\"MAKO-1\",\"text\":\"linha 1\\nlinha \\\"2\\\"", "linha 1\nlinha \"2\"")]
    [InlineData("{\"card\":\"MAKO-1\",\"text\":\"acento \\u00e9 ok", "acento é ok")]
    [InlineData("{\"card\":\"MAKO-1\",\"text\":\"corte no escape \\", "corte no escape ")]
    [InlineData("{\"card\":\"MAKO-1\",\"choice\":{\"text\":\"nao e este\"},\"text\":\"este", "este")]
    [InlineData("{\"card\":\"MAKO-1\",\"te", null)]
    [InlineData("{\"text\":", null)]
    public void Reads_the_text_field_so_far(string json, string? expected) => Assert.Equal(expected, ReplyDraft.PartialField(json, "text"));

    [Fact]
    public void Follows_only_the_reply_tool_and_signals_done_once()
    {
        var d = new ReplyDraft();
        // Outra ferramenta (bloco 0) não conta.
        d.OnStreamEvent(Ev("{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"name\":\"mcp__prmake__prmake_case_context\"}}"));
        Delta(d, 0, "{\"card\":\"MAKO-1\",\"text\":\"nada");
        Assert.Null(d.Next());

        d.OnStreamEvent(Ev("{\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"tool_use\",\"name\":\"mcp__prmake__prmake_case_reply\",\"input\":{}}}"));
        Delta(d, 1, "{\"card\":\"MAKO-1\",");
        Assert.Null(d.Next());
        Delta(d, 1, "\"text\":\"Verifiquei o seu ");
        Assert.Equal(("Verifiquei o seu ", false), d.Next());
        Assert.Null(d.Next()); // nada novo
        Delta(d, 1, "calendário\"}");
        Assert.Equal(("Verifiquei o seu calendário", false), d.Next());
        d.OnStreamEvent(Ev("{\"type\":\"content_block_stop\",\"index\":1}"));
        Assert.Equal(("Verifiquei o seu calendário", true), d.Next());
        Assert.Null(d.Next());
    }

    [Theory]
    [InlineData("prmake_case_reply", true)]
    [InlineData("mcp__prmake__prmake_case_reply", true)]
    [InlineData("mcp__prmake__prmake_case_reply_x", false)]
    [InlineData("prmake_case_context", false)]
    public void Reply_tool(string name, bool expected) => Assert.Equal(expected, ReplyDraft.IsReply(name));
}
