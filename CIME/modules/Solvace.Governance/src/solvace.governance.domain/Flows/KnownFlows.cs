namespace solvace.governance.domain.Flows;

/// <summary>
/// 0113: os fluxos conhecidos de hoje (revisados em 2026-12-01 a partir das skills analisar-bug/analisar-us, do catálogo de
/// fechamento e do código do plano). São o padrão: a governança personaliza sem deploy e "voltar ao padrão" volta para cá.
/// Mudou o fluxo de verdade (skill/código)? Mude aqui também.
/// </summary>
public static class KnownFlows
{
    private static FlowStage S(string key, string title, string kind, string executor, string? unblock, string? devops = null,
        bool optional = false, string? notes = null) =>
        new() { Key = key, Title = title, Kind = kind, Executor = executor, Unblock = unblock, DevopsState = devops, Optional = optional, Notes = notes };

    private static FlowDetour D(string when, string then) => new() { When = when, Then = then };

    private const string C = FlowExecutor.Claude, U = FlowExecutor.User, A = FlowExecutor.Auto;

    /// <summary>Card 80291: a etapa de PR termina com os PRs abertos; o merge é a etapa <c>aguardar-merge-*</c>.</summary>
    private const string PrOpened = "Todos os PRs da etapa abertos (o Claude conclui depois de abrir o último; sem o tratamento rodando, o PRMake).";

    // Desvios que valem em todo fluxo com plano.
    private static readonly FlowDetour ExtraCheck = D("A pessoa pede uma verificação ou ação a mais no meio do caminho",
        "Etapa nova antes da atual (prmake_work_item_add_task, com kind e executor certos); nunca cancelar o item nem criar outro plano.");
    private static readonly FlowDetour Redo = D("Algo que uma etapa concluída entregou foi recusado ou precisa mudar",
        "prmake_work_task_redo na etapa concluída (sub-tarefa nova logo depois, com o motivo e os arquivos); as etapas seguintes continuam onde estão.");
    private static readonly FlowDetour Failed = D("Uma etapa do Claude falhou",
        "A pessoa escolhe Tentar de novo ou Pular; o que depende dela espera essa decisão.");
    private static readonly FlowDetour Replaced = D("Uma etapa foi substituída por outra de verdade",
        "Cancelar com replacedBy = a nova: quem dependia da antiga passa a esperar a nova.");

    /// <summary>
    /// 0122 (revisão dos fluxos): avisos no Teams que valem pedir — QA pronto, chamado aberto, deploy, ajuda, RCA publicado. Só o
    /// pedido de aprovação do PR é automático; os outros são sub-tarefa a pedido, com o grupo escolhido pela pessoa.
    /// </summary>
    private static readonly FlowDetour TeamsNotice = D("A pessoa quer avisar um grupo no Teams (card pronto para QA, chamado aberto, deploy no ambiente, pedido de ajuda, RCA publicado)",
        "Sub-tarefa teams-message (antes/depois da etapa do assunto) com o modelo do assunto e o grupo que a pessoa escolher (escolha clicável com os grupos de prmake_teams_groups); o PRMake envia sozinho quando chega a vez. Só o pedido de aprovação do PR é automático.");

    private static readonly FlowDetour[] CodeDetours =
    [
        D("CI falhou no PR", "Corrigir no mesmo PR (etapa pedida antes da etapa de PR); o PR continua aberto e a espera do merge (aguardar-merge-*) segue."),
        D("Review pediu mudanças no PR", "Item \"Atender o review do PR\" (0106) corrige no mesmo PR; a espera do merge (aguardar-merge-*) continua."),
        D("PR fechado sem merge", "A espera do merge volta para a pessoa: anexar o PR novo na etapa de PR, ou pular/concluir a espera."),
        D("Validação em QA falhou", "Ajustes (pedido-*) antes de \"Validar em QA\", com PR novo; a espera do merge reabre e espera o merge de novo (card 79047)."),
        D("O erro continua no Sentry depois do deploy (0118)",
            "Etapa pedida antes do fechamento para investigar os eventos novos (release, ambiente, frame do nosso código); o card não fecha como resolvido."),
        TeamsNotice, ExtraCheck, Redo, Failed,
    ];

