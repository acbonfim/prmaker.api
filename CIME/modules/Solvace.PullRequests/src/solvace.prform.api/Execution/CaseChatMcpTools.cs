using System.ComponentModel;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;

namespace solvace.prform.Execution;

/// <summary>
/// 0080: ferramentas do Especialista do caso — ler o contexto e as mensagens novas, responder, fixar pontos combinados,
/// propor a nova versão do plano e pedir confirmação de ações. Com o token do caso, só estas e as de leitura passam
/// (<see cref="CaseSpecialistMiddleware"/>).
/// </summary>
[McpServerToolType]
public class CaseChatMcpTools(CaseChatApplication chat, IHttpContextAccessor http, DeskProfileService profile)
{
    // Acentos como estão (menos tokens que \u00E3) — o texto vai para o modelo, não para HTML.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [McpServerTool(Name = "prmake_case_context", ReadOnly = true)]
    [Description("Contexto compacto do caso (Especialista do caso): planos e versoes (com o motivo de cancelamento), decisoes, perguntas abertas, " +
                 "divergencia, PRs, pontos combinados, propostas, acoes, as ultimas mensagens da conversa e, no fim, as MENSAGENS NOVAS para " +
                 "responder (marcadas como lidas — nao precisa de prmake_case_messages em seguida). Comece por aqui.")]
    public Task<string> Context(string card,
        [Description("false = sem as mensagens novas no fim (nao marca como lidas)")] bool newMessages = true,
        CancellationToken ct = default) =>
        Safe(async () =>
        {
            var markdown = await chat.ContextAsync(Card(card), ct);
            // 0099 (ajustes 2): no épico, o perfil de quem pediu (persona PO/gestor de problemas ou dev).
            if (EpicKey.IsEpic(ChatKey.CaseOf(card)) && http.HttpContext?.User is { } user)
                markdown += await profile.MarkdownAsync(user, ct);
            // Card 80284: contexto e mensagens novas numa chamada só (cada chamada a mais relê o contexto inteiro da sessão).
            if (newMessages)
                markdown += "\n\n## Mensagens novas (responda estas)\n" + await NewMessagesAsync(card, null, ct);
            return markdown;
        });

    [McpServerTool(Name = "prmake_case_messages", ReadOnly = true)]
    [Description("Mensagens novas da conversa do caso (depois da ultima que voce leu; 'after' = a partir do numero informado). Marca como lidas. " +
                 "Mensagem de voz vem com a transcricao; arquivos aparecem como 'arquivo #n' (baixe com prmake-case.sh file <card> <n>).")]
    public Task<string> Messages(string card, int? after = null, CancellationToken ct = default) =>
        Safe(() => NewMessagesAsync(card, after, ct));

    private async Task<string> NewMessagesAsync(string card, int? after, CancellationToken ct)
    {
        var messages = await chat.MessagesForSpecialistAsync(Card(card), after, Actor(), ct);
        if (messages.Count == 0) return "Nenhuma mensagem nova.";
        // 0107: resposta clicada numa escolha sua — diz qual escolha e quais opções (ids e textos).
        var answers = messages.Any(m => m.ReplyToNumber is not null) ? await chat.ChoiceAnswersAsync(Card(card), ct) : [];
        return Serialize(messages.Select(m => new
        {
            m.Number,
            who = m.AuthorKind == CaseAuthorKind.Person ? m.AuthorName : m.AuthorKind == CaseAuthorKind.Specialist ? "Especialista" : "PRMake",
            m.Kind,
            // 0129: pedido feito por um botão — o pedido completo (o cartão da tela só mostra o título) e o que a pessoa disse.
            text = m.Kind == CaseMessageKind.Voice ? $"[voz] {m.Transcript ?? "(sem transcricao — peca um resumo em texto)"}"
                : m.Intent is { } intent ? intent.ContextText(m.Text) : m.Text,
            peopleOnly = m.PeopleOnly ? true : (bool?)null,
            deep = m.Deep ? true : (bool?)null,
            replyTo = m.ReplyToNumber,
            choiceAnswer = answers.TryGetValue(m.Number, out var a)
                ? new
                {
                    choiceMessage = a.Source,
                    selected = a.Choice.Answer!.Selected,
                    labels = a.Choice.Options.Where(o => a.Choice.Answer.Selected.Contains(o.Id)).Select(o => o.Label).ToList(),
                    other = a.Choice.Answer.Other,
                    note = a.Choice.Pr is { } pr
                        ? (a.Choice.Answer.Selected.Any(CaseChoicePr.IsAction)
                            ? $"A pessoa ja fez isso no GitHub pela tela, com a integracao pessoal dela, no PR {pr.Repository}#{pr.Number} (texto revisado por ela) — " +
                              "NAO repita nem tente aprovar/comentar/fechar pelo PRMake; confirme em uma frase."
                            : "A pessoa decidiu nao fazer nada no PR agora — so confirme em uma frase.")
                        : "Clicou na sua escolha: isto e a decisao/autorizacao da pessoa — execute a opcao escolhida (Cancelar = nao faca nada)."
                }
                : null,
            files = m.Files.Count == 0 ? null : m.Files.Select(f => $"arquivo #{f.Number} {f.Name} ({f.Kind}, {f.Size / 1024} KB)").ToList(),
            at = m.CreatedAt
        }));
    }

