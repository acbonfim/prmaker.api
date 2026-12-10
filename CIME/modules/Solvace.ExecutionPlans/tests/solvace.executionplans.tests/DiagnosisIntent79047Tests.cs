using solvace.executionplans.domain.Entities;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>Card 79047: pedido de diagnóstico ao especialista sobe sozinho para "investigar a fundo".</summary>
public class DiagnosisIntent79047Tests
{
    [Theory]
    [InlineData("o qa retornou nok em performance test. Cria um item de trabalho pra analisar")]
    [InlineData("por que a sessão cai depois do link?")]
    [InlineData("investiga o que aconteceu no deploy")]
    [InlineData("a tela não carrega depois de trocar de planta")]
    [InlineData("deu erro 500 ao salvar")]
    [InlineData("qual a causa raiz disso?")]
    [InlineData("consegue reproduzir no ambiente?")]
    [InlineData("o usuário foi deslogado")]
    public void Diagnosis_requests_go_deep(string text) => Assert.True(DiagnosisIntent.Matches(text));

    [Theory]
    [InlineData("executa")]
    [InlineData("pode voltar o agendamento da 1196 pra umas 17:20")]
    [InlineData("publica na timeline")]
    [InlineData("lança 2 horas no card")]
    [InlineData("sem problema, pode seguir")]
    [InlineData("se nao eh um bug, vamos levar para uma historia no epico")] // card 80284: "bug" sozinho não é diagnóstico
    [InlineData("")]
    [InlineData(null)]
    public void Simple_requests_stay_quick(string? text) => Assert.False(DiagnosisIntent.Matches(text));

    [Fact]
    public void Deep_from_text_keeps_the_quick_model_and_the_person_mark_upgrades_it()
    {
        var now = DateTimeOffset.UtcNow;
        var owner = Guid.NewGuid();
        ExecutionRequest New() => new("80284", ExecutionRequestKind.Specialist, ExecutionRequestSource.Case, owner, "Alex", owner, "Alex",
            null, null, null, null, false, now);

        var auto = New();
        auto.MarkDeep(now, model: false);
        Assert.True(auto.Deep);
        Assert.False(auto.DeepModel);

        // a pessoa marca "a fundo" depois, com o pedido ainda na fila: sobe para o modelo de investigação
        auto.MarkDeep(now, model: true);
        Assert.True(auto.DeepModel);

        // e não desce de novo
        auto.MarkDeep(now, model: false);
        Assert.True(auto.DeepModel);
    }
}
