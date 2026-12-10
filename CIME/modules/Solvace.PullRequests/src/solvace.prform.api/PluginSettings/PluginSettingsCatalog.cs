using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using solvace.ai.domain.Options;
using solvace.azure.application.Services;
using solvace.azure.domain.Options;
using solvace.executionplans.application.Contracts;
using solvace.knowledge.application.Contracts;
using solvace.knowledge.domain.Entities;
using solvace.knowledge.domain.Reverse;
using solvace.prform.application.Security;
using solvace.prform.application.Teams;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Enums;
using solvace.prform.Execution;
using solvace.prform.Knowledge;
using solvace.prform.Promotion;
using solvace.prform.Skills;

namespace solvace.prform.PluginSettings;

/// <summary>
/// 0086: catálogo das chaves de plugin — fonte única do "o que é cada chave": plugin onde fica, seção, grupo, rótulo,
/// ajuda, tipo de editor, padrão (o MESMO de reserva que o código usa), opções, variáveis, quem lê e se está obsoleta.
/// Só descreve: os valores continuam onde estão (mesmo plugin, mesma chave, mesmo formato). Chave nova no código =
/// entrada nova aqui no mesmo PR (os testes conferem o formato).
/// </summary>
public static class PluginSettingsCatalog
{
    // ------------------------------------------------------------------ plugins
    public static readonly SettingPluginRef Skills = new(SkillsConfigurationKeys.PluginName);
    public static readonly SettingPluginRef Ai = new(AIConfigurationKeys.PluginName);
    public static readonly SettingPluginRef DevOps = new("AzureDevOps Configurations");            // AzureService.PluginName
    public static readonly SettingPluginRef Knowledge = new(KnowledgeCenterConfigurationKeys.PluginName);
    public static readonly SettingPluginRef GitHub = new("Github Configurations");                 // GitHubService.PluginName
    public static readonly SettingPluginRef Teams = new(TeamsApprovalService.PluginName);
    public static readonly SettingPluginRef RealTime = new("Realtime Configurations");             // PluginRealTimeOptionsProvider
    public static readonly SettingPluginRef Claude = new("Claude Plugin");                         // "{Provider} Plugin" (PluginAIService)
    public static readonly SettingPluginRef Gemini = new("Gemini Plugin");
    public static readonly SettingPluginRef OpenAI = new("OpenAI Plugin");
    public static readonly SettingPluginRef Copilot = new("Copilot Plugin");
    /// <summary>Plugin 9 — o front acha pelo id (repositórios/branches da tela de PR).</summary>
    public static readonly SettingPluginRef PullRequest = new("PullRequest", EPlugin.PULLREQUEST);
    /// <summary>Plugin 11 — o ImageController acha pelo id (Cloudinary).</summary>
    public static readonly SettingPluginRef Bucket = new("Cloudinary", EPlugin.BUCKET_IMAGE);
    /// <summary>0118: Sentry (pessoal e opcional — o token é de cada pessoa).</summary>
    public static readonly SettingPluginRef Sentry = new(solvace.prform.Sentry.SentryConfigurationKeys.PluginName);
    /// <summary>0125: sessão (inatividade e oferta da biometria) — vale para todos.</summary>
    public static readonly SettingPluginRef Session = new(solvace.prform.Session.SessionConfigurationKeys.PluginName);

    // Antes das listas abaixo: inicializadores estáticos rodam na ordem do arquivo e os padrões usam estas opções.
    private static readonly JsonSerializerOptions CompactJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions CompactCamelJson = new(CompactJson) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly JsonSerializerOptions IndentedJson = new(CompactJson) { WriteIndented = true };

    // ------------------------------------------------------------------ seções
    public static IReadOnlyList<SettingSectionDef> Sections { get; } =
    [
        new("devops", "Azure DevOps", "view_kanban", "Conexão com o Azure DevOps, campos do card, estados para onde o PRMake move o card e opções de classificação.",
        [
            new("conexao", "Conexão", "Organização, projeto e o token de acesso (cada pessoa usa o próprio token)."),
            new("campos", "Campos do card", "Nomes dos campos do work item que o PRMake lê e grava. Só mude se o processo do DevOps mudar."),
            new("estados", "Estados e movimentos", "Para onde o card vai em cada ação (Ready for QA, Dev Test in QA, Test in Production) e o que acontece sozinho."),
            new("classificacao", "Classificação", "Opções de classificação oferecidas ao fechar o card.")
        ]),
        new("sla", "SLA dos cards", "timer", "Prazo máximo de cada card (em dias úteis) por quem abriu e pela severidade, e as cores grave/atenção/ok no board da Mesa, no card aberto e na Bancada.",
        [
            new("regras", "Prazos e cores", "Prazo máximo em dias úteis por quem abriu o bug (cliente × time interno) e severidade, e quando o card fica grave, em atenção ou ok."),
            new("contagem", "Como conta", "De onde vêm quem abriu, a severidade e a data de abertura, quando o prazo para e os feriados.")
        ]),
        new("branches", "Branches e PRs", "account_tree", "Nomes de branch, commit e título do PR, fluxo por área e repositório, a tela de PR e a promoção em lote.",
        [
            new("padroes", "Padrões de nome", "Como as skills e o PRMake montam nomes de branch, commit e título de PR."),
            new("fluxo", "Fluxo por área e repositório", "Qual fluxo (produção ou release) vale para o card e quais PRs cada tipo de repositório recebe."),
            new("tela-pr", "Tela de PR", "Repositórios e branches de destino oferecidos na tela de PR."),
            new("promocao", "Promoção em lote", "Destinos e nomes de branch da promoção de PRs para release/hotfix.")
        ]),
        new("analise", "Análise e correção", "fact_check", "Etapas padrão dos planos, travas que impedem concluir uma etapa sem a prova certa e os testes locais da correção.",
        [
            new("etapas", "Etapas padrão", "Etapas com que o plano de análise nasce (bug e User Story)."),
            new("travas", "Travas", "Etapas que só concluem com a Base Solvace consultada, o código citado fotografado ou as evidências abertas."),
            new("testes", "Testes locais", "Como a correção roda os testes antes de abrir o PR.")
        ]),
        new("executor", "Executor e modelos", "smart_toy", "Modelos do Claude Code usados pelo executor (prmake-agent) e como ele executa.",
        [
            new("modelos", "Modelos", "Apelido (opus, sonnet, haiku = sempre a versão mais nova) ou id do modelo; vazio = o padrão da máquina."),
            new("execucao", "Execução", "Sessões e execuções simultâneas.")
        ]),
        new("itens", "Itens de trabalho", "checklist", "Tipos de sub-tarefa e modelos prontos dos itens de trabalho (Bancada do card).",
        [
            new("tipos", "Tipos de item e de sub-tarefa", "Os tipos de item, o que cada sub-tarefa faz e quem executa."),
            new("modelos", "Modelos de item", "Itens prontos para criar com um clique."),
            new("validacao", "Validação em ambiente", "Ambientes onde o Claude valida a demanda com prints (URL, usuário padrão, banco, somente leitura)."),
            new("aws", "Deploy na AWS", "Ambientes da aba AWS (esteiras por ambiente e se o código do card já está em cada um) e o acompanhamento do deploy em andamento."),
            new("mesa", "Mesa de gestão", "Histórias e bugs escritos na Mesa de gestão e como viram card no DevOps.")
        ]),
        new("assistente", "Assistente e horas", "schedule", "Sugestões do assistente do card (estimativa inicial, lançar horas, publicar resumos) e as médias de horas do time.",
        [
            new("assistente", "Assistente do card", "Liga o assistente e define quando ele sugere lançar horas."),
            new("estimativa", "Estimativa inicial", "Horas gravadas no card quando a estimativa inicial é aplicada.")
        ]),
        new("ia", "IA do servidor", "psychology", "Qual provedor de IA o PRMake usa nas ações do servidor e a configuração de cada um. Cada pessoa usa a própria chave.",
        [
            new("provedor", "Provedor", "O provedor ativo."),
            new("claude", "Claude (Anthropic)", "Configuração do provedor Claude."),
            new("gemini", "Gemini (Google)", "Configuração do provedor Gemini."),
            new("openai", "OpenAI", "Configuração do provedor OpenAI."),
            new("copilot", "Copilot", "Configuração do provedor Copilot."),
            new("custos", "Custos", "Preços usados para estimar o custo de cada ação de IA.")
        ]),
        new("prompts", "Prompts e modelos de texto", "edit_note", "Textos que a IA segue para gerar PR, resumo e passagem de conhecimento.",
        [
            new("pr", "Pull Request", "Prompts da descrição do PR e do RCA."),
            new("devops", "Resumo no DevOps", "Resumo não técnico postado na discussion do card."),
            new("handover", "Passagem de conhecimento", "Modelo do formulário de handover."),
            new("provedor", "Instruções do provedor", "Instruções fixas enviadas em toda chamada de IA (system prompt)."),
            new("especialistas", "Especialistas e Pergunte", "Orientações a mais que entram no pedido de cada especialista e do Pergunte (0112)."),
            new("textos", "Textos gerados", "Regras do \"Gerar de novo com IA\" dos Textos gerados do card (0112).")
        ]),
        new("engenharia-reversa", "Engenharia reversa", "manage_search", "Aprovação, cobertura, geração e fontes da engenharia reversa (Base Solvace).",
        [
            new("aprovacao", "Aprovação e cobertura", "Quem aprova, o que é exigido para o módulo contar como completo e o que a engenharia reversa substitui."),
            new("geracao", "Geração", "Como a skill gera os documentos."),
            new("fontes", "Fontes", "Banco de referência, traduções, infraestrutura e palavras ignoradas no glossário.")
        ]),
        new("knowledge", "Knowledge Center", "menu_book", "De onde as skills leem as regras de negócio do Knowledge Center e o filtro dos artigos.",
        [
            new("ambiente", "Ambiente", "Qual ambiente do Knowledge Center vale e onde fica cada um."),
            new("filtro", "Filtro", "Regras extras para deixar artigos de teste de fora (somadas ao filtro fixo do código)."),
            new("sync", "Sincronização", "Quando a skill faz a carga completa.")
        ]),
        new("tradutor", "Tradutor", "translate", "Tradutor da barra do topo: quanto pode ser traduzido por mês e quanto já foi.",
        [
            new("limite", "Limite do mês", "O Google cobra pelos caracteres enviados: os primeiros 500.000 do mês são grátis e depois US$ 20 por milhão. Tradução repetida não conta.")
        ]),
        // 0122: grupos do Teams (cadastro em Grupos do Teams) — o envio automático nos fluxos e o layout do pedido de aprovação.
        new("teams", "Teams", "forum", "Envios automáticos nos fluxos e a mensagem do pedido de aprovação de PR. Os grupos e os modelos de mensagem ficam em Grupos do Teams.",
        [
            new("automatico", "Envios automáticos nos fluxos", "Cada PR aberto pelo PRMake ganha, logo depois, a sub-tarefa \"Pedir aprovação no Teams\" para o grupo escolhido (o grupo de cada sub-tarefa pode ser trocado antes do envio)."),
            new("aprovacao", "Mensagem do pedido de aprovação", "Layout fixo do pedido de aprovação de PR (o botão \"Pedir aprovação no Teams\" e a sub-tarefa automática).")
        ]),
        // 0125: sessão encerrada por inatividade e a oferta de entrar com biometria (Touch ID, Face ID, digital, Windows Hello).
        new("sessao", "Sessão e acesso", "lock_clock", "Quanto tempo parado até o PRMake encerrar a sessão e se o PRMake oferece entrar com a biometria do aparelho.",
        [
            new("inatividade", "Inatividade", "Sem uso (mouse, teclado, toque) por esse tempo em nenhuma aba, a sessão encerra e a pessoa entra de novo. Atualizações automáticas da tela não contam como uso."),
            new("biometria", "Entrar com biometria", "Depois de entrar com senha num aparelho com Touch ID, Face ID, digital ou Windows Hello, o PRMake pergunta se a pessoa quer usar a biometria nas próximas vezes.")
        ]),
        new("integracoes", "Integrações", "hub", "GitHub, Sentry, Teams, tempo real e o serviço de imagens.",
        [
            new("github", "GitHub", "Organização, repositório e token do GitHub."),
            new("sentry", "Sentry", "Leitura dos erros dos módulos revamp (só leitura, com o token de cada pessoa): organização, projetos por módulo e ambientes."),
            new("teams", "Teams", "Workflow pessoal do Teams (Minhas integrações) — usado no pedido de aprovação quando nenhum grupo do Teams está escolhido."),
            new("tempo-real", "Tempo real", "Origens aceitas pelo canal de tempo real."),
            new("imagens", "Imagens", "Credenciais do Cloudinary (fotos de perfil).")
        ])
    ];

