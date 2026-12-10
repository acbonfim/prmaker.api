using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.application.Contracts;

/// <summary>Quem está agindo: nome para exibir e se é a skill (executora) ou uma pessoa na tela.</summary>
public record ExecutionActor(Guid? UserId, string Name, bool IsExecutor);

public record ExecutionArtifactUpload(string FileName, string? Kind, string? StepKey, string? Description, string ContentType, byte[] Data);

public record ExecutionArtifactFile(ExecutionArtifactResponse Artifact, byte[] Data);

public interface IExecutionPlanApplication
{
    Task<ExecutionPlanResponse> CreateAsync(CreateExecutionPlanRequest request, ExecutionActor actor, CancellationToken cancellationToken);
    Task<List<ExecutionPlanSummaryResponse>> GetByCardAsync(string cardNumber, CancellationToken cancellationToken);
    Task<ExecutionPlanResponse?> GetCurrentAsync(string cardNumber, CancellationToken cancellationToken);
    Task<ExecutionPlanResponse> GetAsync(Guid planId, CancellationToken cancellationToken);
    /// <summary>
    /// 0122: o plano de entrega aberto do card ganha a etapa "Pedir aprovação no Teams" depois de cada etapa de PR que ainda não
    /// tem (envio automático ligado; plano criado antes da regra). Best-effort; devolve se acrescentou.
    /// </summary>
    Task<bool> EnsureTeamsApprovalStepsAsync(string cardNumber, CancellationToken cancellationToken);

    Task<ExecutionPlanResponse> UpsertStepsAsync(Guid planId, UpsertExecutionStepsRequest request, ExecutionActor actor, CancellationToken cancellationToken);
    /// <summary>Etapa nova, pendente, a pedido de uma pessoa — sem mexer nas outras (antes da etapa em andamento).</summary>
    Task<ExecutionStepResponse> AddStepAsync(Guid planId, ExecutionStepDefinition definition, string? beforeKey, ExecutionActor actor, CancellationToken cancellationToken,
        string? position = null);
    /// <summary>
    /// Card 78794: entrega já feita que foi refeita (script recusado, chamado corrigido). A etapa nova entra logo depois da
    /// refeita, já concluída com o resultado, e leva os arquivos novos. A versão anterior de um arquivo de mesmo nome fica
    /// como "&lt;nome&gt;.anterior". As dependentes são avisadas, e a sub-tarefa refeita ganha "Refeita em #n" no resultado.
    /// </summary>
    Task<ExecutionStepResponse> RedoStepAsync(Guid planId, string redoneKey, ExecutionStepDefinition definition, string reason, string result,
        IReadOnlyList<ExecutionArtifactUpload> files, ExecutionActor actor, CancellationToken cancellationToken);
    /// <summary>
    /// Card 78680: mexe numa etapa sem cancelar o plano — move (first/last/up/down/before), pausa, continua ou cancela (com as
    /// que dependem dela, se pedido). Etapa em andamento atropelada: o plano é pausado e retomado na ordem nova.
    /// </summary>
    Task<ExecutionStepResponse> ControlStepAsync(Guid planId, string stepKey, WorkTaskControlRequest request, string? beforeKey,
        ExecutionActor actor, CancellationToken cancellationToken);
    Task<ExecutionStepResponse> UpdateStepAsync(Guid planId, string stepKey, UpdateExecutionStepRequest request, ExecutionActor actor, CancellationToken cancellationToken);
    Task<ExecutionStepResponse> CancelStepAsync(Guid planId, string stepKey, string reason, ExecutionActor actor, CancellationToken cancellationToken,
        string? replacedBy = null);
    /// <summary>0113: "Tentar de novo" na etapa que falhou.</summary>
    Task<ExecutionStepResponse> RetryStepAsync(Guid planId, string stepKey, ExecutionActor actor, CancellationToken cancellationToken);
    /// <summary>0113: corrige quem faz, o tipo e as dependências de uma etapa ainda não terminada.</summary>
    Task<ExecutionStepResponse> ReshapeStepAsync(Guid planId, string stepKey, string? executor, string? kind, IReadOnlyList<string>? dependsOn,
        ExecutionActor actor, CancellationToken cancellationToken);
    Task<ExecutionPlanResponse> ChangeStatusAsync(Guid planId, ChangeExecutionPlanStatusRequest request, ExecutionActor actor, CancellationToken cancellationToken);

