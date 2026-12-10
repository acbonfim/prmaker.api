using solvace.azure.application.Contract;
using solvace.azure.domain.Models;
using solvace.executionplans.application.Contracts;

namespace solvace.prform.Execution;

/// <summary>0076: evidências do card no DevOps (com a integração do DevOps de quem chama) para o plano de execução.</summary>
public class ExecutionCardEvidenceSource(IAzureService azure) : IExecutionCardEvidenceSource
{
    public async Task<IReadOnlyList<CardEvidence>> ListAsync(string cardNumber, CancellationToken cancellationToken) =>
        // 0099: épico (E123) não é card do DevOps — sem evidências.
        !solvace.executionplans.domain.Entities.OwnerKey.IsCard(cardNumber) ? [] :
        (await azure.GetCardEvidenceAsync(cardNumber.Trim(), cancellationToken))
            .Select(e => new CardEvidence(e.Key, e.Url, e.FileName, e.Source, e.SourceDetail, e.At, e.Size, e.Comment))
            .ToList();

    public async Task<CardEvidenceFile> DownloadAsync(CardEvidence evidence, long maxBytes, CancellationToken cancellationToken)
    {
        var file = await azure.DownloadAttachmentAsync(evidence.Url, maxBytes, cancellationToken);
        return new CardEvidenceFile(file.Data, file.ContentType, file.TooLarge, file.Size);
    }

    public async Task<CardEvidenceStream> OpenAsync(CardEvidence evidence, CancellationToken cancellationToken)
    {
        try
        {
            var file = await azure.OpenAttachmentAsync(evidence.Url, cancellationToken);
            return new CardEvidenceStream(file.Content, file.ContentType, file.Size ?? evidence.Size, file);
        }
        catch (solvace.azure.domain.Exceptions.DevOpsActionException e)
        {
            throw new solvace.executionplans.domain.Entities.DomainException(e.Message);
        }
    }
}