    // ------------------------------------------------------------------ chaves
    private static readonly string[] Api = [SettingReaders.Api];
    private static readonly string[] Sk = [SettingReaders.Skills];
    private static readonly string[] Fe = [SettingReaders.Front];
    private static readonly string[] ApiSk = [SettingReaders.Api, SettingReaders.Skills];
    private static readonly string[] ApiFe = [SettingReaders.Api, SettingReaders.Front];
    private static readonly string[] ApiEx = [SettingReaders.Api, SettingReaders.Executor];
    private static readonly string[] ApiSkFe = [SettingReaders.Api, SettingReaders.Skills, SettingReaders.Front];
    private static readonly string[] FeSk = [SettingReaders.Front, SettingReaders.Skills];
    private static readonly string[] ApiSkEx = [SettingReaders.Api, SettingReaders.Skills, SettingReaders.Executor];

    private static readonly string[] AnalysisStepSources =
    [
        $"{SkillsConfigurationKeys.PluginName}:{SkillsConfigurationKeys.AnalysisDefaultSteps}",
        $"{SkillsConfigurationKeys.PluginName}:{SkillsConfigurationKeys.UsAnalysisDefaultSteps}"
    ];

    private static readonly SettingOption[] ClaudeCodeModels =
    [
        new("opus", "Opus (o mais capaz)"),
        new("sonnet", "Sonnet (equilíbrio)"),
        new("haiku", "Haiku (o mais rápido)")
    ];

    /// <summary>0102: <c>--effort</c> do Claude Code.</summary>
    private static readonly SettingOption[] ClaudeCodeEfforts =
    [
        new("low", "Baixo (mais rápido)"),
        new("medium", "Médio"),
        new("high", "Alto"),
        new("xhigh", "Muito alto"),
        new("max", "Máximo")
    ];

    private static readonly SettingColumn[] StepColumns =
    [
        new("key", "Chave", SettingTypes.Text, Required: true, Width: "sm"),
        new("title", "Título", SettingTypes.Text, Required: true, Width: "md"),
        new("description", "Descrição", SettingTypes.Textarea, Width: "lg"),
        new("kind", "Tipo", SettingTypes.Enum, Options: [new("", "Etapa normal"), new("question", "Pergunta ao usuário")], Width: "sm",
            AllowCustom: true)
    ];

    private static readonly SettingVariable[] TeamsVariables =
    [
        new("cardNumber", "número do card", "77434"),
        new("prNumber", "número do PR no GitHub", "1523"),
        new("prTitle", "título do PR", "AB#77434 QA"),
        new("prUrl", "link do PR", "https://github.com/solvace/edv-solvace/pull/1523"),
        new("repository", "repositório", "edv-solvace"),
        new("branch", "branch do PR", "hotfix/77434-qa"),
        new("targetBranch", "branch de destino", "qa"),
        new("author", "quem pediu a aprovação", "Maria Silva"),
        new("status", "situação do PR", "open")
    ];

    public static IReadOnlyList<SettingDef> Fields { get; } = Build();

