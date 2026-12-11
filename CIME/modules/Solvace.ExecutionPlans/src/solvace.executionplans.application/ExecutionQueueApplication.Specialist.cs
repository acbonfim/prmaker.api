using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;
using solvace.executionplans.domain.Requests;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.application;

/// <summary>
/// 0080: pista do Especialista do caso na fila — pedido <see cref="ExecutionRequestKind.Specialist"/>, um ativo por card,
/// fora do limite de execuções da máquina (até <see cref="SpecialistSlots"/>), só para executor que conhece a pista. A
/// sessão do Claude do especialista é do card (fica no <see cref="CaseChat"/>), não do plano.
/// </summary>
public partial class ExecutionQueueApplication
{
    /// <summary>"Fase" gravada no pedido do especialista (o modelo vem de SpecialistModel/SpecialistDeepModel).</summary>
    public const string SpecialistPhase = "specialist";

    public static bool SupportsSpecialist(ExecutionWorker worker) => !IsOlder(worker.AgentVersion, SpecialistAgentVersion);

    public async Task<ExecutionRequest?> EnqueueSpecialistAsync(string cardNumber, ExecutionActor requester,
        IReadOnlyList<(Guid UserId, string Name)> ownerCandidates, bool deep, CancellationToken cancellationToken, bool deepModel = true,
        string? route = null)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        var now = DateTimeOffset.UtcNow;
        // 0123: na conversa do Mako o nível do roteador decide modelo/effort (sem nível: o do texto padrão).
        var mako = MakoKey.Is(card);
        if (mako) route ??= deep ? MakoRouter.Deep : MakoRouter.Standard;

        if (await _queue.GetActiveSpecialistForCardAsync(card, cancellationToken) is { } active)
        {
            if (active.Status == ExecutionRequestStatus.Queued)
            {
                // Ainda não começou: lê a mensagem nova junto (e passa a investigar a fundo, se pedido).
                if (deep) active.MarkDeep(now, deepModel);
                if (mako) active.SetRoute(route, now);
                active.RunNow(now);
                await SaveQuietlyAsync(cancellationToken);
                await WakeWorkersAsync(active.OwnerUserId, cancellationToken);
                return active;
            }
            await SetPendingRunAsync(card, true, now, cancellationToken);
            return active;
        }

        var candidates = ownerCandidates.Where(c => c.UserId != Guid.Empty).DistinctBy(c => c.UserId).ToList();
        if (candidates.Count == 0)
            throw new DomainException("Ninguém com executor do PRMake neste card — instale o executor em \"Meus executores\".");
        var withWorkers = await _queue.GetOwnersWithWorkersAsync(candidates.Select(c => c.UserId).ToList(), cancellationToken);
        var owner = candidates.FirstOrDefault(c => withWorkers.Contains(c.UserId));
        if (owner == default) owner = candidates[0];

        // A sessão do especialista vive numa máquina: retoma nela se estiver online; senão começa outra (com o contexto do caso).
        var chat = _cases is null ? null : await _cases.GetChatAsync(card, cancellationToken);
        ExecutionSession? session = null;
        Guid? target = null;
        // 0123: o Mako nunca retoma a sessão — cada pedido abre uma sessão nova com o pacote de contexto (item 8 da spec).
        if (!mako && chat?.SessionId is { Length: > 0 } sid && !await SpecialistSessionTooLongAsync(card, sid, cancellationToken))
        {
            var workers = (await _queue.GetWorkersByOwnerAsync(owner.UserId, cancellationToken)).Where(w => !w.IsRevoked).ToList();
            var home = chat.SessionHost is { } host
                ? workers.FirstOrDefault(w => string.Equals(w.Host, host, StringComparison.OrdinalIgnoreCase) && w.IsOnline(now))
                : null;
            if (home is not null)
            {
                session = new ExecutionSession { SessionId = sid, Host = chat.SessionHost, Cwd = chat.SessionCwd };
                target = home.Id;
            }
        }
        _queue.ClearTracking();

