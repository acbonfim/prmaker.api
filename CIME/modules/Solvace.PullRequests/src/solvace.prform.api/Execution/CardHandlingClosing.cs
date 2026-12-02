using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;
using solvace.prform.Skills;

namespace solvace.prform.Execution;

/// <summary>
/// 0117 (card 79155): "Fechar o card pelo PRMake?" — monta o item da ferramenta <c>fechamento-tratamento</c> (texto do PRMake,
/// root cause, classificação + Bug Type, resumo PT/EN e Remaining, gerados a partir de TODOS os itens do card) e, se pedido,
/// executa na máquina de quem clicou. Resolve o resto sob demanda (o plano é dependência do item de trabalho).
/// </summary>
public class CardHandlingClosing(IServiceProvider services, ILogger<CardHandlingClosing> logger) : ICardHandlingClosing
{
    public const string TemplateKey = "fechamento-tratamento";

    public async Task<(bool Ok, string Message, long? Number)> CreateAsync(string cardNumber, bool execute, ExecutionActor actor, CancellationToken cancellationToken)
    {
        var card = cardNumber.Trim();
        var items = services.GetRequiredService<IWorkItemApplication>();
        var existing = (await items.ListAsync(card, cancellationToken))
            .FirstOrDefault(i => i.Type == WorkItemType.Closing && CardHandlingRules.IsHandlingItem(i.Type, i.Status, i.PlanId));
        if (existing is not null)
            return (true, $"O fechamento já está no item #{existing.Number} ({existing.Status}).", existing.Number);

        long number;
        try
        {
            var tools = services.GetRequiredService<WorkItemToolsService>();
            var request = await tools.BuildCreateRequestAsync(card, new CreateFromTemplateRequest { TemplateKey = TemplateKey }, cancellationToken);
            number = (await items.CreateAsync(card, request, WorkItemOrigin.Template, actor, cancellationToken)).Number;
        }
        catch (Exception e) when (e is WorkItemTemplateException or DomainException or InvalidOperationException)
        {
            logger.LogWarning("Fechamento do card {Card} não montado: {Error}", card, e.Message);
            return (false, $"Não consegui montar o fechamento: {e.Message}", null);
        }
        if (!execute)
            return (true, $"Montei o fechamento no item #{number} — confira e clique em Executar.", number);
        try
        {
            await items.ExecuteAsync(number, actor, cancellationToken);
            return (true, $"Montei o fechamento no item #{number} e já pus para executar na sua máquina.", number);
        }
        catch (Exception e) when (e is DomainException or InvalidOperationException)
        {
            // Sem executor ligado, por exemplo: o item fica montado para executar depois.
            return (true, $"Montei o fechamento no item #{number}, mas não deu para executar agora ({e.Message}) — clique em Executar quando puder.", number);
        }
    }
}
