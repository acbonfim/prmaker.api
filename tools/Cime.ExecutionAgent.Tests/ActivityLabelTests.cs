using System.Text.Json;
using Cime.ExecutionAgent;
using Xunit;

namespace Cime.ExecutionAgent.Tests;

/// <summary>
/// Sessão ao vivo: o feed "O que está sendo feito" mais perto do Claude Code — complemento do rótulo (descrição do
/// comando, trecho lido), o que o Claude escreve entre as ferramentas, a lista de tarefas e a ferramenta que falhou.
/// </summary>
public class ActivityLabelTests
{
    private static ActivityItem? From(string json) =>
        ActivityLabel.From(JsonDocument.Parse(json).RootElement, [], "/tmp/ws");

    [Fact]
    public void Bash_keeps_the_label_and_takes_the_description_as_detail_never_the_command()
    {
        var item = From("""{"type":"tool_use","name":"Bash","input":{"command":"grep -rn RN-012 src","description":"Procura a regra RN-012 no módulo"}}""");

        Assert.Equal("Procurando “RN-012”", item!.Label);
        Assert.Equal("Procura a regra RN-012 no módulo", item.Detail);
        Assert.DoesNotContain("grep", item.Detail);
    }

    [Fact]
    public void Description_with_a_secret_is_dropped()
    {
        var item = From("""{"type":"tool_use","name":"Bash","input":{"command":"psql -h db -c select","description":"Conecta com password=abc"}}""");

        Assert.Equal("Consultando o banco", item!.Label);
        Assert.Null(item.Detail);
    }

    [Fact]
    public void Read_with_a_range_says_the_lines()
    {
        var item = From("""{"type":"tool_use","name":"Read","input":{"file_path":"/tmp/ws/api/Foo.cs","offset":120,"limit":40}}""");

        Assert.Equal("Lendo Foo.cs (api)", item!.Label);
        Assert.Equal("linhas 120–159", item.Detail);
    }

    [Fact]
    public void Todo_list_becomes_the_current_task_with_the_count()
    {
        var item = From("""
            {"type":"tool_use","name":"TodoWrite","input":{"todos":[
              {"content":"Ler o card","activeForm":"Lendo o card","status":"completed"},
              {"content":"Confirmar no código","activeForm":"Confirmando no código","status":"in_progress"},
              {"content":"Levantar a causa","activeForm":"Levantando a causa","status":"pending"}]}}
            """);

        Assert.Equal("Confirmando no código (1/3)", item!.Label);
        Assert.Equal(ActivityLabel.TodoTool, item.Tool);
        Assert.Equal("Próximas: Levantar a causa", item.Detail);
    }

    [Fact]
    public void What_Claude_says_splits_into_first_sentence_and_the_rest()
    {
        var item = ActivityLabel.Said("Vou confirmar no **código** onde o filtro entra. Depois comparo com a `RN-012`\n\ne publico.");

        Assert.Equal("Vou confirmar no código onde o filtro entra.", item!.Label);
        Assert.Equal("Depois comparo com a RN-012 e publico.", item.Detail);
        Assert.Equal(ActivityLabel.SayTool, item.Tool);
    }

    [Fact]
    public void Long_sentence_is_cut_in_the_label_and_continues_in_the_detail()
    {
        var text = new string('a', 300);
        var item = ActivityLabel.Said(text);

        Assert.Equal(120, item!.Label.Length);
        Assert.StartsWith("…", item.Detail);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("ok")]
    [InlineData("A conexão usa Server=db.local; e a senha está em PGPASSWORD")]
    public void Empty_or_secret_text_is_not_shown(string? text) => Assert.Null(ActivityLabel.Said(text));

    [Fact]
    public void Failed_tool_keeps_the_label_without_the_error_message()
    {
        var read = From("""{"type":"tool_use","name":"Read","input":{"file_path":"/tmp/ws/api/Foo.cs"}}""")!;

        var failed = ActivityLabel.Failed(read);

        Assert.Equal("Falhou: Lendo Foo.cs (api)", failed.Label);
        Assert.Equal(ActivityLabel.ErrorTool, failed.Tool);
        Assert.Null(failed.Detail);
    }

    [Fact]
    public void Tracker_keeps_forty_and_collapses_only_the_same_label_and_detail()
    {
        var tracker = new ActivityTracker();
        for (var i = 0; i < 50; i++) tracker.Add(new ActivityItem { Label = $"Passo {i}", At = DateTimeOffset.UtcNow });
        tracker.Add(new ActivityItem { Label = "Passo 49", Detail = "outro", At = DateTimeOffset.UtcNow });

        var (current, recent) = tracker.Take();

        Assert.Equal(ActivityTracker.MaxRecent, recent!.Count);
        Assert.Equal("outro", current!.Detail);
        Assert.Equal("Passo 49", recent[1].Label);
    }
}