        var request = new ExecutionRequest(card, ExecutionRequestKind.Specialist, ExecutionRequestSource.Case, owner.UserId, owner.Name,
            requester.UserId, requester.Name, null, session, target, null, false, now);
        if (deep) request.MarkDeep(now, deepModel);
        if (mako) request.SetRoute(route, now);
        var saved = await AddRequestAsync(request, cancellationToken);
        await UpdateWaitReasonsAsync(owner.UserId, now, cancellationToken);
        return saved;
    }

    public async Task<ExecutionRequestResponse?> GetSpecialistRunAsync(string cardNumber, CancellationToken cancellationToken)
    {
        var card = CaseChat.NormalizeCard(cardNumber);
        var active = await _queue.GetActiveSpecialistForCardAsync(card, cancellationToken);
        if (active is not null)
            return await RespondAsync(active, cancellationToken);
        return (await _queue.GetLastSpecialistForCardAsync(card, cancellationToken))?.ToResponse();
    }

    /// <summary>
    /// Contexto médio por chamada (tokens) a partir do qual a próxima resposta abre sessão nova em vez de retomar: cada
    /// chamada da sessão relê o contexto inteiro (cache lido), e a sessão longa do card 78161 chegou a 70 mil por chamada.
    /// A sessão nova lê o contexto do caso (últimas mensagens, pontos, itens) — a conversa não se perde.
    /// </summary>
    public const long SpecialistSessionContextLimit = 70_000;

    private async Task<bool> SpecialistSessionTooLongAsync(string card, string sessionId, CancellationToken cancellationToken)
    {
        var last = await _queue.GetLastSpecialistForCardAsync(card, cancellationToken);
        if (last is null || !string.Equals(last.SessionId, sessionId, StringComparison.Ordinal) || last.Turns is not > 0) return false;
        var context = (last.FreshInputTokens ?? 0) + (last.CacheReadTokens ?? 0) + (last.CacheWriteTokens ?? 0);
        if (context == 0) context = last.InputTokens ?? 0;
        return context / last.Turns.Value > SpecialistSessionContextLimit;
    }

    public Task<CaseUsageResponse> GetSpecialistUsageAsync(string cardNumber, DateTimeOffset? since, CancellationToken cancellationToken) =>
        _queue.GetSpecialistUsageAsync(CaseChat.NormalizeCard(cardNumber), since, cancellationToken);

    public async Task<bool> IsSpecialistRequestActiveAsync(Guid requestId, string cardNumber, CancellationToken cancellationToken) =>
        await _queue.GetRequestAsync(requestId, cancellationToken) is { Kind: ExecutionRequestKind.Specialist } r
        && r.IsActive
        && string.Equals(r.CardNumber, cardNumber, StringComparison.Ordinal);

    public async Task<SpecialistRequester?> GetActiveSpecialistRequesterAsync(Guid requestId, string cardNumber, CancellationToken cancellationToken) =>
        await _queue.GetRequestAsync(requestId, cancellationToken) is { Kind: ExecutionRequestKind.Specialist } r
        && r.IsActive
        && string.Equals(r.CardNumber, cardNumber, StringComparison.Ordinal)
            ? new SpecialistRequester(r.RequestedByUserId, r.RequestedBy, r.OwnerUserId, r.OwnerName)
            : null;

    /// <summary>
    /// Card 80284: executor que recebe a skill no prompt de sistema (<c>--append-system-prompt-file</c>) — sem as voltas de
    /// ler o SKILL.md (o de 77 KB virava arquivo salvo pelo Claude Code e era lido de novo, inteiro e em trecho).
    /// </summary>
    public const string SystemSkillAgentVersion = "1.16.0";

    public static bool SupportsSystemSkill(ExecutionWorker worker) => !IsOlder(worker.AgentVersion, SystemSkillAgentVersion);

    /// <summary>Skill do especialista pela chave da conversa (épico → gestão; PRMAKE → Governança; MAKO-… → Mako; card → caso).</summary>
    public static string SpecialistSkillOf(string chatKey) =>
        MakoKey.Is(chatKey) ? "mako"
        : EpicKey.IsEpic(ChatKey.CaseOf(chatKey)) ? "especialista-de-gestao"
        : PrmakeKey.Is(ChatKey.CaseOf(chatKey)) ? "especialista-do-prmake"
        : "especialista-do-caso";

    /// <summary>Como o Claude recebe as instruções da skill: já no prompt de sistema ou lendo o SKILL.md.</summary>
    internal static string SkillInstructions(string skill, bool inSystem) => inSystem
        ? $"As instrucoes da skill {skill} JA ESTAO no seu prompt de sistema (o executor carregou o SKILL.md): NAO leia o SKILL.md; " +
          $"as referencias dela (~/.claude/skills/{skill}/references/) so quando a skill mandar. NAO use a ferramenta Skill."
        : $"Leia as instrucoes com `cat ~/.claude/skills/{skill}/SKILL.md` (Bash) e siga-as — NAO use a ferramenta Skill.";

    /// <summary>
    /// Card 80284: cada ToolSearch é uma volta inteira do Claude (2 a 4 por sessão) — as ferramentas da conversa num select só.
    /// </summary>
    internal const string CaseToolsLine =
        " Carregue as ferramentas do PRMake num UNICO ToolSearch: `select:mcp__prmake__prmake_case_context,mcp__prmake__prmake_case_messages," +
        "mcp__prmake__prmake_case_reply,mcp__prmake__prmake_case_point,mcp__prmake__prmake_base_search,mcp__prmake__prmake_base_get` " +
        "(outras so quando precisar, tambem juntas num select so).";

    private static string SpecialistPrompt(ExecutionRequest r, bool fresh, bool inSystem = false)
    {
        var deep = r.Deep
            ? "\n\nPediram para INVESTIGAR A FUNDO: confirme no codigo/banco/arquivos antes de responder, sem pressa."
            : "\n\nResposta rapida: o que a pessoa precisa saber agora, com o minimo de leituras (aprofunde so se pedirem).";
        // 0099: chave de épico (E123) = Mesa de gestão — skill especialista-de-gestao (cards seguem com especialista-do-caso).
        // 0116: conversa a mais (E123~2, PRMAKE~3) segue a skill do caso dela.
        if (EpicKey.IsEpic(ChatKey.CaseOf(r.CardNumber)))
            return ManagementSpecialistPrompt(r, fresh, inSystem);
        // 0112: PRMAKE = conversa da Governança — skill especialista-do-prmake.
        if (PrmakeKey.Is(ChatKey.CaseOf(r.CardNumber)))
            return PrmakeSpecialistPrompt(r, fresh, inSystem);
        // 0123: MAKO-<id> = Mako, o assistente pessoal — skill mako, sempre sessão nova.
        if (MakoKey.Is(r.CardNumber))
            return MakoPrompt(r, inSystem);
        var start = fresh
            ? $"Voce e o Especialista do caso do card {r.CardNumber} no PRMake. {SkillInstructions("especialista-do-caso", inSystem)} " +
              $"Comece por prmake_case_context (card {r.CardNumber}) — ele ja traz no fim as mensagens novas — e responda com prmake_case_reply." +
              CaseToolsLine
            : $"Mensagens novas na conversa do caso {r.CardNumber} ({r.RequestedBy} escreveu). Leia com prmake_case_messages (card {r.CardNumber}) " +
              "e responda com prmake_case_reply, conforme a skill especialista-do-caso" + (inSystem
                  ? " (no seu prompt de sistema)."
                  : " (se nao lembrar das regras, `cat ~/.claude/skills/especialista-do-caso/SKILL.md`).");
        return start +
               "\n\nVoce e o guardiao do card: o que a pessoa PEDE na conversa voce executa pelas ferramentas do PRMake, com a integracao " +
               "de quem pediu — Timeline, horas e acoes do card, abrir PR, itens de trabalho e AJUSTES DO PLANO ATUAL (texto de etapa com " +
               "prmake_step, concluir a etapa da pessoa com prmake_advance, contexto da espera com prmake_handoff, texto da situacao com " +
               "prmake_situation_publish, respostas, arquivos). Ajuste simples nunca vira proposta nem item novo; proposta " +
               "(prmake_case_propose) so quando a solucao muda. Acao destrutiva com pedido ambiguo: confirme em uma linha antes. " +
               // Card 79738: a pessoa nao deveria precisar pedir a situacao atualizada.
               "Mudou o tratamento (etapa, sub-tarefa, agendamento, item, decisao da conversa)? Na mesma vez, atualize a Situacao atual " +
               "com prmake_handoff (sem plano: prmake_situation_publish) contando o caso inteiro — todas as sub-tarefas (prmake_handling) " +
               "e o que foi decidido na conversa —, sem esperar pedido. Espera de hora conhecida e prmake_work_schedule, nunca etapa em espera. " +
               // Card 79047: duas investigacoes terminaram "hipoteses sem prova" e o especialista mandou a pessoa pedir HAR ao QA.
               "Causa sem prova nao e resposta: antes de concluir 'inconclusivo' ou pedir captura/HAR/log a uma pessoa, prove voce mesmo — " +
               "reproduza no ambiente com o diagnostico do navegador (validar-ambiente: mark/watch/net/console/cookies/diag), veja o " +
               "commit implantado pela esteira (sourceRevisions + git merge-base) e os logs; o item que voce cria ja pede isso e termina " +
               "com a causa provada e a correcao como item.\n\n" +
               CodeRule + deep +
               "\n\n(Executor do PRMake, sem terminal: responda e encerre a vez — a proxima mensagem retoma esta sessao.)";
    }

    /// <summary>
    /// 0099 (ajustes 2): "investigar a fundo" na Mesa respeita o perfil de quem pediu (banco só no perfil dev). 0115: código em
    /// qualquer perfil — no de gestão, pelo GitHub do PRMake.
    /// </summary>
    private static string DeskDeep(bool deep) => deep
        ? "\n\nPediram para INVESTIGAR A FUNDO: confirme nas fontes (engenharia reversa/Base Solvace primeiro, depois DevOps, PRMake e " +
          "codigo — perfil management so pelo GitHub do PRMake, prmake_github_*; banco so no perfil dev) antes de responder, sem pressa."
        : "\n\nResposta rapida: o que a pessoa precisa saber agora, com o minimo de leituras (aprofunde so se pedirem).";

    /// <summary>
    /// 0115: engenharia reversa antes do código e fotografia de todo trecho citado na conversa (a resposta sem ela é recusada).
    /// </summary>
    private const string CodeRule =
        "Engenharia reversa (prmake_base_search -> prmake_base_get) SEMPRE antes do codigo; todo trecho de codigo citado na resposta " +
        "precisa da fotografia antes (prmake_github_code_ref, ou prmake-plan.sh coderef com o repositorio na maquina) e vai como " +
        "[caminho:linhas](ref:<id>) — sem isso a resposta e recusada.";

    /// <summary>0099: skills do Especialista de gestão (instala/atualiza as que faltam antes de ler o SKILL.md).</summary>
    public const string ManagementSkillsCommand =
        "bash ~/.claude/skills/.prmake/prmake-skills.sh update --quiet especialista-de-gestao tarefas-de-gestao";

    /// <summary>
    /// 0099: prompt do especialista num épico da Mesa de gestão — skill <c>especialista-de-gestao</c> (guardião do épico:
    /// cards do DevOps com a integração de quem pediu, relatórios, duplicados, entendimento, RCA, PDF, itens do épico).
    /// </summary>
    private static string ManagementSpecialistPrompt(ExecutionRequest r, bool fresh, bool inSystem = false)
    {
        var key = ChatKey.CaseOf(r.CardNumber);
        var chat = r.CardNumber;
        var start = fresh
            ? $"Voce e o Especialista de gestao do epico {key} (Mesa de gestao do PRMake — {key} e a chave do epico, NAO um card do DevOps). " +
              (inSystem
                  ? $"{SkillInstructions("especialista-de-gestao", true)} Sem a tarefas-de-gestao na maquina: `{ManagementSkillsCommand}` (Bash). "
                  : $"Primeiro garanta as skills: `{ManagementSkillsCommand}` (Bash). Depois leia as instrucoes com " +
                    "`cat ~/.claude/skills/especialista-de-gestao/SKILL.md` (Bash) e siga-as — NAO use a ferramenta Skill. ") +
              $"Comece por prmake_case_context (card {chat}) — ele ja traz no fim as mensagens novas — e responda com prmake_case_reply." +
              CaseToolsLine
            : $"Mensagens novas na conversa {chat} do epico {key} ({r.RequestedBy} escreveu). Leia com prmake_case_messages (card {chat}) " +
              "e responda com prmake_case_reply, conforme a skill especialista-de-gestao" + (inSystem
                  ? " (no seu prompt de sistema)."
                  : $" (se nao lembrar das regras, `{ManagementSkillsCommand}` e `cat ~/.claude/skills/especialista-de-gestao/SKILL.md`).");
        return start +
               "\n\nVoce e o guardiao do epico: o que a pessoa PEDE na conversa voce executa pelas ferramentas do PRMake, com a integracao " +
               "de quem pediu — consultar, criar, editar e mover cards do DevOps (prmake_devops_*), gerir o epico e os cards dele " +
               "(prmake_epic*), itens de trabalho do epico (relatorios, duplicados, entendimento, RCA, PDF). Antes de criar card, procure " +
               "duplicado; lote com mais de 10 cards, confirme; nunca feche, remova nem mescle card sem a pessoa decidir. Acoes no card " +
               $"(Timeline, horas, estado) usam o numero do card, nunca {key}. " +
               "Veja \"Perfil de quem pediu\" no contexto: perfil management (PO / gestor de problemas) = sem repositorio na maquina, " +
               "banco do cliente nem CLI da AWS — use Base Solvace, engenharia reversa, ferramentas do PRMake, prmake_epic_monitor, " +
               "prmake_aws_status, erros no Sentry (prmake_sentry_issues/prmake_sentry_issue, token de quem pediu), validar-ambiente e, " +
               "para codigo, o GitHub do PRMake (prmake_github_search/prmake_github_file). " +
               CodeRule + DeskDeep(r.Deep) + ThreadNote(r) +
               "\n\n(Executor do PRMake, sem terminal: responda e encerre a vez — a proxima mensagem retoma esta sessao.)";
    }

    /// <summary>
    /// 0116: conversa a mais do caso — a conversa (prmake_case_*) é a chave dela; o resto do caso, a chave do caso; título na
    /// 1ª resposta.
    /// </summary>
    private static string ThreadNote(ExecutionRequest r) => ChatKey.IsThread(r.CardNumber)
        ? $"\n\nEsta e a conversa {r.CardNumber}, uma das conversas do caso {ChatKey.CaseOf(r.CardNumber)}: use card \"{r.CardNumber}\" em " +
          "prmake_case_context, prmake_case_messages, prmake_case_reply, prmake_case_file, prmake_case_point e prmake-case.sh; para tudo " +
          $"o mais do caso (epico, itens de trabalho, fotografias de codigo, regras) use {ChatKey.CaseOf(r.CardNumber)}. Na primeira " +
          "resposta mande tambem title (ate 6 palavras, o assunto pedido) no prmake_case_reply."
        : string.Empty;

    /// <summary>0112: skill do Especialista do PRMake (instala/atualiza antes de ler o SKILL.md).</summary>
    public const string PrmakeSkillsCommand = "bash ~/.claude/skills/.prmake/prmake-skills.sh update --quiet especialista-do-prmake";

    /// <summary>
    /// 0112: prompt do Especialista do PRMake (Governança) — conhece o PRMake, lê skills/ações/ferramentas e, a pedido de um
    /// administrador, grava ajustes sem deploy (sempre com prévia e confirmação).
    /// </summary>
    private static string PrmakeSpecialistPrompt(ExecutionRequest r, bool fresh, bool inSystem = false)
    {
        var key = r.CardNumber;
        var start = fresh
            ? $"Voce e o Especialista do PRMake (conversa {key} da Governanca — {key} NAO e um card do DevOps). " +
              (inSystem
                  ? $"{SkillInstructions("especialista-do-prmake", true)} "
                  : $"Primeiro garanta a skill: `{PrmakeSkillsCommand}` (Bash). Depois leia as instrucoes com " +
                    "`cat ~/.claude/skills/especialista-do-prmake/SKILL.md` (Bash) e siga-as — NAO use a ferramenta Skill. ") +
              $"Comece por prmake_case_context (card {key}) — ele ja traz no fim as mensagens novas — e responda com prmake_case_reply." +
              CaseToolsLine
            : $"Mensagens novas na conversa {key} da Governanca ({r.RequestedBy} escreveu). Leia com prmake_case_messages (card {key}) " +
              "e responda com prmake_case_reply, conforme a skill especialista-do-prmake" + (inSystem
                  ? " (no seu prompt de sistema)."
                  : $" (se nao lembrar das regras, `{PrmakeSkillsCommand}` e `cat ~/.claude/skills/especialista-do-prmake/SKILL.md`).");
        return start +
               "\n\nVoce conhece o PRMake como ninguem: leia antes de responder (prmake_gov_skills, prmake_gov_skill, prmake_gov_actions, " +
               "prmake_gov_tools, prmake_gov_history, prmake_rules). O que a pessoa PEDE para mudar voce grava pelo PRMake (prmake_gov_*), " +
               "valendo para todos sem deploy — sempre mostrando antes o que muda (prmake_gov_skill_preview) e pedindo a confirmacao como " +
               "escolha clicavel; so grava depois do sim. Nunca libere o que as regras fixas proibem; o que precisa de codigo/deploy vira " +
               "sugestao escrita." + (r.Deep
                   ? "\n\nPediram para INVESTIGAR A FUNDO: confirme nas skills, nas configuracoes e (se estiver na maquina) no codigo do PRMake, sem pressa."
                   : "\n\nResposta rapida: o que a pessoa precisa saber agora, com o minimo de leituras.") + ThreadNote(r) +
               "\n\n(Executor do PRMake, sem terminal: responda e encerre a vez — a proxima mensagem retoma esta sessao.)";
    }

    /// <summary>0123: skill do Mako (instala/atualiza antes de ler o SKILL.md).</summary>
    public const string MakoSkillsCommand = "bash ~/.claude/skills/.prmake/prmake-skills.sh update --quiet mako";

    /// <summary>
    /// 0123: prompt do Mako — sempre sessão nova (o servidor não manda a sessão anterior), com o pacote de contexto do
    /// <c>prmake_case_context</c> no lugar do histórico inteiro. Mesmo texto para "fresh" e "resume".
    /// </summary>
    private static string MakoPrompt(ExecutionRequest r, bool inSystem = false)
    {
        var key = r.CardNumber;
        var level = r.Route ?? MakoRouter.Standard;
        return $"Voce e o Mako, o assistente pessoal de {r.OwnerName} no PRMake (conversa {key} — NAO e um card do DevOps). " +
               (inSystem ? SkillInstructions("mako", true) + " "
                   : $"Primeiro garanta a skill: `{MakoSkillsCommand}` (Bash). Depois {SkillInstructions("mako", false)} ") +
               " Carregue as ferramentas num UNICO ToolSearch: `select:mcp__prmake__prmake_case_context,mcp__prmake__prmake_case_messages," +
               "mcp__prmake__prmake_case_reply,mcp__prmake__prmake_mako_feed,mcp__prmake__prmake_mako_memory,mcp__prmake__prmake_mako_tasks` " +
               "(outras so quando precisar, tambem juntas num select so). " +
               $"Comece por prmake_case_context (card {key}): e o pacote do que voce precisa (quem e a pessoa, memorias, tarefas, " +
               "conectores, permissoes, reacoes, ultimas mensagens e tarefas agendadas em execucao). Leia as mensagens novas (prmake_case_messages) " +
               "e responda com prmake_case_reply. Historico mais antigo so se precisar (prmake_mako_history)." +
               $"\n\nNivel deste pedido: {level}. " + level switch
               {
                   MakoRouter.Light => "Resposta curta e direta, sem ler nada que nao seja indispensavel.",
                   MakoRouter.Heavy => "Pedido maior: leia o que precisar (ferramentas do PRMake, Base Solvace, engenharia reversa) e entregue completo, mas objetivo.",
                   MakoRouter.Deep => "Pediram A FUNDO: confirme nas fontes antes de responder, sem pressa.",
                   _ => "Faca o que foi pedido pelas ferramentas do PRMake com o minimo de leituras; responda curto."
               } +
               "\n\nVoce age com a integracao e o papel da propria pessoa (dona da conversa): o que ela pode fazer no PRMake voce faz; o que ela " +
               "nao pode, voce explica e nao tenta contornar. Nao trate card (sem analise, correcao ou plano de tratamento); item de trabalho " +
               "so com o basico, num card que ela ve ou, se for gestor, num epico. Acao destrutiva ou em lote: confirme por escolha clicavel. " +
               "Aprendeu algo duradouro sobre a pessoa? Grave uma memoria curta (prmake_mako_memory)." +
               "\n\nSO COM CERTEZA: sobre o que voce consegue acessar, responda apenas pelo bloco \"Seus acessos\" do contexto e pelo que " +
               $"voce testou nesta vez (maquina: `{MakoAccess.MachineCheck}`; um banco: `{MakoAccess.MachineCheck} banco <ambiente>`). " +
               "Nunca diga que consegue sem testar nem que nao consegue sem testar; dado (tabela, valor, causa) so o que voce leu — " +
               "o que nao achou, diga que nao achou. Nada de nome de ferramenta ou script para a pessoa." +
               "\n\n(Executor do PRMake, sem terminal: responda e encerre a vez — cada pedido abre uma sessao nova.)";
    }

    private async Task RegisterCaseSessionAsync(ExecutionRequest r, Guid workerId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_cases is null || string.IsNullOrEmpty(r.SessionId)) return;
        var host = (await _queue.GetWorkerAsync(workerId, cancellationToken))?.Host;
        await MutateChatAsync(r.CardNumber, chat => chat.RegisterSession(r.SessionId, host, r.SessionCwd, now, r.CreatedAt), now, cancellationToken);
    }

    /// <summary>
    /// Fim de uma resposta do especialista: consumo na última mensagem dele e na conversa; falhou sem responder → aviso na
    /// conversa; chegou mensagem enquanto ele rodava → roda de novo.
    /// </summary>
    private async Task AfterSpecialistAsync(ExecutionRequest r, FinishExecutionRequestRequest finish, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_cases is null) return;
        try
        {
            _cases.ClearTracking();
            var written = await _cases.GetMessagesByRequestAsync(r.Id, cancellationToken);
            // O consumo fica na resposta (texto); só sem resposta, no último cartão (proposta/ação).
            if ((written.LastOrDefault(m => m.Kind == CaseMessageKind.Text) ?? written.LastOrDefault()) is { } last)
            {
                var ms = r.StartedAt is { } st && r.FinishedAt is { } ft ? (int?)Math.Max(0, (ft - st).TotalMilliseconds) : null;
                last.SetUsage(r.InputTokens, r.OutputTokens, ms, r.Model);
            }
            var chat = await _cases.GetChatAsync(r.CardNumber, cancellationToken);
            if (chat is null)
            {
                chat = new CaseChat(r.CardNumber, now);
                _cases.AddChat(chat);
            }
            chat.AddUsage(r.InputTokens, r.OutputTokens, r.CostUsd, now);
            var again = chat.PendingRun && r.Status != ExecutionRequestStatus.Cancelled;
            chat.SetPendingRun(false, now);

            CaseMessage? notice = null;
            if (written.Count == 0 && r.Status is ExecutionRequestStatus.Failed or ExecutionRequestStatus.Expired)
            {
                var number = await _cases.GetMaxMessageNumberAsync(r.CardNumber, cancellationToken) + 1;
                var why = r.LastError ?? r.FinishedReason ?? "o processo terminou com erro";
                notice = new CaseMessage(r.CardNumber, number, CaseAuthorKind.System, null, "PRMake", CaseMessageKind.System,
                    $"{(MakoKey.Is(r.CardNumber) ? "O Mako" : "O especialista")} não conseguiu responder: {why}. Escreva de novo para tentar outra vez.", false, now);
                _cases.AddMessage(notice);
            }
            await _cases.SaveChangesAsync(cancellationToken);
            if (written.Count > 0 || notice is not null)
                await NotifyCaseAsync(r.CardNumber, new
                {
                    cardNumber = r.CardNumber, action = ExecutionPlanRealTimeEvents.CaseActions.Message, number = notice?.Number ?? written.Last().Number
                }, cancellationToken);

            if (again)
            {
                _queue.ClearTracking();
                // Card 78723: a nova vez roda na máquina de quem pediu (pedidos antigos podiam ter dono diferente).
                var home = r.RequestedByUserId is { } requester && requester != Guid.Empty
                    ? (requester, r.RequestedBy)
                    : (r.OwnerUserId, r.OwnerName);
                await EnqueueSpecialistAsync(r.CardNumber, new ExecutionActor(r.RequestedByUserId, r.RequestedBy, false),
                    [home], r.Deep, cancellationToken, r.DeepModel);
            }
        }
        catch (Exception e) when (e is ExecutionPlanConcurrencyException or CaseNumberConflictException)
        {
            // best-effort: o consumo fica no pedido; a conversa segue.
            _cases.ClearTracking();
        }
        // 0123: fecha as execuções das tarefas do Mako que rodaram neste pedido (resultado, modelo e custo).
        if (MakoKey.Is(r.CardNumber) && _services?.GetService(typeof(IMakoRunSink)) is IMakoRunSink sink)
        {
            try
            {
                await sink.RequestFinishedAsync(r, now, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException) { /* o histórico fecha na próxima leitura */ }
        }
    }

    private async Task SetPendingRunAsync(string card, bool pending, DateTimeOffset now, CancellationToken cancellationToken) =>
        await MutateChatAsync(card, chat => chat.SetPendingRun(pending, now), now, cancellationToken);

    private async Task MutateChatAsync(string card, Action<CaseChat> mutate, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_cases is null) return;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            _cases.ClearTracking();
            var chat = await _cases.GetChatAsync(card, cancellationToken);
            if (chat is null)
            {
                chat = new CaseChat(card, now);
                _cases.AddChat(chat);
            }
            mutate(chat);
            try
            {
                await _cases.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (Exception e) when (e is ExecutionPlanConcurrencyException or CaseNumberConflictException)
            {
                await Task.Delay(Random.Shared.Next(10, 40) * attempt, cancellationToken);
            }
        }
    }

    private async Task SaveQuietlyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _queue.SaveChangesAsync(cancellationToken);
        }
        catch (ExecutionPlanConcurrencyException)
        {
            // O executor pegou o pedido ao mesmo tempo — ele lê as mensagens novas de qualquer jeito.
            _queue.ClearTracking();
        }
    }

    /// <summary>0124: maior rascunho repassado à tela (a resposta final vem pela mensagem gravada).</summary>
    public const int MaxDraftLength = 20_000;

    /// <summary>
    /// 0124: rascunho da resposta do especialista/Mako enquanto o Claude escreve (o texto do <c>prmake_case_reply</c> chegando
    /// aos pedaços no executor). Não grava nada: só repassa para a tela pelo tempo real (<c>caseChatUpdated</c> com
    /// <c>action = draft</c>); a mensagem gravada no fim substitui o rascunho. Pedido de outro executor ou já encerrado → ignora.
    /// </summary>
    public async Task<bool> PublishDraftAsync(Guid requestId, Guid workerId, string? text, bool done, CancellationToken cancellationToken)
    {
        var r = await _queue.GetRequestAsync(requestId, cancellationToken);
        if (r is null || r.Kind != ExecutionRequestKind.Specialist || r.WorkerId != workerId || !r.IsActive) return false;
        var t = text ?? string.Empty;
        if (t.Length > MaxDraftLength) t = t[..MaxDraftLength];
        await NotifyCaseAsync(r.CardNumber, new
        {
            cardNumber = r.CardNumber, action = ExecutionPlanRealTimeEvents.CaseActions.Draft, requestId = r.Id, text = t, done
        }, cancellationToken);
        return true;
    }

    private async Task NotifyCaseAsync(string card, object payload, CancellationToken cancellationToken)
    {
        try
        {
            await _realTime.NotifyGroupAsync(ExecutionPlanRealTimeEvents.Group(card), ExecutionPlanRealTimeEvents.EventCaseUpdated, payload, cancellationToken);
        }
        catch
        {
            // best-effort
        }
    }
}
