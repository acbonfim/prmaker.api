using solvace.prform.domain.Entities;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// Card 79807: PR do PRMake só abre com descrição de verdade — a referência ao card, links e a marca de quem pediu não contam.
/// </summary>
public class PullRequestDescription79807Tests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("AB#79807")]
    [InlineData("[AB#79807](https://dev.azure.com/solvacelabs/65d2329a-ef8a-41fd-8a14-96be000e7c91/_workitems/edit/79807)")]
    [InlineData("AB#79807\n\n_via Especialista do caso, a pedido de Alguém Com Um Nome Bem Comprido da Silva._")]
    [InlineData("AB#79807 fix")]
    [InlineData("https://github.com/electradv/edv-solvace/pull/31541 https://github.com/electradv/edv-solvace/pull/31542")]
    public void Reference_links_and_marks_alone_are_not_a_description(string? text) =>
        Assert.False(PullRequestDescription.IsMeaningful(text));

    [Theory]
    [InlineData("**Summary**\nRemoves the redirectId from the saved Kaizen search filter so the list is not frozen on one item.")]
    [InlineData("AB#79807\n\nO filtro salvo da Busca de Kaizen não guarda mais o redirectId; Limpar filtros solta a lista.")]
    public void Real_text_is_a_description(string text) =>
        Assert.True(PullRequestDescription.IsMeaningful(text));

    [Fact]
    public void Message_tells_what_to_do()
    {
        Assert.StartsWith("Sem descrição o PR não é aberto", PullRequestDescription.MissingMessage);
        Assert.DoesNotContain("pr-text", PullRequestDescription.MissingMessage); // texto de tela, sem nome de script
    }
}