    [McpServerTool(Name = "prmake_case_reply")]
    [Description("Responde na conversa do caso (markdown: trechos de codigo com caminho:linha, links, tabelas). 'steps' = o que voce fez para " +
                 "responder (frases curtas: 'Li o print', 'Consultei X na QA (so leitura)'); 'files' = numeros dos arquivos que voce subiu " +
                 "(prmake-case.sh upload) e entram nesta mensagem. " +
                 "0107 'choice' = a pessoa responde CLICANDO (nunca 'responda 1 ou 2'): sempre que oferecer opcoes, pedir para seguir com " +
                 "uma solucao ou confirmar o proximo passo. choice: {mode: buttons (padrao; cada botao responde na hora, ate 6) | single " +
                 "(escolha unica) | multi (checklist) | select (lista suspensa, muitas opcoes), question?, options: [{id, label (o que vai " +
                 "acontecer: 'Criar item e executar agora', 'So criar o item', 'Cancelar'), detail?, style?: primary|danger|neutral, " +
                 "recommended?}], allowOther?, otherLabel?}. Depois de mandar a escolha, encerre a vez: o clique chega como mensagem com " +
                 "choiceAnswer e E a autorizacao — execute a opcao escolhida. Escolha nova fecha as anteriores abertas. " +
                 "REVISAO DE PR: choice.pr = {repository, number, url?, recommend: approve|request-changes|comment|close} — os botoes " +
                 "(Aprovar, Pedir mudancas, So comentar, Fechar, Nao fazer nada) sao fixos e o texto da mensagem (a sua analise, em markdown) " +
                 "abre na tela para a pessoa revisar e publicar no GitHub com a conta dela; voce nunca aprova, pede mudancas nem fecha.")]
    public Task<string> Reply(string card, string text, string[]? steps = null, int? replyTo = null, int[]? files = null, CaseChoiceRequest? choice = null,
        [Description("0116: titulo curto da conversa (ate 6 palavras, o assunto pedido) — so na 1a resposta de uma conversa a mais " +
                     "(chave E<n>~<m> ou PRMAKE~<m>); nunca muda o titulo que a pessoa deu")] string? title = null,
        CancellationToken ct = default) =>
        Safe(async () =>
        {
            var m = await chat.ReplyAsync(Card(card), new CaseReplyRequest
            {
                Text = text, Steps = steps?.ToList(), ReplyTo = replyTo, Files = files?.ToList(), Choice = choice, Title = title
            }, Actor(), null, ct);
            return m.Choice is { } c
                ? $"Mensagem {m.Number} enviada com a escolha ({c.Mode}: {string.Join(" | ", c.Options.Select(o => $"{o.Id}={o.Label}"))}) — encerre a vez e espere o clique."
                : $"Mensagem {m.Number} enviada.";
        });

    [McpServerTool(Name = "prmake_case_point")]
    [Description("Fixa (ou atualiza, com id) um ponto combinado na conversa: status agreed (combinado), discussing (em discussao) ou dropped " +
                 "(descartado). Os pontos sao a base da proposta de mudanca do plano.")]
    public Task<string> Point(string card, string? text = null, string? status = null, int? messageNumber = null, string? id = null, CancellationToken ct = default) =>
        Safe(async () =>
        {
            var request = new CasePointRequest { Text = text, Status = status, MessageNumber = messageNumber };
            var p = Guid.TryParse(id, out var pid)
                ? await chat.UpdatePointAsync(Card(card), pid, request, Actor(), ct)
                : await chat.AddPointAsync(Card(card), request, Actor(), ct);
            return $"Ponto {p.Id} ({p.Status}): {p.Text}";
        });

