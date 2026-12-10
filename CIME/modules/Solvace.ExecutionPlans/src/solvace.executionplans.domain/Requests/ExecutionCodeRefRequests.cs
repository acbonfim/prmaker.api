using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.domain.Requests;

/// <summary>0075: fotografia de um trecho de código (o <c>prmake-plan.sh coderef</c> monta a partir do arquivo local).</summary>
public class SaveExecutionCodeRefRequest
{
    public string? Repository { get; set; }
    public string? Path { get; set; }
    public string? CommitSha { get; set; }
    public string? Branch { get; set; }
    public string? Language { get; set; }
    public int StartLine { get; set; }
    public int? EndLine { get; set; }
    public int? FirstLine { get; set; }
    public string? Snapshot { get; set; }
    public string? Change { get; set; }
    public string? Title { get; set; }
    public string? Why { get; set; }
    public string? Proposal { get; set; }
    public List<ExecutionCodeAnnotation>? Annotations { get; set; }

    public ExecutionCodeCapture ToCapture() => new(Repository, Path, CommitSha, Branch, Language, StartLine, EndLine, FirstLine,
        Snapshot, Change, Title, Why, Proposal, Annotations);
}

/// <summary>0076: preferência de publicação automática da situação (null = seguir o padrão global).</summary>
public class SituationPostSettingsRequest
{
    public bool? AutoPost { get; set; }
}

/// <summary>0076: seguir a análise sem as evidências do DevOps (o usuário autorizou).</summary>
/// <summary>0128: leitura de uma evidência (texto completo do leitor de evidências, markdown).</summary>
public class SaveEvidenceReadingRequest
{
    public string? Text { get; set; }
}

public class SkipExecutionEvidenceRequest
{
    public string? Reason { get; set; }
}

/// <summary>0075: contexto da passagem gravado pela skill ao entrar em espera.</summary>
public class SetExecutionHandoffRequest
{
    public string? Text { get; set; }
}

/// <summary>0075: a situação renderizada (HTML) para a discussion do DevOps.</summary>
public class PublishExecutionSituationRequest
{
    public string? Html { get; set; }
    /// <summary>0078: texto editado pela pessoa (markdown); vazio = o resumo gerado.</summary>
    public string? Markdown { get; set; }
}

/// <summary>0078: responder uma sugestão do assistente.</summary>
public class ActOnSuggestionRequest
{
    public string? Action { get; set; }
}

/// <summary>0078: texto novo de um arquivo do plano.</summary>
public class UpdateArtifactTextRequest
{
    public string? Content { get; set; }
}

/// <summary>0075: ajuste parcial (campo ausente = não muda; texto vazio limpa).</summary>
public class PatchExecutionCodeRefRequest
{
    public string? Change { get; set; }
    public string? Title { get; set; }
    public string? Why { get; set; }
    public string? Proposal { get; set; }
    public List<ExecutionCodeAnnotation>? Annotations { get; set; }
    public string? Implemented { get; set; }
    public string? ImplementedSha { get; set; }

    public ExecutionCodeRefPatch ToPatch() => new(Change, Title, Why, Proposal, Annotations, Implemented, ImplementedSha);
}

/// <summary>0117: começar o tratamento sem plano — o que a pessoa já sabe (análise feita fora, o caminho escolhido).</summary>
public class StartCardHandlingRequest
{
    public string? Note { get; set; }
}