    private static readonly FlowDetour[] TicketDetours =
    [
        D("Script recusado no chamado (DBA/SRE pediu outro formato, deu erro)",
            "Refazer o script com prmake_work_task_redo e ajustar a instrução da MESMA etapa do chamado (\"devolva o script novo no chamado N\"). Nunca pular a etapa do chamado nem criar outra: o chamado é o mesmo (card 79229)."),
        D("Chamado fechado sem resolução", "Reabrir o chamado (menu Chamado) ou anexar outro chamado na mesma etapa."),
        D("Chamado resolvido", "A pessoa marca \"Marcar como resolvido\" no menu Chamado (lista, sessão ou detalhe da sub-tarefa): a etapa conclui e a conferência começa."),
        D("A conferência dos dados divergiu", "A conferência falha dizendo o que ficou diferente; o chamado volta para a pessoa."),
        D("Sem acesso ao banco para conferir", "A etapa espera a pessoa liberar o acesso (\"Já resolvi\")."),
        TeamsNotice, ExtraCheck, Redo, Failed, Replaced,
    ];

    /// <summary>0118: conferir no Sentry depois do deploy (sub-tarefa <c>sentry</c>, mode=verify) — prova de que a correção funcionou.</summary>
    private static FlowStage SentryVerify(string environment) => S("conferir-sentry", "Conferir o erro no Sentry depois do deploy", "task", C,
        $"A issue do Sentry citada na análise não recebe eventos na release nova ({environment}); segue acontecendo → desvio \"O erro continua no Sentry\".",
        optional: true,
        notes: "Só módulo revamp com issue do Sentry na análise — principalmente bug de produção. Sub-tarefa sentry (mode=verify), " +
               "depois do deploy mapeado; nunca trava o plano: sem eventos novos ainda, conclui dizendo até quando olhou.");

    /// <summary>0118: investigar no Sentry (sub-tarefa <c>sentry</c>, mode=investigate) onde não há plano de análise que já o fez.</summary>
    private static readonly FlowStage SentryInvestigate = S("investigar-sentry", "Investigar o erro no Sentry", "task", C,
        "Issue do Sentry com onde acontece (frames do nosso código), desde quando, quais clientes/ambientes e os logs antes do erro; link no card.",
        optional: true,
        notes: "Só módulo revamp com erro relatado (principalmente em produção). Sub-tarefa sentry (mode=investigate), token de quem executa.");

    /// <summary>
    /// 0122: pedido de aprovação no Teams depois de cada PR (uma etapa por PR). Entra sozinha quando o envio automático está ligado
    /// e com grupo (Configurações → Teams); o servidor envia assim que o PR abre e conclui a etapa.
    /// </summary>
    private static readonly FlowStage TeamsApproval = S("aprovacao-teams-*", "Pedir aprovação no Teams (um por PR)", "task", A,
        "Mensagem enviada pelo PRMake ao grupo do Teams; nunca trava o plano (falhou → a pessoa troca o grupo ou tenta de novo).",
        notes: "Automática: o PRMake põe a etapa depois de cada PR e envia sozinho (mesma mensagem do botão \"Pedir aprovação no Teams\"). " +
               "O Claude não executa nem conclui esta etapa.");

    /// <summary>
    /// Card 80291: a espera do merge depois do PR e do pedido de aprovação (uma etapa por PR). O PRMake a põe sozinho, a deixa
    /// aguardando enquanto há PR aberto e a conclui quando todos mesclam — o que vem depois só começa com o código mesclado.
    /// </summary>
    private static readonly FlowStage MergeWait = S("aguardar-merge-*", "Aguardar o merge (um por PR)", "task", A,
        "Todos os PRs da etapa mesclados (sozinho).", "Dev Test in QA",
        notes: "Automática: entra depois do pedido de aprovação; o Claude não executa nem conclui esta etapa. O PRMake move para " +
               "Dev Test in QA quando o PR da branch de QA mescla.");