    // 0024 — ações do usuário, perguntas e links
    Task<ExecutionStepResponse> StartStepAsync(Guid planId, string stepKey, ExecutionActor actor, CancellationToken cancellationToken);
    Task<ExecutionStepResponse> CompleteStepAsync(Guid planId, string stepKey, string? reason, ExecutionActor actor, CancellationToken cancellationToken);
    Task<List<ExecutionQuestionResponse>> AskAsync(Guid planId, AskExecutionQuestionsRequest request, ExecutionActor actor, CancellationToken cancellationToken);
    Task<ExecutionQuestionResponse> AnswerAsync(Guid planId, Guid questionId, string answer, ExecutionActor actor, CancellationToken cancellationToken);
    Task<ExecutionQuestionResponse> CancelQuestionAsync(Guid planId, Guid questionId, string? reason, ExecutionActor actor, CancellationToken cancellationToken);
    Task<List<ExecutionQuestionResponse>> CancelQuestionsAsync(Guid planId, CancelExecutionQuestionsRequest request, ExecutionActor actor, CancellationToken cancellationToken);
    Task<ExecutionLinkResponse> AddLinkAsync(Guid planId, string stepKey, AddExecutionLinkRequest request, ExecutionActor actor, CancellationToken cancellationToken);
    Task<ExecutionLinkResponse> UpdateLinkAsync(Guid planId, Guid linkId, UpdateExecutionLinkRequest request, ExecutionActor actor, CancellationToken cancellationToken);
    Task DeleteLinkAsync(Guid planId, Guid linkId, ExecutionActor actor, CancellationToken cancellationToken);

    // 0075 — arquivos do card (todos os planos) e um arquivo pelo nome (imagem anexo:<nome> no texto)
    Task<List<ExecutionArtifactResponse>> GetCardArtifactsAsync(string cardNumber, CancellationToken cancellationToken);
    Task<ExecutionArtifactFile> GetCardArtifactFileByNameAsync(string cardNumber, string name, CancellationToken cancellationToken);

    // 0076 — evidências do card no DevOps guardadas no plano
    Task<CardEvidenceResponse> ImportEvidenceAsync(Guid planId, ExecutionActor actor, CancellationToken cancellationToken);
    Task<CardEvidenceResponse> ListEvidenceAsync(string cardNumber, CancellationToken cancellationToken);
    Task<CardEvidenceResponse> SkipEvidenceAsync(Guid planId, string reason, ExecutionActor actor, CancellationToken cancellationToken);
    Task<CardEvidenceItem> SaveEvidenceReadingAsync(Guid planId, int number, string text, ExecutionActor actor, CancellationToken cancellationToken);
    Task<(string FileName, CardEvidenceStream Stream)> OpenEvidenceSourceAsync(string cardNumber, int number, CancellationToken cancellationToken);
    Task<string?> CheckEvidenceAsync(Guid planId, CancellationToken cancellationToken);

    // 0078 — assistente do card (sugestões que não travam) e publicação por card
    Task<List<ExecutionSuggestionResponse>> GetSuggestionsAsync(string cardNumber, CancellationToken cancellationToken);
    Task<ExecutionSuggestionResponse> ActOnSuggestionAsync(Guid suggestionId, string action, ExecutionActor actor, CancellationToken cancellationToken);
    Task<ExecutionSuggestionResponse> DismissSuggestionAsync(Guid suggestionId, ExecutionActor actor, CancellationToken cancellationToken);
    Task<CardSituationResponse> SetCardSituationAutoPostAsync(string cardNumber, bool? autoPost, ExecutionActor actor, CancellationToken cancellationToken);
    /// <summary>0078: edita o texto de um arquivo do plano (análise, soluções, chamado...).</summary>
    Task<ExecutionArtifactResponse> UpdateArtifactTextAsync(Guid planId, Guid artifactId, string content, ExecutionActor actor, CancellationToken cancellationToken);