    [McpServerTool(Name = "prmake_case_propose")]
    [Description("Propoe mudar a SOLUCAO do plano atual (vira um cartao na conversa; nada muda ate alguem com permissao aceitar; aceita, o " +
                 "tratamento ajusta o MESMO plano — nao existe versao nova do plano). Outra entrega/outra solucao a parte = item de trabalho novo " +
                 "(prmake_work_item_create), nao proposta. " +
                 "0096: ajuste do plano atual (texto de etapa, espera, situacao, concluir etapa) nao e proposta — faca direto (prmake_step, prmake_handoff...). " +
                 "changes: [{kind: add|change|remove|decision|keep, title, detail?, fromMessage?}]; phase: correction (padrao) ou analysis; " +
                 "message: o texto do cartao ('Chegamos a uma conclusao...').")]
    public Task<string> Propose(string card, string title, CaseProposalChange[] changes, string? summary = null, string? phase = null, string? message = null,
        CancellationToken ct = default) =>
        Safe(async () =>
        {
            var p = await chat.ProposeAsync(Card(card), new CaseProposalRequest
            {
                Title = title, Summary = summary, Phase = phase, Changes = changes.ToList(), Message = message
            }, Actor(), ct);
            return $"Proposta #{p.Number} criada ({p.Changes.Count} mudancas) — aguardando a decisao de uma pessoa.";
        });

    [McpServerTool(Name = "prmake_case_action")]
    [Description("Pede confirmacao para uma acao com efeito fora da conversa quando o pedido e ambiguo ou a acao nao tem ferramenta do PRMake " +
                 "(ex.: subir arquivo num ambiente). Acao pedida explicitamente (Timeline, horas/estado do card, PR, item de trabalho) roda direto " +
                 "pela ferramenta dela, que ja registra o cartao. So execute depois da mensagem 'confirmou a acao #n'; ao terminar, prmake_case_action_done.")]
    public Task<string> Action(string card, string title, string? detail = null, string? message = null, CancellationToken ct = default) =>
        Safe(async () =>
        {
            var a = await chat.RequestActionAsync(Card(card), new CaseActionRequest { Title = title, Detail = detail, Message = message }, Actor(), ct);
            return $"Acao #{a.Number} (id {a.Id}) aguardando confirmacao — encerre a vez; a confirmacao chega como mensagem.";
        });

    [McpServerTool(Name = "prmake_case_action_done")]
    [Description("Registra o resultado de uma acao confirmada (ok=false quando falhou).")]
    public Task<string> ActionDone(string card, string id, bool ok = true, string? result = null, CancellationToken ct = default) =>
        Safe(async () =>
        {
            if (!Guid.TryParse(id, out var aid)) throw new DomainException("Informe o id da acao.");
            var a = await chat.FinishActionAsync(Card(card), aid, new CaseActionFinishRequest { Ok = ok, Result = result }, Actor(), ct);
            return $"Acao #{a.Number}: {a.Status}.";
        });

    [McpServerTool(Name = "prmake_case_file")]
    [Description("Grava um arquivo de TEXTO gerado por voce na conversa (script .sql, texto de chamado .md, .csv). Devolve o numero para usar em " +
                 "prmake_case_reply(files). Imagens: prmake-case.sh upload <card> <arquivo>.")]
    public Task<string> File(string card, string name, string content, CancellationToken ct = default) =>
        Safe(async () =>
        {
            var type = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".md" => "text/markdown",
                ".csv" => "text/csv",
                ".json" => "application/json",
                ".sql" => "application/sql",
                ".html" => "text/html",
                _ => "text/plain"
            };
            var f = await chat.UploadAsync(Card(card), new ExecutionArtifactUpload(name, null, null, null, type, Encoding.UTF8.GetBytes(content)), Actor(), ct);
            return $"arquivo #{f.Number} {f.Name}";
        });

    private string Card(string card)
    {
        var c = CaseChat.NormalizeCard(card);
        if (CaseClaims.CardOf(User) is not { } own) return c;
        // 0116: a conversa do token (a principal ou uma a mais) — a chave do caso vai para ela.
        var conversation = CaseClaims.ChatOf(User) ?? own;
        if (string.Equals(c, conversation, StringComparison.Ordinal) || string.Equals(c, own, StringComparison.Ordinal))
            return conversation;
        throw new ExecutionForbiddenException($"Este token e da conversa {conversation}.");
    }

    private ClaimsPrincipal User => http.HttpContext?.User ?? new ClaimsPrincipal();

    private CaseActor Actor() =>
        CaseClaims.SpecialistOf(User)
        ?? new CaseActor(Guid.TryParse(User.FindFirst("ExternalId")?.Value, out var id) ? id : null, User.FindFirst(ClaimTypes.Name)?.Value ?? "Usuario");

    private static async Task<string> Safe(Func<Task<string>> body)
    {
        try
        {
            return await body();
        }
        catch (Exception e) when (e is DomainException or ExecutionPlanNotFoundException or ExecutionForbiddenException or ExecutionPlanConcurrencyException
                                       or CaseNumberConflictException)
        {
            throw new McpException(e.Message, e);
        }
    }

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
}
