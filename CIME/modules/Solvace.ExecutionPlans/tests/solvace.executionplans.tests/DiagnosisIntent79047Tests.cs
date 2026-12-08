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
    [InlineData("")]
    [InlineData(null)]
    public void Simple_requests_stay_quick(string? text) => Assert.False(DiagnosisIntent.Matches(text));
}