    // 0117 — tratamento do card sem depender da análise do botão (card 79155)
    /// <summary>Contexto do tratamento: planos, TODOS os itens, situação e pendências do fechamento (markdown para os textos).</summary>
    Task<CardHandlingResponse> GetHandlingAsync(string cardNumber, bool withDevOps, CancellationToken cancellationToken);
    /// <summary>Começa o tratamento sem plano (análise feita fora, fluxo atípico): registra, sugere e publica como o plano faria.</summary>
    Task<CardHandlingResponse> StartHandlingAsync(string cardNumber, string? note, ExecutionActor actor, CancellationToken cancellationToken);
    /// <summary>Um item de trabalho do card mudou: tratamento sem plano, sugestões (horas, fechamento) e situação automática.</summary>
    Task OnWorkItemChangedAsync(string cardNumber, long number, string action, CancellationToken cancellationToken);

    // 0075 — situação atual do card (o que está sendo aguardado) e o contexto da passagem
    Task<CardSituationResponse> GetSituationAsync(string cardNumber, bool withDevOps, CancellationToken cancellationToken);
    Task<CardSituationResponse> SetHandoffAsync(Guid planId, string? text, ExecutionActor actor, CancellationToken cancellationToken);
    /// <summary>0113: o fluxo conhecido que o plano segue (null tira).</summary>
    Task SetFlowAsync(Guid planId, string? flowKey, ExecutionActor actor, CancellationToken cancellationToken);
    /// <summary>Publica (ou atualiza) a situação na discussion do card no DevOps — manual, pela tela.</summary>
    Task<int> PublishSituationAsync(string cardNumber, string? html, ExecutionActor actor, CancellationToken cancellationToken, string? markdown = null);
    /// <summary>0076: publicação automática da situação — preferência do usuário e o padrão global.</summary>
    Task<SituationPostSettingsResponse> GetSituationPostSettingsAsync(Guid userId, CancellationToken cancellationToken);
    Task<SituationPostSettingsResponse> SetSituationPostSettingsAsync(Guid userId, bool? autoPost, CancellationToken cancellationToken);

    // 0075 — fotografias do código citado
    Task<ExecutionCodeRefResponse> SaveCodeRefAsync(Guid planId, string reference, ExecutionCodeCapture capture, ExecutionActor actor, CancellationToken cancellationToken);
    Task<ExecutionCodeRefResponse> PatchCodeRefAsync(Guid planId, string reference, ExecutionCodeRefPatch patch, ExecutionActor actor, CancellationToken cancellationToken);
    Task DeleteCodeRefAsync(Guid planId, string reference, ExecutionActor actor, CancellationToken cancellationToken);
    /// <summary>Grava pelo card: no plano do card ou, sem plano, como fotografia do card (PlanId nulo).</summary>
    /// <remarks>0115: <paramref name="fromConversation"/> = citada pelo especialista na conversa (sempre no card, apagada no <c>/clear</c>).</remarks>
    Task<ExecutionCodeRefResponse> SaveCardCodeRefAsync(string cardNumber, string reference, ExecutionCodeCapture capture, ExecutionActor actor,
        CancellationToken cancellationToken, string? conversation = null);
    /// <summary>0115: refs citadas por item/plano/análise deixam de ser só da conversa.</summary>
    Task<int> PromoteCardCodeRefsAsync(string cardNumber, IReadOnlyCollection<string> references, CancellationToken cancellationToken);
    /// <summary>0115: apaga as fotografias do card sem plano — só as da conversa ou todas.</summary>
    Task<int> DeleteCardCodeRefsAsync(string cardNumber, bool onlyConversation, CancellationToken cancellationToken, string? conversation = null);
    /// <summary>Ajusta pelo card: no plano do card (ou outra ref do card) ou, sem plano, a fotografia do card.</summary>
    Task<ExecutionCodeRefResponse> PatchCardCodeRefAsync(string cardNumber, string reference, ExecutionCodeRefPatch patch, ExecutionActor actor, CancellationToken cancellationToken);
    Task<List<ExecutionCodeRefHeadResponse>> GetCodeRefHeadsAsync(Guid planId, CancellationToken cancellationToken);
    Task<List<ExecutionCodeRefHeadResponse>> GetCardCodeRefHeadsAsync(string cardNumber, CancellationToken cancellationToken);
    Task<ExecutionCodeRefResponse> GetCardCodeRefAsync(string cardNumber, string reference, CancellationToken cancellationToken);