    public static readonly IReadOnlyList<FlowDefinition> All =
    [
        // ───────────────────────────────────────────────────────────── Bug
        new()
        {
            Key = "bug-codigo-qa", Type = FlowType.Bug, Title = "Bug com correção de código (com QA no fluxo)",
            When = "Defeito no código de um repositório cujo fluxo tem PR para QA (legado, revamp-frontend).",
            Signals = ["code-fix", "code-data-fix", "PR para a branch de QA", "issue do Sentry"],
            Stages =
            [
                S("impacto-na-base", "Impacto na base", "task", C, "Lista o que mais usa cada ponto tocado (roteiro de regressão)."),
                S("corrigir-*", "Corrigir o código (um por repositório)", "code", C, "Código corrigido e commitado na branch do fluxo."),
                S("validar", "Validar (build, testes, reprodução)", "validation", C, "Build e testes verdes; o defeito não reproduz mais."),
                S("pr-*", "PR (um por repositório)", "pr", C, PrOpened),
                TeamsApproval,
                MergeWait,
                S("mapear-deploy-aws", "Mapear o deploy na AWS", "task", A, "Resumo por ambiente; nunca trava o plano."),
                SentryVerify("ambiente de QA"),
                S("preparar-fechamento", "Preparar o fechamento", "task", C,
                    "Depois do merge: root cause, classificação + Bug Type, resumo PT/EN e Remaining zerado (sem mover o card)."),
                S("validar-qa", "Validar em QA", "validation", U, "A pessoa conclui ao validar em QA (o diálogo oferece mover para Ready for QA)."),
                S("fechar-card", "Fechar o card", "task", C, "Card sem pendências movido para Ready for QA.", "Ready for QA"),
            ],
            Detours = [.. CodeDetours],
            Closing = "Ready for QA (fim do fluxo do dev) — exige root cause, Resolution Type, classificações, Bug Type e Remaining zerado.",
        },
        new()
        {
            Key = "bug-codigo-sem-qa", Type = FlowType.Bug, Title = "Bug com correção de código (sem branch de QA: revamp-backend)",
            When = "Defeito no código de um repositório sem PR para QA (revamp-backend: só development). O PR para development é o " +
                   "que chega ao QA — a correção passa pelo QA como no fluxo com QA (card 79912: nunca direto para Test in Production).",
            Signals = ["code-fix", "revamp-backend", "issue do Sentry"],
            Stages =
            [
                S("impacto-na-base", "Impacto na base", "task", C, "Lista o que mais usa cada ponto tocado."),
                S("corrigir-*", "Corrigir o código (um por repositório)", "code", C, "Código corrigido e commitado na branch do fluxo."),
                S("validar", "Validar (build, testes, reprodução)", "validation", C, "Build e testes verdes; o defeito não reproduz mais."),
                S("pr-*", "PR para development (um por repositório)", "pr", C, PrOpened),
                TeamsApproval,
                S("aguardar-merge-*", "Aguardar o merge (um por PR)", "task", A, "Todos os PRs da etapa mesclados (sozinho).", "Dev Test in QA",
                    notes: "Sem PR para QA no plano, o PRMake move para Dev Test in QA quando todos os PRs (development) mesclam."),
                S("mapear-deploy-aws", "Mapear o deploy na AWS", "task", A, "Resumo por ambiente; nunca trava o plano."),
                SentryVerify("ambiente de QA"),
                S("preparar-fechamento", "Preparar o fechamento", "task", C,
                    "Depois do merge: root cause, classificação + Bug Type, resumo PT/EN e Remaining zerado (sem mover o card)."),
                S("validar-qa", "Validar em QA", "validation", U, "A pessoa conclui ao testar em QA (o diálogo oferece mover para Ready for QA)."),
                S("fechar-card", "Fechar o card", "task", C, "Card sem pendências movido para Ready for QA.", "Ready for QA",
                    notes: "Nunca Test in Production: card com código passa pelo QA (o PRMake recusa o Test in Production pedido pelo Claude)."),
            ],
            Detours = [.. CodeDetours],
            Closing = "Ready for QA (fim do fluxo do dev) — depois da validação em QA pela pessoa; nunca Test in Production com código.",
        },
        new()
        {
            Key = "bug-script-chamado", Type = FlowType.Bug, Title = "Bug de dados resolvido por script via chamado",
            When = "Dados errados ou apagados que só um script no banco do cliente corrige — o script vai para o DBA/SRE por chamado.",
            Signals = ["script-defect", "script-user-action", "script-environment", "restaurar dados", "backup"],
            Stages =
            [
                S("preparar-script-*", "Preparar o script e o texto do chamado", "task", C,
                    "Script com rollback (01_/99_<card>_...sql) e o texto do chamado anexados na etapa do chamado."),
                S("chamado-*", "Chamado (a pessoa abre e acompanha)", "ticket", U,
                    "Chamado marcado como resolvido no menu Chamado — a etapa conclui sozinha. Fechado sem resolução volta para a pessoa."),
                S("validar-chamado-*", "Conferir os dados depois do chamado", "validation", C,
                    "A consulta de validação (somente leitura) confirma que os dados mudaram como o script previa."),
                S("fechar-card", "Fechar o card", "task", C,
                    "Root cause, classificação script-*, resumo PT/EN com a orientação ao cliente, Remaining zerado e Test in Production.",
                    "Test in Production"),
            ],
            Detours = [.. TicketDetours],
            Closing = "Test in Production · classificação script-defect, script-user-action ou script-environment.",
        },
        new()
        {
            Key = "bug-dynamodb-pontual", Type = FlowType.Bug, Title = "Bug de dado errado num item do DynamoDB (correção pontual)",
            When = "A análise encontrou o erro num item salvo no DynamoDB (ex.: filtro avançado salvo com data inválida) — o Claude " +
                   "corrige só aquele item (autorizado em 2026-12-01). Banco SQL continua por script via chamado.",
            Signals = ["DynamoDB", "item salvo inválido", "script-user-action", "script-defect"],
            Stages =
            [
                S("ler-item-dynamodb", "Ler o item e guardar o backup", "task", C,
                    "get-item da chave do erro gravado como evidência (JSON do backup) e o comando de desfazer (put-item com o backup)."),
                S("corrigir-item-dynamodb", "Corrigir só o item do erro", "task", C,
                    "update-item/put-item/delete-item na chave lida, com --condition-expression conferindo o valor lido; nunca em lote, laço ou scan."),
                S("conferir-item-dynamodb", "Conferir a correção", "validation", C,
                    "get-item mostra o valor corrigido e a tela volta a funcionar (print quando houver acesso)."),
                S("fechar-card", "Fechar o card", "task", C, "Root cause, classificação, resumo PT/EN e Test in Production.", "Test in Production"),
            ],
            Detours =
            [
                D("Sem permissão de escrita no DynamoDB nesta máquina", "A etapa espera a pessoa liberar o acesso (\"Já resolvi\") ou vira o fluxo de script via chamado."),
                D("O erro atinge vários itens", "Não é correção pontual: script via chamado (bug-script-chamado), com a lista dos itens e o backup."),
                D("O item mudou entre a leitura e a correção (condição falhou)", "Ler de novo, refazer o backup e corrigir sobre o valor novo."),
                ExtraCheck, Failed,
            ],
            Closing = "Test in Production · classificação script-user-action ou script-defect.",
        },
        new()
        {
            Key = "bug-configuracao", Type = FlowType.Bug, Title = "Bug resolvido por configuração",
            When = "O sistema faz o certo, mas está configurado errado para o cliente (tela de configuração, parâmetro).",
            Signals = ["configuration", "configuration-change-request"],
            Stages =
            [
                S("configurar-*", "Configurar na tela (a pessoa faz)", "task", U,
                    "A pessoa conclui depois de aplicar o passo a passo (ambiente, tela, campo, valor antes/depois)."),
                S("validar-configuracao", "Validar a configuração", "validation", C, "O resultado esperado aparece no ambiente.", optional: true),
                S("fechar-card", "Fechar o card", "task", C, "Classificação configuration, resumo PT/EN e Test in Production.", "Test in Production"),
            ],
            Detours = [ExtraCheck, Failed],
            Closing = "Test in Production · classificação configuration.",
        },
        new()
        {
            Key = "bug-orientacao", Type = FlowType.Bug, Title = "Não é defeito: orientação ao usuário",
            When = "O sistema funciona como deve; o usuário precisa de orientação (uso, regra de negócio).",
            Signals = ["user-education", "user-education-change-request"],
            Stages =
            [
                S("fechar-card", "Fechar o card com a orientação", "task", C,
                    "Resumo PT/EN com a orientação ao cliente (o que aconteceu, o que fazer, passo a passo), classificação e Test in Production.",
                    "Test in Production", notes: "A orientação ao cliente não é etapa: é o resumo não técnico."),
            ],
            Detours = [ExtraCheck],
            Closing = "Test in Production · classificação user-education.",
        },
        new()
        {
            Key = "bug-acesso", Type = FlowType.Bug, Title = "Acesso ou usuário (Cognito, permissões)",
            When = "Usuário sem acesso, login, grupo ou permissão — resolve no Cognito/tela, às vezes com script no banco.",
            Signals = ["Cognito", "acesso", "permissão", "configuration", "script-user-action"],
            Stages =
            [
                S("liberar-acesso", "Liberar o acesso (a pessoa faz)", "task", U, "A pessoa conclui depois de aplicar o passo a passo."),
                S("preparar-script-*", "Preparar o script e o chamado (se mexer no banco)", "task", C, "Script e texto do chamado anexados.", optional: true),
                S("chamado-*", "Chamado (se houver script)", "ticket", U, "Chamado marcado como resolvido.", optional: true),
                S("validar-chamado-*", "Conferir depois do chamado (se houver script)", "validation", C, "A consulta confirma.", optional: true),
                S("fechar-card", "Fechar o card", "task", C, "Classificação, resumo PT/EN e Test in Production.", "Test in Production"),
            ],
            Detours = [.. TicketDetours],
            Closing = "Test in Production · script-*, configuration ou user-education.",
        },
        new()
        {
            Key = "bug-mudanca", Type = FlowType.Bug, Title = "Na verdade é pedido de mudança",
            When = "O comportamento é o especificado; o cliente quer outro (change request ou requisito não mapeado).",
            Signals = ["change-request", "not-mapped-requirement"],
            Stages =
            [
                S("encaminhar-mudanca", "Justificar e encaminhar (a pessoa decide)", "task", U, "A pessoa conclui depois de encaminhar (US, backlog, produto)."),
                S("fechar-card", "Fechar o card", "task", C, "Classificação change-request/not-mapped-requirement e resumo PT/EN."),
            ],
            Detours = [ExtraCheck],
            Closing = "Classificação change-request ou not-mapped-requirement.",
        },
        new()
        {
            Key = "bug-nao-reproduz", Type = FlowType.Bug, Title = "Não reproduz / sem retorno do cliente",
            When = "As tentativas não reproduzem o problema ou faltam dados do cliente.",
            Signals = ["cannot-reproduce", "no-user-feedback", "Sentry sem ocorrências"],
            Stages =
            [
                S("reproduzir", "Tentar reproduzir", "task", C, "Tentativas registradas (ambiente, usuário, passos)."),
                SentryInvestigate with
                {
                    Unblock = "O Sentry confirma (ou não) o erro do cliente: eventos no ambiente e no período do relato, usuário mascarado, URL e o frame."
                },
                S("pedir-informacoes", "Pedir informações ao cliente", "task", U,
                    "A pessoa conclui quando o cliente responder — ou agenda a conferência (0103) para uma data."),
                S("fechar-card", "Fechar o card", "task", C, "Classificação cannot-reproduce/no-user-feedback e resumo PT/EN."),
            ],
            Detours =
            [
                D("O cliente respondeu com dados novos", "Voltar à análise com os dados (etapa pedida antes do fechamento); se reproduzir, o fluxo passa a ser o do tipo de solução."),
                D("O Sentry mostra o erro do cliente, mesmo sem reproduzir (0118)",
                    "Não é \"não reproduz\": voltar à análise com a issue e os eventos (etapa pedida antes do fechamento); o fluxo passa a ser o do tipo de solução."),
                TeamsNotice, ExtraCheck,
            ],
            Closing = "Classificação cannot-reproduce ou no-user-feedback.",
        },
        new()
        {
            Key = "bug-duplicado", Type = FlowType.Bug, Title = "Duplicado",
            When = "O mesmo problema já tem outro card.",
            Signals = ["duplicated"],
            Stages =
            [
                S("vincular-original", "Vincular ao card original (a pessoa confirma)", "task", U, "A pessoa conclui depois de vincular/avisar."),
                S("fechar-card", "Fechar o card", "task", C, "Classificação duplicated e resumo PT/EN citando o original."),
            ],
            Detours = [ExtraCheck],
            Closing = "Classificação duplicated.",
        },
        new()
        {
            Key = "bug-tratamento-pelos-itens", Type = FlowType.Bug, Title = "Bug tratado pelos itens, sem a análise do botão",
            When = "A pessoa já trouxe a análise pronta ou quer um caminho atípico (ex.: paliativo no banco por chamado + correção " +
                   "pontual de código) — o card segue por itens de trabalho, sem plano (0117, card 79155).",
            Signals = ["análise feita fora", "paliativo + correção", "prmake_handling_start"],
            Stages =
            [
                S("comecar-tratamento", "Começar o tratamento (contexto de quem já analisou)", "task", A,
                    "prmake_handling_start com o que a pessoa já sabe — ou o 1º item de tratamento, que já começa sozinho. O botão " +
                    "\"Analisar bug\" some; estimativa inicial e publicar a situação viram sugestões."),
                SentryInvestigate,
                S("itens-da-solucao", "Itens da solução (dados, código, configuração, chamado, PR)", "task", C,
                    "Cada item concluído; a situação do card sai dos itens (chamado, PR, o que espera a pessoa) e cada item " +
                    "concluído sugere lançar horas."),
                SentryVerify("ambiente onde o deploy chegou"),
                S("fechamento-tratamento", "Fechamento do tratamento", "task", C,
                    "Ferramenta fechamento-tratamento (sugerida quando os itens terminam): texto do PRMake e RCA de TODOS os itens, " +
                    "root cause, classificação + Bug Type, resumo PT/EN e Remaining zerado."),
                S("estado-final", "Estado final do card", "task", U,
                    "Ready for QA depois da validação em QA, ou Test in Production com autorização — o fechamento não move o card."),
            ],
            Detours =
            [
                D("A pessoa pede a análise do padrão no meio do caminho",
                    "prmake_analysis_start: a análise parte dos itens já feitos (não refaz) e o card passa a seguir o plano."),
                D("Um item da solução falhou ou foi recusado", "Tentar de novo, pular ou refazer a sub-tarefa no próprio item; o fechamento espera."),
                ExtraCheck,
            ],
            Closing = "Pelo item fechamento-tratamento; o estado final segue a regra do fluxo (Ready for QA / Test in Production).",
        },

        // ───────────────────────────────────────────────────────────── US
        new()
        {
            Key = "us-desenvolvimento", Type = FlowType.Us, Title = "US: melhoria ou novo desenvolvimento",
            When = "User Story de melhoria ou funcionalidade nova (não é de RCA).",
            Signals = ["User Story", "melhoria", "novo desenvolvimento"],
            Stages =
            [
                S("entender-us", "Entender a US e os critérios de aceite", "task", C, "Pedido, regras e critérios de aceite entendidos."),
                S("consultar-base", "Consultar a Base Solvace", "task", C, "Itens da ER (regras, telas, tabelas) que a US toca."),
                S("desenhar-solucao", "Desenhar a solução", "task", C, "Solução por repositório e entregas previstas (backend, frontend, banco, testes)."),
                S("especificar-us", "Especificar a US no DevOps", "task", C,
                    "As 5 seções gravadas nos campos da US (prmake_devops_spec) e conferidas pela pessoa."),
                S("planejar-entregas", "Planejar os itens de trabalho (um por entrega)", "question", U,
                    "A pessoa aprova as entregas: cada uma vira item de trabalho próprio com as sub-tarefas dela."),
                S("implementar-*", "Implementar (um por repositório/entrega)", "code", C, "Código da entrega pronto na branch do fluxo."),
                S("validar", "Validar (build, testes, critérios)", "validation", C, "Build/testes verdes e critérios de aceite atendidos em dev."),
                S("pr-*", "PR (um por repositório)", "pr", C, PrOpened),
                TeamsApproval,
                MergeWait,
                S("validar-qa", "Validar em QA", "validation", U, "A pessoa valida os critérios de aceite em QA.", optional: true,
                    notes: "Só quando o repositório tem PR para QA."),
                S("fechar-card", "Fechar a US", "task", C, "Remaining zerado e a US movida para o estado de pronto.", "Ready for QA"),
            ],
            Detours =
            [
                D("Entrega independente (outro repositório, outro time, outra data)",
                    "Item de trabalho próprio por entrega (prmake_work_item_create, tipo implementation), ligado à US; o plano acompanha."),
                D("Escopo mudou", "Atualizar a especificação (prmake_devops_spec) e ajustar o plano no lugar (prmake_step / add_task); nunca uma versão nova do plano."),
                D("Precisa de script de dados", "Trio preparar-script-* → chamado-* (pessoa) → validar-chamado-*, como no Bug de dados."),
                .. CodeDetours,
            ],
            Closing = "Ready for QA da US (sem classificação de Bug).",
        },

        // ───────────────────────────────────────────────────────────── RCA
        new()
        {
            Key = "rca-bug", Type = FlowType.Rca, Title = "RCA do bug (no PR e no fechamento)",
            When = "Todo Bug com correção: o RCA segue o Modelo do RCA do prompt de Bug (inglês).",
            Signals = ["Bug", "Main Cause", "Modelo do RCA"],
            Stages =
            [
                S("pr-*", "RCA na descrição do PR", "pr", C, "O <RCA> do PR passa na conferência do formato (rca_check)."),
                TeamsApproval,
                MergeWait,
                S("preparar-fechamento", "Root cause no card", "task", C, "Root cause gravado no DevOps a partir do RCA do PR, com classificação e Bug Type."),
                S("fechar-card", "Fechar o card", "task", C, "Card sem pendências no estado final do fluxo."),
            ],
            Detours =
            [
                D("Bug sem código (script, configuração, orientação)", "O RCA vai só no fechamento (root cause), no mesmo Modelo do RCA."),
                D("Módulo revamp com issue no Sentry (0118)",
                    "O RCA usa o Sentry: Impact com desde quando (1ª vez/1ª release) e o alcance (eventos, clientes, ambientes); Main Cause com o frame " +
                    "confirmado no código; o link da issue no Ticket/Modified files. Depois do deploy, \"Conferir o erro no Sentry\" prova a solução."),
                ExtraCheck,
            ],
            Closing = "Root cause no card no Modelo do RCA (Main Cause, Contributing Factors, Impact, Applied Solution, Action/Prevention Plan, Modified files, Ticket).",
        },
        new()
        {
            Key = "rca-us", Type = FlowType.Rca, Title = "US de RCA",
            When = "User Story aberta para tratar a causa raiz de um problema ([RCA] no título ou Requirement Type = RCA).",
            Signals = ["[RCA] no título", "Requirement Type RCA"],
            Stages =
            [
                S("entender-us", "Entender a US e o card de origem", "task", C, "O card de origem (o problema) e a Main Cause identificados."),
                S("implementar-*", "Implementar a prevenção", "code", C, "Código/configuração da ação de prevenção pronto."),
                S("pr-*", "PR (um por repositório)", "pr", C, PrOpened),
                TeamsApproval,
                MergeWait,
                S("validar-qa", "Validar em QA", "validation", U, "A pessoa valida os critérios de aceite em QA."),
                S("fechamento-rca-us", "Fechamento do RCA da US", "task", C,
                    "RCA no Modelo (na US vai como comentário na discussion), classificação, resumo PT/EN, Remaining zerado e Ready for QA.",
                    "Ready for QA"),
            ],
            Detours =
            [
                D("Sem card de origem", "Perguntar à pessoa qual é o problema de origem antes do fechamento; a Main Cause não se inventa."),
                .. CodeDetours,
            ],
            Closing = "Ready for QA da US, com o RCA publicado na discussion (a US não tem o campo de root cause).",
        },
        new()
        {
            Key = "rca-documento", Type = FlowType.Rca, Title = "Documento de RCA (gestão)",
            When = "RCA formal de um incidente para o cliente ou a gestão (documento/PDF), a partir de um épico ou bug.",
            Signals = ["rca-pdf", "rca-doc", "incidente"],
            Stages =
            [
                S("levantar-fatos", "Levantar os fatos e a linha do tempo", "task", C, "Cards, PRs, deploys e a linha do tempo do incidente reunidos."),
                S("redigir-rca", "Redigir o RCA no Modelo", "task", C, "Documento com Main Cause, fatores, impacto, solução e plano de prevenção."),
                S("revisar-rca", "Revisar e aprovar (a pessoa)", "validation", U, "A pessoa aprova o texto (ou pede ajustes)."),
                S("publicar-rca", "Gerar o PDF e publicar", "task", C, "PDF gerado e anexado onde a pessoa pediu."),
            ],
            Detours = [D("A pessoa pediu ajustes", "Refazer a redação (prmake_work_task_redo) e voltar à revisão."), TeamsNotice, ExtraCheck],
            Closing = "Documento aprovado e publicado.",
        },
    ];

    public static FlowDefinition? Find(string key) => All.FirstOrDefault(f => f.Key == key);
}
