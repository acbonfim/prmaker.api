using System.ComponentModel;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using solvace.azure.application.Contract;
using solvace.azure.domain.Models;
using solvace.azure.domain.Requests;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;
using solvace.executionplans.domain.Responses;

namespace solvace.prform.Execution;

/// <summary>
/// Servidor MCP remoto do PRMake (0039): as operações do plano de execução que a skill fazia pelo
/// <c>prmake-plan.sh</c>, como ferramentas — sobre a mesma camada de aplicação dos controllers. Quem chama é sempre
/// tratado como executor (mesma semântica do header <c>X-Execution-Client: skill</c>). Respostas enxutas: só o que a
/// skill usa.
/// </summary>
[McpServerToolType]
public partial class PrmakeMcpTools(
    IExecutionPlanApplication plans,
    IExecutionQueueApplication queue,
    IExecutionTimelineWriter timeline,
    DevOpsActionRunner devops,
    IAzureService azure,
    solvace.prform.Skills.SkillsConfigService skillsConfig,
    IHttpContextAccessor http,
    solvace.timeline.application.Contracts.IUserRepository users,
    solvace.knowledge.application.Contracts.IReverseEngineeringApplication reverse,
    CodeCitationGate citations,
    EvidenceGate evidenceGate,
    SpecialistActions specialist)
{
    public const string Instructions =
        "PRMake: plano de execucao do card (etapas, andamento, perguntas ao usuario, comentarios e anexos, Timeline, " +
        "mover o card no DevOps). Toda gravacao no PRMake passa por aqui ou pelo prmake-plan.sh. Informe sempre o card; " +
        "'phase' (analysis|correction) escolhe o plano quando o card tem os dois (padrao: o plano aberto mais recente). " +
        "Ciclo do plano: prmake_advance (conclui uma etapa e inicia a proxima), prmake_block (trava esperando o usuario), " +
        "prmake_ask/prmake_answer (nova rodada da analise: a pergunta revisada leva replaces e as que perderam o sentido vao para " +
        "prmake_cancel_questions — so ficam abertas as que ainda decidem o plano), prmake_correction (plano de correcao), prmake_file (grava script/analise/chamado nos arquivos do plano). " +
        "Git e o 'status' final ficam no prmake-plan.sh. " +
        "0075: codigo citado = fotografia (prmake-plan.sh coderef; cite [caminho:linhas](ref:<id>); ajuste com prmake_code_ref); " +
        "ao entrar em espera (chamado, PR, QA) grave prmake_handoff com o contexto da passagem. " +
        "0076: evidencias do card (anexos, prints da descricao e da discussion) com prmake_evidence — abra todas antes da causa raiz. " +
        "Base Solvace ANTES do codigo (0052): prmake_base_search (itens da engenharia reversa: regras RN, casos de uso UC, telas, " +
        "endpoints, tabelas, integracoes) -> prmake_base_get (so o texto do item) -> prmake_base_impact (quem mais usa); informe o card. " +
        "Codigo so para confirmar o 'Onde:' que o item cita. " +
        "0085: regras do card (nome de branch por destino, fluxo, padroes) com prmake_rules — nunca invente branch; itens de trabalho " +
        "com prmake_work_items/prmake_work_item (confira antes de criar: nao duplique), prmake_work_item_create/_update (so pending) e " +
        "prmake_work_task (start|complete|fail|wait|skip|revert de cada sub-tarefa, em ordem). " +
        "0091: o que a sub-tarefa gerou vira entrega dela — PR aberto pelo PRMake, acoes do DevOps e Timeline sozinhos (informe taskNumber quando souber); " +
        "codigo alterado com prmake-plan.sh deliver-code no worktree ao fim de cada etapa/sub-tarefa de codigo; o resto com prmake_work_deliverable. " +
        "0085 r4: ferramentas do card (modelos prontos: PR para uma branch, PRs do fluxo, promocao, fechamento, QA, script, resumo...) com " +
        "prmake_tools (applicable + perguntas ask) e prmake_tool_run (cria o item com as respostas) — prefira a ferramenta ao item livre. " +
        "Tipo do item = WorkItemTypes (task, pull-request, review, fix, implementation, adjustment, closing, data, ticket, text, analysis); " +
        "nunca bug/user-story (tipo do card no DevOps). " +
        "0085 r5: abrir PR de branch existente com prmake_pr_open (nome pelas regras); cancelar/executar item com " +
        "prmake_work_item_cancel/prmake_work_item_execute; sub-tarefa a mais no item espelho do plano com prmake_work_item_add_task " +
        "(etapa pedido-* pendente antes da etapa atual: o tratamento a faz primeiro e nunca a remove); item avulso ja comecado: sub-tarefa a mais " +
        "com prmake_work_item_add_task e pendente editada com prmake_work_task_update; concluido/cancelado: prmake_work_item_reopen (redo = " +
        "sub-tarefas a refazer) antes; entrega ja concluida que foi refeita (script recusado pela infra, chamado corrigido) com " +
        "prmake_work_task_redo (sub-tarefa nova logo depois, concluida, com motivo, resultado e arquivos; nunca so regravar o arquivo); " +
        "horas com prmake_devops log-hours. Item com sub-tarefa sql-script ganha " +
        "sozinho as sub-tarefas do chamado (gerar o arquivo do chamado + a pessoa abre no sistema de chamados). " +
        "Analise respondida sem plano de implementacao/correcao ('so a analise por enquanto'): a pessoa pede os itens depois com " +
        "prmake_analysis_items(card, start) — o Claude do tratamento monta o plano (start=false: deixa pausado ate o Executar do item). " +
        "0103: AGENDAMENTO — espera por horario conhecido (esteira de deploy de ~2h depois do merge, pipeline manual, job que roda de " +
        "madrugada) nunca fica em wait: agende com prmake_work_schedule (item ou sub-tarefa: set+at | park | clear | run-now; at ISO-8601, " +
        "sem fuso = Brasilia, ou +2h30m). Sub-tarefa agendada: ela e as que dependem dela esperam; as independentes seguem; no horario o " +
        "PRMake continua sozinho na maquina de quem agendou. Item novo ja agendado/em espera: scheduledAt/parked no prmake_work_item_create, " +
        "prmake_tool_run e prmake_env_validation (ex.: PR mesclado → validacao no ambiente com scheduledAt +2h30m, ou parked=true se a " +
        "pipeline e manual). Item agendado so executa antes com runNow=true (a pedido da pessoa). " +
        "0118: SENTRY (modulos revamp, so leitura, token de quem pediu) — erro relatado num modulo revamp: prmake_sentry_issues " +
        "(ambiente e dia do relato +-1, no maximo 7 dias) → prmake_sentry_issue (excecao, frames, tags) / prmake_sentry_events; vazio = " +
        "'Sentry sem ocorrencias no periodo' (nao amplie); sem integracao = diga que nao consultou e siga. " +
        "0106: LICOES APRENDIDAS — o prmake_rules e o prmake_case_context trazem as licoes (erros que ja aconteceram: aplique) e os sinais de " +
        "erro abertos do card. Errou e foi corrigido (a pessoa disse 'na verdade...', cancelou/refez o que voce fez, uma recusa mostrou o " +
        "caminho)? prmake_lesson_record na mesma vez, com a licao GERAL (trigger = situacao, lesson = o que fazer/nunca, why = o que " +
        "aconteceu); sinal aberto do card: grave a licao (signal: n) ou descarte (prmake_lesson_signal_dismiss). Analise inicial pedida = " +
        "prmake_analysis_start (nunca item de analise montado a mao). PEDIDO DE MUDANCAS (request changes) num PR: os repositorios ficam no " +
        "GITHUB — leia com prmake_pr_reviews (so os pontos em codigo NOVO do PR entram; o resto e seguimento), ajuste, leve aos PRs do card " +
        "(PR aberto: mesma branch, o PR se atualiza; PR ja mesclado: cherry-pick na MESMA branch do destino + PR novo dela com prmake_pr_open) " +
        "e responda cada comentario (prmake_pr_review_reply) pedindo nova revisao (prmake_pr_request_review). O PRMake cria sozinho o item " +
        "'Atender o review do PR' (ferramenta atender-review-pr) quando o PR recebe o pedido. " +
        "0107: na conversa do caso, opcoes e 'posso seguir?' vao como ESCOLHA CLICAVEL (prmake_case_reply com choice: botoes com o que vai " +
        "acontecer, escolha unica, checklist ou lista) — a resposta clicada (choiceAnswer) e a decisao da pessoa. Texto que o usuario final " +
        "le (mensagem, rotulo, aviso, e-mail) usa termo JA CADASTRADO no Multilingual (base-solvace/scripts/mlg.sh search|exists|check); " +
        "termo novo so com aprovacao do time do produto.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    [McpServerTool(Name = "prmake_plan", ReadOnly = true)]
    [Description("Estado do plano do card: status, etapas (chave, status, executor, aguardando quem, motivo), perguntas abertas, pendencias do usuario e o pedido da fila.")]
    public Task<string> Plan(
        [Description("Numero do card")] string card,
        [Description("analysis | correction (opcional)")] string? phase = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        var plan = await plans.GetAsync(await PlanIdAsync(card, phase, ct), ct);
        var request = (await queue.GetCardAsync(card, null, ct)).Active;
        var codeRefs = await plans.GetCardCodeRefHeadsAsync(card, ct);
        return Serialize(new
        {
            plan.Id, plan.Phase, plan.Status, plan.StatusReason, plan.Title,
            steps = plan.Steps.OrderBy(s => s.Order).Select(s => new
            {
                s.Key, s.Title, s.Status, s.Executor, s.Kind, s.TaskKind, s.WaitingOn, reason = s.StatusReason, s.DependsOn, s.Repository,
                // Card 78680: pausada pela pessoa (nao comece, nem as que dependem dela); posicao escolhida pela pessoa.
                held = s.Held ? true : (bool?)null, heldBy = s.Held ? s.HeldBy : null, pinned = s.OrderPinned ? true : (bool?)null,
                scheduledAt = s.ScheduledAt is { } sa ? ScheduleTime.Format(sa) : null,
                // 0041: o que o resume-info mostrava — onde parou e o que estava fazendo.
                s.Checkpoint, s.Activity,
                links = plan.Links.Where(l => l.StepKey == s.Key).Select(l => new
                {
                    l.Kind, title = l.Title ?? l.Url, l.Status, l.Url,
                    // 0069: CI do PR; falha que a base já tem (alreadyFailsOnBase) não é do card
                    ci = l.ChecksStatus,
                    ciFailed = l.ChecksFailed.Count > 0 ? l.ChecksFailed.Select(c => new { c.Name, c.Url, alreadyFailsOnBase = c.Preexisting }).ToList() : null
                }).ToList() is { Count: > 0 } ls ? ls : null,
                // 0050: arquivos anexados à etapa (pela key) — cite-os pelo nome na etapa, na mensagem final e na Timeline
                files = plan.Artifacts.Where(a => a.StepKey == s.Key && a.NoteId is null).Select(a => new { a.Name, a.Kind }).ToList() is { Count: > 0 } fs ? fs : null
            }),
            openQuestions = plan.Questions.Count(q => q.Status == ExecutionQuestionStatus.Open),
            userActions = plan.UserActions.Count,
            lastUserNote = plan.Notes.Where(n => !n.FromExecutor).Select(n => n.Number).DefaultIfEmpty(0).Max(),
            plan.NotesReadNumber,
            // 0075: fotografias de codigo do card (cite com [texto](ref:<id>))
            codeRefs = codeRefs.Count > 0 ? codeRefs.Select(r => $"{r.Ref} {r.Change} {r.Path}:{r.StartLine}-{r.EndLine}").ToList() : null,
            request = request is null ? null : new { request.Id, request.Kind, request.Status, request.Attempts, request.WaitReason }
        });
    });

    [McpServerTool(Name = "prmake_steps")]
    [Description("Cria ou atualiza as etapas do plano (upsert pela chave). executor: claude|user; kind: task|code|pr|ticket|question|validation; taskKind = tipo da sub-tarefa na Bancada (research, sql-query, sql-script, devops-action, notify, decision, task... — catalogo WorkItemTaskKinds; sem ele o PRMake deduz). " +
                 "Lista parcial so muda as etapas enviadas (title opcional nas que existem) — nenhuma sai nem muda de lugar; para tirar etapa pendente mande o plano inteiro com replace: true.")]
    public Task<string> Steps(
        string card,
        [Description("Etapas: [{ key, title, description?, executor?, kind?, taskKind?, repository?, dependsOn? }]")] List<ExecutionStepDefinition> steps,
        string? phase = null,
        [Description("true = a lista e o plano inteiro: pendentes omitidas saem (padrao false)")] bool replace = false,
        CancellationToken ct = default) => Safe(async () =>
    {
        var plan = await plans.UpsertStepsAsync(await PlanIdAsync(card, phase, ct), new UpsertExecutionStepsRequest { Steps = steps, Replace = replace }, await ActorAsync(ct), ct);
        return Serialize(new { plan.Status, steps = plan.Steps.OrderBy(s => s.Order).Select(s => new { s.Key, s.Status }) });
    });

    [McpServerTool(Name = "prmake_step")]
    [Description("Atualiza uma etapa: status (pending|running|waiting|completed|failed|cancelled), motivo, atividade (o que esta fazendo agora), checkpoint (onde retomar), waitingOn (answer|user|external). " +
                 "0096: title/description ajustam o texto da etapa no lugar (so ela; as outras nao mudam) — a sub-tarefa pendente/em espera do item acompanha. " +
                 "0113: executor/kind/dependsOn corrigem a forma de uma etapa ainda nao terminada.")]
    public Task<string> Step(
        string card,
        [Description("Chave da etapa")] string key,
        string? status = null,
        string? reason = null,
        string? activity = null,
        string? checkpoint = null,
        string? waitingOn = null,
        string? phase = null,
        [Description("Titulo novo da etapa (opcional)")] string? title = null,
        [Description("Descricao/instrucao nova da etapa (opcional)")] string? description = null,
        [Description("Resultado da etapa em markdown rico (card 78505) — vai para a sub-tarefa espelho; so 'result' completa o de uma etapa ja concluida")] string? result = null,
        [Description("0113: quem faz a etapa ainda nao terminada (claude|user) — ex.: etapa de chamado e da pessoa")] string? executor = null,
        [Description("0113: tipo da etapa ainda nao terminada (task|code|pr|ticket|question|validation)")] string? kind = null,
        [Description("0113: chaves das etapas que precisam terminar antes desta (lista completa; [] = nenhuma)")] List<string>? dependsOn = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        var planId = await StepPlanIdAsync(card, phase, key, ct);
        if (executor is not null || kind is not null || dependsOn is not null)
            await plans.ReshapeStepAsync(planId, key, executor, kind, dependsOn, await ActorAsync(ct), ct);
        // 0096: o especialista ajusta etapa que existe — chave errada criaria uma etapa nova sem querer.
        if (specialist.IsSpecialist && (await plans.GetAsync(planId, ct)).Steps.All(s => s.Key != key.Trim().ToLowerInvariant()))
            throw new McpException($"Etapa '{key}' nao existe no plano — confira as chaves com prmake_plan (etapa nova: prmake_work_item_add_task).");
        var step = await plans.UpdateStepAsync(planId, key, new UpdateExecutionStepRequest
        {
            Status = status, Reason = reason, Activity = activity, Checkpoint = checkpoint, WaitingOn = waitingOn,
            Title = title, Description = description, Result = result
        }, await ActorAsync(ct), ct);
        return Serialize(new { step.Key, step.Status, step.WaitingOn, reason = step.StatusReason });
    });

    [McpServerTool(Name = "prmake_log")]
    [Description("Registra andamento no plano (aparece ao vivo na tela). kind: info|progress|finding|decision|warning|error|divergence (0080: a base real difere da analise — vira alerta e trava a etapa de PR ate a pessoa confirmar).")]
    public Task<string> Log(string card, string message, string? kind = null, string? stepKey = null, string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        var count = await plans.AppendLogsAsync(await PlanIdAsync(card, phase, ct), new AppendExecutionLogsRequest
        {
            Logs = [new ExecutionLogItem { Message = message, Kind = kind, StepKey = stepKey }]
        }, ct, await ActorAsync(ct));
        return count > 0 ? "ok" : "ignorado (duplicado)";
    });

    [McpServerTool(Name = "prmake_control")]
    [Description("Checagem entre etapas: action continue|wait (pausado pela tela)|stop (cancelado/concluido), etapas prontas, aguardando, perguntas abertas e se os comentarios do usuario mudaram.")]
    public Task<string> Control(string card, string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        var c = await plans.ControlAsync(await PlanIdAsync(card, phase, ct), ct);
        return Serialize(new
        {
            c.Action, c.Status, c.StatusReason, c.StatusChangedBy, c.ReadySteps, c.WaitingSteps, c.CancelledSteps,
            c.OpenQuestions, c.UserPending, c.LastUserNoteNumber,
            // 0050: etapa de chamado com o usuário sem script/texto do chamado — anexe com prmake_file antes de seguir
            ticketStepsMissingFiles = c.TicketStepsMissingFiles.Count > 0 ? c.TicketStepsMissingFiles : null
        });
    });

    [McpServerTool(Name = "prmake_plan_status")]
    [Description("Muda o status do plano: running (retomar/continuar), paused (pausar), completed (com resumo), failed (com motivo), " +
                 "cancelled (com motivo). status e obrigatorio — para so ver o status, use prmake_plan.")]
    public Task<string> PlanStatus(string card,
        [Description("running | paused | completed | failed | cancelled")] string? status = null,
        string? reason = null, string? summary = null, string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        // Card 78505: sem status o binding do MCP respondia "arguments dictionary is missing a value" — diga o que mandar.
        if (string.IsNullOrWhiteSpace(status))
            throw new McpException("Informe status: running (retomar), paused, completed, failed ou cancelled. Para ver o status: prmake_plan.");
        var plan = await plans.ChangeStatusAsync(await PlanIdAsync(card, phase, ct), new ChangeExecutionPlanStatusRequest
        {
            Status = status, Reason = reason, Summary = summary
        }, await ActorAsync(ct), ct);
        return Serialize(new { plan.Status, plan.StatusReason });
    });

    [McpServerTool(Name = "prmake_ask")]
    [Description("Pergunta ao usuario pela tela do card (a etapa fica aguardando a resposta). Cada opcao: { label (a propria opcao), description?, recommended? }. " +
                 "Nova rodada (comentario/anexo novo): a pergunta revisada leva replaces: [numeros das antigas] — as abertas sao canceladas; " +
                 "nunca escreva 'substitui a pergunta N' no texto sem o replaces. A resposta lista as perguntas anteriores ainda abertas.")]
    public Task<string> Ask(
        string card,
        [Description("Perguntas: [{ stepKey?, text, options?: [{ label, description?, recommended? }], allowFreeText?, replaces?: [numeros] }]")] List<ExecutionQuestionItem> questions,
        string? phase = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        var planId = await PlanIdAsync(card, phase, ct);
        var created = await plans.AskAsync(planId, new AskExecutionQuestionsRequest { Questions = questions }, await ActorAsync(ct), ct);
        var newIds = created.Select(q => q.Id).ToHashSet();
        var plan = await plans.GetAsync(planId, ct);
        var stillOpen = plan.Questions.Where(q => q.Status == ExecutionQuestionStatus.Open && !newIds.Contains(q.Id)).OrderBy(q => q.Order)
            .Select(q => new { q.Order, q.Text }).ToList();
        return Serialize(new
        {
            created = created.Select(q => new { q.Id, q.Order, q.Status }),
            replaced = plan.Questions.Where(q => q.ReplacedBy is not null && created.Any(c => c.Order == q.ReplacedBy)).OrderBy(q => q.Order)
                .Select(q => new { q.Order, q.Status, q.ReplacedBy }),
            stillOpen,
            hint = stillOpen.Count == 0 ? null
                : "Perguntas anteriores ainda abertas: as que perderam o sentido com esta rodada -> prmake_cancel_questions(card, numbers, reason)."
        });
    });

    [McpServerTool(Name = "prmake_cancel_questions")]
    [Description("Cancela perguntas abertas que perderam o sentido (nova rodada da analise, o usuario ja respondeu em comentario, a duvida sumiu). " +
                 "Informe os numeros e o motivo (aparece na tela e na Timeline). Pergunta que so mudou de texto: crie a nova com replaces no prmake_ask.")]
    public Task<string> CancelQuestions(string card, [Description("Numeros das perguntas (1, 2...)")] List<int> numbers,
        [Description("Motivo curto, ex.: 'Ja nao se aplica: o print mostrou que o erro e de permissao'")] string reason,
        string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new McpException("Informe o motivo do cancelamento.");
        var result = await plans.CancelQuestionsAsync(await PlanIdAsync(card, phase, ct),
            new CancelExecutionQuestionsRequest { Numbers = numbers, Reason = reason }, await ActorAsync(ct), ct);
        return Serialize(result.Select(q => new { q.Order, q.Status, q.CancelReason }));
    });

    [McpServerTool(Name = "prmake_answers", ReadOnly = true)]
    [Description("Perguntas do plano com as respostas (de quem, por onde). replacedBy = a resposta foi superada pela da pergunta indicada.")]
    public Task<string> Answers(string card, string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        var plan = await plans.GetAsync(await PlanIdAsync(card, phase, ct), ct);
        return Serialize(plan.Questions.OrderBy(q => q.Order).Select(q => new
        {
            q.Order, q.StepKey, q.Text, q.Status, q.Answer, q.AnsweredBy, q.AnsweredVia, q.CancelReason,
            // Respondida e depois substituida: a resposta nao vale mais — vale a da pergunta nova.
            q.ReplacedBy
        }));
    });

    [McpServerTool(Name = "prmake_notes")]
    [Description("Comentarios do usuario (e do Claude) no plano do card, com os anexos numerados (#n). Ler marca como lidos ate o ultimo.")]
    public Task<string> Notes(string card, [Description("So o comentario de numero n (opcional)")] int? number = null, CancellationToken ct = default) => Safe(async () =>
    {
        var notes = await plans.GetNotesByCardAsync(card.Trim(), ct, fromExecutor: true);
        return Serialize(notes.Where(n => number is null || n.Number == number).Select(n => new
        {
            n.Number, n.PlanPhase, n.StepKey, n.AuthorName, n.FromExecutor, n.CreatedAt, n.Text,
            attachments = n.Attachments.Select(a => new { a.Number, a.Name, a.ContentType, a.Size })
        }));
    });

    [McpServerTool(Name = "prmake_attachment", ReadOnly = true)]
    [Description("Abre um anexo do card ou um arquivo dos planos: imagem volta como imagem; texto volta como texto. Referencia: '#12', '12', 'imagem 2' (a 2a imagem anexada pelo usuario), ou o nome do arquivo (ex.: mock-depois.png).")]
    public Task<CallToolResult> Attachment(string card, [Description("'#12', 'imagem 2', 'print.png'...")] string reference, CancellationToken ct = default) => Safe(async () =>
    {
        var attachments = (await plans.GetNotesByCardAsync(card.Trim(), ct)).SelectMany(n => n.Attachments).OrderBy(a => a.Number).ToList();
        // 0075: número/nome também acham os arquivos do plano (mock-depois.png, analise-inicial.md); "imagem n" segue
        // contando só as imagens que o usuário anexou.
        var all = (await plans.GetCardArtifactsAsync(card.Trim(), ct)).Where(a => a.NoteId is null).Concat(attachments).OrderBy(a => a.Number).ToList();
        var found = OrdinalRef().IsMatch(reference.Trim()) ? Resolve(attachments, reference) : Resolve(all, reference);
        if (found is null)
            return Error($"Anexo '{reference}' nao encontrado. Anexos do card: " +
                         (all.Count == 0 ? "nenhum" : string.Join(", ", all.Select(a => $"#{a.Number} {a.Name}"))));
        // 0128: evidência só no DevOps (grande demais) — devolve a leitura dela; sem leitura, manda ao leitor de evidências.
        if (found.RemoteSize is { } remoteSize)
        {
            var evidence = (await plans.ListEvidenceAsync(card.Trim(), ct)).Items.FirstOrDefault(i => i.ArtifactId == found.Id);
            if (evidence?.ReadingArtifactId is not { } readingId || evidence.PlanId is null)
                return Error($"#{found.Number} {found.Name} ({EvidenceSize(remoteSize)}) fica so no DevOps e ainda nao tem leitura: levante o " +
                             "subagente leitor-de-evidencias para ela (ele baixa o original e grava a leitura com prmake_evidence_reading).");
            var reading = (await plans.GetCardArtifactsAsync(card.Trim(), ct)).First(a => a.Id == readingId);
            var readingFile = await plans.GetArtifactFileAsync(reading.PlanId, reading.Id, ct);
            return new CallToolResult
            {
                Content = [new TextContentBlock { Text = $"#{found.Number} {found.Name} ({EvidenceSize(remoteSize)}, so no DevOps) — leitura #{reading.Number}:" },
                    new TextContentBlock { Text = Encoding.UTF8.GetString(readingFile.Data) }]
            };
        }
        var file = await plans.GetArtifactFileAsync(found.PlanId, found.Id, ct, markRead: true);
        var header = new TextContentBlock { Text = $"#{found.Number} {found.Name} ({found.ContentType}, {found.Size} bytes)" };
        if (found.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && !found.ContentType.Contains("svg"))
            return new CallToolResult { Content = [header, ImageContentBlock.FromBytes(file.Data, found.ContentType)] };
        switch (AttachmentText.Classify(found.ContentType, found.Name, file.Data))
        {
            case AttachmentText.Kind.Office when AttachmentText.Office(file.Data, found.Name) is { Length: > 0 } office:
                return new CallToolResult { Content = [header, new TextContentBlock { Text = office.Length > 60_000 ? office[..60_000] + "\n... (cortado)" : office }] };
            case AttachmentText.Kind.Text:
                var text = Encoding.UTF8.GetString(file.Data);
                if (text.Length > 60_000) text = text[..60_000] + "\n... (cortado)";
                return new CallToolResult { Content = [header, new TextContentBlock { Text = text }] };
            default:
                return new CallToolResult
                {
                    Content = [header, new TextContentBlock { Text = $"PDF/video/audio/compactado/binario — nao se le como texto: levante o subagente " +
                        $"leitor-de-evidencias para #{found.Number} (ele baixa e le o arquivo inteiro); nunca diga que nao da para ler sem ele." }]
                };
        }
    });

    [McpServerTool(Name = "prmake_timeline")]
    [Description("Escreve na Timeline do card (markdown). O PRMake ja escreve sozinho os marcos do plano — nao duplique. " +
                 "Especialista do caso: so quando a pessoa pede; o PRMake grava com o nome de quem pediu e a marca 'via Especialista do caso'.")]
    public Task<string> Timeline(string card, string markdown,
        [Description("0091: sub-tarefa (#n) que publicou — vira entrega dela (padrao: a sub-tarefa em andamento no card)")] long? taskNumber = null,
        CancellationToken ct = default) => Safe(() =>
        specialist.RunAsync(card.Trim(), "Publicar na Timeline", Trim(markdown, 600), async () =>
        {
            var actor = await ActorAsync(ct);
            await timeline.WriteAsync(card.Trim(), specialist.Mark(markdown), actor.UserId, actor.Name, ct);
            if (Hooks is { } hooks)
                await hooks.TimelineAsync(card.Trim(), markdown, taskNumber, specialist.Via is null, actor, ct);
            return ("ok", "publicado na Timeline do card");
        }, ct));

    /// <summary>0091: ganchos das entregas (resolvidos pelo pedido — o construtor fica como está).</summary>
    private WorkDeliverableHooks? Hooks => http.HttpContext?.RequestServices.GetService<WorkDeliverableHooks>();

    [McpServerTool(Name = "prmake_devops", Destructive = true)]
    [Description("Move/atualiza o card no Azure DevOps pelas regras configuradas no PRMake e registra na Timeline. action: dev-test-in-qa | ready-for-qa | test-in-production | zero-remaining | initial-estimate | classify | set-state (0085: 'state' = estado valido do tipo do card; desfazer de item volta o estado anterior) | log-hours (r5: 'hours' trabalhadas — soma no Completed Work e tira do Remaining). ready-for-qa so com a etapa validar-qa concluida pelo usuario ou com 'authorization' (quem autorizou e quando, explicitamente). test-in-production (card 79912): card com codigo (etapa de codigo concluida ou PR mesclado) nunca vai para Test in Production — passa pelo QA (Dev Test in QA -> validar-qa -> ready-for-qa), mesmo sem branch de QA (revamp-backend); so com 'authorization' explicita da pessoa. User Story (fechamento do RCA, ferramenta fechamento-rca-us): classify (sem bugType), zero-remaining e ready-for-qa (estado de pronto da US) valem; dev-test-in-qa/test-in-production/initial-estimate sao so do Bug. classify: 'preset' (chave de prmake_devops_config) ou os tres valores e, nos Bugs, 'bugType' (um valor de bugTypes do prmake_devops_config, pela area/funcionalidade afetada; pode ir sozinho). Especialista do caso: so com pedido explicito da pessoa (usa a integracao de quem pediu).")]
    public Task<string> DevOps(string card, string action,
        [Description("Autorizacao explicita do usuario para ready-for-qa (ou test-in-production num card com codigo)")] string? authorization = null,
        [Description("classify: chave da classificacao pronta")] string? preset = null,
        [Description("classify: Resolution Type")] string? resolutionType = null,
        [Description("classify: General Classification")] string? generalClassification = null,
        [Description("classify: Classification")] string? classification = null,
        [Description("classify: Bug Type (um valor de bugTypes do prmake_devops_config)")] string? bugType = null,
        [Description("set-state: estado de destino (valido para o tipo do card)")] string? state = null,
        [Description("set-state: comentario na Discussion (opcional)")] string? reason = null,
        [Description("log-hours: horas trabalhadas (ex.: 1.5)")] decimal? hours = null,
        [Description("0091: sub-tarefa (#n) que fez a acao — vira entrega dela (padrao: a de DevOps em andamento no card)")] long? taskNumber = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        var id = card.Trim();
        DevOpsActionRunner.EnsureCard(id); // 0099: épico (E…) não é card do DevOps
        if (specialist.Via is { } via && !string.IsNullOrWhiteSpace(reason))
            reason = $"{reason.Trim()} ({via})";
        Func<IDevOpsActionsService, Task<DevOpsActionResponse>> run = action.Trim().ToLowerInvariant() switch
        {
            "log-hours" => a => a.LogHoursAsync(id, hours is > 0 ? hours.Value : throw new McpException("log-hours: informe 'hours' (> 0)."), ct),
            "dev-test-in-qa" => a => a.MoveToDevTestInQaAsync(id, ct),
            "test-in-production" => a => a.MoveToTestInProductionAsync(id, ct),
            "zero-remaining" => a => a.ZeroRemainingAsync(id, ct),
            "initial-estimate" => a => a.SetInitialEstimateAsync(id, ct),
            "ready-for-qa" => a => a.MoveToReadyForQaAsync(id, ct),
            "classify" => a => a.ClassifyAsync(id, new ClassifyCardRequest
            {
                Preset = preset, ResolutionType = resolutionType, GeneralClassification = generalClassification, Classification = classification,
                BugType = bugType
            }, ct),
            "set-state" => a => a.SetStateAsync(id, state ?? throw new McpException("set-state: informe 'state'."), reason, ct),
            _ => throw new McpException($"Acao desconhecida: {action}")
        };
        if (action.Trim().Equals("ready-for-qa", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(authorization) && !await QaValidatedAsync(id, ct))
            throw new McpException("Ready for QA so com a etapa validar-qa concluida pelo usuario no plano ou com a autorizacao explicita dele (informe em 'authorization').");
        // Card 79912: card com código passa pelo QA — Test in Production só com a autorização explícita da pessoa.
        if (action.Trim().Equals("test-in-production", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(authorization) && await CodeCardQa.HasCodeAsync(plans, id, ct))
            throw new McpException(CodeCardQa.TestInProductionRefused);
        var label = action.Trim().ToLowerInvariant() switch
        {
            "log-hours" => $"Lançar {hours}h no card",
            "set-state" => $"Mover o card para {state}",
            var other => $"Ação do card no DevOps: {other}"
        };
        return await specialist.RunAsync(id, label, null, async () =>
        {
            var result = await devops.RunAsync(id, run, http.HttpContext?.User ?? new ClaimsPrincipal(), ct, specialist.Via);
            if (Hooks is { } hooks)
                await hooks.DevOpsAsync(id, action, result.Message, hours, state, taskNumber, specialist.Via is null, await ActorAsync(ct), ct);
            return (Serialize(result), result.Message);
        }, ct);
    });

    [McpServerTool(Name = "prmake_devops_spec", Destructive = true)]
    [Description("Card 78525: especificacao da User Story (refinamento) nos campos do card no DevOps. Sem document/fields = so le (secoes configuradas, campo de cada uma e o texto atual). " +
                 "document = o texto inteiro em markdown com UMA LINHA DE TITULO POR SECAO, exatamente os nomes das secoes (ex.: '1. High Level Business Specification (PM)', " +
                 "'2. Detailed Business Specification (PO)', '3. Specification Main Highlights', '4. Technical Specification (Tech Lead / Architect)', '5. Main Validation Scenarios (QA)') " +
                 "e o texto embaixo; fields = {secao ou campo: texto} (campo que nao e secao, ex.: picklist Custom.AgreedLevelofTechnicalSpecification, vai como veio). " +
                 "Markdown vira HTML; secao vazia nao apaga o campo; [ ] / [x] viram ☐ / ☑. Imagens: ![legenda](anexo:<nome do arquivo>) — o PRMake acha o arquivo pelo nome nos arquivos do card " +
                 "(e dos cards em filesFrom, ex.: o card onde a analise gravou os prints), sobe como anexo do DevOps e aponta para ele; imagem nao achada recusa a gravacao. " +
                 "Registra na Timeline. Especialista do caso: so com pedido explicito da pessoa.")]
    public Task<string> DevOpsSpec(string card,
        [Description("Documento inteiro (markdown) com uma linha de titulo por secao")] string? document = null,
        [Description("{secao ou campo: texto} (objeto JSON ou o JSON em texto)")] JsonElement? fields = null,
        [Description("0091: sub-tarefa (#n) que fez a acao — vira entrega dela")] long? taskNumber = null,
        [Description("Cards onde estao os arquivos citados como anexo:<nome> (alem do proprio card), ex.: [\"78505\"]")] string[]? filesFrom = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        var id = card.Trim();
        var map = ParseStringMap(fields);
        if (string.IsNullOrWhiteSpace(document) && map.Count == 0)
            return Serialize(await devops.SpecAsync(id, ct));
        var request = new WriteSpecRequest { Document = document, Fields = map.Count == 0 ? null : map, FilesFrom = filesFrom?.ToList() };
        return await specialist.RunAsync(id, "Gravar a especificação da US no card", null, async () =>
        {
            var result = await devops.RunAsync(id, a => a.WriteSpecAsync(id, request, ct), http.HttpContext?.User ?? new ClaimsPrincipal(), ct, specialist.Via);
            if (Hooks is { } hooks)
                await hooks.DevOpsAsync(id, "spec", result.Message, null, null, taskNumber, specialist.Via is null, await ActorAsync(ct), ct);
            return (Serialize(result), result.Message);
        }, ct);
    });

    private static Dictionary<string, string> ParseStringMap(JsonElement? value)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (value is not { } v) return result;
        var element = v;
        if (v.ValueKind == JsonValueKind.String)
        {
            var text = v.GetString();
            if (string.IsNullOrWhiteSpace(text)) return result;
            try { element = JsonDocument.Parse(text).RootElement.Clone(); }
            catch (JsonException) { throw new McpException("fields: envie um objeto {secao: texto}."); }
        }
        if (element.ValueKind != JsonValueKind.Object) return result;
        foreach (var p in element.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.String)
                result[p.Name] = p.Value.GetString()!;
        return result;
    }

    [McpServerTool(Name = "prmake_devops_config", ReadOnly = true)]
    [Description("Regras das acoes do DevOps configuradas no PRMake (estados/colunas de cada acao, area exigida, comentarios), as classificacoes prontas (presets) e os valores do Bug Type (bugTypes, picklist do DevOps).")]
    public Task<string> DevOpsConfig(CancellationToken ct = default) => Safe(async () =>
    {
        var (bugTypes, bugTypesError) = await devops.BugTypesAsync(ct);
        return Serialize(new { actions = await devops.ConfigAsync(ct), classifications = await devops.ClassificationsAsync(ct), bugTypes, bugTypesError });
    });

    [McpServerTool(Name = "prmake_config", ReadOnly = true)]
    [Description("Configuracao das skills no PRMake (Skills Configurations: fluxo de branches, padroes de nome/commit/titulo, repositorio padrao...), quais prompts existem e os nomes dos campos do DevOps. Nunca escreva essas regras de memoria.")]
    public Task<string> Config(CancellationToken ct = default) => Safe(async () =>
    {
        var c = await skillsConfig.BuildAsync(ct);
        return Serialize(new
        {
            c.Available, c.Settings,
            prompts = new { bug = c.Prompts.Bug is not null, userStory = c.Prompts.UserStory is not null, summary = c.Prompts.Summary is not null },
            c.Fields
        });
    });

    [McpServerTool(Name = "prmake_card", ReadOnly = true)]
    [Description("Card do Azure DevOps compacto: titulo, tipo, estado, area, responsavel, prioridade, tags, descricao e repro steps (texto), ultimos comentarios e alertas de fechamento.")]
    public Task<string> Card(string card, [Description("Quantos comentarios (do mais recente), padrao 10")] int comments = 10,
        CancellationToken ct = default) => Safe(async () =>
    {
        if (solvace.executionplans.domain.Entities.PrmakeKey.Is(card))
            throw new McpException("PRMAKE é a conversa da Governança, não um card do DevOps.");
        if (solvace.executionplans.domain.Entities.EpicKey.IsEpic(card))
            throw new McpException($"{card.Trim()} é um épico da Mesa de gestão, não um card do DevOps — detalhe com prmake_epic; cards do épico com prmake_devops_card_get(id).");
        AzureCardFullResponse? full;
        try
        {
            full = await azure.GetCardFullAsync(card.Trim(), ct);
        }
        catch (Exception e) when (e is not (OperationCanceledException or McpException or InvalidOperationException
                                            or solvace.prform.application.UserIntegrations.PersonalIntegrationRequiredException))
        {
            // O DevOps respondeu erro (card inexistente, PAT sem acesso): a mensagem dele vai para o Claude.
            throw new McpException($"Azure DevOps: {e.Message}", e);
        }
        if (full is null) throw new McpException($"Card {card} nao encontrado no Azure DevOps.");
        if (!string.IsNullOrEmpty(full.Error)) throw new McpException(full.Error);
        string? F(string key, int max = 4000)
        {
            if (!full.Fields.TryGetValue(key, out var v)) return null;
            var text = v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Object when v.TryGetProperty("displayName", out var dn) => dn.GetString(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => v.ToString()
            };
            text = StripHtml(text);
            return string.IsNullOrWhiteSpace(text) ? null : text.Length <= max ? text : text[..max] + " (...)";
        }
        return Serialize(new
        {
            id = full.Id, full.Url,
            title = F("System.Title"), type = F("System.WorkItemType"), state = F("System.State"), area = F("System.AreaPath"),
            assignedTo = F("System.AssignedTo"), priority = F("Microsoft.VSTS.Common.Priority"), severity = F("Microsoft.VSTS.Common.Severity"),
            tags = F("System.Tags"), created = F("System.CreatedDate"), changed = F("System.ChangedDate"),
            description = F("System.Description"), reproSteps = F("Microsoft.VSTS.TCM.ReproSteps"),
            // Card 78525: User Story — a especificação (seções configuradas) já preenchida no card.
            spec = string.Equals(F("System.WorkItemType"), "User Story", StringComparison.OrdinalIgnoreCase)
                ? (await azure.GetUserStorySpecFieldsAsync(ct)).Where(m => m.Field != "System.Description")
                    .Select(m => new { section = m.Section, field = m.Field, text = F(m.Field) }).Where(s => s.text is not null).ToList()
                : null,
            comments = full.Comments.OrderByDescending(x => x.CreatedDate).Take(Math.Clamp(comments, 0, 50))
                .Select(x => new { by = x.CreatedByName, at = x.CreatedDate, text = Trim(StripHtml(x.Text), 1500) }),
            alerts = full.Alerts
        });
    });

    [McpServerTool(Name = "prmake_queue", ReadOnly = true)]
    [Description("Pedido do executor no card (na fila, rodando, falhou), o que o Claude esta fazendo agora (activity) e os ultimos pedidos.")]
    public Task<string> Queue(string card, CancellationToken ct = default) => Safe(async () =>
    {
        var state = await queue.GetCardAsync(card.Trim(), null, ct);
        return Serialize(new
        {
            active = state.Active is { } a
                ? new
                {
                    a.Id, a.Kind, a.Status, a.WorkerName, a.Attempts, a.MaxAttempts, a.WaitCode, a.WaitReason, a.LastError, a.CreatedAt, a.StartedAt,
                    // 0050: o que o Claude está fazendo agora (rótulo do executor) e as últimas atividades
                    activity = a.CurrentActivity,
                    recentActivities = a.RecentActivities
                }
                : null,
            recent = state.Recent.Select(r => new { r.Id, r.Kind, r.Status, r.FinishedReason, r.LastError, r.CostUsd })
        });
    });

    // ── 0041: o ciclo inteiro do plano ──────────────────────────────────────────────────────────

    [McpServerTool(Name = "prmake_advance")]
    [Description("Conclui uma etapa e inicia a proxima numa chamada (equivale a prmake-plan.sh advance). 'to' vazio = so conclui. 'message' vira registro da etapa concluida (kind: progress|finding|decision|warning). " +
                 "'result' = o RESULTADO da etapa em markdown rico, que aparece na hora na sub-tarefa do item (consulta: a SQL + tabela com as linhas; Base Solvace: tabela dos itens consultados/encontrados; codigo: [caminho:linhas](ref:<id>) fotografados + o que confirmam; causa raiz: a analise detalhada) — sem ele vale o 'message'.")]
    public Task<string> Advance(string card, [Description("Etapa que terminou")] string from, [Description("Proxima etapa (opcional)")] string? to = null,
        string? message = null, string? kind = null, string? phase = null,
        [Description("Resultado da etapa (markdown rico) — vai para a sub-tarefa espelho assim que a etapa conclui")] string? result = null,
        [Description("Mais etapas que terminaram em seguida, na ordem, nesta MESMA chamada (economiza uma resposta inteira por etapa): " +
                     "[{ from, to?, message?, kind?, result? }] — cada uma como um advance; para no primeiro erro.")] List<AdvanceStepItem>? then = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        var lines = new List<string> { await AdvanceOneAsync(card, from, to, message, kind, phase, result, ct) };
        foreach (var next in then ?? [])
        {
            if (string.IsNullOrWhiteSpace(next.From))
                throw new McpException($"then: informe 'from' de cada etapa. Feito ate aqui:\n{string.Join("\n", lines)}");
            try
            {
                lines.Add(await AdvanceOneAsync(card, next.From, next.To, next.Message, next.Kind, phase, next.Result, ct));
            }
            catch (McpException e)
            {
                throw new McpException($"{string.Join("\n", lines)}\nPAROU em {next.From}: {e.Message}");
            }
        }
        return string.Join("\n", lines);
    });

    /// <summary>Um passo do <c>prmake_advance</c> (a chamada pode encadear vários com <c>then</c>).</summary>
    private async Task<string> AdvanceOneAsync(string card, string from, string? to, string? message, string? kind, string? phase, string? result,
        CancellationToken ct)
    {
        var planId = await StepPlanIdAsync(card, phase, from, ct);
        var actor = await ActorAsync(ct);
        // 0052: módulo com engenharia reversa completa — a investigação só conclui consultando a base ou citando item/lacuna.
        if (await reverse.CheckGateAsync(card, from, string.Join("\n", new[] { message, result }.Where(t => !string.IsNullOrWhiteSpace(t))), ct) is { } gate)
            throw new McpException(gate);
        // 0075: análise/soluções só concluem com toda citação de código fotografada.
        if (await citations.CheckAsync(planId, from, ct) is { } missing)
            throw new McpException(missing);
        // 0076: evidências do card importadas e abertas.
        if (await evidenceGate.CheckAsync(planId, from, ct) is { } unread)
            throw new McpException(unread);
        if (!string.IsNullOrWhiteSpace(message))
            await plans.AppendLogsAsync(planId, new AppendExecutionLogsRequest
            {
                Logs = [new ExecutionLogItem { StepKey = from, Kind = string.IsNullOrWhiteSpace(kind) ? ExecutionLogKind.Progress : kind, Message = message }]
            }, ct, actor);
        await plans.UpdateStepAsync(planId, from, new UpdateExecutionStepRequest { Status = ExecutionStatus.Completed, Message = message, Result = result }, actor, ct);
        // 0091: etapa de código da correção sem o diff registrado — aviso (não recusa).
        var warning = http.HttpContext?.RequestServices.GetService<IWorkItemDeliverableApplication>() is { } deliverables
            ? await deliverables.MissingCodeWarningAsync(planId, from, ct)
            : null;
        var note = warning is null ? string.Empty : $"\nAVISO: {warning}";
        if (string.IsNullOrWhiteSpace(to) || to == "-")
            return $"OK {from} -> completed{note}";
        // Card 78505 (#874): quem não é o executor não "começa" a próxima etapa — ela ficava em andamento sem ninguém
        // trabalhando. Fica pronta e o executor do dono foi pedido ao concluir a etapa (UpdateStepAsync).
        if (!actor.IsExecutor)
            return $"OK {from} -> completed · {to} fica pronta para o tratamento (executor pedido){note}";
        // Card 78680: a pessoa pode ter reordenado/pausado etapas — a próxima é a primeira pronta da ordem atual.
        var current = await plans.GetAsync(planId, ct);
        var target = current.Steps.FirstOrDefault(s => s.Key == ExecutionStep.NormalizeKey(to));
        // 0122: etapa de mensagem no Teams é do servidor (enviada quando a anterior terminou) e, card 80291, a espera do merge
        // também (concluída quando os PRs mesclam) — a vez segue para a próxima pronta.
        if (target is not null && WorkTaskKind.IsServerHandled(target.TaskKind))
        {
            // Pronta = pendente, sem pausa, com as dependências e as etapas fixas antes dela terminadas (a espera do merge segura o resto).
            bool Finished(string key) => current.Steps.FirstOrDefault(d => d.Key == key) is not { } d || ExecutionStatus.IsStepFinished(d.Status);
            var after = current.Steps.Where(s => s.Order > target.Order && s.Status == ExecutionStatus.Pending && !s.Held
                                                 && !WorkTaskKind.IsServerHandled(s.TaskKind) && s.DependsOn.All(Finished)
                                                 && current.Steps.Where(p => p.OrderPinned && p.Order < s.Order).All(p => Finished(p.Key)))
                .OrderBy(s => s.Order).FirstOrDefault();
            var what = WorkTaskKind.IsServerRun(target.TaskKind)
                ? "mensagem no Teams (" + (target.Status == ExecutionStatus.Completed ? "enviada pelo PRMake"
                    : target.Status == ExecutionStatus.Failed ? "falhou — a pessoa troca o grupo ou tenta de novo pela tela; nao tente enviar"
                    : $"{target.Status}, o PRMake envia sozinho") + ")"
                : "espera do merge (o PRMake conclui quando os PRs mesclarem; nao a execute nem conclua)";
            if (after is null)
                return $"OK {from} -> completed · {to} e {what} — sem outra etapa pronta: encerre a vez{note}";
            await plans.UpdateStepAsync(planId, after.Key, new UpdateExecutionStepRequest { Status = ExecutionStatus.Running }, actor, ct);
            return $"OK {from} -> completed · {to} e {what} · {after.Key} -> running{note}";
        }
        if (target is { Held: true })
        {
            var next = current.Steps.Where(s => s.Status == ExecutionStatus.Pending && !s.Held).OrderBy(s => s.Order).FirstOrDefault();
            return $"OK {from} -> completed · {to} esta PAUSADA por {target.HeldBy ?? "uma pessoa"} (nao comece)" +
                   (next is null ? " — sem outra etapa pronta: encerre a vez" : $" — siga para '{next.Key}'") + note;
        }
        var earlier = current.Steps.Where(s => s.OrderPinned && s.Status == ExecutionStatus.Pending && !s.Held && target is not null && s.Order < target.Order)
            .OrderBy(s => s.Order).FirstOrDefault();
        await plans.UpdateStepAsync(planId, to, new UpdateExecutionStepRequest { Status = ExecutionStatus.Running }, actor, ct);
        return $"OK {from} -> completed · {to} -> running{note}" +
               (earlier is null ? string.Empty : $"\nATENCAO: a pessoa pos '{earlier.Key}' antes de '{to}' — faca '{earlier.Key}' primeiro (prmake_step running).");
    }

    [McpServerTool(Name = "prmake_block")]
    [Description("Trava a etapa esperando o USUARIO (permissao, VPN, credencial, acesso): o texto diz exatamente o que ele precisa fazer (o que liberar, o comando e a alternativa) — aparece no PRMake e no sino. Nunca deixe a etapa 'running' parada.")]
    public Task<string> Block(string card, string key, [Description("O que o usuario precisa fazer para destravar")] string text, string? phase = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        if (string.IsNullOrWhiteSpace(text)) throw new McpException("Diga o que o usuario precisa fazer para destravar a etapa.");
        var reason = text.Trim().Length > 1000 ? text.Trim()[..1000] : text.Trim();
        var planId = await PlanIdAsync(card, phase, ct);
        await plans.UpdateStepAsync(planId, key, new UpdateExecutionStepRequest
        {
            Status = ExecutionStatus.Waiting, WaitingOn = ExecutionWaitingOn.User, Reason = reason
        }, await ActorAsync(ct), ct);
        await plans.AppendLogsAsync(planId, new AppendExecutionLogsRequest
        {
            Logs = [new ExecutionLogItem { StepKey = key, Kind = ExecutionLogKind.Warning, Message = $"Aguardando voce: {reason}" }]
        }, ct);
        return $"OK {key} -> aguardando o usuario. Diga o mesmo no chat. No executor do PRMake, encerre a vez (ele retoma quando o usuario clicar 'Ja resolvi'); no terminal, deixe o vigia em segundo plano (prmake-plan.sh watch {card}).";
    });

    [McpServerTool(Name = "prmake_unblock")]
    [Description("A etapa travada volta a andar (o usuario resolveu pelo chat).")]
    public Task<string> Unblock(string card, string key, string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        await plans.UpdateStepAsync(await PlanIdAsync(card, phase, ct), key, new UpdateExecutionStepRequest { Status = ExecutionStatus.Running }, await ActorAsync(ct), ct);
        return $"OK {key} -> running";
    });

    [McpServerTool(Name = "prmake_checkpoint")]
    [Description("Guarda onde parou na etapa (para retomar depois sem refazer).")]
    public Task<string> Checkpoint(string card, string key, string text, string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        await plans.UpdateStepAsync(await PlanIdAsync(card, phase, ct), key, new UpdateExecutionStepRequest { Checkpoint = text }, await ActorAsync(ct), ct);
        return $"OK checkpoint {key}";
    });

    [McpServerTool(Name = "prmake_answer")]
    [Description("Grava a resposta que o usuario deu NO CHAT para uma pergunta do plano (numero da pergunta, 1 = primeira, ou o id).")]
    public Task<string> Answer(string card, [Description("Numero (1, 2...) ou id da pergunta")] string question, string text, string? phase = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        if (string.IsNullOrWhiteSpace(text)) throw new McpException("Resposta vazia.");
        var planId = await PlanIdAsync(card, phase, ct);
        Guid questionId;
        if (int.TryParse(question.Trim().TrimStart('#'), out var n))
        {
            var plan = await plans.GetAsync(planId, ct);
            var ordered = plan.Questions.OrderBy(q => q.Order).ToList();
            if (n < 1 || n > ordered.Count) throw new McpException($"Pergunta {n} nao existe (o plano tem {ordered.Count}).");
            questionId = ordered[n - 1].Id;
        }
        else if (!Guid.TryParse(question, out questionId))
            throw new McpException("Informe o numero ou o id da pergunta.");
        await plans.AnswerAsync(planId, questionId, text.Trim(), await ActorAsync(ct), ct);
        return "OK resposta gravada (via claude)";
    });

    [McpServerTool(Name = "prmake_file")]
    [Description("Grava um arquivo de texto nos arquivos do plano (script .sql com rollback, analise .md, texto do chamado, dados .csv/.json) " +
                 "direto pelo PRMake, sem depender da pasta local do card. Mesmo nome + tipo substitui a versao anterior. " +
                 "Use para todo script/analise/chamado que o usuario precisa ver no plano. " +
                 "Analise (phase analysis): so consultas somente leitura (00_<card>_consulta-<assunto>.sql), analise .md e dados. " +
                 "Correcao/implementacao (phase correction — na User Story e o plano de implementacao): script que altera dados (com rollback), " +
                 "validacao e o chamado completo (chamado-<card>-<nome>.md, kind ticket), com key = a etapa do chamado — todo script vai com chamado.")]
    public Task<string> SaveFile(string card,
        [Description("Nome do arquivo com extensao, ex.: 01_mover_usuario.sql, analise-inicial.md, chamado.md")] string name,
        [Description("Conteudo completo do arquivo (texto UTF-8)")] string content,
        [Description("script | analysis | data | image | attachment | ticket (padrao: pela extensao; chamado*.md = ticket)")] string? kind = null,
        [Description("Chave da etapa a que o arquivo pertence (opcional)")] string? key = null,
        [Description("Descricao curta (opcional)")] string? description = null,
        [Description("analysis | correction (padrao: o plano aberto mais recente)")] string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        if (string.IsNullOrWhiteSpace(name)) throw new McpException("Informe o nome do arquivo (com extensao).");
        if (string.IsNullOrEmpty(content)) throw new McpException("Conteudo vazio.");
        var fileName = Path.GetFileName(name.Trim().Replace('\\', '/'));
        var upload = new ExecutionArtifactUpload(fileName, kind, string.IsNullOrWhiteSpace(key) ? null : key.Trim(), description,
            solvace.prform.Controllers.ExecutionPlanController.ResolveContentType(fileName, "text/plain; charset=utf-8"),
            Encoding.UTF8.GetBytes(content));
        var artifact = await plans.UploadArtifactAsync(await PlanIdAsync(card, phase, ct), upload, await ActorAsync(ct), ct);
        return Serialize(new { artifact.Id, artifact.Number, artifact.Name, artifact.Kind, artifact.Size, artifact.StepKey });
    });

    [McpServerTool(Name = "prmake_code_ref")]
    [Description("0075: fotografia de um trecho de codigo citado na analise/correcao (o popover do link ref:<id> e das citacoes caminho:linha). " +
                 "A fotografia (codigo real) se grava pelo script: prmake-plan.sh coderef (le o arquivo local, nao cole codigo aqui). " +
                 "Aqui: ajuste why/notas/proposta/change de uma ref existente (do plano ou de outro plano do card), ou crie uma 'create' (arquivo novo) " +
                 "informando path + linhas + proposal. Notas: [{side: old|new, from, to, text}] — por que este codigo, por que faz sentido. " +
                 "Card sem plano (itens de trabalho avulsos): funciona igual — a fotografia fica no card.")]
    public Task<string> CodeRef(string card,
        [Description("Id da ref (slug: sa3-init); o texto cita [texto](ref:sa3-init)")] string reference,
        [Description("change | create | remove | suspect | read")] string? change = null,
        string? title = null,
        [Description("Por que o trecho importa / muda (1-3 frases)")] string? why = null,
        [Description("Mudanca proposta em diff unificado")] string? proposal = null,
        [Description("Notas por faixa de linhas: [{ side: old|new, from, to, text }]")] List<ExecutionCodeAnnotation>? annotations = null,
        [Description("So para criar 'create' sem fotografia: caminho do arquivo novo no repositorio")] string? path = null,
        string? repository = null, int? startLine = null, int? endLine = null,
        string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        // Sem 'phase': pelo card — o plano aberto mais recente (senao o mais recente), como o PlanIdAsync; card sem plano
        // (itens de trabalho avulsos) = fotografia do card. Com 'phase': o plano daquela fase.
        Guid? planId = string.IsNullOrWhiteSpace(phase) ? null : await PlanIdAsync(card, phase, ct);
        var actor = await ActorAsync(ct);
        ExecutionCodeRefResponse saved;
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!string.Equals(change?.Trim(), ExecutionCodeChange.Create, StringComparison.OrdinalIgnoreCase))
                throw new McpException("Fotografia de codigo existente so pelo script (prmake-plan.sh coderef); aqui, path so para change=create.");
            var capture = new ExecutionCodeCapture(repository, path, null, null, null,
                startLine ?? 1, endLine, null, null, change, title, why, proposal, annotations);
            saved = planId is { } id
                ? await plans.SaveCodeRefAsync(id, reference, capture, actor, ct)
                : await plans.SaveCardCodeRefAsync(card, reference, capture, actor, ct);
        }
        else
        {
            var patch = new ExecutionCodeRefPatch(change, title, why, proposal, annotations);
            saved = planId is { } id
                ? await plans.PatchCodeRefAsync(id, reference, patch, actor, ct)
                : await plans.PatchCardCodeRefAsync(card, reference, patch, actor, ct);
        }
        return Serialize(new { saved.Ref, saved.Path, lines = $"{saved.StartLine}-{saved.EndLine}", saved.Change, saved.HasProposal, notes = saved.Annotations.Count });
    });

    [McpServerTool(Name = "prmake_evidence")]
    [Description("0076: EVIDENCIAS do card no DevOps — importa (idempotente) para os arquivos do plano os anexos do card e as imagens/arquivos " +
                 "colados na descricao, nos campos e na discussion, e lista cada uma com o numero (#n), a origem e se ja foi aberta. " +
                 "Abra TODAS as legiveis com prmake_attachment(card, \"#n\") antes da causa raiz e diga na analise o que cada uma mostrou — " +
                 "montar-analise nao conclui sem isso. Sem acesso ao DevOps: pergunte ao usuario e, com o ok dele, skip=\"motivo\".")]
    public Task<string> Evidence(string card,
        [Description("So com o ok do usuario: motivo para seguir a analise sem as evidencias")] string? skip = null,
        string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        var planId = await PlanIdAsync(card, phase, ct);
        var actor = await ActorAsync(ct);
        var result = string.IsNullOrWhiteSpace(skip)
            ? await plans.ImportEvidenceAsync(planId, actor, ct)
            : await plans.SkipEvidenceAsync(planId, skip, actor, ct);
        var sb = new StringBuilder();
        if (result.Error is not null) sb.AppendLine($"ERRO: {result.Error}");
        if (result.SkipReason is not null) sb.AppendLine($"Seguindo sem as evidencias: {result.SkipReason}");
        sb.AppendLine(result.Items.Count == 0 ? "Nenhuma evidencia no card (sem anexos nem imagens na descricao/discussion)."
            : $"{result.Items.Count} evidencia(s); {result.Unread} legivel(is) ainda nao aberta(s); {result.AwaitingReading} esperando o leitor de evidencias:");
        foreach (var i in result.Items)
            sb.AppendLine(i.Number is { } n
                ? $"#{n} {i.Name} ({EvidenceSize(i.Size)}{(i.Remote ? ", so no DevOps" : "")}) — {i.SourceDetail} · {EvidenceState(i)}"
                : $"(nao importada) {i.Name} — {i.Source}{(i.SourceDetail is null ? "" : $" ({i.SourceDetail})")}: {i.Error}");
        if (result.AwaitingReading > 0)
            sb.AppendLine("0128: as PRECISA DE LEITURA so abrem com o subagente leitor-de-evidencias (um por evidencia, em paralelo): ele baixa o " +
                          "original (evidence/{n}/source), extrai tudo (quadros, texto da tela, audio, arquivos de dentro) e grava a leitura com " +
                          "prmake_evidence_reading. Depois traga na analise o que cada leitura achou.");
        return sb.ToString().TrimEnd();
    });

    private static string EvidenceSize(long? bytes) => bytes switch
    {
        null => "tamanho ?",
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B"
    };

    private static string EvidenceState(CardEvidenceItem i) =>
        i.ReadingNumber is { } r ? $"leitura #{r}"
        : i.NeedsReading ? "PRECISA DE LEITURA (leitor-de-evidencias)"
        : i.ReadAt is not null ? "aberta"
        : "NAO ABERTA";

    [McpServerTool(Name = "prmake_evidence_reading")]
    [Description("0128: grava a LEITURA de uma evidencia do card (#n de prmake_evidence) — o texto completo que o leitor de evidencias " +
                 "extraiu (video quadro a quadro com os tempos, texto da tela, audio, arquivos de dentro do compactado, log/HAR resumido). " +
                 "Vira o arquivo '<evidencia>.leitura.md' do plano, ligado a evidencia, e a evidencia conta como aberta. Reenviar substitui. " +
                 "Quem chama e o leitor-de-evidencias; a analise cita a leitura (#n) na secao Evidencias do card.")]
    public Task<string> EvidenceReading(string card,
        [Description("Numero da evidencia: '#7' ou '7'")] string evidence,
        [Description("Leitura completa em markdown (sem limite pratico; nao resuma para caber)")] string text,
        string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        if (!int.TryParse(evidence.Trim().TrimStart('#'), out var number))
            return $"ERRO: evidencia '{evidence}' invalida — use o #n de prmake_evidence.";
        var planId = await PlanIdAsync(card, phase, ct);
        var saved = await plans.SaveEvidenceReadingAsync(planId, number, text, await ActorAsync(ct), ct);
        return $"Leitura da evidencia #{saved.Number} {saved.Name} gravada como #{saved.ReadingNumber} ({EvidenceSize(saved.ReadingSize)}).";
    });

    [McpServerTool(Name = "prmake_handoff")]
    [Description("0075: contexto da passagem (handoff) ao entrar em ESPERA (chamado aberto, PR aguardando aprovacao/merge, validacao em QA): " +
                 "o que foi feito, o que se espera e de quem, riscos e como retomar — curto (ate ~1.500 caracteres), para outra pessoa assumir. " +
                 "O PRMake junta com os fatos (PRs, aprovacoes, CI, chamado, DevOps) no resumo 'Situacao atual' do card, na discussion do DevOps e no handover. " +
                 "0096: escreva em PRIMEIRA PESSOA, como quem trata o card (o comentario sai no nome dele): 'Abri o chamado...', 'Vou validar em QA...', " +
                 "com a espera como status ('Aguardando o merge do PR #489') — nunca 'voce'/'quem trata o card' nem o PRMake ('no PRMake', 'conclua a etapa'): " +
                 "o comentario parece escrito pela pessoa — texto com o PRMake ou funcoes dele (Ja resolvi, nesta etapa, no plano, Bancada, clique, voce) e recusado. " +
                 "78794: grave tambem nas esperas do seu lado (conferir amanha, validar depois do deploy, esperar outra area) — o motivo da espera da etapa e da tela " +
                 "e nao vai para a discussion: diga o que ja fez, o que esta pendente e de quem, e QUANDO vai conferir ('Depois das 04:30 de Brasilia de 26/11 vou conferir...'); " +
                 "reescreva a cada conferencia para o card ficar atualizado. Texto vazio limpa.")]
    public Task<string> Handoff(string card, [Description("Contexto da passagem (markdown curto)")] string text, string? phase = null, CancellationToken ct = default) => Safe(async () =>
    {
        var situation = await plans.SetHandoffAsync(await PlanIdAsync(card, phase, ct), text, await ActorAsync(ct), ct);
        return Serialize(new { situation.Kind, situation.Title, situation.Since, situation.Next });
    });

    [McpServerTool(Name = "prmake_situation")]
    [Description("0096: 'Situacao atual' do card como o PRMake monta (markdown) e o que esta publicado na discussion do DevOps " +
                 "(publishedMarkdown, quando e por quem; autoPost = publica sozinho a cada mudanca). Leia antes de ajustar o texto.")]
    public Task<string> Situation(string card, CancellationToken ct = default) => Safe(async () =>
    {
        var s = await plans.GetSituationAsync(card.Trim(), false, ct);
        return Serialize(new { s.Kind, s.Title, s.Markdown, s.PublishedMarkdown, s.PublishedAt, s.PublishedBy, s.AutoPost, s.PublishPending });
    });

    [McpServerTool(Name = "prmake_situation_publish")]
    [Description("0096: publica a 'Situacao atual' na discussion do DevOps ATUALIZANDO o mesmo comentario do card (nunca cria outro " +
                 "quando ja existe). Sem markdown = o texto que o PRMake monta; com markdown = o texto ajustado como a pessoa pediu " +
                 "(primeira pessoa, como quem trata o card, sem citar o PRMake). Para mudar so o contexto da espera prefira prmake_handoff (o comentario " +
                 "acompanha sozinho). O texto ajustado vale ate a situacao mudar — ai o PRMake atualiza o comentario de novo.")]
    public Task<string> SituationPublish(string card, [Description("Texto (markdown) ajustado; vazio = o montado pelo PRMake")] string? markdown = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        PublicVoice.Ensure(markdown, "O texto da situação");
        var commentId = await plans.PublishSituationAsync(card.Trim(), null, await ActorAsync(ct), ct, markdown);
        return Serialize(new { commentId, updated = true });
    });

    [McpServerTool(Name = "prmake_link")]
    [Description("Anexa um link a etapa: chamado (kind ticket; blocks=true trava a etapa ate ser resolvido), PR, documento.")]
    public Task<string> Link(string card, string key, string url, string? title = null,
        [Description("ticket | pr | doc | other (padrao: pela URL)")] string? kind = null,
        [Description("O chamado trava a etapa ate ser resolvido")] bool blocks = false, string? phase = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        var link = await plans.AddLinkAsync(await PlanIdAsync(card, phase, ct), key, new AddExecutionLinkRequest
        {
            Url = url, Title = title, Kind = kind, BlocksStep = blocks
        }, await ActorAsync(ct), ct);
        return Serialize(new { link.Id, link.Kind, link.Status, link.BlocksStep });
    });

    [McpServerTool(Name = "prmake_correction")]
    [Description("Cria o plano de correcao (Bug) ou de implementacao (User Story, Kind analisar-us — titulo 'Implementacao <card>: ...'; nunca 'correcao' na US) do card a partir do plano de analise (equivale a prmake-plan.sh correction). Herda a sessao do Claude. O plano nao tem versoes: com um plano de correcao aberto no card, ajusta esse mesmo (etapas pela chave; as feitas ficam). Depois, o 'phase' padrao das ferramentas passa a ser 'correction'; se usar o script, rode antes: prmake-plan.sh use <card> correction.")]
    public Task<string> Correction(string card, string title,
        [Description("Etapas: [{ key, title, description?, executor?, kind?, taskKind?, repository?, dependsOn? }]")] List<ExecutionStepDefinition> steps,
        [Description("0113: chave do fluxo conhecido que a correcao segue (prmake_flows; ex.: bug-script-chamado, us-desenvolvimento)")] string? flow = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        var analysis = (await plans.GetByCardAsync(card.Trim(), ct)).FirstOrDefault(p => p.Phase == ExecutionPhase.Analysis)
                       ?? throw new McpException($"O card {card} nao tem plano de analise.");
        var flowKey = flow is null ? null : await RequireFlowAsync(flow, ct);
        // 0087: etapas ricas — código citado com fotografia (popover) e toda etapa de código dizendo onde muda.
        if (await citations.CheckWorkAsync(card.Trim(), steps.SelectMany(s => new[] { s.Title, s.Description }),
                steps.Select(s => (s.Title, s.Kind, s.Description)), ct) is { } incomplete)
            throw new McpException(incomplete);
        var plan = await plans.CreateAsync(new CreateExecutionPlanRequest
        {
            // 0085: a correção herda a skill da análise (analisar-us numa User Story).
            CardNumber = card.Trim(), Kind = string.IsNullOrWhiteSpace(analysis.Kind) ? "analisar-bug" : analysis.Kind, Title = title, Phase = ExecutionPhase.Correction,
            ParentPlanId = analysis.Id, Steps = steps
        }, await ActorAsync(ct), ct);
        if (flowKey is not null)
        {
            await plans.SetFlowAsync(plan.Id, flowKey, await ActorAsync(ct), ct);
            foreach (var p in new[] { analysis.Id }.Where(_ => analysis.FlowKey is null))
                await plans.SetFlowAsync(p, flowKey, await ActorAsync(ct), ct);
        }
        return Serialize(new
        {
            plan.Id, plan.Phase, plan.Status, flow = flowKey,
            steps = plan.Steps.OrderBy(s => s.Order).Select(s => new { s.Key, s.Status, s.Executor, s.Kind }),
            script = $"prmake-plan.sh use {card.Trim()} correction"
        });
    });

    [McpServerTool(Name = "prmake_plan_flow")]
    [Description("0113: diz qual FLUXO CONHECIDO o plano do card segue (prmake_flows lista; ex.: bug-script-chamado). A Bancada mostra 'onde " +
                 "estou no fluxo' e quem trata/o especialista segue os desvios dele. Grave assim que souber o tipo de solucao (na analise, ao " +
                 "propor; na correcao, o prmake_correction ja aceita flow). Mudou o tipo de solucao? Grave o fluxo novo. flow vazio tira.")]
    public Task<string> PlanFlow(string card, [Description("Chave do fluxo (prmake_flows)")] string? flow, string? phase = null,
        CancellationToken ct = default) => Safe(async () =>
    {
        var key = string.IsNullOrWhiteSpace(flow) ? null : await RequireFlowAsync(flow, ct);
        var planId = await PlanIdAsync(card, phase, ct);
        await plans.SetFlowAsync(planId, key, await ActorAsync(ct), ct);
        return key is null ? "Plano sem fluxo conhecido." : $"Plano segue o fluxo {key}. Leia os desvios com prmake_flows(key: \"{key}\").";
    });

    /// <summary>0113: a chave existe entre os fluxos vigentes (padrao ou da governanca)?</summary>
    private async Task<string> RequireFlowAsync(string flow, CancellationToken ct)
    {
        var flows = http.HttpContext?.RequestServices.GetService<solvace.governance.application.IGovernanceFlowsApplication>()
                    ?? throw new McpException("Fluxos indisponiveis.");
        var state = await flows.GetAsync(flow, ct);
        if (state is null || state.Status != solvace.governance.domain.Entities.SkillOverrideStatus.Active)
            throw new McpException($"Fluxo '{flow}' nao existe (ou esta desligado) — liste com prmake_flows.");
        return state.Flow.Key;
    }

    // ── Internos ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Erro de regra (etapa inexistente, plano cancelado, DevOps recusou...) vai com a mensagem para o Claude.</summary>
    private static async Task<T> Safe<T>(Func<Task<T>> body)
    {
        try
        {
            return await body();
        }
        catch (Exception e) when (e is DomainException or ExecutionPlanNotFoundException or ExecutionForbiddenException
                                       or ExecutionPlanConcurrencyException or solvace.azure.domain.Exceptions.DevOpsActionException
                                       or solvace.prform.application.UserIntegrations.PersonalIntegrationRequiredException
                                       or InvalidOperationException)
        {
            // InvalidOperation: integração do Azure ausente ("Plugin ... não encontrado") — a mensagem diz o que configurar.
            throw new McpException(e.Message, e);
        }
    }


    private async Task<Guid> PlanIdAsync(string card, string? phase, CancellationToken ct)
    {
        var summaries = await plans.GetByCardAsync(card.Trim(), ct);
        if (summaries.Count == 0)
            throw new McpException($"O card {card} ainda nao tem plano — crie com prmake-plan.sh start/contexto.");
        var p = phase?.Trim().ToLowerInvariant();
        var candidates = string.IsNullOrEmpty(p) ? summaries : summaries.Where(s => s.Phase == p).ToList();
        if (candidates.Count == 0)
            throw new McpException($"O card {card} nao tem plano de {p}.");
        var open = candidates.Where(s => s.Status is not (ExecutionStatus.Completed or ExecutionStatus.Cancelled)).ToList();
        // Card 78344: duas versões abertas — vale o plano que o executor foi chamado a retomar (o do item), não o mais novo.
        if (open.Count > 1 && await queue.ActivePlanIdAsync(card, ct) is { } active && open.Any(s => s.Id == active))
            return active;
        return (open.FirstOrDefault() ?? candidates[0]).Id;
    }

    /// <summary>
    /// Card 79218: sem phase, a etapa vai para o plano que TEM essa chave. Antes, depois de criar a correção, o
    /// <c>prmake_advance(from: "propor-solucoes")</c> caía na correção (o plano padrão) e criava lá uma etapa avulsa
    /// "propor-solucoes". Chave que nenhum plano tem continua no plano padrão (a skill pode declarar etapa nova assim).
    /// </summary>
    private async Task<Guid> StepPlanIdAsync(string card, string? phase, string key, CancellationToken ct)
    {
        var planId = await PlanIdAsync(card, phase, ct);
        if (!string.IsNullOrWhiteSpace(phase)) return planId;
        var k = ExecutionStep.NormalizeKey(key);
        if ((await plans.GetAsync(planId, ct)).Steps.Any(s => s.Key == k)) return planId;
        foreach (var other in (await plans.GetByCardAsync(card.Trim(), ct)).Where(s => s.Id != planId && s.Status != ExecutionStatus.Cancelled))
            if ((await plans.GetAsync(other.Id, ct)).Steps.Any(s => s.Key == k))
                return other.Id;
        return planId;
    }

    private async Task<ExecutionActor> ActorAsync(CancellationToken ct)
    {
        // 0096: mudança do plano pelo especialista — grava como "Especialista do caso, a pedido de X" e, como não é o
        // executor, a mudança acorda o tratamento quando há trabalho para ele (ex.: a pessoa concluiu a etapa dela).
        if (http.HttpContext?.Items.ContainsKey(SpecialistPlanEdits.ItemKey) == true && specialist.Actor() is { } asked)
            return asked;
        var user = http.HttpContext?.User ?? new ClaimsPrincipal();
        Guid? userId = Guid.TryParse(user.FindFirst("ExternalId")?.Value, out var id) ? id : null;
        string? name = userId.HasValue ? await users.GetFullNameAsync(userId.Value, ct) : null;
        name ??= user.FindFirst(ClaimTypes.Name)?.Value;
        return new ExecutionActor(userId, string.IsNullOrWhiteSpace(name) ? "Claude" : name.Trim(), true);
    }

    private async Task<bool> QaValidatedAsync(string card, CancellationToken ct)
    {
        foreach (var summary in await plans.GetByCardAsync(card, ct))
        {
            var plan = await plans.GetAsync(summary.Id, ct);
            if (plan.Steps.Any(s => s.Key == "validar-qa" && s.Status == ExecutionStatus.Completed))
                return true;
        }
        return false;
    }

    [GeneratedRegex(@"^(imagem|image|img|anexo|arquivo)\s*#?(\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex OrdinalRef();

    private static ExecutionArtifactResponse? Resolve(List<ExecutionArtifactResponse> all, string reference)
    {
        var r = reference.Trim();
        var m = OrdinalRef().Match(r);
        if (m.Success)
        {
            var n = int.Parse(m.Groups[2].Value);
            var pool = m.Groups[1].Value.StartsWith("im", StringComparison.OrdinalIgnoreCase)
                ? all.Where(a => a.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)).ToList()
                : all;
            // "imagem 2" = a 2ª imagem; se não houver, tenta como número do anexo.
            return n >= 1 && n <= pool.Count ? pool[n - 1] : all.FirstOrDefault(a => a.Number == n);
        }
        if (int.TryParse(r.TrimStart('#'), out var number))
            return all.FirstOrDefault(a => a.Number == number);
        return all.LastOrDefault(a => string.Equals(a.Name, r, StringComparison.OrdinalIgnoreCase))
               ?? all.LastOrDefault(a => a.Name.Contains(r, StringComparison.OrdinalIgnoreCase));
    }

    private static string? StripHtml(string? html) =>
        string.IsNullOrEmpty(html) ? html
            : System.Net.WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"<(br|/p|/div|/li)[^>]*>", "\n", RegexOptions.IgnoreCase), "<.*?>", string.Empty)).Trim();

    private static string? Trim(string? value, int max) => value is null || value.Length <= max ? value : value[..max] + " (...)";

    private static CallToolResult Error(string message) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = message }] };

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
}

/// <summary>Etapa encadeada no <c>prmake_advance</c> (<c>then</c>).</summary>
public sealed class AdvanceStepItem
{
    [Description("Etapa que terminou")] public string From { get; set; } = string.Empty;
    [Description("Proxima etapa (opcional)")] public string? To { get; set; }
    public string? Message { get; set; }
    public string? Kind { get; set; }
    [Description("Resultado da etapa (markdown rico)")] public string? Result { get; set; }
}