    /// <summary>Heartbeat da skill: registra o sinal de vida e diz se ela segue, espera ou para.</summary>
    Task<ExecutionControlResponse> ControlAsync(Guid planId, CancellationToken cancellationToken);

    /// <summary>Grava um lote de pedaços de andamento; devolve quantos eram novos.</summary>
    /// <param name="actor">Quem registra: só o executor conta como atividade do Claude (padrão: executor).</param>
    Task<int> AppendLogsAsync(Guid planId, AppendExecutionLogsRequest request, CancellationToken cancellationToken, ExecutionActor? actor = null);
    Task<List<ExecutionLogResponse>> GetLogsAsync(Guid planId, long afterId, string? stepKey, int limit, CancellationToken cancellationToken);

    Task<ExecutionArtifactResponse> UploadArtifactAsync(Guid planId, ExecutionArtifactUpload upload, ExecutionActor actor, CancellationToken cancellationToken);
    /// <param name="markRead">0076: quem pede é a skill — a evidência conta como aberta.</param>
    Task<ExecutionArtifactFile> GetArtifactFileAsync(Guid planId, Guid artifactId, CancellationToken cancellationToken, bool markRead = false);
    Task DeleteArtifactAsync(Guid planId, Guid artifactId, CancellationToken cancellationToken);

    // 0031 — comentários com anexos
    /// <summary>0080: confirma a divergência pendente (a etapa de PR pode começar).</summary>
    Task<ExecutionPlanResponse> ConfirmDivergenceAsync(Guid planId, ExecutionActor actor, CancellationToken cancellationToken);
        Task<ExecutionNoteResponse> AddNoteAsync(Guid planId, string? text, string? stepKey, IReadOnlyList<ExecutionArtifactUpload> files, ExecutionActor actor, CancellationToken cancellationToken);
    Task<ExecutionNoteResponse> EditNoteAsync(Guid planId, Guid noteId, string? text, ExecutionActor actor, CancellationToken cancellationToken);
    Task DeleteNoteAsync(Guid planId, Guid noteId, ExecutionActor actor, CancellationToken cancellationToken);
    /// <param name="fromExecutor">A skill está lendo: grava até qual comentário ela leu (0037).</param>
    Task<List<ExecutionNoteResponse>> GetNotesByCardAsync(string cardNumber, CancellationToken cancellationToken, bool fromExecutor = false);

    /// <summary>Todos os arquivos do plano num .zip (uma pasta por tipo) e o nome sugerido.</summary>
    Task<(string FileName, byte[] Data)> BuildZipAsync(Guid planId, CancellationToken cancellationToken);

    // 0033: sessão do Claude Code, custo e "continuar"
    Task<ExecutionSessionResponse> RegisterSessionAsync(Guid planId, RegisterExecutionSessionRequest request, CancellationToken cancellationToken);
    /// <param name="sessionEnded">0049: consumo final mandado pelo executor depois que o processo terminou — não é sinal de
    /// sessão viva (senão a resposta/comentário dos próximos 150 s não retomaria o card).</param>
    Task<ExecutionUsageResponse> RecordUsageAsync(Guid planId, RecordExecutionUsageRequest request, CancellationToken cancellationToken, bool sessionEnded = false);
    Task<ExecutionPlanSummaryResponse> RequestResumeAsync(Guid planId, ExecutionActor actor, CancellationToken cancellationToken);
    Task AcknowledgeResumeAsync(Guid planId, CancellationToken cancellationToken);
    /// <summary>O que o vigia local desta máquina deve retomar (host = nome da máquina; null = qualquer).</summary>
    Task<ExecutionUsageReportResponse> GetUsageReportAsync(Guid? userId, int days, CancellationToken cancellationToken);
    Task<List<ExecutionResumeCandidateResponse>> GetResumeCandidatesAsync(Guid? userId, string? host, CancellationToken cancellationToken);

    // 0037: pendências do usuário
    Task<ExecutionStepResponse> ResolveStepAsync(Guid planId, string stepKey, string? note, ExecutionActor actor, CancellationToken cancellationToken);
    Task<List<ExecutionUserPendingResponse>> GetUserPendingAsync(Guid userId, CancellationToken cancellationToken);
}
