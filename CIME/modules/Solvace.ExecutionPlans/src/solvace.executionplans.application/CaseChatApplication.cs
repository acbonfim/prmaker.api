using System.Text;
using Cime.BuildingBlocks.RealTime;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;
using solvace.executionplans.domain.Requests;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.application;

/// <summary>Quem escreve: uma pessoa (com permissão de decidir ou não) ou o especialista (token do caso).</summary>
public record CaseActor(Guid? UserId, string Name, bool IsManager = false, Guid? SpecialistRequestId = null)
{
    public bool IsSpecialist => SpecialistRequestId is not null;
    public ExecutionActor AsExecutionActor() => new(UserId, Name, false);
}

/// <summary>
/// 0080: Especialista do caso — a conversa do card entre as pessoas e um agente próprio (pista do especialista no
/// executor). Ajuste pedido na conversa o especialista faz direto no plano atual (0096); versão nova só pela proposta
/// aceita por quem pode decidir, que vira uma instrução no plano atual (o executor principal monta a nova versão); "Levar para o plano" faz o mesmo com uma mensagem.
/// </summary>
public class CaseChatApplication(
    ICaseChatRepository cases,
    IExecutionPlanRepository plans,
    IExecutionPlanApplication planApp,
    IExecutionQueueApplication queue,
    IRealTimeNotifier realTime,
    IPrmakeRulesProvider? rules = null,
    IWorkItemApplication? workItems = null,
    IEpicApplication? epics = null,
    IPrmakeGovernanceContext? governance = null,
    MakoApplication? mako = null)
{
    public const string SpecialistName = "Especialista do caso";

    /// <summary>0123: na conversa do Mako quem responde é o Mako.</summary>
    public static string SpecialistNameOf(string card) => MakoKey.Is(card) ? MakoValues.Name : SpecialistName;
    private const int DefaultPageSize = 200;
    private const int ContextMessages = 30;
    private const int Retries = 6;

    // ── Tela ─────────────────────────────────────────────────────────────────────────────────────

    public async Task<CaseChatResponse> GetAsync(string cardNumber, CaseActor viewer, int? limit, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        var size = Math.Clamp(limit ?? DefaultPageSize, 1, 500);
        var messages = await cases.GetMessagesAsync(card, null, size + 1, cancellationToken);
        var hasMore = messages.Count > size;
        if (hasMore) messages = messages.Skip(1).ToList();

        var files = await cases.GetFilesAsync(card, null, cancellationToken);
        var byMessage = files.Where(f => f.MessageId is not null).ToLookup(f => f.MessageId!.Value);
        var chat = await cases.GetChatAsync(card, cancellationToken);
        var currentPlan = await CurrentPlanAsync(card, cancellationToken);

        var notes = await plans.GetNotesByCardAsync(card, cancellationToken);
        var phases = notes.Count == 0 ? [] : (await plans.GetSummariesByCardAsync(card, cancellationToken)).ToDictionary(p => p.Id, p => p.Phase);
        var noteFiles = (notes.Count == 0 ? [] : await plans.GetNoteAttachmentsAsync(notes.Select(n => n.Id).ToList(), cancellationToken))
            .ToLookup(a => a.NoteId!.Value);

        return new CaseChatResponse
        {
            CardNumber = card,
            Messages = messages.Select(m => m.ToResponse(byMessage[m.Id])).ToList(),
            HasMore = hasMore,
            // 0090: depois de um /clear, só o que veio depois da limpeza.
            Points = (await cases.GetPointsAsync(card, cancellationToken)).Where(p => Shows(chat, p.CreatedAt)).Select(p => p.ToResponse()).ToList(),
            Proposals = (await cases.GetProposalsAsync(card, cancellationToken)).Where(p => Shows(chat, p.CreatedAt)).Select(p => p.ToResponse()).ToList(),
            Actions = (await cases.GetActionsAsync(card, cancellationToken)).Where(a => Shows(chat, a.CreatedAt)).Select(a => a.ToResponse()).ToList(),
            // 0085 r5 (1.7): o áudio da mensagem de voz toca na mensagem, mas não é arquivo da conversa.
            Files = CaseFile.Listed(files).Where(f => Shows(chat, f.CreatedAt)).Select(f => f.ToResponse()).ToList(),
            Participants = (await cases.GetParticipantsAsync(card, cancellationToken))
                .Select(p => new CaseParticipantResponse { UserId = p.UserId, Name = p.Name, Messages = p.Messages, LastAt = p.LastAt }).ToList(),
            PlanNotes = notes.Select(n => new CasePlanNoteResponse
            {
                Number = n.Number,
                PlanPhase = phases.GetValueOrDefault(n.PlanId, ExecutionPhase.Analysis),
                StepKey = n.StepKey,
                Text = n.Text,
                AuthorUserId = n.AuthorUserId,
                AuthorName = n.FromExecutor ? "Claude" : n.AuthorName,
                FromExecutor = n.FromExecutor,
                CreatedAt = n.CreatedAt,
                Attachments = noteFiles[n.Id].Select(a => a.Name).ToList()
            }).ToList(),
            Knows = await KnowsAsync(card, cancellationToken),
            Run = await queue.GetSpecialistRunAsync(card, cancellationToken),
            SessionHost = chat?.SessionHost,
            SpecialistReadNumber = chat?.LastReadNumber ?? 0,
            Readers = (await cases.GetReadersAsync(card, cancellationToken))
                .Select(r => new CaseReaderResponse { UserId = r.UserId, Name = r.Name, Number = r.LastSeenNumber, At = r.SeenAt }).ToList(),
            InputTokens = chat?.InputTokens ?? 0,
            OutputTokens = chat?.OutputTokens ?? 0,
            CostUsd = chat?.CostUsd ?? 0,
            Usage = await queue.GetSpecialistUsageAsync(card, chat?.ClearedAt, cancellationToken),
            CanDecide = CanDecide(viewer, currentPlan),
            HasPlan = currentPlan is not null,
            ServerTime = DateTimeOffset.UtcNow
        };
    }

    /// <summary>Mensagem de uma pessoa: grava, avisa a tela e, se for para o especialista, pede a resposta dele.</summary>
    public async Task<CaseMessageResponse> PostAsync(string cardNumber, PostCaseMessageRequest request, IReadOnlyList<ExecutionArtifactUpload> uploads,
        CaseActor actor, CancellationToken cancellationToken)
    {
        if (actor.IsSpecialist)
            throw new ExecutionForbiddenException("O especialista responde com prmake_case_reply.");
        var card = CaseChat.NormalizeCard(cardNumber);
        ValidateUploads(uploads);
        await RequireThreadAsync(card, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var kind = request.Voice ? CaseMessageKind.Voice : CaseMessageKind.Text;
        if (request.Voice && !uploads.Any(u => CaseFile.KindOf(u.ContentType ?? string.Empty, u.FileName) == "audio"))
            throw new DomainException("A mensagem de voz precisa do áudio.");

        var (message, files) = await AddMessageAsync(card, now, number =>
        {
            var m = new CaseMessage(card, number, CaseAuthorKind.Person, actor.UserId, actor.Name, kind, request.Text, uploads.Count > 0, now);
            if (request.Voice) m.SetVoice(request.Transcript);
            m.SetFlags(request.PeopleOnly, request.Deep);
            m.SetReplyTo(request.ReplyTo);
            // 0129: pedido feito por um botão — o cartão aparece na mensagem; o pedido completo vai para a IA.
            m.SetIntent(request.Intent is { } i ? CaseIntent.Create(i.Key, i.Icon, i.Title, i.Subtitle, i.Prompt) : null);
            return m;
        }, uploads, actor.Name, fromSpecialist: false, cancellationToken);

        await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Message, number = message.Number, userId = actor.UserId },
            cancellationToken);

        // 0116: conversa a mais — o título sai da 1ª mensagem; a lista de conversas reordena.
        await ThreadActivityAsync(card, t => t.TitleFromMessage(request.Voice ? request.Transcript ?? request.Text : request.Text), cancellationToken);
        // 0112: na conversa do Especialista do PRMake toda mensagem é um pedido a ele (mesmo com vários admins na conversa).
        // 0123: na do Mako também (a conversa é só da dona).
        var makoChat = MakoKey.Is(card);
        var people = PrmakeKey.Is(ChatKey.CaseOf(card)) || makoChat ? 1 : (await cases.GetParticipantsAsync(card, cancellationToken)).Count;
        var spoken = request.Voice ? request.Transcript ?? request.Text : request.Text;
        if (message.Intent is { } asked) spoken = asked.ContextText(spoken);
        // 79047: pedido de diagnóstico sobe sozinho para "investigar a fundo" (a pessoa não precisa marcar) — com o modelo
        // rápido; o de investigação só quando a pessoa marca (card 80284). 0123: no Mako o roteador escolhe o nível
        // (modelo/effort) pelo pedido e só "a fundo" explícito vira deep.
        if (message.AsksSpecialist(people))
            await AskSpecialistAsync(card, actor, makoChat ? message.Deep : message.Deep || DiagnosisIntent.Matches(spoken), cancellationToken,
                deepModel: message.Deep, route: makoChat ? MakoRouter.Route(spoken, message.Deep, uploads.Count > 0, request.Voice) : null);
        return message.ToResponse(files);
    }

    /// <summary>
    /// 0107: a pessoa respondeu clicando na escolha do especialista — grava a resposta na escolha (uma só), vira mensagem
    /// dela em resposta à escolha e chama o especialista (sempre: a escolha foi para ele, mesmo com várias pessoas).
    /// </summary>
    public async Task<CaseMessageResponse> AnswerChoiceAsync(string cardNumber, Guid messageId, CaseChoiceAnswerRequest request, CaseActor actor,
        CancellationToken cancellationToken)
    {
        if (actor.IsSpecialist)
            throw new ExecutionForbiddenException("Quem responde a escolha é uma pessoa.");
        var card = CaseChat.NormalizeCard(cardNumber);
        var now = DateTimeOffset.UtcNow;
        CaseMessage message;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                cases.ClearTracking();
                var source = await cases.GetMessageAsync(card, messageId, cancellationToken);
                if (source is null || source.IsDeleted || source.Choice is not { } choice)
                    throw new ExecutionPlanNotFoundException("Escolha não encontrada.");
                var chat = await cases.GetChatAsync(card, cancellationToken);
                if (chat is not null && !chat.Shows(source.CreatedAt))
                    throw new DomainException("A conversa foi limpa — esta escolha não vale mais.");
                var picked = choice.Respond(request.Selected, request.Other, actor.UserId, actor.Name, now);
                var number = await cases.GetMaxMessageNumberAsync(card, cancellationToken) + 1;
                choice.Answer!.MessageNumber = number;
                source.SetChoice(choice);
                message = new CaseMessage(card, number, CaseAuthorKind.Person, actor.UserId, actor.Name, CaseMessageKind.Text,
                    CaseChoice.AnswerText(picked, choice.Answer.Other), false, now);
                message.SetReplyTo(source.Number);
                cases.AddMessage(message);
                if (chat is null)
                    cases.AddChat(new CaseChat(card, now));
                await cases.SaveChangesAsync(cancellationToken);
                break;
            }
            catch (CaseNumberConflictException) when (attempt < Retries)
            {
                await Task.Delay(Random.Shared.Next(10, 50) * attempt, cancellationToken);
            }
        }

        await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Message, number = message.Number, userId = actor.UserId },
            cancellationToken);
        await AskSpecialistAsync(card, actor, false, cancellationToken);
        return message.ToResponse();
    }

    public async Task<CaseMessageResponse> EditAsync(string cardNumber, Guid messageId, string? text, CaseActor actor, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        var message = await cases.GetMessageAsync(card, messageId, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Mensagem não encontrada.");
        if (message.IsDeleted || !message.CanBeChangedBy(actor.UserId))
            throw new ExecutionForbiddenException("Só quem escreveu a mensagem pode editá-la.");
        message.Edit(text, DateTimeOffset.UtcNow);
        await cases.SaveChangesAsync(cancellationToken);
        await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Edited, number = message.Number }, cancellationToken);
        return message.ToResponse(await cases.GetFilesAsync(card, [message.Id], cancellationToken));
    }

    public async Task DeleteAsync(string cardNumber, Guid messageId, CaseActor actor, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        var message = await cases.GetMessageAsync(card, messageId, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Mensagem não encontrada.");
        if (!message.CanBeChangedBy(actor.UserId))
            throw new ExecutionForbiddenException("Só quem escreveu a mensagem pode apagá-la.");
        message.Delete(DateTimeOffset.UtcNow);
        await cases.SaveChangesAsync(cancellationToken);
        await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Deleted, number = message.Number }, cancellationToken);
    }

    /// <summary>
    /// 0090 (<c>/clear</c>): limpa a conversa para todos — para a resposta em andamento, apaga (DeletedAt) as mensagens,
    /// tira da tela e do contexto os arquivos, pontos, propostas e ações de antes (filtro pela data da limpeza), dá como
    /// substituída a proposta pendente e como não autorizada a ação pendente, e esquece a sessão do Claude do especialista
    /// (a próxima resposta começa do zero, só com o contexto do caso). 0115: os arquivos da conversa e as fotografias de
    /// código que ela gerou (as que nenhum item/plano/análise cita) saem do banco; as mensagens ficam com <c>DeletedAt</c> e
    /// fica a mensagem do sistema.
    /// </summary>
    public async Task ClearAsync(string cardNumber, CaseActor actor, CancellationToken cancellationToken)
    {
        if (actor.IsSpecialist)
            throw new ExecutionForbiddenException("Só uma pessoa limpa a conversa do caso.");
        var card = CaseChat.NormalizeCard(cardNumber);
        if (await queue.GetSpecialistRunAsync(card, cancellationToken) is { Status: ExecutionRequestStatus.Queued or ExecutionRequestStatus.Claimed or ExecutionRequestStatus.Running } run)
        {
            try
            {
                await queue.CancelAsync(run.Id, "Conversa do caso limpa", actor.AsExecutionActor(), cancellationToken);
            }
            catch (DomainException)
            {
                // terminou entre a leitura e o cancelamento
            }
        }

        var now = DateTimeOffset.UtcNow;
        var last = await cases.GetMaxMessageNumberAsync(card, cancellationToken);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                cases.ClearTracking();
                var chat = await cases.GetChatAsync(card, cancellationToken);
                if (chat is null)
                {
                    chat = new CaseChat(card, now);
                    cases.AddChat(chat);
                }
                chat.Clear(actor.Name, last, now);
                foreach (var p in (await cases.GetProposalsAsync(card, cancellationToken)).Where(p => p.IsPending))
                    p.Supersede(now);
                foreach (var a in (await cases.GetActionsAsync(card, cancellationToken)).Where(a => a.Status == CaseActionStatus.Pending))
                    a.Decide(false, actor.Name, now);
                await cases.SaveChangesAsync(cancellationToken);
                break;
            }
            catch (Exception e) when (e is ExecutionPlanConcurrencyException or CaseNumberConflictException && attempt < Retries)
            {
                await Task.Delay(Random.Shared.Next(10, 50) * attempt, cancellationToken);
            }
        }
        await cases.DeleteMessagesUpToAsync(card, last, now, cancellationToken);
        await cases.DeleteFilesUpToAsync(card, now, cancellationToken);
        await planApp.DeleteCardCodeRefsAsync(ChatKey.CaseOf(card), onlyConversation: true, cancellationToken, conversation: card);
        await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Cleared, by = actor.Name }, cancellationToken);
        await SystemMessageAsync(card, $"{actor.Name} limpou a conversa — os arquivos e as fotografias de código da conversa foram apagados e o especialista " +
                                       "recomeça do zero (o plano, os itens de trabalho e o card não mudam).",
            cancellationToken);
    }

    /// <summary>
    /// 0090 (<c>/cancelar-item-de-trabalho #n</c>): cancela um item de trabalho deste card pela conversa — com
    /// <paramref name="undo"/> desfaz o que ele já fez; item já concluído/cancelado só desfaz. Avisa na conversa.
    /// </summary>
    public async Task<WorkItemResponse> CancelWorkItemAsync(string cardNumber, long number, bool undo, string? reason, CaseActor actor,
        CancellationToken cancellationToken)
    {
        if (actor.IsSpecialist)
            throw new ExecutionForbiddenException("O especialista cancela itens com prmake_work_item_cancel.");
        if (workItems is null)
            throw new DomainException("Itens de trabalho indisponíveis.");
        var card = CaseChat.NormalizeCard(cardNumber);
        var item = await workItems.GetAsync(number, false, cancellationToken);
        // 0116: numa conversa a mais o item é do caso; o aviso fica na conversa em que a pessoa pediu.
        if (!string.Equals(CaseChat.NormalizeCard(item.CardNumber), ChatKey.CaseOf(card), StringComparison.OrdinalIgnoreCase))
            throw new DomainException($"O item #{number} é do card {item.CardNumber}, não deste — cancele pela conversa daquele card.");

        var anythingDone = item.Tasks.Any(t => t.Status == WorkTaskStatus.Completed);
        WorkItemResponse result;
        string text;
        switch (item.Status)
        {
            case WorkItemStatus.Reverting:
                throw new DomainException($"O item #{number} já está sendo desfeito.");
            case WorkItemStatus.Reverted:
                throw new DomainException($"O item #{number} já foi desfeito.");
            case WorkItemStatus.Completed or WorkItemStatus.Cancelled:
                if (!undo || !anythingDone)
                    throw new DomainException(item.Status == WorkItemStatus.Completed
                        ? $"O item #{number} já foi concluído — para voltar o que ele fez, marque desfazer."
                        : $"O item #{number} já está cancelado e não tem nada feito para desfazer.");
                result = await workItems.UndoAsync(number, actor.AsExecutionActor(), cancellationToken);
                text = $"{actor.Name} pediu para desfazer o item #{number} — {item.Title} (o executor desfaz em ordem reversa).";
                break;
            default:
                result = await workItems.CancelAsync(number, undo, reason, actor.AsExecutionActor(), cancellationToken);
                text = $"{actor.Name} cancelou o item #{number} — {item.Title}" + (undo && anythingDone ? " e pediu para desfazer o que já foi feito." : ".");
                break;
        }
        var why = reason?.Trim();
        if (!string.IsNullOrEmpty(why))
            text += $" Motivo: {Cut(why, 300)}";
        await SystemMessageAsync(card, text, cancellationToken);
        return result;
    }

    /// <summary>"Fulano está digitando" — só tempo real, nada gravado.</summary>
    public Task TypingAsync(string cardNumber, CaseActor actor, CancellationToken cancellationToken) =>
        NotifyAsync(CaseChat.NormalizeCard(cardNumber),
            new { cardNumber = CaseChat.NormalizeCard(cardNumber), action = ExecutionPlanRealTimeEvents.CaseActions.Typing, by = actor.Name, userId = actor.UserId },
            cancellationToken);

    /// <summary>A pessoa viu a conversa até <paramref name="number"/>: grava (só avança) e avisa quem escreveu (✓✓).</summary>
    public async Task SeenAsync(string cardNumber, int number, CaseActor actor, CancellationToken cancellationToken)
    {
        if (actor.IsSpecialist || actor.UserId is not { } userId || number <= 0) return;
        var card = CaseChat.NormalizeCard(cardNumber);
        var max = await cases.GetMaxMessageNumberAsync(card, cancellationToken);
        var seen = Math.Min(number, max);
        if (seen <= 0) return;
        if (await cases.MarkSeenAsync(new CaseReader(card, userId, actor.Name, seen, DateTimeOffset.UtcNow), cancellationToken))
            await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Seen, number = seen, by = actor.Name, userId },
                cancellationToken);
    }

    /// <summary>Pede ao especialista para responder agora (ex.: "Tentar de novo", atalhos sem texto).</summary>
    public async Task<ExecutionRequestResponse?> AskAsync(string cardNumber, bool deep, CaseActor actor, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        await AskSpecialistAsync(card, actor, deep, cancellationToken);
        return await queue.GetSpecialistRunAsync(card, cancellationToken);
    }

    public async Task<(CaseFile File, byte[] Data)> GetFileAsync(string cardNumber, Guid fileId, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        var file = await cases.GetFileAsync(card, fileId, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Arquivo não encontrado.");
        var data = await cases.GetFileContentAsync(file.Id, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Arquivo sem conteúdo.");
        return (file, data);
    }

    public async Task<(CaseFile File, byte[] Data)> GetFileByNumberAsync(string cardNumber, int number, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        var file = await cases.GetFileByNumberAsync(card, number, cancellationToken) ?? throw new ExecutionPlanNotFoundException($"Arquivo #{number} não encontrado.");
        var data = await cases.GetFileContentAsync(file.Id, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Arquivo sem conteúdo.");
        return (file, data);
    }

    /// <summary>"Levar para o plano": a mensagem vira uma instrução no plano atual (decisão explícita da pessoa).</summary>
    public async Task<ExecutionNoteResponse> ToPlanAsync(string cardNumber, Guid messageId, string? extra, CaseActor actor, CancellationToken cancellationToken)
    {
        if (actor.IsSpecialist)
            throw new ExecutionForbiddenException("O especialista não leva nada para o plano: proponha (prmake_case_propose).");
        var card = CaseChat.NormalizeCard(cardNumber);
        var message = await cases.GetMessageAsync(card, messageId, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Mensagem não encontrada.");
        var plan = await CurrentPlanAsync(card, cancellationToken) ?? throw new DomainException("O card ainda não tem plano — não há onde registrar.");
        var content = message.Kind == CaseMessageKind.Voice && message.Transcript is { } t ? t : message.Text;
        var text = new StringBuilder()
            .AppendLine($"**Da conversa com o Especialista do caso** (mensagem {message.Number} de {message.AuthorName}, levada para o plano por {actor.Name}):")
            .AppendLine()
            .AppendLine(string.Join("\n", content.Split('\n').Select(l => "> " + l)));
        if (!string.IsNullOrWhiteSpace(extra))
            text.AppendLine().AppendLine(extra.Trim());
        var note = await planApp.AddNoteAsync(plan.Id, text.ToString(), null, [], actor.AsExecutionActor(), cancellationToken);
        await RequestWhenPlanStoppedAsync(card, plan, ExecutionRequestSource.CaseProposal, text.ToString(), actor, cancellationToken);
        await SystemMessageAsync(card, $"{actor.Name} levou a mensagem {message.Number} para o plano (comentário #{note.Number}).", cancellationToken);
        return note;
    }

    // ── Pontos combinados ────────────────────────────────────────────────────────────────────────

    public async Task<CasePointResponse> AddPointAsync(string cardNumber, CasePointRequest request, CaseActor actor, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        var point = new CasePoint(card, request.Text ?? string.Empty, request.Status, request.MessageNumber,
            actor.IsSpecialist ? SpecialistName : actor.Name, actor.IsSpecialist, DateTimeOffset.UtcNow);
        cases.AddPoint(point);
        await cases.SaveChangesAsync(cancellationToken);
        await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Point }, cancellationToken);
        return point.ToResponse();
    }

    public async Task<CasePointResponse> UpdatePointAsync(string cardNumber, Guid pointId, CasePointRequest request, CaseActor actor, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        var point = await cases.GetPointAsync(card, pointId, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Ponto não encontrado.");
        point.Update(request.Text, request.Status, DateTimeOffset.UtcNow);
        await cases.SaveChangesAsync(cancellationToken);
        await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Point }, cancellationToken);
        return point.ToResponse();
    }

    // ── Propostas ────────────────────────────────────────────────────────────────────────────────

    /// <summary>O especialista propõe uma nova versão do plano: cartão na conversa; as pendentes anteriores saem.</summary>
    public async Task<CaseProposalResponse> ProposeAsync(string cardNumber, CaseProposalRequest request, CaseActor actor, CancellationToken cancellationToken)
    {
        RequireSpecialist(actor);
        var card = CaseChat.NormalizeCard(cardNumber);
        var now = DateTimeOffset.UtcNow;
        CaseProposal? proposal = null;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                cases.ClearTracking();
                foreach (var pending in (await cases.GetProposalsAsync(card, cancellationToken)).Where(p => p.IsPending))
                    pending.Supersede(now);
                proposal = new CaseProposal(card, await cases.GetMaxProposalNumberAsync(card, cancellationToken) + 1, request.Title ?? string.Empty,
                    request.Summary, request.Phase, request.Changes ?? [], now);
                cases.AddProposal(proposal);
                var message = await NewSpecialistMessageAsync(card, CaseMessageKind.Proposal,
                    string.IsNullOrWhiteSpace(request.Message) ? $"Chegamos a uma conclusão. Quer que eu ajuste o plano com isso? **{proposal.Title}**" : request.Message,
                    actor, now, cancellationToken);
                message.LinkProposal(proposal.Id);
                proposal.LinkMessage(message.Id);
                await cases.SaveChangesAsync(cancellationToken);
                await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Proposal, number = message.Number }, cancellationToken);
                return proposal.ToResponse();
            }
            catch (CaseNumberConflictException) when (attempt < Retries)
            {
                await Task.Delay(Random.Shared.Next(10, 50) * attempt, cancellationToken);
            }
        }
    }

    /// <summary>Aceitar (vira instrução no plano atual) ou recusar — só quem pode decidir.</summary>
    public async Task<CaseProposalResponse> DecideProposalAsync(string cardNumber, Guid proposalId, CaseProposalDecisionRequest request, CaseActor actor,
        CancellationToken cancellationToken)
    {
        if (actor.IsSpecialist)
            throw new ExecutionForbiddenException("Quem decide a proposta é uma pessoa.");
        var card = CaseChat.NormalizeCard(cardNumber);
        var plan = await CurrentPlanAsync(card, cancellationToken);
        if (request.Accept && !CanDecide(actor, plan))
            throw new ExecutionForbiddenException("Só o dono do plano, um admin ou um gestor aceita a proposta — comente na conversa.");
        var proposal = await cases.GetProposalAsync(card, proposalId, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Proposta não encontrada.");
        var now = DateTimeOffset.UtcNow;
        if (!request.Accept)
        {
            proposal.Reject(request.Reason, actor.Name, now);
            await cases.SaveChangesAsync(cancellationToken);
            await SystemMessageAsync(card, $"{actor.Name} recusou a proposta #{proposal.Number}" +
                                           (string.IsNullOrWhiteSpace(request.Reason) ? "." : $": {request.Reason.Trim()}"), cancellationToken);
            return proposal.ToResponse();
        }

        if (plan is null)
            throw new DomainException("O card ainda não tem plano — peça a análise antes de aceitar a proposta.");
        proposal.Accept(request.Execute, actor.Name, now);
        await cases.SaveChangesAsync(cancellationToken);
        var instruction = proposal.InstructionText(actor.Name, plan.Kind);
        var note = await planApp.AddNoteAsync(plan.Id, instruction, null, [], actor.AsExecutionActor(), cancellationToken);
        cases.ClearTracking();
        var saved = await cases.GetProposalAsync(card, proposalId, cancellationToken) ?? proposal;
        saved.SetPlanNote(note.Number);
        await cases.SaveChangesAsync(cancellationToken);
        await RequestWhenPlanStoppedAsync(card, plan, ExecutionRequestSource.CaseProposal, instruction, actor, cancellationToken);
        await SystemMessageAsync(card,
            $"{actor.Name} aceitou a proposta #{saved.Number}{(saved.Execute ? " para já executar" : string.Empty)} — virou o comentário #{note.Number} do plano e o " +
            "Claude do tratamento ajusta o mesmo plano.", cancellationToken);
        return saved.ToResponse();
    }

    // ── Ações com confirmação ────────────────────────────────────────────────────────────────────

    public async Task<CaseActionResponse> RequestActionAsync(string cardNumber, CaseActionRequest request, CaseActor actor, CancellationToken cancellationToken)
    {
        RequireSpecialist(actor);
        var card = CaseChat.NormalizeCard(cardNumber);
        var now = DateTimeOffset.UtcNow;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                cases.ClearTracking();
                var action = new CaseAction(card, await cases.GetMaxActionNumberAsync(card, cancellationToken) + 1, request.Title ?? string.Empty, request.Detail, now);
                cases.AddAction(action);
                var message = await NewSpecialistMessageAsync(card, CaseMessageKind.Action,
                    string.IsNullOrWhiteSpace(request.Message) ? $"Posso fazer isto? **{action.Title}**" : request.Message, actor, now, cancellationToken);
                message.LinkAction(action.Id);
                action.LinkMessage(message.Id);
                await cases.SaveChangesAsync(cancellationToken);
                await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Action, number = message.Number }, cancellationToken);
                return action.ToResponse();
            }
            catch (CaseNumberConflictException) when (attempt < Retries)
            {
                await Task.Delay(Random.Shared.Next(10, 50) * attempt, cancellationToken);
            }
        }
    }

    public async Task<CaseActionResponse> DecideActionAsync(string cardNumber, Guid actionId, bool confirm, CaseActor actor, CancellationToken cancellationToken)
    {
        if (actor.IsSpecialist)
            throw new ExecutionForbiddenException("Quem confirma a ação é uma pessoa.");
        var card = CaseChat.NormalizeCard(cardNumber);
        var action = await cases.GetActionAsync(card, actionId, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Ação não encontrada.");
        action.Decide(confirm, actor.Name, DateTimeOffset.UtcNow);
        await cases.SaveChangesAsync(cancellationToken);
        await SystemMessageAsync(card, confirm
            ? $"{actor.Name} confirmou a ação #{action.Number}: {action.Title}. O especialista pode executar."
            : $"{actor.Name} não autorizou a ação #{action.Number}: {action.Title}.", cancellationToken);
        if (confirm)
            await AskSpecialistAsync(card, actor, false, cancellationToken);
        return action.ToResponse();
    }

    public async Task<CaseActionResponse> FinishActionAsync(string cardNumber, Guid actionId, CaseActionFinishRequest request, CaseActor actor,
        CancellationToken cancellationToken)
    {
        RequireSpecialist(actor);
        var card = CaseChat.NormalizeCard(cardNumber);
        var action = await cases.GetActionAsync(card, actionId, cancellationToken) ?? throw new ExecutionPlanNotFoundException("Ação não encontrada.");
        action.Finish(request.Ok, request.Result, DateTimeOffset.UtcNow);
        await cases.SaveChangesAsync(cancellationToken);
        await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Action }, cancellationToken);
        return action.ToResponse();
    }

    /// <summary>
    /// r5: ação que o especialista executou a pedido de uma pessoa (Timeline, horas, PR, card, item...) — vira um cartão de
    /// ação já decidido por quem pediu e concluído (ou falho) na conversa. Nunca derruba a ação: falha aqui só não registra.
    /// </summary>
    public async Task<CaseActionResponse?> RecordActionAsync(string cardNumber, string title, string? detail, bool ok, string? result,
        string requestedBy, CaseActor actor, CancellationToken cancellationToken)
    {
        RequireSpecialist(actor);
        var card = CaseChat.NormalizeCard(cardNumber);
        var now = DateTimeOffset.UtcNow;
        var by = string.IsNullOrWhiteSpace(requestedBy) ? "Usuário" : requestedBy.Trim();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                cases.ClearTracking();
                var action = new CaseAction(card, await cases.GetMaxActionNumberAsync(card, cancellationToken) + 1, title, detail, now);
                action.Decide(true, by, now);
                action.Finish(ok, result, now);
                cases.AddAction(action);
                var text = ok
                    ? $"Feito a pedido de {by}: **{action.Title}**" + (action.Result is null ? string.Empty : $" — {action.Result}")
                    : $"Não consegui (a pedido de {by}): **{action.Title}**" + (action.Result is null ? string.Empty : $" — {action.Result}");
                var message = await NewSpecialistMessageAsync(card, CaseMessageKind.Action, text, actor, now, cancellationToken);
                message.LinkAction(action.Id);
                action.LinkMessage(message.Id);
                await cases.SaveChangesAsync(cancellationToken);
                await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Action, number = message.Number }, cancellationToken);
                return action.ToResponse();
            }
            catch (CaseNumberConflictException) when (attempt < Retries)
            {
                await Task.Delay(Random.Shared.Next(10, 50) * attempt, cancellationToken);
            }
        }
    }

    /// <summary>Há ação confirmada e ainda não concluída (o especialista pode executá-la).</summary>
    public async Task<CaseAction?> ConfirmedActionAsync(string cardNumber, Guid actionId, CancellationToken cancellationToken) =>
        await cases.GetActionAsync(CaseChat.NormalizeCard(cardNumber), actionId, cancellationToken) is { Status: CaseActionStatus.Confirmed } a ? a : null;

    // ── Especialista ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Mensagens novas para o especialista (depois da última que ele leu, ou de <paramref name="after"/>) — marca como lidas.</summary>
    public async Task<List<CaseMessageResponse>> MessagesForSpecialistAsync(string cardNumber, int? after, CaseActor actor, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        var chat = await cases.GetChatAsync(card, cancellationToken);
        var from = after ?? chat?.LastReadNumber ?? 0;
        var messages = await cases.GetMessagesAsync(card, from, 100, cancellationToken);
        var files = (await cases.GetFilesAsync(card, messages.Select(m => m.Id).ToList(), cancellationToken)).ToLookup(f => f.MessageId!.Value);
        if (actor.IsSpecialist && messages.Count > 0)
        {
            var now = DateTimeOffset.UtcNow;
            if (chat is null)
            {
                chat = new CaseChat(card, now);
                cases.AddChat(chat);
            }
            chat.MarkRead(messages.Max(m => m.Number), now);
            var read = chat.LastReadNumber;
            try
            {
                await cases.SaveChangesAsync(cancellationToken);
                // ✓✓ nas mensagens de quem escreveu: o especialista leu.
                await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Seen, number = read, by = SpecialistNameOf(card), specialist = true },
                    cancellationToken);
            }
            catch (Exception e) when (e is ExecutionPlanConcurrencyException or CaseNumberConflictException)
            {
                cases.ClearTracking();
            }
        }
        // As dele mesmo (respostas, propostas, ações) não são "novas" para ele; marcar lido só no que ele leu evita pular
        // a mensagem que alguém mandou enquanto ele escrevia.
        // 0085 r5 (1.7): o áudio de quem fala não vai para o especialista — ele lê a transcrição.
        return messages.Where(m => !(actor.IsSpecialist && m.FromSpecialist)).Select(m => m.ToResponse(CaseFile.Listed(files[m.Id]))).ToList();
    }

    /// <summary>0107: respostas a escolhas, pelo número da mensagem da pessoa → (mensagem da escolha, escolha respondida).</summary>
    public async Task<Dictionary<int, (int Source, CaseChoice Choice)>> ChoiceAnswersAsync(string cardNumber, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        cases.ClearTracking();
        var result = new Dictionary<int, (int, CaseChoice)>();
        foreach (var m in await cases.GetChoiceMessagesAsync(card, 50, cancellationToken))
            if (m.Choice is { Answer.MessageNumber: { } n } c)
                result[n] = (m.Number, c);
        return result;
    }

    /// <summary>Resposta do especialista (com os passos que ele fez e os arquivos que gerou).</summary>
    public async Task<CaseMessageResponse> ReplyAsync(string cardNumber, CaseReplyRequest request, CaseActor actor, string? model, CancellationToken cancellationToken)
    {
        RequireSpecialist(actor);
        var card = CaseChat.NormalizeCard(cardNumber);
        // 0115: código citado na conversa precisa de fotografia — quem lê (inclusive sem o código) abre o trecho.
        if (CodeCitations.Extract(request.Text).Count > 0 || CodeCitations.RefLinks(request.Text).Count > 0)
            UnphotographedError(ChatKey.CaseOf(card), CodeCitations.Check(request.Text, await planApp.GetCardCodeRefHeadsAsync(ChatKey.CaseOf(card), cancellationToken)));
        var now = DateTimeOffset.UtcNow;
        var fileNumbers = (request.Files ?? []).Distinct().ToList();
        // 0107: valida a escolha antes de gravar (erro volta para o especialista corrigir).
        var choice = request.Choice is { } c ? CaseChoice.Create(c.Mode, c.Question, c.Options, c.AllowOther, c.OtherLabel, c.Pr) : null;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                cases.ClearTracking();
                var attached = new List<CaseFile>();
                foreach (var n in fileNumbers)
                    attached.Add(await cases.GetFileByNumberAsync(card, n, cancellationToken) ?? throw new DomainException($"Arquivo #{n} não encontrado."));
                var number = await cases.GetMaxMessageNumberAsync(card, cancellationToken) + 1;
                var message = new CaseMessage(card, number, CaseAuthorKind.Specialist, actor.UserId, SpecialistNameOf(card), CaseMessageKind.Text,
                    string.IsNullOrWhiteSpace(request.Text) && choice?.Question is { } q ? q : request.Text, attached.Count > 0, now);
                message.SetSteps(request.Steps);
                message.SetReplyTo(request.ReplyTo);
                message.SetRequest(actor.SpecialistRequestId, model);
                if (choice is not null)
                {
                    // Escolha nova fecha as anteriores ainda abertas: só a mais nova vale um clique.
                    foreach (var old in await cases.GetChoiceMessagesAsync(card, 20, cancellationToken))
                        if (old.Choice is { IsOpen: true } open)
                        {
                            open.Close(now);
                            old.SetChoice(open);
                        }
                    message.SetChoice(choice);
                }
                cases.AddMessage(message);
                await cases.SaveChangesAsync(cancellationToken);
                if (attached.Count > 0)
                {
                    foreach (var f in attached)
                        f.AttachTo(message.Id); // valida (arquivo de outra mensagem não muda de lugar)
                    await cases.AttachFilesAsync(attached.Select(f => f.Id).ToList(), message.Id, cancellationToken);
                }
                await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Message, number }, cancellationToken);
                await CaptureRelatedAsync(message, cancellationToken);
                // 0116: conversa a mais — o especialista resume o assunto no título (uma vez); a lista reordena.
                await ThreadActivityAsync(card, t => t.TitleFromSpecialist(request.Title), cancellationToken);
                return message.ToResponse(await cases.GetFilesAsync(card, [message.Id], cancellationToken));
            }
            catch (CaseNumberConflictException) when (attempt < Retries)
            {
                await Task.Delay(Random.Shared.Next(10, 50) * attempt, cancellationToken);
            }
        }
    }

    /// <summary>
    /// 0115: recusa a resposta com código sem fotografia e diz como corrigir (GitHub do PRMake em qualquer perfil, o clone
    /// local no perfil dev, ou o item da Base no lugar do caminho). Público para teste.
    /// </summary>
    public static void UnphotographedError(string card, CodeCitations.CitationCheck check)
    {
        if (check.Ok) return;
        static string List(IReadOnlyList<string> items) => string.Join(", ", items.Take(8)) + (items.Count > 8 ? $" (e mais {items.Count - 8})" : "");
        var sb = new StringBuilder("0115: a resposta cita código sem a fotografia — quem lê a conversa (inclusive quem não tem o código) veria um link vazio.");
        if (check.Missing.Count > 0) sb.Append(" Citações sem fotografia: ").Append(List(check.Missing)).Append('.');
        if (check.UnknownRefs.Count > 0) sb.Append(" Links ref: sem fotografia: ").Append(List(check.UnknownRefs)).Append('.');
        sb.Append($" Antes de responder, grave cada trecho no caso {card}: pelo GitHub do PRMake (qualquer perfil) ")
          .Append($"`prmake_github_code_ref(card: \"{card}\", reference, repository, path, startLine, endLine, branch)`; com o repositório na máquina ")
          .Append($"(perfil dev), `prmake-plan.sh coderef {card} <ref> --repo <repositorio> --file <caminho> --lines A-B --branch <branch>`. ")
          .Append("Cite com [caminho:linhas](ref:<ref>) e mande a resposta de novo. Sem acesso ao código: tire o caminho:linha e cite o item da ")
          .Append("Base Solvace (UC-…/RN-…).");
        throw new DomainException(sb.ToString());
    }

    /// <summary>Arquivo gerado pelo especialista (imagem, script, CSV): fica na conversa e entra numa resposta pelo número.</summary>
    public async Task<CaseFileResponse> UploadAsync(string cardNumber, ExecutionArtifactUpload upload, CaseActor actor, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        ValidateUploads([upload]);
        var now = DateTimeOffset.UtcNow;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                cases.ClearTracking();
                if (await cases.GetFilesSizeAsync(card, cancellationToken) + upload.Data.LongLength > CaseFile.MaxCardBytes)
                    throw new DomainException($"Os arquivos da conversa passariam do limite de {CaseFile.MaxCardBytes / (1024 * 1024)} MB.");
                var file = new CaseFile(card, null, await cases.GetMaxFileNumberAsync(card, cancellationToken) + 1, upload.FileName, upload.ContentType,
                    upload.Data, actor.IsSpecialist ? SpecialistName : actor.Name, actor.IsSpecialist, now);
                cases.AddFile(file);
                await cases.SaveChangesAsync(cancellationToken);
                return file.ToResponse();
            }
            catch (CaseNumberConflictException) when (attempt < Retries)
            {
                await Task.Delay(Random.Shared.Next(10, 50) * attempt, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Contexto compacto do caso para o especialista: planos e versões (com motivo do cancelamento), decisões, perguntas
    /// abertas, divergência, PRs, pontos combinados, propostas, ações e as últimas mensagens — sem o texto grande das
    /// análises (ele busca sob demanda).
    /// </summary>
    public async Task<string> ContextAsync(string cardNumber, CancellationToken cancellationToken)
    {
        // 0116: a conversa (mensagens, pontos, propostas, ações, arquivos) é a da chave; o resto (épico, itens, regras) é do caso.
        var chatKey = CaseChat.NormalizeCard(cardNumber);
        var card = ChatKey.CaseOf(chatKey);
        // 0123: conversa do Mako — o pacote enxuto (perfil, memórias, tarefas, conectores, últimas mensagens), nada de card/plano.
        if (MakoKey.Is(card))
            return mako is null ? "Conversa do Mako (contexto indisponível agora — use prmake_case_messages)." : await mako.ContextMarkdownAsync(chatKey, cancellationToken);
        var sb = new StringBuilder();
        if (ChatKey.NumberOf(chatKey) is { } threadNumber)
        {
            var thread = await cases.GetThreadAsync(card, threadNumber, cancellationToken);
            sb.AppendLine($"# Conversa \"{thread?.Title ?? CaseThread.DefaultTitle}\" ({chatKey}) — uma das conversas do caso {card}");
            sb.AppendLine($"Use card \"{chatKey}\" em prmake_case_context, prmake_case_messages, prmake_case_reply, prmake_case_file, " +
                          $"prmake_case_point e prmake-case.sh (arquivos desta conversa). Para tudo o mais do caso (épico, itens de trabalho, " +
                          $"fotografias de código, regras) use {card}. As outras conversas do caso não entram aqui." +
                          (thread?.TitleSource is CaseThreadTitleSource.Default or CaseThreadTitleSource.Message
                              ? " Na primeira resposta mande também `title` (até 6 palavras, o assunto pedido)."
                              : string.Empty));
            sb.AppendLine();
        }
        // 0099: chave de épico (E123) = caso da Mesa de gestão — o épico no lugar dos planos do card (épico não tem plano).
        var epic = EpicKey.TryParse(card, out var epicNumber) && epics is not null;
        // 0112: conversa da Governança — skills, ações e ferramentas no lugar de card/plano.
        var prmake = PrmakeKey.Is(card);
        if (prmake)
        {
            card = PrmakeKey.Value;
            sb.AppendLine("# Especialista do PRMake — conversa da Governança");
            sb.AppendLine("Esta conversa é a da Governança do PRMake (não um card do DevOps): sem branch, PR, plano nem estado de card. " +
                          "Aqui as pessoas (administradores) pedem ajustes nas skills, nas ações inteligentes e nas ferramentas do especialista.");
            if (governance is not null)
            {
                try
                {
                    sb.AppendLine().Append(await governance.MarkdownAsync(cancellationToken));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    sb.AppendLine().AppendLine($"(não consegui montar o resumo da governança: {e.Message} — use prmake_gov_skills / prmake_gov_actions)");
                }
            }
        }
        else if (epic)
        {
            card = EpicKey.Of(epicNumber);
            sb.AppendLine($"# Caso {card} — épico da Mesa de gestão");
            sb.AppendLine("Este caso é um ÉPICO do PRMake (não um card do DevOps): sem branch, PR, plano nem estado de card. Os itens de " +
                          $"trabalho do épico usam a chave {card}; ações no DevOps vão para os cards (número do card, nunca {card}).");
            try
            {
                sb.AppendLine().Append(await epics!.ContextMarkdownAsync(epicNumber, cancellationToken));
            }
            catch (ExecutionPlanNotFoundException)
            {
                sb.AppendLine().AppendLine($"O épico #{epicNumber} não existe (foi removido?) — confirme com a pessoa.");
            }
        }
        else
            sb.AppendLine($"# Caso {card}");
        List<ExecutionPlanSummaryResponse> summaries = epic || prmake ? [] : await planApp.GetByCardAsync(card, cancellationToken);
        if (summaries.Count == 0 && !epic && !prmake)
            sb.AppendLine().AppendLine("O card ainda não tem plano de execução (nenhuma análise registrada no PRMake).");

        foreach (var phase in new[] { ExecutionPhase.Analysis, ExecutionPhase.Correction })
        {
            var versions = summaries.Where(s => s.Phase == phase).OrderBy(s => s.VersionNumber).ToList();
            if (versions.Count == 0) continue;
            sb.AppendLine().AppendLine(phase == ExecutionPhase.Analysis ? "## Análise" : $"## {PlanTerms.DeliveryTitle(versions[0].Kind)}");
            foreach (var v in versions)
            {
                var reason = string.IsNullOrWhiteSpace(v.StatusReason) ? string.Empty : $" — motivo: \"{v.StatusReason}\"";
                var by = string.IsNullOrWhiteSpace(v.StatusChangedBy) ? string.Empty : $" por {v.StatusChangedBy}";
                sb.AppendLine($"- v{v.VersionNumber} ({v.Status}{by}{reason}): {v.Title} · {v.StepsCompleted}/{v.StepsTotal} etapas · criada {v.CreatedAt:dd/MM HH:mm} UTC");
            }
            var latest = await planApp.GetAsync(versions[^1].Id, cancellationToken);
            sb.AppendLine($"### Versão atual (v{versions[^1].VersionNumber})");
            foreach (var st in latest.Steps.OrderBy(s => s.Order))
            {
                var r = string.IsNullOrWhiteSpace(st.StatusReason) ? string.Empty : $" — {Cut(st.StatusReason, 200)}";
                sb.AppendLine($"- [{st.Status}] {st.Key}: {st.Title}{(st.Executor == ExecutionExecutor.User ? " (pessoa)" : string.Empty)}{r}");
            }
            var answered = latest.Questions.Where(q => q.Status == ExecutionQuestionStatus.Answered && q.ReplacedBy is null).ToList();
            if (answered.Count > 0)
            {
                sb.AppendLine("Decisões (perguntas respondidas):");
                foreach (var q in answered)
                    sb.AppendLine($"- {Cut(Plain(q.Text), 220)} → **{q.Answer}** ({q.AnsweredBy})");
            }
            var open = latest.Questions.Where(q => q.Status == ExecutionQuestionStatus.Open).ToList();
            if (open.Count > 0)
            {
                sb.AppendLine("Perguntas abertas (esperando a pessoa):");
                foreach (var q in open)
                    sb.AppendLine($"- {Cut(Plain(q.Text), 300)}");
            }
            foreach (var l in latest.Links.Where(l => l.Kind == "pr"))
                sb.AppendLine($"- PR: {l.Title ?? l.Url} ({l.Status ?? "?"}{(l.ChecksStatus is { } ci ? ", CI " + ci : string.Empty)}) {l.Url}");
            if (latest.Divergence is { } d)
                sb.AppendLine($"Divergência{(d.Pending ? " PENDENTE" : $" confirmada por {d.ConfirmedBy}")}: {Cut(d.Text, 600)}");
            if (!string.IsNullOrWhiteSpace(latest.Summary))
                sb.AppendLine($"Resumo do plano: {Cut(latest.Summary, 1500)}");
            var files = latest.Artifacts.Where(a => a.NoteId is null).Select(a => $"{a.Name} ({a.Kind})").Take(30).ToList();
            if (files.Count > 0)
                sb.AppendLine($"Arquivos do plano: {string.Join(", ", files)} — leia com prmake_attachment se precisar.");
        }

        // 0085: regras do card (o especialista não inventa nome de branch) e itens de trabalho (não repete item).
        if (rules is not null && await rules.RulesMarkdownAsync(card, summary: true, cancellationToken) is { Length: > 0 } rulesText)
        {
            sb.AppendLine().AppendLine(epic ? "## Regras de gestão do PRMake (resumo)" : "## Regras do PRMake (resumo)");
            sb.Append(rulesText);
            sb.AppendLine(epic || prmake
                ? "Regras completas em prmake_rules (card " + card + ")."
                : "Nunca invente nome de branch, base ou destino: use estas regras (completas em prmake_rules).");
        }
        // 0106: lições aprendidas do especialista e sinais de erro abertos deste card (vira lição na mesma vez).
        if (rules is not null && await rules.LessonsMarkdownAsync(prmake ? "especialista-do-prmake" : epic ? "especialista-de-gestao" : "especialista-do-caso", card, 15, cancellationToken)
                is { Length: > 0 } lessonsText)
            sb.Append(lessonsText);
        if (workItems is not null && !prmake)
        {
            sb.AppendLine().AppendLine("## Itens de trabalho");
            string? itemsText = null;
            try
            {
                itemsText = await workItems.SummaryMarkdownAsync(card, cancellationToken, compact: true);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                itemsText = $"(não consegui listar os itens: {e.Message} — use prmake_work_items)";
            }
            sb.AppendLine(string.IsNullOrWhiteSpace(itemsText) ? (epic ? "Nenhum item de trabalho no épico." : "Nenhum item de trabalho no card.") : itemsText.TrimEnd());
            sb.AppendLine("Antes de propor ou criar um item, confira se já existe item com o mesmo objetivo (fingerprint/status) — " +
                          "pendente igual: ajuste com prmake_work_item_update; iniciado/concluído: não repita. Duplicata só com " +
                          "allowDuplicate + motivo, quando for de fato outro trabalho. Sub-tarefa a mais pedida no item da " +
                          "análise/correção (espelho do plano): prmake_work_item_add_task — não item novo. Item avulso já " +
                          "concluído/cancelado que a pessoa quer refazer ou completar: prmake_work_item_reopen (redo = " +
                          "sub-tarefas a refazer) e depois prmake_work_item_add_task / prmake_work_task_update.");

            // 0094: relatados do card (itens de outros cards relacionados por menção ou à mão) — resumo compacto.
            try
            {
                if (await workItems.RelatedSummaryMarkdownAsync(card, cancellationToken) is { Length: > 0 } relatedText)
                {
                    sb.AppendLine().Append(relatedText.TrimEnd()).AppendLine();
                    sb.AppendLine("Use os relatados como contexto (itens de outros cards ligados a este); o detalhe de um deles é prmake_work_item(card, n).");
                }
            }
            catch (Exception e) when (e is not OperationCanceledException) { /* contexto best-effort */ }
        }

        var chat = await cases.GetChatAsync(chatKey, cancellationToken);
        var points = (await cases.GetPointsAsync(chatKey, cancellationToken)).Where(p => Shows(chat, p.CreatedAt)).ToList();
        if (points.Count > 0)
        {
            sb.AppendLine().AppendLine("## Pontos combinados na conversa");
            foreach (var p in points.Where(p => p.Status != CasePointStatus.Dropped))
                sb.AppendLine($"- [{p.Status}] {p.Text}");
        }
        var proposals = (await cases.GetProposalsAsync(chatKey, cancellationToken)).Where(p => Shows(chat, p.CreatedAt)).ToList();
        if (proposals.Count > 0)
        {
            sb.AppendLine().AppendLine("## Propostas");
            foreach (var p in proposals.TakeLast(5))
                sb.AppendLine($"- #{p.Number} [{p.Status}{(p.DecidedBy is null ? string.Empty : " por " + p.DecidedBy)}] {p.Title}{(p.RejectReason is null ? string.Empty : " — " + p.RejectReason)}");
        }
        var actions = (await cases.GetActionsAsync(chatKey, cancellationToken)).Where(a => Shows(chat, a.CreatedAt)).ToList();
        if (actions.Count > 0)
        {
            sb.AppendLine().AppendLine("## Ações");
            foreach (var a in actions.TakeLast(10))
                sb.AppendLine($"- #{a.Number} [{a.Status}] {a.Title} (id {a.Id}){(a.Result is null ? string.Empty : " — " + Cut(a.Result, 200))}");
        }

        var notes = await plans.GetNotesByCardAsync(card, cancellationToken);
        if (notes.Count > 0)
        {
            sb.AppendLine().AppendLine("## Comentários antigos dos planos (histórico)");
            foreach (var n in notes.TakeLast(8))
                sb.AppendLine($"- #{n.Number} {(n.FromExecutor ? "Claude" : n.AuthorName)} {n.CreatedAt:dd/MM HH:mm}: {Cut(Plain(n.Text), 300)}");
        }

        var messages = await cases.GetMessagesAsync(chatKey, null, ContextMessages, cancellationToken);
        if (chat?.ClearedAt is { } cleared)
            sb.AppendLine().AppendLine($"A conversa foi limpa por {chat.ClearedBy} em {cleared:dd/MM HH:mm} UTC: o que foi dito antes não vale mais — " +
                                       "não retome assuntos de antes da limpeza a não ser que alguém peça.");
        if (messages.Count > 0)
        {
            sb.AppendLine().AppendLine($"## Conversa (últimas {messages.Count} mensagens)");
            var files = (await cases.GetFilesAsync(chatKey, messages.Select(m => m.Id).ToList(), cancellationToken)).ToLookup(f => f.MessageId!.Value);
            foreach (var m in messages)
                sb.AppendLine(MessageLine(m, files[m.Id]));
        }
        sb.AppendLine().AppendLine("Arquivos da conversa: prmake-case.sh file <card> <n> baixa o arquivo #n (imagem/áudio/documento) para ler.");
        sb.AppendLine("Na conversa, `#123` é o item de trabalho 123 do PRMake (a tela vira link com o popover do item) — leia com " +
                      "prmake_work_item; ao citar um item, escreva `#<número>`. A numeração é a mesma dos épicos: `#n` que não é item " +
                      "pode ser um épico (prmake_epic(n)); citar `#<épico>` na conversa de um card põe o card no épico.");
        return sb.ToString();
    }

    public static string MessageLine(CaseMessage m, IEnumerable<CaseFile> files)
    {
        var who = m.AuthorKind switch
        {
            CaseAuthorKind.Specialist => "Especialista",
            CaseAuthorKind.System => "PRMake",
            _ => m.AuthorName
        };
        var content = m.Kind == CaseMessageKind.Voice
            ? $"[mensagem de voz] {m.Transcript ?? "(sem transcrição — peça um resumo em texto)"}"
            : m.Text;
        // 0129: pedido feito por um botão — a IA lê o pedido completo (o cartão da tela só mostra o título).
        if (m.Intent is { } intent) content = intent.ContextText(content);
        var flags = (m.PeopleOnly ? " [só entre pessoas]" : string.Empty) + (m.Deep ? " [investigar a fundo]" : string.Empty);
        // 0085 r5 (1.7): áudio de quem fala fica fora (a mensagem de voz já traz a transcrição).
        var att = string.Join(", ", CaseFile.Listed(files).Select(f => $"arquivo #{f.Number} {f.Name} ({f.Kind})"));
        // 0107: a escolha clicável da mensagem (opções e se já foi respondida).
        var choice = m.Choice is { } c ? " " + c.ContextLine() : string.Empty;
        var reply = m.ReplyToNumber is { } r ? $" (em resposta à {r})" : string.Empty;
        return $"- ({m.Number}) {who} {m.CreatedAt:dd/MM HH:mm}{flags}{reply}: {Cut(content, 1500)}{choice}{(att.Length > 0 ? " — " + att : string.Empty)}";
    }

    // ── Conversas a mais (0116) ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// 0116: conversas do caso — a principal (fixa no topo) e as a mais, da última interação para a mais antiga. Só épico e
    /// PRMAKE; card da Bancada devolve só a principal.
    /// </summary>
    public async Task<List<CaseThreadResponse>> ListThreadsAsync(string caseKey, CancellationToken cancellationToken)
    {
        var card = ChatKey.CaseOf(CaseChat.NormalizeCard(caseKey));
        var threads = ChatKey.Supports(card) ? await cases.GetThreadsAsync(card, cancellationToken) : [];
        var keys = threads.Select(t => t.Key).Append(card).ToList();
        var last = await cases.GetLastMessagesAsync(keys, cancellationToken);
        var runs = new Dictionary<string, string?>();
        foreach (var k in keys)
            runs[k] = (await queue.GetSpecialistRunAsync(k, cancellationToken))?.Status;

        CaseThreadResponse Item(string key, int number, string? title, string? source, DateTimeOffset created, string? by) =>
            new()
            {
                Key = key, CaseKey = card, Number = number, Main = number == 1, Title = title, TitleSource = source,
                CreatedAt = created, CreatedByName = by,
                LastActivityAt = last.TryGetValue(key, out var m) ? m.At : created,
                LastMessage = last.TryGetValue(key, out var lm) ? Preview(lm) : null,
                Running = runs.GetValueOrDefault(key) is ExecutionRequestStatus.Queued or ExecutionRequestStatus.Claimed or ExecutionRequestStatus.Running
            };

        var main = await cases.GetChatAsync(card, cancellationToken);
        var list = new List<CaseThreadResponse> { Item(card, 1, null, null, main?.CreatedAt ?? DateTimeOffset.MinValue, null) };
        list.AddRange(threads.Select(t => Item(t.Key, t.Number, t.Title, t.TitleSource, t.CreatedAt, t.CreatedByName))
            .OrderByDescending(t => t.LastActivityAt).ThenByDescending(t => t.Number));
        return list;
    }

    /// <summary>0116: conversa nova ("Novo chat") no caso — volta a chave para a tela abrir nela.</summary>
    public async Task<CaseThreadResponse> CreateThreadAsync(string caseKey, CaseActor actor, CancellationToken cancellationToken)
    {
        if (actor.IsSpecialist)
            throw new ExecutionForbiddenException("Só uma pessoa abre conversa nova.");
        var card = CaseChat.NormalizeCard(caseKey);
        if (ChatKey.IsThread(card))
            throw new DomainException("Abra a conversa nova pelo caso (épico ou PRMAKE), não por outra conversa.");
        if (!ChatKey.Supports(card))
            throw new DomainException("Conversas a mais só na Mesa de gestão (épico) e no Especialista do PRMake — a Bancada tem uma conversa.");
        var now = DateTimeOffset.UtcNow;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                cases.ClearTracking();
                var thread = new CaseThread(card, await cases.GetMaxThreadNumberAsync(card, cancellationToken) + 1, actor.UserId, actor.Name, now);
                cases.AddThread(thread);
                cases.AddChat(new CaseChat(thread.Key, now));
                await cases.SaveChangesAsync(cancellationToken);
                await NotifyThreadsAsync(card, thread.Key, cancellationToken);
                return new CaseThreadResponse
                {
                    Key = thread.Key, CaseKey = card, Number = thread.Number, Title = thread.Title, TitleSource = thread.TitleSource,
                    CreatedAt = now, CreatedByName = thread.CreatedByName, LastActivityAt = now
                };
            }
            catch (CaseNumberConflictException) when (attempt < Retries)
            {
                await Task.Delay(Random.Shared.Next(10, 50) * attempt, cancellationToken);
            }
        }
    }

    /// <summary>0116: a pessoa dá o título da conversa a mais (ninguém mais muda depois).</summary>
    public async Task RenameThreadAsync(string chatKey, string? title, CaseActor actor, CancellationToken cancellationToken)
    {
        if (actor.IsSpecialist)
            throw new ExecutionForbiddenException("O especialista dá o título com prmake_case_reply(title).");
        var key = CaseChat.NormalizeCard(chatKey);
        var thread = await LoadThreadAsync(key, cancellationToken);
        thread.Rename(title);
        await cases.SaveChangesAsync(cancellationToken);
        await NotifyThreadsAsync(thread.CaseKey, key, cancellationToken);
    }

    /// <summary>
    /// 0116: exclui a conversa a mais — para a resposta em andamento e apaga de verdade mensagens, arquivos, pontos, propostas,
    /// ações, leitores, o estado e as fotografias de código dela (como o <c>/clear</c> da 0115). Itens de trabalho são do caso e
    /// ficam. A principal não se exclui (só se limpa).
    /// </summary>
    public async Task DeleteThreadAsync(string chatKey, CaseActor actor, CancellationToken cancellationToken)
    {
        if (actor.IsSpecialist)
            throw new ExecutionForbiddenException("Só uma pessoa exclui a conversa.");
        var key = CaseChat.NormalizeCard(chatKey);
        if (!ChatKey.IsThread(key))
            throw new DomainException("A conversa principal não se exclui — use /clear para limpar.");
        var thread = await LoadThreadAsync(key, cancellationToken);
        if (await queue.GetSpecialistRunAsync(key, cancellationToken) is { Status: ExecutionRequestStatus.Queued or ExecutionRequestStatus.Claimed or ExecutionRequestStatus.Running } run)
        {
            try { await queue.CancelAsync(run.Id, "Conversa excluída", actor.AsExecutionActor(), cancellationToken); }
            catch (DomainException) { /* terminou entre a leitura e o cancelamento */ }
        }
        await cases.DeleteConversationAsync(key, cancellationToken);
        await planApp.DeleteCardCodeRefsAsync(thread.CaseKey, onlyConversation: true, cancellationToken, conversation: key);
        await NotifyAsync(key, new { cardNumber = key, action = ExecutionPlanRealTimeEvents.CaseActions.ThreadDeleted }, cancellationToken);
        await NotifyThreadsAsync(thread.CaseKey, key, cancellationToken);
    }

    private async Task<CaseThread> LoadThreadAsync(string key, CancellationToken cancellationToken)
    {
        if (ChatKey.NumberOf(key) is not { } number)
            throw new DomainException("A conversa principal não tem título próprio.");
        return await cases.GetThreadAsync(ChatKey.CaseOf(key), number, cancellationToken)
               ?? throw new ExecutionPlanNotFoundException($"Conversa {key} não encontrada (foi excluída?).");
    }

    /// <summary>0116: mensagem numa conversa a mais que não existe (excluída ou inventada) é recusada.</summary>
    private async Task RequireThreadAsync(string key, CancellationToken cancellationToken)
    {
        if (ChatKey.IsThread(key))
            await LoadThreadAsync(key, cancellationToken);
    }

    /// <summary>0116: título automático (se couber) e aviso para a lista de conversas reordenar. Best-effort.</summary>
    private async Task ThreadActivityAsync(string key, Func<CaseThread, bool> title, CancellationToken cancellationToken)
    {
        if (ChatKey.NumberOf(key) is not { } number) return;
        try
        {
            cases.ClearTracking();
            var thread = await cases.GetThreadAsync(ChatKey.CaseOf(key), number, cancellationToken);
            if (thread is null) return;
            thread.Touch(DateTimeOffset.UtcNow);
            title(thread);
            await cases.SaveChangesAsync(cancellationToken);
            await NotifyThreadsAsync(thread.CaseKey, key, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException) { /* a conversa segue; o título fica para a próxima */ }
    }

    private Task NotifyThreadsAsync(string caseKey, string key, CancellationToken cancellationToken) =>
        NotifyAsync(caseKey, new { cardNumber = caseKey, action = ExecutionPlanRealTimeEvents.CaseActions.Threads, key }, cancellationToken);

    private static string? Preview(CaseLastMessage m)
    {
        var text = Plain(m.Text ?? string.Empty);
        if (text.Length == 0) return null;
        var who = m.AuthorKind == CaseAuthorKind.Specialist ? "Especialista" : m.AuthorKind == CaseAuthorKind.System ? "PRMake" : m.AuthorName;
        return $"{who}: {(text.Length <= 90 ? text : text[..90] + "…")}";
    }

    // ── Internos ─────────────────────────────────────────────────────────────────────────────────

    private async Task AskSpecialistAsync(string card, CaseActor actor, bool deep, CancellationToken cancellationToken, bool deepModel = true,
        string? route = null)
    {
        // Máquina: SEMPRE de quem escreveu — o especialista age com o token, o gh e as integrações do dono da máquina (card
        // 78723: nunca na máquina do dono do plano). Sem executor, o pedido espera uma máquina de quem escreveu.
        if (actor.UserId is not { } me || me == Guid.Empty)
            return;
        var candidates = new List<(Guid, string)> { (me, actor.Name) };
        try
        {
            await queue.EnqueueSpecialistAsync(card, actor.AsExecutionActor(), candidates, deep, cancellationToken, deepModel, route);
        }
        catch (DomainException e)
        {
            await SystemMessageAsync(card, $"{(MakoKey.Is(card) ? "O Mako" : "O especialista")} não pôde ser chamado: {e.Message}", cancellationToken);
        }
    }

    private async Task<(CaseMessage Message, List<CaseFile> Files)> AddMessageAsync(string card, DateTimeOffset now, Func<int, CaseMessage> create,
        IReadOnlyList<ExecutionArtifactUpload> uploads, string createdBy, bool fromSpecialist, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                cases.ClearTracking();
                if (uploads.Count > 0 && await cases.GetFilesSizeAsync(card, cancellationToken) + uploads.Sum(u => u.Data.LongLength) > CaseFile.MaxCardBytes)
                    throw new DomainException($"Os arquivos da conversa passariam do limite de {CaseFile.MaxCardBytes / (1024 * 1024)} MB.");
                var message = create(await cases.GetMaxMessageNumberAsync(card, cancellationToken) + 1);
                cases.AddMessage(message);
                var files = new List<CaseFile>();
                var fileNumber = await cases.GetMaxFileNumberAsync(card, cancellationToken);
                foreach (var u in uploads)
                {
                    var file = new CaseFile(card, message.Id, ++fileNumber, u.FileName, u.ContentType, u.Data, createdBy, fromSpecialist, now);
                    cases.AddFile(file);
                    files.Add(file);
                }
                if (await cases.GetChatAsync(card, cancellationToken) is null)
                    cases.AddChat(new CaseChat(card, now));
                await cases.SaveChangesAsync(cancellationToken);
                await CaptureRelatedAsync(message, cancellationToken);
                return (message, files);
            }
            catch (CaseNumberConflictException) when (attempt < Retries)
            {
                await Task.Delay(Random.Shared.Next(10, 50) * attempt, cancellationToken);
            }
        }
    }

    /// <summary>0094: menções (<c>#n</c>/<c>##n</c>) na mensagem viram relatados do card (best-effort, só item de outro card).</summary>
    private async Task CaptureRelatedAsync(CaseMessage message, CancellationToken cancellationToken)
    {
        if (workItems is null || message.AuthorKind == CaseAuthorKind.System || string.IsNullOrWhiteSpace(message.Text)) return;
        try
        {
            await workItems.CaptureMentionsAsync(ChatKey.CaseOf(message.CardNumber), message.Text, WorkItemRelatedSource.Specialist,
                $"conversa do especialista, msg #{message.Number}",
                new ExecutionActor(message.AuthorUserId, message.AuthorName, false), cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException) { /* best-effort */ }
    }

    private async Task<CaseMessage> NewSpecialistMessageAsync(string card, string kind, string text, CaseActor actor, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var message = new CaseMessage(card, await cases.GetMaxMessageNumberAsync(card, cancellationToken) + 1, CaseAuthorKind.Specialist, actor.UserId,
            SpecialistNameOf(card), kind, text, false, now);
        message.SetRequest(actor.SpecialistRequestId, null);
        cases.AddMessage(message);
        return message;
    }

    /// <summary>0106: aviso do PRMake na conversa do caso (ex.: PR do card recebeu pedido de mudanças).</summary>
    public Task PostSystemAsync(string card, string text, CancellationToken cancellationToken) => SystemMessageAsync(card, text, cancellationToken);

    private async Task SystemMessageAsync(string card, string text, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var (message, _) = await AddMessageAsync(card, now,
            number => new CaseMessage(card, number, CaseAuthorKind.System, null, "PRMake", CaseMessageKind.System, text, false, now),
            [], "PRMake", false, cancellationToken);
        await NotifyAsync(card, new { cardNumber = card, action = ExecutionPlanRealTimeEvents.CaseActions.Message, number = message.Number }, cancellationToken);
    }

    private async Task<ExecutionPlan?> CurrentPlanAsync(string card, CancellationToken cancellationToken) =>
        await plans.GetCurrentPlanIdAsync(card, cancellationToken) is { } id ? await plans.GetPlanWithStepsAsync(id, cancellationToken) : null;

    /// <summary>
    /// O comentário só retoma plano ativo: com o plano cancelado, concluído ou com falha ninguém chamava o executor e a
    /// proposta aceita ficava parada (card 77900). Aí o pedido vai direto para a fila — nova análise (ou retomada, na
    /// falha) com a instrução no prompt.
    /// </summary>
    private async Task RequestWhenPlanStoppedAsync(string card, ExecutionPlan plan, string source, string instruction, CaseActor actor,
        CancellationToken cancellationToken)
    {
        if (!plan.IsFinished && plan.Status != ExecutionStatus.Failed)
            return;
        try
        {
            await queue.CreateAsync(new CreateExecutionRequestRequest { CardNumber = card, Note = instruction }, actor.AsExecutionActor(), source,
                cancellationToken);
        }
        catch (DomainException e)
        {
            await SystemMessageAsync(card, $"O Claude do tratamento não pôde ser chamado: {e.Message}", cancellationToken);
        }
    }

    private static bool Shows(CaseChat? chat, DateTimeOffset createdAt) => chat is null || chat.Shows(createdAt);

    private static bool CanDecide(CaseActor actor, ExecutionPlan? plan) =>
        !actor.IsSpecialist && (actor.IsManager || (actor.UserId is { } me && plan?.CreatedByUserId == me));

    private async Task<List<string>> KnowsAsync(string chatKey, CancellationToken cancellationToken)
    {
        var card = ChatKey.CaseOf(chatKey);
        // 0123: o Mako conhece a pessoa (memória), o PRMake, a Base Solvace e a engenharia reversa.
        if (MakoKey.Is(card))
            return ["Você (memória)", "Seus cards e épicos", "Tarefas e feed", "Base Solvace", "Engenharia reversa", "Conectores ligados"];
        // 0112: o Especialista do PRMake conhece as skills, as ações inteligentes, as ferramentas e a governança.
        if (PrmakeKey.Is(card))
            return ["Skills (versão vigente)", "Ações inteligentes", "Ferramentas do especialista", "Governança", "Código do PRMake (se estiver na máquina)"];
        // 0099: no épico o especialista conhece o épico, os cards e o board do DevOps (não há card nem plano).
        if (EpicKey.IsEpic(card))
            return ["Épico + cards", "Board do DevOps", "Itens de trabalho", "Base Solvace", "Banco (só leitura)"];
        var knows = new List<string> { "Card + discussion" };
        var summaries = await planApp.GetByCardAsync(card, cancellationToken);
        if (summaries.Where(s => s.Phase == ExecutionPhase.Analysis).MaxBy(s => s.VersionNumber) is { } a)
            knows.Add($"Análise v{a.VersionNumber}");
        if (summaries.Where(s => s.Phase == ExecutionPhase.Correction).MaxBy(s => s.VersionNumber) is { } c)
            knows.Add($"{PlanTerms.DeliveryTitle(c.Kind)} v{c.VersionNumber} · {StatusLabel(c.Status)}");
        knows.AddRange(["Base Solvace", "Banco (só leitura)", "Código"]);
        return knows;
    }

    private static string StatusLabel(string status) => status switch
    {
        ExecutionStatus.Completed => "concluída",
        ExecutionStatus.Cancelled => "cancelada",
        ExecutionStatus.Failed => "falhou",
        ExecutionStatus.Paused => "pausada",
        _ => "em andamento"
    };

    private static void RequireSpecialist(CaseActor actor)
    {
        if (!actor.IsSpecialist)
            throw new ExecutionForbiddenException("Só o Especialista do caso (pelo executor) usa esta operação.");
    }

    private static void ValidateUploads(IReadOnlyList<ExecutionArtifactUpload> uploads)
    {
        if (uploads.Count > CaseMessage.MaxAttachments)
            throw new DomainException($"Anexe no máximo {CaseMessage.MaxAttachments} arquivos por mensagem.");
        foreach (var u in uploads)
        {
            if (u.Data.LongLength == 0)
                throw new DomainException($"O arquivo '{u.FileName}' está vazio.");
            if (u.Data.LongLength > CaseFile.MaxFileBytes)
                throw new DomainException($"O arquivo '{u.FileName}' passa do limite de {CaseFile.MaxFileBytes / (1024 * 1024)} MB.");
        }
    }

    private async Task NotifyAsync(string card, object payload, CancellationToken cancellationToken)
    {
        try
        {
            await realTime.NotifyGroupAsync(ExecutionPlanRealTimeEvents.Group(card), ExecutionPlanRealTimeEvents.EventCaseUpdated, payload, cancellationToken);
        }
        catch
        {
            // best-effort: a tela também recarrega ao abrir
        }
    }

    private static string Plain(string text) => text.Replace('\n', ' ').Replace("**", string.Empty).Trim();

    private static string Cut(string? text, int max)
    {
        var t = text ?? string.Empty;
        return t.Length <= max ? t : t[..max] + "…";
    }
}