    private static List<SettingDef> Build() =>
    [
        // ============================================================== Tradutor (0120)
        new() { Section = "tradutor", Group = "limite", Plugin = Skills, Key = SkillsConfigurationKeys.TranslatorMonthlyCharLimit, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Limite de caracteres por mês",
            Help = "Ao chegar no limite, o tradutor avisa e para até o mês seguinte. 500.000 = só a cota grátis do Google. 0 desliga o tradutor.",
            Default = solvace.prform.Translation.TranslationService.DefaultMonthlyCharLimit.ToString(CultureInfo.InvariantCulture), Min = 0, Max = 100_000_000, Unit = "caracteres" },

        // ============================================================== Azure DevOps — Conexão
        new() { Section = "devops", Group = "conexao", Plugin = DevOps, Key = "Organization", Type = SettingTypes.Text, ReadBy = ApiFe,
            Label = "Organização", Help = "Nome da organização no Azure DevOps (o que vem depois de dev.azure.com/)." },
        new() { Section = "devops", Group = "conexao", Plugin = DevOps, Key = "Project", Type = SettingTypes.Text, ReadBy = ApiFe,
            Label = "Projeto", Help = "Projeto do Azure DevOps onde ficam os cards." },
        new() { Section = "devops", Group = "conexao", Plugin = DevOps, Key = "ApiVersion", Type = SettingTypes.Text, ReadBy = Api, Advanced = true,
            Label = "Versão da API", Help = "Versão da API REST do Azure DevOps (ex.: 7.1). Só mude com orientação técnica.",
            Options = [new("7.1", "7.1")], AllowCustom = true },
        new() { Section = "devops", Group = "conexao", Plugin = DevOps, Key = "PersonalAccessToken", Type = SettingTypes.Secret, ReadBy = Api,
            Label = "Personal Access Token (PAT)",
            Help = "Token do Azure DevOps (User settings → Personal access tokens, escopo Work Items: Read & write). Em uso pessoal, cada pessoa preenche o seu em Minhas integrações." },

        // ============================================================== Azure DevOps — Campos do card
        new() { Section = "devops", Group = "campos", Plugin = DevOps, Key = AzureDevOpsFieldKeys.ResolutionType, Type = SettingTypes.Text, ReadBy = ApiSk,
            Label = "Campo: Resolution Type", Help = "Nome de referência do campo no work item.", Default = AzureDevOpsFieldKeys.Defaults[AzureDevOpsFieldKeys.ResolutionType] },
        new() { Section = "devops", Group = "campos", Plugin = DevOps, Key = AzureDevOpsFieldKeys.GeneralClassification, Type = SettingTypes.Text, ReadBy = ApiSk,
            Label = "Campo: General Classification", Help = "Nome de referência do campo no work item.", Default = AzureDevOpsFieldKeys.Defaults[AzureDevOpsFieldKeys.GeneralClassification] },
        new() { Section = "devops", Group = "campos", Plugin = DevOps, Key = AzureDevOpsFieldKeys.Classification, Type = SettingTypes.Text, ReadBy = ApiSk,
            Label = "Campo: Classification", Help = "Nome de referência do campo no work item.", Default = AzureDevOpsFieldKeys.Defaults[AzureDevOpsFieldKeys.Classification] },
        new() { Section = "devops", Group = "campos", Plugin = DevOps, Key = AzureDevOpsFieldKeys.BugType, Type = SettingTypes.Text, ReadBy = ApiSk,
            Label = "Campo: Bug Type", Help = "Nome de referência do campo no Bug (picklist). Os valores aceitos vêm do próprio DevOps; Bug sem ele fica com pendência.",
            Default = AzureDevOpsFieldKeys.Defaults[AzureDevOpsFieldKeys.BugType] },
        new() { Section = "devops", Group = "campos", Plugin = DevOps, Key = AzureDevOpsFieldKeys.RemainingWork, Type = SettingTypes.Text, ReadBy = ApiSk,
            Label = "Campo: Remaining Work", Help = "Horas restantes do card.", Default = AzureDevOpsFieldKeys.Defaults[AzureDevOpsFieldKeys.RemainingWork] },
        new() { Section = "devops", Group = "campos", Plugin = DevOps, Key = AzureDevOpsFieldKeys.OriginalEstimate, Type = SettingTypes.Text, ReadBy = ApiSk,
            Label = "Campo: Original Estimate", Help = "Estimativa original do card.", Default = AzureDevOpsFieldKeys.Defaults[AzureDevOpsFieldKeys.OriginalEstimate] },
        new() { Section = "devops", Group = "campos", Plugin = DevOps, Key = AzureDevOpsFieldKeys.CompletedWork, Type = SettingTypes.Text, ReadBy = ApiSk,
            Label = "Campo: Completed Work", Help = "Horas já lançadas no card.", Default = AzureDevOpsFieldKeys.Defaults[AzureDevOpsFieldKeys.CompletedWork] },
        new() { Section = "devops", Group = "campos", Plugin = DevOps, Key = AzureDevOpsFieldKeys.RootCauseFieldPath, Type = SettingTypes.Text, ReadBy = ApiSk,
            Label = "Campo do Root Cause (caminho)", Help = "Onde o RCA é gravado no card, no formato /fields/<campo>.",
            Default = AzureDevOpsFieldKeys.Defaults[AzureDevOpsFieldKeys.RootCauseFieldPath] },
        new() { Section = "devops", Group = "campos", Plugin = DevOps, Key = AzureDevOpsFieldKeys.UserStorySpecFields, Type = SettingTypes.Map, ReadBy = ApiSk,
            Label = "Especificação da User Story",
            Help = "Seções da especificação (refinamento) → campo do work item, na ordem do formulário. A análise grava cada seção no seu campo (prmake_devops_spec); o título da seção é o que vai no documento, o rótulo do formulário pode ser outro.",
            MapKeyLabel = "Seção", MapValueLabel = "Campo", MapValueType = SettingTypes.Text,
            Default = Compact(AzureDevOpsFieldKeys.DefaultUserStorySpecFieldsJson) },
        new() { Section = "devops", Group = "campos", Plugin = DevOps, Key = "TitleFieldName", Type = SettingTypes.Text, ReadBy = Fe,
            Label = "Campo do título", Help = "Campo do work item com o título do card (lido pela tela de PR). Vazio = o título padrão do DevOps." },
        new() { Section = "devops", Group = "campos", Plugin = DevOps, Key = "RetroStepsFieldName", Type = SettingTypes.Text, ReadBy = Fe,
            Label = "Campo dos passos para reproduzir", Help = "Campo do work item com os Repro Steps (lido pela tela de PR).",
            Default = "Microsoft.VSTS.TCM.ReproSteps" },

        // ============================================================== Azure DevOps — Estados e movimentos
        new() { Section = "devops", Group = "estados", Plugin = Ai, Key = AIConfigurationKeys.BugReadyForQaState, Type = SettingTypes.Text, ReadBy = Api,
            Label = "Ready for QA: estado do card", Help = "Estado para onde o bug vai ao ser liberado para o QA (ex.: In Development (done)). Vazio = a ação fica indisponível." },
        new() { Section = "devops", Group = "estados", Plugin = Ai, Key = AIConfigurationKeys.UserStoryReadyForQaState, Type = SettingTypes.Text, ReadBy = Api,
            Label = "Ready for QA da User Story: estado do card",
            Help = "Estado para onde a User Story (US de RCA) vai no fechamento, depois da validação em QA, da classificação e do Remaining zerado.",
            Default = solvace.azure.application.Services.DevOpsActionsService.DefaultUserStoryReadyForQaState },
        new() { Section = "devops", Group = "estados", Plugin = Ai, Key = AIConfigurationKeys.BugDevTestInQaState, Type = SettingTypes.Text, ReadBy = Api,
            Label = "Dev Test in QA: estado do card", Help = "Estado do card enquanto o dev valida a correção em QA (ex.: In Development (doing))." },
        new() { Section = "devops", Group = "estados", Plugin = Ai, Key = AIConfigurationKeys.BugDevTestInQaColumn, Type = SettingTypes.Text, ReadBy = Api,
            Label = "Dev Test in QA: coluna do board", Help = "Coluna do board junto com o estado (ex.: Dev Test in QA). Vazio = só muda o estado." },
        new() { Section = "devops", Group = "estados", Plugin = Skills, Key = SkillsConfigurationKeys.AutoDevTestInQa, Type = SettingTypes.Bool, ReadBy = Api,
            Label = "Mover para Dev Test in QA sozinho", Help = "Quando o PR da branch de QA é mesclado, o card vai sozinho para Dev Test in QA.",
            Default = Bool(ExecutionQaSettings.Default.AutoDevTestInQa) },
        new() { Section = "devops", Group = "estados", Plugin = Skills, Key = SkillsConfigurationKeys.QaBranchPattern, Type = SettingTypes.List, ListFormat = "csv", ReadBy = Api,
            Label = "Branches de QA", Help = "Branches de destino que contam como QA. Termine com * para valer como prefixo (qa* = qa, qa2, qa-edge…).",
            Default = string.Join(",", ExecutionQaSettings.Default.QaBranches) },
        new() { Section = "devops", Group = "estados", Plugin = Skills, Key = SkillsConfigurationKeys.SituationPostToDevOps, Type = SettingTypes.Bool, ReadBy = Api,
            Label = "Publicar a situação do card no DevOps", Help = "O resumo da situação (chamado, PR, QA) vai sozinho para a discussion do card, sempre no mesmo comentário. Cada pessoa pode desligar para si.",
            Default = Bool(ExecutionQaSettings.Default.PostSituationToDevOps) },
        new() { Section = "devops", Group = "estados", Plugin = Ai, Key = AIConfigurationKeys.BugTestInProductionRequiredArea, Type = SettingTypes.Text, ReadBy = Api,
            Label = "Test in Production: área exigida", Help = "O card só pode ir para Test in Production se estiver nesta área. Vazio = qualquer área." },
        new() { Section = "devops", Group = "estados", Plugin = Ai, Key = AIConfigurationKeys.BugTestInProductionArea, Type = SettingTypes.Text, ReadBy = Api,
            Label = "Test in Production: área de destino", Help = "Área para onde o card vai. Área ou estado vazios = a ação fica indisponível." },
        new() { Section = "devops", Group = "estados", Plugin = Ai, Key = AIConfigurationKeys.BugTestInProductionState, Type = SettingTypes.Text, ReadBy = Api,
            Label = "Test in Production: estado de destino", Help = "Estado para onde o card vai." },
        new() { Section = "devops", Group = "estados", Plugin = Ai, Key = AIConfigurationKeys.BugTestInProductionColumn, Type = SettingTypes.Text, ReadBy = Api,
            Label = "Test in Production: coluna do board",
            Help = "Coluna do board junto com o estado (ex.: estado Test QA na coluna QA Done). Vazio = só muda o estado." },
        new() { Section = "devops", Group = "estados", Plugin = Ai, Key = AIConfigurationKeys.BugTestInProductionComment, Type = SettingTypes.Textarea, ReadBy = Api,
            Label = "Test in Production: comentário", Help = "Comentário postado no card ao mover. Vazio = sem comentário." },

        // ============================================================== Azure DevOps — Classificação
        new() { Section = "devops", Group = "classificacao", Plugin = Ai, Key = AIConfigurationKeys.BugClassificationPresets, Type = SettingTypes.Table, ReadBy = Api,
            Label = "Opções de classificação",
            Help = "Combinações oferecidas ao classificar o card. Resolution Type, General Classification e Classification precisam ser valores que existem no DevOps; o padrão (A–H) é o da skill analisar-bug. Vazio = as opções do código.",
            Columns =
            [
                new("key", "Chave", SettingTypes.Text, Required: true, Width: "sm"),
                new("label", "Rótulo", SettingTypes.Text, Width: "md"),
                new("resolutionType", "Resolution Type", SettingTypes.Text, Required: true, Width: "md"),
                new("generalClassification", "General Classification", SettingTypes.Text, Required: true, Width: "md"),
                new("classification", "Classification", SettingTypes.Text, Required: true, Width: "lg"),
                new("pattern", "Padrão", SettingTypes.Text, Width: "sm")
            ],
            Default = Compact(DevOpsActionsService.DefaultClassificationPresets, camelCase: true) },

        // ============================================================== SLA dos cards (0105)
        new() { Section = "sla", Group = "regras", Plugin = DevOps, Key = CardSlaKeys.Enabled, Type = SettingTypes.Bool, ReadBy = Api,
            Label = "Mostrar o SLA", Help = "Selo do SLA no board da Mesa, no card aberto e na Bancada.", Default = Bool(true) },
        new() { Section = "sla", Group = "regras", Plugin = DevOps, Key = CardSlaKeys.Rules, Type = SettingTypes.Table, ReadBy = Api,
            Label = "Prazo máximo (dias úteis)",
            Help = "Uma linha por quem abriu × severidade. A severidade casa com o valor do DevOps com ou sem o número (Critical = 1 - Critical). Card sem linha = sem SLA.",
            Columns =
            [
                new("origin", "Quem abriu", SettingTypes.Enum, Required: true, Width: "md",
                    Options: [new(CardSlaSettings.Client, "Cliente"), new(CardSlaSettings.Internal, "Time interno")]),
                new("severity", "Severidade", SettingTypes.Enum, Required: true, Width: "md", AllowCustom: true,
                    Options: [new("1 - Critical", "Critical"), new("2 - High", "High"), new("3 - Medium", "Medium"), new("4 - Low", "Low")]),
                new("days", "Prazo (d.u.)", SettingTypes.Number, Required: true, Width: "sm")
            ],
            Default = Compact(CardSlaSettings.DefaultRulesJson) },
        new() { Section = "sla", Group = "regras", Plugin = DevOps, Key = CardSlaKeys.GraveMaxDays, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Grave: faltando até", Help = "Card com este tanto de dias úteis ou menos até o prazo (ou já vencido) fica vermelho.",
            Default = CardSlaSettings.DefaultGraveMaxDays.ToString(), Min = 0, Max = 365, Unit = "d.u." },
        new() { Section = "sla", Group = "regras", Plugin = DevOps, Key = CardSlaKeys.AttentionMaxDays, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Atenção: faltando até", Help = "Acima do grave e até este tanto de dias úteis = amarelo; acima = ok (verde).",
            Default = CardSlaSettings.DefaultAttentionMaxDays.ToString(), Min = 0, Max = 365, Unit = "d.u." },
        new() { Section = "sla", Group = "contagem", Plugin = DevOps, Key = CardSlaKeys.WorkItemTypes, Type = SettingTypes.List, ListFormat = "csv", ReadBy = Api,
            Label = "Tipos de card com SLA", Default = CardSlaSettings.DefaultWorkItemTypes },
        new() { Section = "sla", Group = "contagem", Plugin = DevOps, Key = CardSlaKeys.OriginField, Type = SettingTypes.Text, ReadBy = Api,
            Label = "Campo de quem abriu", Help = "Campo do card que diz quem encontrou o bug (Found by).", Default = CardSlaSettings.DefaultOriginField },
        new() { Section = "sla", Group = "contagem", Plugin = DevOps, Key = CardSlaKeys.InternalValues, Type = SettingTypes.List, ListFormat = "csv", ReadBy = Api,
            Label = "Valores do time interno", Help = "Valores do campo de quem abriu que contam como time interno; qualquer outro (ou vazio) = cliente.",
            Default = CardSlaSettings.DefaultInternalValues },
        new() { Section = "sla", Group = "contagem", Plugin = DevOps, Key = CardSlaKeys.SeverityField, Type = SettingTypes.Text, ReadBy = Api,
            Label = "Campo da severidade", Default = CardSlaSettings.DefaultSeverityField },
        new() { Section = "sla", Group = "contagem", Plugin = DevOps, Key = CardSlaKeys.StartFields, Type = SettingTypes.List, ListFormat = "csv", ReadBy = Api,
            Label = "Data de abertura", Help = "Campos de data, na ordem: o primeiro preenchido é o início do prazo (Creation Date vem do HubSpot; Created Date é a do DevOps).",
            Default = CardSlaSettings.DefaultStartFields },
        new() { Section = "sla", Group = "contagem", Plugin = DevOps, Key = CardSlaKeys.StopStates, Type = SettingTypes.List, ListFormat = "csv", ReadBy = Api,
            Label = "Estados em que o prazo para", Help = "Card nestes estados para de contar no dia em que entrou neles e mostra Cumprido ou Estourado.",
            Default = CardSlaSettings.DefaultStopStates },
        new() { Section = "sla", Group = "contagem", Plugin = DevOps, Key = CardSlaKeys.Holidays, Type = SettingTypes.List, ListFormat = "csv", ReadBy = Api,
            Label = "Feriados", Help = "Datas fora da contagem de dias úteis, no formato aaaa-mm-dd (ex.: 2026-12-25). Sábado e domingo já ficam de fora." },
        new() { Section = "sla", Group = "contagem", Plugin = DevOps, Key = CardSlaKeys.TimeZone, Type = SettingTypes.Text, ReadBy = Api, Advanced = true,
            Label = "Fuso horário", Help = "Fuso em que o dia vira (id IANA).", Default = CardSlaSettings.DefaultTimeZone },

        // ============================================================== Branches e PRs — Padrões de nome
        new() { Section = "branches", Group = "padroes", Plugin = Skills, Key = SkillsConfigurationKeys.BranchNamePattern, Type = SettingTypes.Pattern, ReadBy = ApiSk,
            Label = "Nome da branch de correção (Bug)", Help = "Branch principal de um card do tipo Bug.", Default = "hotfix/{card}",
            Variables = [new("card", "número do card", "77434")] },
        new() { Section = "branches", Group = "padroes", Plugin = Skills, Key = SkillsConfigurationKeys.BranchNamePatternUserStory, Type = SettingTypes.Pattern, ReadBy = ApiSk,
            Label = "Nome da branch da User Story", Help = "Branch principal de um card do tipo User Story (feature/, nunca hotfix/).", Default = "feature/{card}",
            Variables = [new("card", "número do card", "77988")] },
        new() { Section = "branches", Group = "padroes", Plugin = Skills, Key = SkillsConfigurationKeys.BranchSuffixByTarget, Type = SettingTypes.Map, ReadBy = ApiSk,
            Label = "Sufixo da branch por destino",
            Help = "Branch de trabalho de cada destino = branch principal + sufixo (release-version → -rv = hotfix/77434-rv). Destino sem sufixo vira -<destino>.",
            MapKeyLabel = "Destino", MapValueLabel = "Sufixo", MapValueType = SettingTypes.Text, Default = Compact(BranchRules.DefaultSuffixesJson) },
        new() { Section = "branches", Group = "padroes", Plugin = Skills, Key = SkillsConfigurationKeys.CommitMessagePattern, Type = SettingTypes.Pattern, ReadBy = ApiSk,
            Label = "Mensagem de commit", Default = "AB#{card} {summary}",
            Variables = [new("card", "número do card", "77434"), new("summary", "resumo da alteração", "corrige o filtro de datas")] },
        new() { Section = "branches", Group = "padroes", Plugin = Skills, Key = SkillsConfigurationKeys.PrTitlePattern, Type = SettingTypes.Pattern, ReadBy = ApiSk,
            Label = "Título do PR", Default = "AB#{card} {TARGET}",
            Variables = [new("card", "número do card", "77434"), new("TARGET", "destino em maiúsculas", "QA"), new("target", "destino como está", "qa")] },
        new() { Section = "branches", Group = "padroes", Plugin = Skills, Key = SkillsConfigurationKeys.DefaultRepository, Type = SettingTypes.Text, ReadBy = ApiSk,
            Label = "Repositório padrão", Help = "Usado quando a pasta não tem git remote (ex.: edv-solvace). Vazio = a skill pede o repositório." },

        // ============================================================== Branches e PRs — Fluxo
        new() { Section = "branches", Group = "fluxo", Plugin = Skills, Key = SkillsConfigurationKeys.BranchFlowByArea, Type = SettingTypes.Table, ReadBy = ApiSk,
            Label = "Fluxo pela área do card",
            Help = "A primeira linha cuja área está contida na área do card decide o fluxo. Nenhuma casou = a skill pergunta.",
            Columns =
            [
                new("areaContains", "Área contém", SettingTypes.Text, Required: true, Width: "lg"),
                new("flow", "Fluxo", SettingTypes.Enum, Required: true, Options: [new("producao", "Produção"), new("release", "Release")], Width: "sm",
                    AllowCustom: true) // fluxo novo = chave nova em BranchStrategy.flows
            ] },
        new() { Section = "branches", Group = "fluxo", Plugin = Skills, Key = SkillsConfigurationKeys.BranchStrategy, Type = SettingTypes.Json, JsonRoot = "object", ReadBy = ApiSkEx,
            Label = "Estratégia de branches por tipo de repositório",
            Help = "repositories: [{match, kind}] diz o tipo de cada repositório; flows: {fluxo: {tipo: {base | baseOptions, askBase, prs: [{suffix, from?, target}]}}} diz de onde a branch sai e para onde vão os PRs. {base} = a base escolhida.",
            MultilineHint = true },

        // ============================================================== Branches e PRs — Tela de PR (plugin 9)
        new() { Section = "branches", Group = "tela-pr", Plugin = PullRequest, Key = "ActiveRepositories", Type = SettingTypes.Table, ReadBy = Fe,
            Label = "Repositórios da tela de PR", Help = "Repositórios oferecidos ao registrar um PR.",
            Columns = [new("label", "Rótulo", SettingTypes.Text, Required: true, Width: "md"), new("value", "Repositório", SettingTypes.Text, Required: true, Width: "md")] },
        new() { Section = "branches", Group = "tela-pr", Plugin = PullRequest, Key = "ActiveBranchs", Type = SettingTypes.Table, ReadBy = Fe,
            Label = "Branches de destino da tela de PR", Help = "Destinos oferecidos ao registrar um PR.",
            Columns = [new("label", "Rótulo", SettingTypes.Text, Required: true, Width: "md"), new("branchName", "Branch", SettingTypes.Text, Required: true, Width: "md")] },

        // ============================================================== Branches e PRs — Promoção em lote
        new() { Section = "branches", Group = "promocao", Plugin = Skills, Key = SkillsConfigurationKeys.PromotionProfiles, Type = SettingTypes.Json, JsonRoot = "object", ReadBy = Api,
            Label = "Destinos da promoção por tipo de repositório",
            Help = "{profiles: {tipo: {label, targets: [{branch, draft?, mode?}]}}}. {version} na branch = a versão do lote.",
            MultilineHint = true },
        new() { Section = "branches", Group = "promocao", Plugin = Skills, Key = SkillsConfigurationKeys.PromotionBranchPattern, Type = SettingTypes.Pattern, ReadBy = Api,
            Label = "Nome da branch do cherry-pick", Default = "{branch}-{target}",
            Variables = [new("branch", "branch principal do card", "hotfix/77434"), new("suffix", "sufixo do destino (Sufixo da branch por destino)", "-rv"),
                new("target", "destino", "release-version")] },
        new() { Section = "branches", Group = "promocao", Plugin = Ai, Key = PromotionParser.PromptKey, Type = SettingTypes.Prompt, ReadBy = Api, Advanced = true,
            Label = "Prompt da leitura da mensagem do Release Manager",
            Help = "Como a IA lê a mensagem colada na promoção em lote. Vazio = o prompt do código.",
            Default = PromotionParser.DefaultPrompt,
            Variables = [new("kinds", "tipos de repositório (chave — rótulo)", "- legacy — Legado"), new("text", "mensagem colada", "Branch para ticket Netcore: hotfix-version")] },

        // ============================================================== Análise e correção — Etapas padrão
        new() { Section = "analise", Group = "etapas", Plugin = Skills, Key = SkillsConfigurationKeys.AnalysisDefaultSteps, Type = SettingTypes.Table, ReadBy = Sk,
            Label = "Etapas da análise de bug", Help = "Etapas com que o plano da analisar-bug nasce. Tipo \"pergunta\" = a etapa espera a resposta do usuário. Vazio = as etapas da skill.",
            Columns = StepColumns },
        new() { Section = "analise", Group = "etapas", Plugin = Skills, Key = SkillsConfigurationKeys.UsAnalysisDefaultSteps, Type = SettingTypes.Table, ReadBy = Sk,
            Label = "Etapas da análise de User Story", Help = "Etapas com que o plano da analisar-us nasce. Vazio = as etapas da skill.",
            Columns = StepColumns },
        new() { Section = "analise", Group = "etapas", Plugin = Skills, Key = SkillsConfigurationKeys.TicketSystem, Type = SettingTypes.Text, ReadBy = Sk,
            Label = "Sistema de chamados", Help = "Nome do sistema onde os chamados de script são abertos (ex.: Freshservice), citado no texto das etapas." },

        // ============================================================== Análise e correção — Travas
        new() { Section = "analise", Group = "travas", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringGateStep, Type = SettingTypes.Steps, ListFormat = "csv",
            StepSources = AnalysisStepSources, ReadBy = Api,
            Label = "Etapas que exigem a Base Solvace",
            Help = "Só concluem consultando/citando a engenharia reversa quando o módulo está completo. Vazio desliga.",
            Default = ReverseSettings.Default.GateStep },
        new() { Section = "analise", Group = "travas", Plugin = Skills, Key = SkillsConfigurationKeys.CodeRefGateSteps, Type = SettingTypes.Steps, ListFormat = "csv",
            StepSources = AnalysisStepSources, ReadBy = Api,
            Label = "Etapas que exigem o código fotografado",
            Help = "Só concluem com toda citação caminho:linha fotografada (coderef). Vazio desliga.",
            Default = string.Join(",", CodeCitationGate.DefaultSteps) },
        new() { Section = "analise", Group = "travas", Plugin = Skills, Key = SkillsConfigurationKeys.EvidenceGateSteps, Type = SettingTypes.Steps, ListFormat = "csv",
            StepSources = AnalysisStepSources, ReadBy = Api,
            Label = "Etapas que exigem as evidências do card",
            Help = "Só concluem com os anexos e prints do card no DevOps importados e abertos. Vazio desliga.",
            Default = string.Join(",", EvidenceGate.DefaultSteps) },
        new() { Section = "analise", Group = "travas", Plugin = Skills, Key = SkillsConfigurationKeys.EvidenceReaderParallel, Type = SettingTypes.Number, ReadBy = Sk, Advanced = true,
            Label = "Leitores de evidência ao mesmo tempo",
            Help = "Vídeos, áudios, compactados e arquivos grandes (guardados só no DevOps) viram texto pelo leitor de evidências — um por evidência, até este tanto em paralelo.",
            Default = "4", Min = 1, Max = 8 },
        new() { Section = "analise", Group = "travas", Plugin = Skills, Key = SkillsConfigurationKeys.CodeRefContextLines, Type = SettingTypes.Number, ReadBy = Sk, Advanced = true,
            Label = "Linhas de contexto do código citado", Help = "Linhas antes e depois do trecho citado na fotografia do código (máx. 600 linhas por fotografia).",
            Default = "30", Min = 0, Max = 300, Unit = "linhas" }, // reserva da skill (prmake-plan.sh coderef)

        // ============================================================== Análise e correção — Testes locais
        new() { Section = "analise", Group = "testes", Plugin = Skills, Key = SkillsConfigurationKeys.CorrectionLocalTests, Type = SettingTypes.Enum, ReadBy = Sk,
            Label = "Testes locais da correção",
            Options = [new("changed", "Só os testes do que mudou"), new("off", "Desligados (só o CI do PR)")], Default = "changed" },
        new() { Section = "analise", Group = "testes", Plugin = Skills, Key = SkillsConfigurationKeys.CorrectionTestMaxSeconds, Type = SettingTypes.Number, ReadBy = Sk,
            Label = "Limite dos testes locais", Help = "Passou do limite = segue para o PR e o CI valida.", Default = "420", Min = 30, Max = 3600, Unit = "s" },

        // ============================================================== Executor e modelos
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.ExecutorAnalysisModel, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Modelo da análise", Help = "Modelo do Claude Code na análise pelo executor. Vazio = o padrão da máquina.",
            Options = ClaudeCodeModels, AllowCustom = true },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.ExecutorCorrectionModel, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Modelo da correção", Help = "Modelo do Claude Code na correção e nos itens de trabalho. Vazio = o padrão da máquina.",
            Options = ClaudeCodeModels, AllowCustom = true },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.EvidenceReaderModel, Type = SettingTypes.Enum, ReadBy = Sk,
            Label = "Leitor de evidências", Help = "Modelo do subagente que abre vídeos, áudios, compactados e arquivos grandes do card e devolve tudo em texto para a análise.",
            Options = ClaudeCodeModels, AllowCustom = true, Default = "sonnet" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.SpecialistModel, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Especialista do caso: respostas rápidas", Options = ClaudeCodeModels, AllowCustom = true, Default = "sonnet" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.SpecialistDeepModel, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Especialista do caso: investigar a fundo", Help = "Só quando a pessoa marca \"investigar a fundo\". A mensagem que pede diagnóstico (nok, erro, \"por que\", investigar) investiga com o modelo das respostas rápidas e o esforço abaixo.",
            Options = ClaudeCodeModels, AllowCustom = true, Default = "opus" },
        // 79047: esforço de quem investiga e corrige (antes ia o padrão da máquina e a investigação parava cedo).
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.SpecialistDeepEffort, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Especialista do caso: esforço ao investigar", Help = "Quanto o Claude pensa (--effort) no especialista a fundo e no diagnóstico. As respostas rápidas seguem sem esforço definido.",
            Options = ClaudeCodeEfforts, Default = "high" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.ExecutorAnalysisEffort, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Esforço da análise", Help = "Quanto o Claude pensa (--effort) na análise pelo executor.", Options = ClaudeCodeEfforts, Default = "high" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.ExecutorCorrectionEffort, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Esforço da correção", Help = "Quanto o Claude pensa (--effort) no plano de correção pelo executor.", Options = ClaudeCodeEfforts, Default = "medium" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.ExecutorWorkItemEffort, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Esforço dos itens de trabalho", Help = "Quanto o Claude pensa (--effort) nos itens de trabalho — pesquisa, reprodução e validação precisam de esforço alto.",
            Options = ClaudeCodeEfforts, Default = "high" },
        // 0102: perguntas da Base Solvace pelo executor (quem escolheu "Executor" em Minhas integrações).
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.BaseAskExecutorModel, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Perguntas da Base Solvace: modelo", Help = "Modelo do Claude Code no Pergunte da Base Solvace pelo executor. Um modelo básico basta — ele só consulta a Base.",
            Options = ClaudeCodeModels, AllowCustom = true, Default = "sonnet" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.BaseAskExecutorEffort, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Perguntas da Base Solvace: esforço", Help = "Quanto o Claude pensa antes de responder (--effort). Baixo = mais rápido.",
            Options = ClaudeCodeEfforts, Default = "low" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.BaseAskExecutorDeepEffort, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Perguntas da Base Solvace: esforço ao analisar a fundo", Help = "\"Analisar a fundo\" lê mais itens e pode confirmar no código da máquina.",
            Options = ClaudeCodeEfforts, Default = "medium" },
        // 0123: Mako — modelo e esforço por nível do roteador (cada pedido abre uma sessão nova no modelo do nível).
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = "MakoModelLight", Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Mako: pedidos simples (modelo)", Help = "Conversa curta, lembrete, pergunta rápida.", Options = ClaudeCodeModels, AllowCustom = true, Default = "haiku" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = "MakoEffortLight", Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Mako: pedidos simples (esforço)", Help = "Quanto o Claude pensa (--effort) neste nível do Mako.", Options = ClaudeCodeEfforts, Default = "low" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = "MakoModelStandard", Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Mako: ações no PRMake (modelo)", Help = "Criar item, agendar, consultar a Base Solvace/ER, anexos e áudio.", Options = ClaudeCodeModels, AllowCustom = true, Default = "sonnet" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = "MakoEffortStandard", Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Mako: ações no PRMake (esforço)", Help = "Quanto o Claude pensa (--effort) neste nível do Mako.", Options = ClaudeCodeEfforts, Default = "low" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = "MakoModelHeavy", Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Mako: análises e relatórios (modelo)", Help = "Relatório, análise, \"investigue\", planejamento, texto longo.", Options = ClaudeCodeModels, AllowCustom = true, Default = "sonnet" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = "MakoEffortHeavy", Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Mako: análises e relatórios (esforço)", Help = "Quanto o Claude pensa (--effort) neste nível do Mako.", Options = ClaudeCodeEfforts, Default = "medium" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = "MakoModelDeep", Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Mako: a fundo (modelo)", Help = "Quando a pessoa pede a fundo.", Options = ClaudeCodeModels, AllowCustom = true, Default = "opus" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = "MakoEffortDeep", Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Mako: a fundo (esforço)", Help = "Quanto o Claude pensa (--effort) neste nível do Mako.", Options = ClaudeCodeEfforts, Default = "high" },
        // 0111: ações de IA da tela pelo executor (sem chave de provedor, ou "IA da tela" = executor em Minhas integrações).
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.AiExecutorModel, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "IA da tela pelo executor: modelo", Help = "Modelo do Claude Code nas ações de IA da tela (descrição do PR, Root Cause, resumos, assistente) para quem usa o executor em vez de uma chave de API.",
            Options = ClaudeCodeModels, AllowCustom = true, Default = "sonnet" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.AiExecutorEffort, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "IA da tela pelo executor: esforço", Help = "Quanto o Claude pensa antes de escrever (--effort). Baixo = mais rápido; a pessoa espera na tela.",
            Options = ClaudeCodeEfforts, Default = "low" },
        new() { Section = "executor", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.AiExecutorTimeoutSeconds, Type = SettingTypes.Number, ReadBy = Api,
            Label = "IA da tela pelo executor: espera máxima", Help = "Quanto a tela espera o texto do executor antes de desistir com uma mensagem (o pedido é cancelado).",
            Default = ExecutorAIRunner.DefaultTimeoutSeconds.ToString(), Min = ExecutorAIRunner.MinTimeoutSeconds, Max = ExecutorAIRunner.MaxTimeoutSeconds, Unit = "s" },
        new() { Section = "executor", Group = "execucao", Plugin = Skills, Key = SkillsConfigurationKeys.ExecutorCorrectionNewSession, Type = SettingTypes.Bool, ReadBy = Api,
            Label = "Correção numa sessão nova", Help = "A correção abre uma sessão nova do Claude, só com o resumo da análise, em vez de continuar a sessão da análise.",
            Default = Bool(ExecutionQueueOptions.Default.CorrectionInNewSession) },
        new() { Section = "executor", Group = "execucao", Plugin = Skills, Key = SkillsConfigurationKeys.WorkItemSlots, Type = SettingTypes.Number, ReadBy = ApiEx,
            Label = "Itens de trabalho simultâneos por máquina", Help = "Quantos itens de trabalho rodam ao mesmo tempo em cada máquina (fora do limite das análises/correções).",
            Default = ExecutionQueueOptions.DefaultWorkItemSlots.ToString(), Min = 1, Max = 10 },
        new() { Section = "executor", Group = "execucao", Plugin = Skills, Key = SkillsConfigurationKeys.ManagedRepositoriesPrefetch, Type = SettingTypes.List, ListFormat = "csv", ReadBy = ApiEx,
            Label = "Repositórios clonados adiantado pelo executor",
            Help = "Depois da instalação, o executor de cada máquina clona estes repositórios em segundo plano (clone parcial em ~/.prmake/repos, " +
                   "\"gerenciados\"), para a primeira análise não esperar o clone. Nome do repositório no GitHub (ex.: edv-solvace, revamp-auditoria). " +
                   "Vazio = nenhum (o executor clona só quando um trabalho precisar). Quem já tem o próprio clone não ganha outro: o mapa da pessoa vence.",
            Default = "" },
        new() { Section = "executor", Group = "execucao", Plugin = Skills, Key = SkillsConfigurationKeys.ExecutorNoteDelaySeconds, Type = SettingTypes.Number, ReadBy = [], Obsolete = true,
            Label = "Espera depois de um comentário (obsoleta)", Help = "Não é mais lida (0080): o plano retoma na hora. Pode remover.", Unit = "s" },

        // ============================================================== Itens de trabalho
        new() { Section = "itens", Group = "tipos", Plugin = Skills, Key = SkillsConfigurationKeys.WorkItemTypes, Type = SettingTypes.Table, ReadBy = Api,
            Label = "Tipos de item de trabalho",
            Help = "Tipos que um item pode ter na Bancada (0085 r4). A chave é o que as skills e o MCP usam — não renomeie uma chave em uso.",
            Columns = [new("key", "Chave", SettingTypes.Text, Required: true, Width: "sm"), new("label", "Nome", SettingTypes.Text, Required: true, Width: "md"),
                new("icon", "Ícone (Material)", SettingTypes.Text, Width: "sm"), new("color", "Cor", SettingTypes.Text, Width: "sm"),
                new("description", "Descrição", SettingTypes.Textarea)] },
        new() { Section = "itens", Group = "tipos", Plugin = Skills, Key = SkillsConfigurationKeys.WorkItemTaskKinds, Type = SettingTypes.Json, JsonRoot = "array", ReadBy = Api,
            Label = "Tipos de sub-tarefa",
            Help = "[{kind, label, icon, executor, description, params: [{key, label, required?}], undo?}] — o que cada sub-tarefa faz, quem executa (claude/user) e os parâmetros que pede.",
            MultilineHint = true },
        new() { Section = "itens", Group = "modelos", Plugin = Skills, Key = SkillsConfigurationKeys.WorkItemTemplates, Type = SettingTypes.Json, JsonRoot = "array", ReadBy = Api,
            Label = "Modelos de item de trabalho",
            Help = "[{key, title, description, type?, tasks: [{title, kind, executor?, params, repeat?}]}]. Marcadores: {card}, {branch}, {suffix:destino}, {repository}, {flowTargets}; repeat = uma sub-tarefa por valor ({each}, {eachLabel}).",
            MultilineHint = true },
        new() { Section = "itens", Group = "validacao", Plugin = Skills, Key = SkillsConfigurationKeys.ValidationEnvironments, Type = SettingTypes.Json, JsonRoot = "object", ReadBy = ApiSk,
            Label = "Ambientes de validação",
            Help = "environments: [{key, label, url, user?, kind?, readOnly?, client?, note?, database: {host = alias das credenciais da máquina, global}}]; " +
                   "plantAdminPattern (admin da planta: admin{plant}@solvacelabs.com); corporate (banco com todos os ambientes); productionReadOnly; " +
                   "defaults por tipo do card (bug, user-story). readOnly = o navegador da validação bloqueia gravações (DEMO, produção); " +
                   "readOnlyAllow (geral) e allow (por ambiente) = trechos de rota que podem gravar mesmo assim porque só guardam preferência/filtro do usuário (ex.: user-report-preferences). Senha nunca aqui: só na máquina de quem valida.",
            Default = Indented(ValidationEnvironments.DefaultJson), MultilineHint = true },
        new() { Section = "itens", Group = "validacao", Plugin = Skills, Key = SkillsConfigurationKeys.DatabaseServers, Type = SettingTypes.Table, ReadBy = ApiFe,
            Label = "Servidores de banco (Meus acessos)",
            Help = "Aliases de banco que aparecem para escolher em Meus acessos (o alias é o nome que as skills usam: sql-query.sh --host <alias>). " +
                   "Os bancos dos ambientes de validação e o corporativo entram sozinhos. Hosts é opcional (preenche o campo na tela). " +
                   "Senha nunca aqui: cada pessoa grava a sua, só na própria máquina.",
            Columns = [new("alias", "Alias", SettingTypes.Text, Required: true, Width: "sm"), new("label", "Descrição", SettingTypes.Text, Width: "md"),
                new("hosts", "Hosts (opcional)", SettingTypes.Text, Width: "md")],
            Default = Compact(AccessCatalog.DefaultDatabaseServersJson) },
        new() { Section = "itens", Group = "aws", Plugin = Skills, Key = SkillsConfigurationKeys.AwsDeployEnvironments, Type = SettingTypes.Table, ReadBy = ApiSkFe,
            Label = "Ambientes da aba AWS",
            Help = "Ambientes mostrados na aba AWS da Bancada, na ordem. host = domínio do ambiente (o script descobre no CloudFront o tier das " +
                   "esteiras e o Elastic Beanstalk do legado); tier (dev, qa, edge, rc, rt, prod) é opcional e vence a descoberta.",
            Columns = [new("key", "Chave", SettingTypes.Text, Required: true, Width: "sm"), new("label", "Nome", SettingTypes.Text, Required: true, Width: "sm"),
                new("host", "Host", SettingTypes.Text, Required: true, Width: "md"), new("tier", "Tier (opcional)", SettingTypes.Text, Width: "sm"),
                new("order", "Ordem", SettingTypes.Number, Width: "sm")],
            Default = Compact(AwsDeploy.AwsDeploySettings.DefaultEnvironmentsJson) },
        new() { Section = "itens", Group = "aws", Plugin = Skills, Key = SkillsConfigurationKeys.AwsDeployFollowMinutes, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Acompanhar deploy: intervalo", Help = "Retrato com deploy em andamento pede outra coleta à mesma máquina depois deste intervalo.",
            Default = AwsDeploy.AwsDeploySettings.DefaultFollowMinutes.ToString(), Min = 1, Max = 60, Unit = "min" },
        new() { Section = "itens", Group = "aws", Plugin = Skills, Key = SkillsConfigurationKeys.AwsDeployFollowMax, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Acompanhar deploy: coletas no máximo", Help = "Quantas coletas de acompanhamento por pedido (0 = não acompanha).",
            Default = AwsDeploy.AwsDeploySettings.DefaultFollowMax.ToString(), Min = 0, Max = 100 },
        new() { Section = "itens", Group = "mesa", Plugin = Skills, Key = SkillsConfigurationKeys.DeskStoryFieldMap, Type = SettingTypes.Json, JsonRoot = "object", ReadBy = Api,
            Label = "Histórias da Mesa → campos do card",
            Help = "Para onde vai cada parte da história/bug ao virar card no DevOps, por tipo: {\"user-story\": {type, description, acceptanceCriteria}, " +
                   "\"bug\": {type, description, reproSteps}} — valores são o referenceName do campo (markdown vira HTML). priority/severity opcionais " +
                   "(padrão Microsoft.VSTS.Common.Priority/Severity; \"\" desliga). Texto sem campo (ex.: critérios de aceite num Bug) entra como seção da descrição.",
            Default = Indented(Execution.DeskStoryFieldMap.DefaultJson), MultilineHint = true },

        // ============================================================== Assistente e horas
        new() { Section = "assistente", Group = "assistente", Plugin = Skills, Key = SkillsConfigurationKeys.AssistantEnabled, Type = SettingTypes.Bool, ReadBy = Api,
            Label = "Assistente do card ligado", Help = "Sugere estimativa inicial, lançar horas e publicar resumos (sugestões que não travam).",
            Default = Bool(ExecutionAssistantSettings.Default.Enabled) },
        new() { Section = "assistente", Group = "assistente", Plugin = Skills, Key = SkillsConfigurationKeys.AssistantHoursSteps, Type = SettingTypes.Steps, ListFormat = "csv",
            StepSources = AnalysisStepSources, ReadBy = Api,
            Label = "Etapas que sugerem lançar horas", Help = "Ao concluir estas etapas o assistente sugere lançar horas. Termine com * para prefixo (corrigir-*).",
            Default = string.Join(",", ExecutionAssistantSettings.Default.HoursSteps) },
        new() { Section = "assistente", Group = "assistente", Plugin = Skills, Key = SkillsConfigurationKeys.AssistantHoursPerStep, Type = SettingTypes.Number, ReadBy = ApiFe,
            Label = "Horas sugeridas por etapa", Default = Number(ExecutionAssistantSettings.Default.HoursPerStep), Min = 0.5m, Max = 8, Unit = "h" },
        new() { Section = "assistente", Group = "assistente", Plugin = Skills, Key = SkillsConfigurationKeys.AssistantAverageHours, Type = SettingTypes.Number, ReadBy = ApiFe,
            Label = "Média de horas do time por card", Help = "O assistente avisa quando o card passa da média.",
            Default = Number(ExecutionAssistantSettings.Default.AverageHours), Min = 0.5m, Max = 80, Unit = "h" },
        new() { Section = "assistente", Group = "assistente", Plugin = Skills, Key = SkillsConfigurationKeys.AssistantAverageHoursBug, Type = SettingTypes.Number, ReadBy = Fe,
            Label = "Média de horas por bug", Help = "Vazio = a média por card.", Min = 0.5m, Max = 80, Unit = "h" },
        new() { Section = "assistente", Group = "assistente", Plugin = Skills, Key = SkillsConfigurationKeys.AssistantAverageHoursUserStory, Type = SettingTypes.Number, ReadBy = Fe,
            Label = "Média de horas por User Story", Help = "Vazio = a média por card.", Min = 0.5m, Max = 80, Unit = "h" },
        new() { Section = "assistente", Group = "estimativa", Plugin = Ai, Key = AIConfigurationKeys.BugInitialOriginalEstimate, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Estimativa original", Help = "As três horas precisam estar preenchidas para a estimativa inicial ficar disponível.", Min = 0, Unit = "h" },
        new() { Section = "assistente", Group = "estimativa", Plugin = Ai, Key = AIConfigurationKeys.BugInitialRemainingWork, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Horas restantes", Min = 0, Unit = "h" },
        new() { Section = "assistente", Group = "estimativa", Plugin = Ai, Key = AIConfigurationKeys.BugInitialCompletedWork, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Horas lançadas", Min = 0, Unit = "h" },

        // ============================================================== IA do servidor
        new() { Section = "ia", Group = "provedor", Plugin = Ai, Key = "Provider", Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Provedor de IA", Help = "Provedor usado nas ações de IA do servidor (PR, resumo, Pergunte, chat). A configuração dele fica no grupo do provedor.",
            Options = [new("Claude", "Claude"), new("Gemini", "Gemini"), new("OpenAI", "OpenAI"), new("Copilot", "Copilot")] },
        new() { Section = "ia", Group = "provedor", Plugin = Ai, Key = solvace.ai.application.Services.AIRunner.Key, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "IA da tela",
            Help = "Quem roda as ações de IA da tela (descrição do PR, Root Cause, resumos, assistente). Automático: com a chave do provedor, o provedor; sem chave e com o executor, o Claude Code da sua máquina (assinatura, sem custo de API). Cada pessoa escolhe em Minhas integrações.",
            Options = [new(solvace.ai.application.Services.AIRunner.Auto, "Automático (chave do provedor, senão o executor)"),
                new(solvace.ai.application.Services.AIRunner.Provider, "Provedor de IA (sua chave de API)"),
                new(solvace.ai.application.Services.AIRunner.Executor, "Executor (Claude Code na sua máquina)")],
            Default = solvace.ai.application.Services.AIRunner.Auto },
        new() { Section = "ia", Group = "provedor", Plugin = Ai, Key = BaseSolvaceRunner.Key, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Perguntas da Base Solvace",
            Help = "Quem responde o Pergunte e o \"Analisar a fundo\" da Base Solvace: o provedor de IA do servidor (cobra a chave de API) ou o executor — o Claude Code da sua máquina (assinatura), mais preciso. Cada pessoa escolhe em Minhas integrações.",
            Options = [new(BaseSolvaceRunner.Provider, "Provedor de IA (servidor)"), new(BaseSolvaceRunner.Executor, "Executor (Claude Code na sua máquina)")],
            Default = BaseSolvaceRunner.Provider },

        new() { Section = "ia", Group = "claude", Plugin = Claude, Key = "ApiKey", Type = SettingTypes.Secret, ReadBy = Api,
            Label = "Chave da API da Anthropic", Help = "platform.claude.com → API keys (sk-ant-…). As ações de IA são cobradas nesta chave; em uso pessoal, cada pessoa usa a sua." },
        new() { Section = "ia", Group = "claude", Plugin = Claude, Key = "Model", Type = SettingTypes.Text, ReadBy = Api,
            Label = "Modelo", Help = "Id do modelo, sem data (ex.: claude-haiku-4-5).", Default = ClaudeOptions.DefaultModel,
            Options = [new("claude-haiku-4-5", "Haiku 4.5"), new("claude-sonnet-5", "Sonnet 5"), new("claude-opus-5", "Opus 5")], AllowCustom = true },
        new() { Section = "ia", Group = "claude", Plugin = Claude, Key = "Effort", Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Esforço", Help = "Quanto o modelo pensa antes de responder. Não use com o Haiku 4.5. Vazio = o padrão do modelo.",
            Options = [new("low", "Baixo"), new("medium", "Médio"), new("high", "Alto"), new("max", "Máximo")] },
        new() { Section = "ia", Group = "claude", Plugin = Claude, Key = "MaxOutputTokens", Type = SettingTypes.Number, ReadBy = Api,
            Label = "Tamanho máximo da resposta", Help = "Atingido o teto, a resposta vem cortada e o PRMake avisa.",
            Default = ClaudeOptions.DefaultMaxOutputTokens.ToString(), Min = 1, Unit = "tokens" },
        new() { Section = "ia", Group = "claude", Plugin = Claude, Key = "TimeoutSeconds", Type = SettingTypes.Number, ReadBy = Api, Advanced = true,
            Label = "Tempo limite de cada tentativa", Default = ClaudeOptions.DefaultTimeoutSeconds.ToString(), Min = 1, Unit = "s" },
        new() { Section = "ia", Group = "claude", Plugin = Claude, Key = "MaxRetries", Type = SettingTypes.Number, ReadBy = Api, Advanced = true,
            Label = "Novas tentativas automáticas", Help = "Em sobrecarga, limite de uso ou falha de conexão.", Default = ClaudeOptions.DefaultMaxRetries.ToString(), Min = 0, Max = 10 },
        new() { Section = "ia", Group = "claude", Plugin = Claude, Key = "BaseUrl", Type = SettingTypes.Text, ReadBy = Api, Advanced = true,
            Label = "Endereço da API", Default = ClaudeOptions.DefaultBaseUrl },
        new() { Section = "ia", Group = "claude", Plugin = Claude, Key = "WorkspaceId", Type = SettingTypes.Text, ReadBy = Api, Advanced = true,
            Label = "Workspace da Anthropic", Help = "Só para chave de organização, fora de um workspace (wrkspc_…)." },

        new() { Section = "ia", Group = "gemini", Plugin = Gemini, Key = "ApiKey", Type = SettingTypes.Secret, ReadBy = Api,
            Label = "Chave da API do Gemini", Help = "aistudio.google.com → Get API key. As ações de IA são cobradas nesta chave." },
        new() { Section = "ia", Group = "gemini", Plugin = Gemini, Key = "Model", Type = SettingTypes.Text, ReadBy = Api,
            Label = "Modelo", Default = new GeminiOptions().Model },
        new() { Section = "ia", Group = "gemini", Plugin = Gemini, Key = "ThinkingLevel", Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Nível de raciocínio", Help = "Vazio = o padrão do modelo.",
            Options = [new("minimal", "Mínimo"), new("low", "Baixo"), new("medium", "Médio"), new("high", "Alto")] },
        new() { Section = "ia", Group = "gemini", Plugin = Gemini, Key = "MaxOutputTokens", Type = SettingTypes.Number, ReadBy = Api,
            Label = "Tamanho máximo da resposta", Help = "Vazio = o limite do modelo.", Min = 1, Unit = "tokens" },
        new() { Section = "ia", Group = "gemini", Plugin = Gemini, Key = "TimeoutSeconds", Type = SettingTypes.Number, ReadBy = Api, Advanced = true,
            Label = "Tempo limite da requisição", Help = "Vazio = 100 s.", Min = 1, Unit = "s" },
        new() { Section = "ia", Group = "gemini", Plugin = Gemini, Key = "BaseUrl", Type = SettingTypes.Text, ReadBy = Api, Advanced = true,
            Label = "Endereço da API", Default = new GeminiOptions().BaseUrl },

        new() { Section = "ia", Group = "openai", Plugin = OpenAI, Key = "ApiKey", Type = SettingTypes.Secret, ReadBy = Api, Label = "Chave da API da OpenAI" },
        new() { Section = "ia", Group = "openai", Plugin = OpenAI, Key = "Model", Type = SettingTypes.Text, ReadBy = Api, Label = "Modelo", Default = new OpenAIOptions().Model },
        new() { Section = "ia", Group = "openai", Plugin = OpenAI, Key = "BaseUrl", Type = SettingTypes.Text, ReadBy = Api, Advanced = true,
            Label = "Endereço da API", Default = new OpenAIOptions().BaseUrl },

        new() { Section = "ia", Group = "copilot", Plugin = Copilot, Key = "ApiKey", Type = SettingTypes.Secret, ReadBy = Api, Label = "Chave da API do Copilot" },
        new() { Section = "ia", Group = "copilot", Plugin = Copilot, Key = "Model", Type = SettingTypes.Text, ReadBy = Api, Label = "Modelo" },
        new() { Section = "ia", Group = "copilot", Plugin = Copilot, Key = "BaseUrl", Type = SettingTypes.Text, ReadBy = Api, Advanced = true, Label = "Endereço da API" },

        new() { Section = "ia", Group = "custos", Plugin = Ai, Key = AiUsage.AiUsageRecorder.PricesKey, Type = SettingTypes.Table, RowKey = "model", ReadBy = Api,
            Label = "Preços da IA (US$ por milhão de tokens)",
            Help = "Usado só para estimar o custo de cada ação (Meu consumo de IA). O modelo casa pelo prefixo mais longo; leitura/escrita de cache vazias = 10% e 125% da entrada.",
            Columns =
            [
                new("model", "Modelo (prefixo)", SettingTypes.Text, Required: true, Width: "md"),
                new("input", "Entrada", SettingTypes.Number, Required: true, Width: "sm"),
                new("output", "Saída", SettingTypes.Number, Required: true, Width: "sm"),
                new("cacheRead", "Leitura de cache", SettingTypes.Number, Width: "sm"),
                new("cacheWrite", "Escrita de cache", SettingTypes.Number, Width: "sm")
            ] },

        // ============================================================== Prompts e modelos de texto
        new() { Section = "prompts", Group = "pr", Plugin = Ai, Key = "PromptBug", Type = SettingTypes.Prompt, ReadBy = ApiSkFe,
            Label = "Prompt do PR de bug", Help = "Como a IA escreve a descrição do PR e o RCA (entre <RCA> e </RCA>) de um bug.",
            Variables = [new("cardNumber", "número do card", "77434"), new("description", "repro steps / descrição do card", "Ao filtrar por data…"),
                new("githubCommitDiff", "commits e diff da branch", "diff --git a/…")] },
        new() { Section = "prompts", Group = "pr", Plugin = Ai, Key = "PromptUS", Type = SettingTypes.Prompt, ReadBy = ApiSkFe,
            Label = "Prompt do PR de User Story", Help = "Como a IA escreve a descrição do PR de uma User Story.",
            Variables = [new("cardNumber", "número do card", "77434"), new("description", "descrição da US", "Como gestor, quero…"),
                new("githubCommitDiff", "commits e diff da branch", "diff --git a/…")] },
        new() { Section = "prompts", Group = "devops", Plugin = Ai, Key = AIConfigurationKeys.BugSummaryPrompt, Type = SettingTypes.Prompt, ReadBy = ApiSkFe,
            Label = "Prompt do resumo no DevOps", Help = "Resumo não técnico (PT/EN) postado na discussion do card. Vazio = as regras da skill gerar-prmake.",
            Variables =
            [
                new("cardNumber", "número do card", "77434"), new("title", "título do card", "Filtro de datas não respeita o fuso"),
                new("reproSteps", "passos para reproduzir", "1. Abrir o relatório…"), new("description", "descrição do PR", "Corrige o filtro…"),
                new("rootCause", "root cause (RCA)", "A data era comparada em UTC…"), new("context", "contexto completo do card (situação, PR, RCA, alterações)", "## Situação do card…")
            ] },
        new() { Section = "prompts", Group = "handover", Plugin = Ai, Key = "TemplatePassagemConhecimento", Type = SettingTypes.Prompt, ReadBy = FeSk,
            Label = "Modelo da passagem de conhecimento", Help = "Formulário (markdown) que a tela e a skill gerar-handover preenchem com os dados do card." },
        // 0112: prompts que eram fixos no código — vazio = o texto de sempre (Governança → Ações inteligentes).
        new() { Section = "prompts", Group = "handover", Plugin = Ai, Key = AIConfigurationKeys.HandoverInstructions, Type = SettingTypes.Prompt, ReadBy = Fe,
            Label = "Instruções da passagem de conhecimento", Default = solvace.prform.Governance.SmartActionDefaults.HandoverInstructions,
            Help = "O que a IA da tela recebe antes do modelo e dos dados do card ao gerar a passagem de conhecimento. Vazio = o padrão." },
        new() { Section = "prompts", Group = "textos", Plugin = Ai, Key = AIConfigurationKeys.TextRegenerateRules, Type = SettingTypes.Prompt, ReadBy = Fe,
            Label = "Regras do \"Gerar de novo com IA\"", Default = solvace.prform.Governance.SmartActionDefaults.TextRegenerateRules,
            Help = "Regras (markdown, uma por linha) que a IA segue ao reescrever um texto do card. Vazio = o padrão." },
        new() { Section = "prompts", Group = "especialistas", Plugin = Skills, Key = SkillsConfigurationKeys.SpecialistCaseInstructions, Type = SettingTypes.Prompt, ReadBy = Api,
            Label = "Especialista do caso: orientações a mais", Help = "Entram no pedido de cada resposta do especialista do card, depois das instruções de sempre. Vazio = nenhuma." },
        new() { Section = "prompts", Group = "especialistas", Plugin = Skills, Key = SkillsConfigurationKeys.SpecialistDeskInstructions, Type = SettingTypes.Prompt, ReadBy = Api,
            Label = "Especialista de gestão: orientações a mais", Help = "Entram no pedido do especialista dos épicos (Mesa de gestão). Vazio = nenhuma." },
        new() { Section = "prompts", Group = "especialistas", Plugin = Skills, Key = SkillsConfigurationKeys.SpecialistPrmakeInstructions, Type = SettingTypes.Prompt, ReadBy = Api,
            Label = "Especialista do PRMake: orientações a mais", Help = "Entram no pedido do Especialista do PRMake (Governança). Vazio = nenhuma." },
        // 0123: orientações a mais do Mako (no fim de cada pedido).
        new() { Section = "prompts", Group = "especialistas", Plugin = Skills, Key = SkillsConfigurationKeys.MakoInstructions, Type = SettingTypes.Prompt, ReadBy = Api,
            Label = "Mako: orientações a mais", Help = "Entram em todo pedido do Mako (conversa e tarefas agendadas). Vazio = nenhuma." },
        new() { Section = "prompts", Group = "especialistas", Plugin = Skills, Key = SkillsConfigurationKeys.BaseAskInstructions, Type = SettingTypes.Prompt, ReadBy = Api,
            Label = "Pergunte da Base Solvace: orientações a mais", Help = "Entram nas respostas do Pergunte (pelo executor e pelo provedor). Vazio = nenhuma." },
        new() { Section = "prompts", Group = "provedor", Plugin = Claude, Key = "SystemInstruction", Type = SettingTypes.Prompt, ReadBy = Api,
            Label = "Instruções fixas do Claude", Help = "Enviadas como system prompt em toda chamada. Vazio = nenhuma." },
        new() { Section = "prompts", Group = "provedor", Plugin = Gemini, Key = "SystemInstruction", Type = SettingTypes.Prompt, ReadBy = Api,
            Label = "Instruções fixas do Gemini", Help = "Diretrizes de precisão e estilo enviadas em toda chamada. Vazio = nenhuma." },
        new() { Section = "teams", Group = "aprovacao", Plugin = Teams, Key = TeamsConfigurationKeys.MessageTitle, Type = SettingTypes.Prompt, ReadBy = Api,
            Label = "Título da mensagem", Default = TeamsApprovalService.DefaultTitle, Variables = TeamsVariables },
        new() { Section = "teams", Group = "aprovacao", Plugin = Teams, Key = TeamsConfigurationKeys.MessageBody, Type = SettingTypes.Prompt, ReadBy = Api,
            Label = "Corpo da mensagem", Help = "Aceita markdown simples (negrito, quebras de linha).", Default = TeamsApprovalService.DefaultBody, Variables = TeamsVariables },

        // ============================================================== Engenharia reversa — Aprovação e cobertura
        new() { Section = "engenharia-reversa", Group = "aprovacao", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringApproverRoles, Type = SettingTypes.List, ListFormat = "csv", ReadBy = Api,
            Label = "Papéis que aprovam e publicam", Help = "Papéis do PRMake (admin, gestor, management, support, user).",
            Options = [new("admin", "admin"), new("gestor", "gestor"), new("management", "management"), new("support", "support"), new("user", "user")],
            Default = string.Join(",", ReverseSettings.Default.ApproverRoles) },
        new() { Section = "engenharia-reversa", Group = "aprovacao", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringRequiredDocs, Type = SettingTypes.List, ListFormat = "csv", ReadBy = Api,
            Label = "Documentos exigidos", Help = "Documentos que o módulo precisa ter publicados para contar como completo. Design e visão foram descontinuados (0097); a visão prática é sob demanda e o índice técnico nunca conta.",
            Options = ReverseDocTypes.All.Where(d => !d.Generated).Select(d => new SettingOption(d.Key, d.Title)).ToList(),
            Default = string.Join(",", ReverseDocTypes.DefaultRequired) },
        new() { Section = "engenharia-reversa", Group = "aprovacao", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringPracticalMinQuestions, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Perguntas sem resposta para sugerir a visão prática",
            Help = "A visão prática é sob demanda (0097): a tela a sugere quando o módulo acumula esse número de perguntas sem resposta no Pergunte (e a prática não existe ou está desatualizada).",
            Default = Number(ReverseSettings.DefaultPracticalMinQuestions), Min = 0, Max = 1000 },
        new() { Section = "engenharia-reversa", Group = "aprovacao", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringMinCoverage, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Cobertura mínima do inventário", Help = "De 0 a 1 (0.9 = 90%). Abaixo disso o revisor vê o aviso.",
            Default = Number((decimal)ReverseSettings.Default.MinCoverage), Min = 0, Max = 1 },
        new() { Section = "engenharia-reversa", Group = "aprovacao", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringSupersedes, Type = SettingTypes.Map, ReadBy = Api, Advanced = true,
            Label = "Seções antigas substituídas",
            Help = "Seção antiga da Base Solvace → documentos que a substituem; com todos publicados, a antiga sai do espelho, da busca e do MCP. guia-* = seções do Guia; @armadilhas = armadilhas migradas.",
            MapKeyLabel = "Seção antiga", MapValueLabel = "Documentos", MapValueType = SettingTypes.List,
            Default = Compact(ReverseSettings.DefaultSupersedes) },

        // ============================================================== Engenharia reversa — Geração
        new() { Section = "engenharia-reversa", Group = "geracao", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringGeneration, Type = SettingTypes.Json, JsonRoot = "object", ReadBy = ApiSk, Advanced = true,
            Label = "Como a skill gera",
            Help = "subagentModel (sonnet|haiku|opus), modelByDoc {documento: modelo}, maxParallel (subagentes ao mesmo tempo), areaBudgetKb, checkpointEvery, snapshotMaxAgeDays, smallFileLines, blockMaxLines.",
            Default = Indented(ReverseSettings.DefaultGeneration), MultilineHint = true },
        new() { Section = "engenharia-reversa", Group = "geracao", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringTemplates, Type = SettingTypes.Map, ReadBy = Api, Advanced = true,
            Label = "Modelos dos documentos", Help = "Documento → modelo em markdown que substitui o do código. Sem linha = o modelo do código.",
            MapKeyLabel = "Documento", MapValueLabel = "Modelo (markdown)", MapValueType = SettingTypes.Textarea, Default = "{}" },

        // ============================================================== Engenharia reversa — Fontes
        new() { Section = "engenharia-reversa", Group = "fontes", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringReferenceDatabase, Type = SettingTypes.Json, JsonRoot = "object", ReadBy = ApiSk, Advanced = true,
            Label = "Banco de referência",
            Help = "Banco lido direto pela skill: {environment, host = alias das credenciais da máquina, global, locals: []} — a DEMO, que reflete produção.",
            Default = Indented(Compact(new
            {
                environment = ReverseReferenceDatabase.Demo.Environment,
                host = ReverseReferenceDatabase.Demo.Host,
                global = ReverseReferenceDatabase.Demo.Global,
                locals = ReverseReferenceDatabase.Demo.Locals
            })) },
        new() { Section = "engenharia-reversa", Group = "fontes", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringTranslations, Type = SettingTypes.Json, JsonRoot = "object", ReadBy = ApiSk, Advanced = true,
            Label = "Fonte das traduções do glossário",
            Help = "O Multilingual do revamp: source, environment (bloco do arquivo de credenciais da máquina), schema, credentials, secretId, languages. Sem segredo.",
            Default = Indented(ReverseSettings.DefaultTranslations) },
        new() { Section = "engenharia-reversa", Group = "fontes", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringInfra, Type = SettingTypes.Json, JsonRoot = "object", ReadBy = ApiSk, Advanced = true,
            Label = "Infraestrutura (AWS)",
            Help = "Etapa opcional de infra: accounts [{id, label}] (o perfil do AWS CLI é achado pela conta), regions, readOnly. Nada de segredo.",
            Default = Indented(ReverseSettings.DefaultInfra) },
        new() { Section = "engenharia-reversa", Group = "fontes", Plugin = Skills, Key = SkillsConfigurationKeys.ReverseEngineeringGlossaryExclusions, Type = SettingTypes.List, ListFormat = "json", ReadBy = Api, Advanced = true,
            Label = "Palavras ignoradas no glossário", Help = "Palavras genéricas de interface (Salvar, Cancelar…) que não contam na cobertura de termos.",
            Default = Compact(ReverseSettings.DefaultGlossaryExclusions) },

        // ============================================================== Knowledge Center
        new() { Section = "knowledge", Group = "ambiente", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.Environment, Type = SettingTypes.Enum, ReadBy = ApiSk,
            Label = "Ambiente ativo",
            Help = "Trocar para prod: a credencial 'prod' precisa estar no ~/.claude/knowledgecenter-credentials.json de quem sincroniza; a próxima sincronização faz a carga completa.",
            Options = [new(KnowledgeEnvironment.Dev, "Desenvolvimento"), new(KnowledgeEnvironment.Prod, "Produção")], Default = KnowledgeEnvironment.Dev },
        new() { Section = "knowledge", Group = "ambiente", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.DevHost, Type = SettingTypes.Text, ReadBy = ApiSk,
            Label = "DEV: host do banco", Help = "Somente leitura." },
        new() { Section = "knowledge", Group = "ambiente", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.DevDatabase, Type = SettingTypes.Text, ReadBy = ApiSk, Label = "DEV: database" },
        new() { Section = "knowledge", Group = "ambiente", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.DevSchema, Type = SettingTypes.Text, ReadBy = ApiSk, Label = "DEV: schema" },
        new() { Section = "knowledge", Group = "ambiente", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.ProdHost, Type = SettingTypes.Text, ReadBy = ApiSk,
            Label = "PROD: host do banco", Help = "Somente leitura." },
        new() { Section = "knowledge", Group = "ambiente", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.ProdDatabase, Type = SettingTypes.Text, ReadBy = ApiSk, Label = "PROD: database" },
        new() { Section = "knowledge", Group = "ambiente", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.ProdSchema, Type = SettingTypes.Text, ReadBy = ApiSk, Label = "PROD: schema" },
        new() { Section = "knowledge", Group = "filtro", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.ExcludePatterns, Type = SettingTypes.List, ListFormat = "json", ReadBy = ApiSk,
            Label = "Padrões extras de teste", Help = "Expressões regulares; artigo que casa fica de fora. Somadas ao filtro fixo do código.", Default = "[]" },
        new() { Section = "knowledge", Group = "filtro", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.ExcludeArticles, Type = SettingTypes.List, ListFormat = "json", ReadBy = ApiSk,
            Label = "Artigos sempre fora", Help = "Número do artigo (12 ou ART-12).", Default = "[]" },
        new() { Section = "knowledge", Group = "filtro", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.AllowArticles, Type = SettingTypes.List, ListFormat = "json", ReadBy = ApiSk,
            Label = "Artigos liberados apesar do filtro", Help = "Passam pelos padrões de teste, nunca por rascunho/arquivado/removido.", Default = "[]" },
        new() { Section = "knowledge", Group = "filtro", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.MinTextLength, Type = SettingTypes.Number, ReadBy = ApiSk,
            Label = "Texto mínimo do artigo", Help = $"Artigos com menos texto ficam de fora. Só vale acima do piso fixo de {solvace.knowledge.domain.Filtering.KnowledgeNoiseFilter.FloorMinTextLength}.",
            Min = 0, Unit = "caracteres" },
        new() { Section = "knowledge", Group = "sync", Plugin = Knowledge, Key = KnowledgeCenterConfigurationKeys.FullSyncHours, Type = SettingTypes.Number, ReadBy = ApiSk,
            Label = "Carga completa a cada", Help = "A carga completa pega renomes de categoria e remoções.", Default = "24", Min = 1, Unit = "h" },

        // ============================================================== Sessão e acesso (0125)
        new() { Section = "sessao", Group = "inatividade", Plugin = Session, Key = solvace.prform.Session.SessionConfigurationKeys.IdleTimeoutMinutes, Type = SettingTypes.Number, ReadBy = ApiFe,
            Label = "Encerrar a sessão depois de",
            Help = "Minutos sem uso até a sessão encerrar (em todas as abas). 0 = nunca encerra por inatividade.",
            Default = solvace.prform.Session.SessionSettingsResponse.DefaultIdleTimeoutMinutes.ToString(CultureInfo.InvariantCulture),
            Min = 0, Max = solvace.prform.Session.SessionSettingsResponse.MaxIdleTimeoutMinutes, Unit = "minutos" },
        new() { Section = "sessao", Group = "inatividade", Plugin = Session, Key = solvace.prform.Session.SessionConfigurationKeys.IdleWarningSeconds, Type = SettingTypes.Number, ReadBy = ApiFe,
            Label = "Avisar antes do fim",
            Help = "Quanto tempo antes de encerrar aparece o aviso com o botão \"Continuar conectado\".",
            Default = solvace.prform.Session.SessionSettingsResponse.DefaultIdleWarningSeconds.ToString(CultureInfo.InvariantCulture),
            Min = solvace.prform.Session.SessionSettingsResponse.MinIdleWarningSeconds, Max = solvace.prform.Session.SessionSettingsResponse.MaxIdleWarningSeconds, Unit = "segundos" },
        new() { Section = "sessao", Group = "biometria", Plugin = Session, Key = solvace.prform.Session.SessionConfigurationKeys.PasskeyOfferEnabled, Type = SettingTypes.Bool, ReadBy = ApiFe,
            Label = "Oferecer entrar com biometria", Default = "true",
            Help = "Desligado, o PRMake não pergunta mais depois do login com senha. Quem já ativou continua entrando com a biometria." },

        // ============================================================== Integrações — GitHub
        new() { Section = "integracoes", Group = "github", Plugin = GitHub, Key = "Owner", Type = SettingTypes.Text, ReadBy = Api,
            Label = "Organização (owner)", Help = "Dono dos repositórios no GitHub (ex.: solvace)." },
        new() { Section = "integracoes", Group = "github", Plugin = GitHub, Key = "Repo", Type = SettingTypes.Text, ReadBy = Api,
            Label = "Repositório padrão", Help = "Usado quando a ação não informa o repositório." },
        new() { Section = "integracoes", Group = "github", Plugin = GitHub, Key = "Token", Type = SettingTypes.Secret, ReadBy = Api,
            Label = "Token do GitHub", Help = "GitHub → Settings → Developer settings → Tokens (classic), escopo repo; autorize o SSO da organização. Em uso pessoal, cada pessoa usa o seu." },
        new() { Section = "integracoes", Group = "github", Plugin = GitHub, Key = "ApiBaseUrl", Type = SettingTypes.Text, ReadBy = Api, Advanced = true,
            Label = "Endereço da API", Help = "Só para GitHub Enterprise. Vazio = https://api.github.com/." },
        new() { Section = "integracoes", Group = "github", Plugin = GitHub, Key = "OAuthClientId", Type = SettingTypes.Text, ReadBy = Api, Advanced = true,
            Label = "Client ID do app OAuth", Help = "\"Conectar com GitHub\" em Minhas integrações (0108). O client secret fica só no servidor (GitHub:OAuth:ClientSecret, Secret Manager); sem ele o botão não aparece.",
            Default = "Ov23licNOQeVrVu0uITc" },
        new() { Section = "integracoes", Group = "github", Plugin = GitHub, Key = "OAuthScopes", Type = SettingTypes.Text, ReadBy = Api, Advanced = true,
            Label = "Escopos do app OAuth", Help = "Pedidos ao conectar com GitHub, separados por espaço.", Default = "repo read:org" },
        new() { Section = "integracoes", Group = "github", Plugin = GitHub, Key = "Branch", Type = SettingTypes.Text, ReadBy = [], Obsolete = true,
            Label = "Branch (obsoleta)", Help = "Não é lida pelo código. Pode remover." },

        // ============================================================== Integrações — Sentry (0118)
        new() { Section = "integracoes", Group = "sentry", Plugin = Sentry, Key = solvace.prform.Sentry.SentryConfigurationKeys.AuthToken, Type = SettingTypes.Secret, ReadBy = Api,
            Label = "Token do Sentry",
            Help = "Cada pessoa cola o seu em Minhas integrações: Sentry → User Settings → Personal Tokens, escopos org:read, project:read e event:read. Só leitura." },
        new() { Section = "integracoes", Group = "sentry", Plugin = Sentry, Key = solvace.prform.Sentry.SentryConfigurationKeys.Organization, Type = SettingTypes.Text, ReadBy = Api,
            Label = "Organização", Help = "Id ou slug da organização no Sentry (o número depois de \"o\" no DSN dos módulos).",
            Default = solvace.prform.Sentry.SentrySettings.DefaultOrganization },
        new() { Section = "integracoes", Group = "sentry", Plugin = Sentry, Key = solvace.prform.Sentry.SentryConfigurationKeys.ApiBaseUrl, Type = SettingTypes.Text, ReadBy = Api, Advanced = true,
            Label = "Endereço da API", Help = "Região da organização (US: https://us.sentry.io/api/0/; EU: https://de.sentry.io/api/0/).",
            Default = solvace.prform.Sentry.SentrySettings.DefaultApiBaseUrl },
        new() { Section = "integracoes", Group = "sentry", Plugin = Sentry, Key = solvace.prform.Sentry.SentryConfigurationKeys.Projects, Type = SettingTypes.Table, ReadBy = Api,
            Label = "Projetos por módulo",
            Help = "Só para o que a descoberta pelo nome não acerta: módulo (chave da Base Solvace ou repositório, ex.: revamp-bos) → projetos do Sentry (slugs separados por vírgula). Vazio = o módulo é procurado no nome dos projetos.",
            Columns = [new("module", "Módulo", SettingTypes.Text, Required: true, Width: "sm"), new("projects", "Projetos do Sentry", SettingTypes.Text, Required: true, Width: "md")],
            Default = solvace.prform.Sentry.SentrySettings.DefaultProjectsJson },
        new() { Section = "integracoes", Group = "sentry", Plugin = Sentry, Key = solvace.prform.Sentry.SentryConfigurationKeys.Environments, Type = SettingTypes.Table, ReadBy = Api,
            Label = "Ambientes",
            Help = "Ambiente do PRMake (mesmas chaves da aba AWS) → environments do Sentry, separados por vírgula (o back usa o nome do ambiente do host, ex.: ReleaseVersion; os apps Angular usam dev, qa, rc, demo, production).",
            Columns = [new("key", "Chave", SettingTypes.Text, Required: true, Width: "sm"), new("label", "Nome", SettingTypes.Text, Width: "sm"),
                new("environments", "Environments do Sentry", SettingTypes.Text, Required: true, Width: "md")],
            Default = Compact(solvace.prform.Sentry.SentrySettings.DefaultEnvironmentsJson) },
        new() { Section = "integracoes", Group = "sentry", Plugin = Sentry, Key = solvace.prform.Sentry.SentryConfigurationKeys.MaxDays, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Janela máxima da busca", Help = "Busca com período maior é cortada (a análise usa o dia do relato ±1).",
            Default = solvace.prform.Sentry.SentrySettings.DefaultMaxDays.ToString(), Min = 1, Max = 30, Unit = "dias" },
        new() { Section = "integracoes", Group = "sentry", Plugin = Sentry, Key = solvace.prform.Sentry.SentryConfigurationKeys.MaxIssues, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Issues por busca", Default = solvace.prform.Sentry.SentrySettings.DefaultMaxIssues.ToString(), Min = 1, Max = 50 },
        new() { Section = "integracoes", Group = "sentry", Plugin = Sentry, Key = solvace.prform.Sentry.SentryConfigurationKeys.MaxEvents, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Eventos por consulta", Default = solvace.prform.Sentry.SentrySettings.DefaultMaxEvents.ToString(), Min = 1, Max = 100 },

        // ============================================================== Teams — envios automáticos (0122)
        new() { Section = "teams", Group = "automatico", Plugin = Teams, Key = TeamsConfigurationKeys.ApprovalAutoEnabled, Type = SettingTypes.Bool, ReadBy = Api,
            Label = "Pedir aprovação no Teams depois de cada PR", Default = "true",
            Help = "Ligado e com grupo escolhido: cada PR aberto pelo PRMake (item de trabalho ou etapa do plano) ganha a sub-tarefa \"Pedir aprovação no Teams\", enviada sozinha assim que o PR abre." },
        new() { Section = "teams", Group = "automatico", Plugin = Teams, Key = TeamsConfigurationKeys.ApprovalGroupId, Type = SettingTypes.TeamsGroup, ReadBy = ApiFe,
            Label = "Grupo do pedido de aprovação",
            Help = "Grupo que recebe o pedido de aprovação dos PRs (sub-tarefa automática e botão \"Pedir aprovação no Teams\"). Só aparecem grupos ativos e com a URL do Workflow. Vazio = sem envio automático; o botão usa o Workflow pessoal." },

        // ============================================================== Integrações — Teams
        new() { Section = "integracoes", Group = "teams", Plugin = Teams, Key = TeamsConfigurationKeys.WebhookUrl, Type = SettingTypes.Secret, ReadBy = Api,
            Label = "URL do Workflow do Teams", Help = "No grupo do Teams: ⋯ → Workflows → \"Enviar alertas de webhook para um chat\". Cada pessoa cola a sua em Minhas integrações." },
        new() { Section = "teams", Group = "aprovacao", Plugin = Teams, Key = TeamsConfigurationKeys.GroupName, Type = SettingTypes.Text, ReadBy = ApiFe,
            Label = "Nome do grupo do Workflow pessoal", Help = "Exibido na tela ao pedir a aprovação pelo Workflow pessoal (sem grupo do Teams escolhido)." },
        new() { Section = "teams", Group = "aprovacao", Plugin = Teams, Key = TeamsConfigurationKeys.ButtonText, Type = SettingTypes.Pattern, ReadBy = Api,
            Label = "Texto do botão", Default = TeamsApprovalService.DefaultButton, Variables = TeamsVariables },
        new() { Section = "teams", Group = "aprovacao", Plugin = Teams, Key = TeamsConfigurationKeys.TitleColor, Type = SettingTypes.Enum, ReadBy = Api,
            Label = "Cor do título", Default = TeamsApprovalService.DefaultTitleColor,
            Options = [new("Default", "Padrão"), new("Dark", "Escura"), new("Light", "Clara"), new("Accent", "Destaque"), new("Good", "Verde"),
                new("Warning", "Amarela"), new("Attention", "Vermelha")] },
        new() { Section = "teams", Group = "aprovacao", Plugin = Teams, Key = TeamsConfigurationKeys.IncludeDescription, Type = SettingTypes.Bool, ReadBy = Api,
            Label = "Incluir a descrição do PR", Default = "false" },
        new() { Section = "teams", Group = "aprovacao", Plugin = Teams, Key = TeamsConfigurationKeys.DescriptionMaxLength, Type = SettingTypes.Number, ReadBy = Api,
            Label = "Tamanho máximo da descrição", Help = "Passou, a descrição é cortada.", Default = TeamsApprovalService.DefaultDescriptionMaxLength.ToString(), Min = 1, Unit = "caracteres" },

        // ============================================================== Integrações — Tempo real e imagens
        new() { Section = "integracoes", Group = "tempo-real", Plugin = RealTime, Key = "AllowedOrigins", Type = SettingTypes.List, ListFormat = "csv", ReadBy = Api, Advanced = true,
            Label = "Origens permitidas", Help = "Endereços do front aceitos pelo canal de tempo real (ex.: https://prmake.solvace.com). Sem a chave = a configuração do servidor." },
        new() { Section = "integracoes", Group = "imagens", Plugin = Bucket, Key = "ApiKey", Type = SettingTypes.Secret, ReadBy = Api, Label = "Cloudinary: API key" },
        new() { Section = "integracoes", Group = "imagens", Plugin = Bucket, Key = "ApiSecret", Type = SettingTypes.Secret, ReadBy = Api, Label = "Cloudinary: API secret" },
        new() { Section = "integracoes", Group = "imagens", Plugin = Bucket, Key = "CloudinaryUrl", Type = SettingTypes.Secret, ReadBy = Api,
            Label = "Cloudinary: URL", Help = "cloudinary://<api_key>:<api_secret>@<cloud_name> — contém o segredo, por isso nunca é exibida." },
    ];

    // ------------------------------------------------------------------ consultas

    /// <summary>Plugins citados pelo catálogo (sem repetir).</summary>
    public static IReadOnlyList<SettingPluginRef> PluginRefs { get; } = Fields.Select(f => f.Plugin).Distinct().ToList();

    /// <summary>Entrada do catálogo da chave neste plugin (chave com maiúsculas exatas, como os leitores).</summary>
    public static SettingDef? Find(Plugin plugin, string key) =>
        Fields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal) && f.Plugin.Matches(plugin));

    /// <summary>Segredo: pelo tipo do catálogo ou, fora dele, pelo nome (SensitiveFieldPolicy). Nunca sai em valor.</summary>
    public static bool IsSecret(Plugin plugin, string key) =>
        Find(plugin, key)?.Type == SettingTypes.Secret || SensitiveFieldPolicy.IsSensitive(key);

    // ------------------------------------------------------------------ formato dos padrões

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Number(decimal value) => value.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>JSON compacto (texto JSON é normalizado; objeto é serializado).</summary>
    private static string Compact(object value, bool camelCase = false) => value is string json
        ? JsonNode.Parse(json)!.ToJsonString(CompactJson)
        : JsonSerializer.Serialize(value, camelCase ? CompactCamelJson : CompactJson);

    private static string Indented(string json) => JsonNode.Parse(json)!.ToJsonString(IndentedJson);
}
