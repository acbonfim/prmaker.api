using solvace.azure.domain.Options;
using solvace.prform.PluginSettings;
using solvace.prform.Skills;

namespace solvace.prform.Governance;

/// <summary>
/// 0112: textos padrão dos prompts que eram fixos na tela (o front tem a mesma cópia como reserva — mudou aqui, mude lá:
/// <c>text-center.model.ts</c> e <c>handover-dialog.component.ts</c>).
/// </summary>
public static class SmartActionDefaults
{
    public const string TextRegenerateRules =
        "- Use SOMENTE as informações do contexto abaixo; não invente fatos, números, datas, nomes nem soluções.\n" +
        "- Se o contexto não mostra que o problema foi corrigido, não diga que foi corrigido.\n" +
        "- Responda em português do Brasil, a menos que a pessoa peça outro idioma.\n" +
        "- Responda APENAS com o novo texto, em markdown, sem comentários antes ou depois e sem cercar com ```.";

    public const string HandoverInstructions =
        "Você é um assistente que preenche um formulário de PASSAGEM DE CONHECIMENTO (handover) de um card de bug, para que o próximo " +
        "turno dê continuidade ao tratamento sem perder contexto.\n\n" +
        "Preencha EXATAMENTE o layout abaixo, mantendo todos os títulos e a estrutura, substituindo os espaços em branco pelas " +
        "informações reais, cruzando TODOS os dados fornecidos (card do DevOps, histórico de alterações, comentários, Pull Request " +
        "salvo e linha do tempo). Onde não houver informação, escreva \"—\".\n\n" +
        "Regras:\n" +
        "- Responda em português.\n" +
        "- Saída em MARKDOWN, contendo APENAS o formulário preenchido, sem nenhum texto antes ou depois e sem blocos de código (```).\n" +
        "- Seja objetivo e técnico; priorize o que ajuda o próximo turno a continuar (o que já foi investigado, onde está o problema, " +
        "o que foi descartado, causa provável e próximo passo).";
}

/// <summary>Tipos de ponto de configuração de uma ação inteligente.</summary>
public static class SmartPointKind
{
    /// <summary>Chave do catálogo 0086 (prompt/texto/tabela) — grava pelo <see cref="PluginSettingsService"/>.</summary>
    public const string Setting = "setting";
    /// <summary>Seção de uma skill (ajuste replace/append).</summary>
    public const string Section = "section";
    /// <summary>Orientação compartilhada (ajuste add) com título próprio, nas skills listadas.</summary>
    public const string Orientation = "orientation";
    /// <summary>Ferramenta do especialista (modelo de item de trabalho).</summary>
    public const string Tool = "tool";
    /// <summary>Tipo de sub-tarefa (a instrução de cada sub-tarefa).</summary>
    public const string Kind = "kind";
    /// <summary>Seção relacionada, só para ler (onde a skill trata do assunto hoje; edita-se na aba Skills).</summary>
    public const string Ref = "ref";
}

/// <summary>Ponto de configuração: o que muda o comportamento da ação. O <see cref="Id"/> identifica o ponto na gravação.</summary>
public sealed record SmartPoint
{
    public required string Kind { get; init; }
    public required string Label { get; init; }
    public string? Help { get; init; }
    public string? Plugin { get; init; }
    public string? Key { get; init; }
    public string? Skill { get; init; }
    public string File { get; init; } = "SKILL.md";
    public string? Heading { get; init; }
    public IReadOnlyList<string>? Skills { get; init; }
    public string? Tool { get; init; }
    public string? TaskKind { get; init; }

    public string Id => Kind switch
    {
        SmartPointKind.Setting => $"setting:{Plugin}:{Key}",
        SmartPointKind.Section or SmartPointKind.Ref => $"{Kind}:{Skill}:{File}:{Heading}",
        SmartPointKind.Orientation => $"orientation:{Heading}",
        SmartPointKind.Tool => $"tool:{Tool}",
        SmartPointKind.Kind => $"kind:{TaskKind}",
        _ => Kind
    };
}

/// <summary>Ação inteligente: o que o PRMake gera com IA ou pelas skills, onde roda e o que a configura.</summary>
public sealed record SmartAction(string Key, string Group, string Name, string Description, IReadOnlyList<string> RunsOn,
    IReadOnlyList<SmartPoint> Points);

/// <summary>
/// 0112: catálogo das ações inteligentes (Governança → Ações inteligentes). Cada ação lista os pontos que mudam o que ela
/// gera — prompt das configurações, seção de skill, orientação compartilhada, ferramenta ou tipo de sub-tarefa. Os testes
/// conferem que toda seção existe nas skills e toda chave existe no catálogo 0086.
/// </summary>
public static class SmartActionsCatalog
{
    public const string RunsServer = "servidor";
    public const string RunsScreen = "tela (IA do provedor ou executor)";
    public const string RunsExecutor = "executor";
    public const string RunsSkill = "skill";

    private static readonly string Ai = AIConfigurationKeys.PluginName;
    private static readonly string Sk = SkillsConfigurationKeys.PluginName;

    /// <summary>Skills que escrevem a Situação atual e os textos da discussion (a orientação compartilhada vale para todas).</summary>
    public static readonly IReadOnlyList<string> SituationSkills =
        ["analisar-bug", "analisar-us", "executar-item-de-trabalho", "especialista-do-caso"];

    public static readonly IReadOnlyList<string> DiscussionSkills =
        ["analisar-bug", "analisar-us", "executar-item-de-trabalho", "especialista-do-caso", "especialista-de-gestao", "gerar-prmake", "validar-ambiente"];

    public static readonly IReadOnlyList<string> RcaSkills =
        ["gerar-prmake", "analisar-bug", "executar-item-de-trabalho", "especialista-do-caso", "tarefas-de-gestao"];

    private static SmartPoint Setting(string plugin, string key, string label, string? help = null) =>
        new() { Kind = SmartPointKind.Setting, Plugin = plugin, Key = key, Label = label, Help = help };

    private static SmartPoint Section(string skill, string heading, string label, string file = "SKILL.md", string? help = null) =>
        new() { Kind = SmartPointKind.Section, Skill = skill, Heading = heading, File = file, Label = label, Help = help };

    private static SmartPoint Ref(string skill, string heading, string label, string file = "SKILL.md") =>
        new() { Kind = SmartPointKind.Ref, Skill = skill, Heading = heading, File = file, Label = label };

    private static SmartPoint Orientation(string title, IReadOnlyList<string> skills, string label, string? help = null) =>
        new() { Kind = SmartPointKind.Orientation, Heading = title, Skills = skills, Label = label, Help = help };

    private static SmartPoint Tool(string key, string label) => new() { Kind = SmartPointKind.Tool, Tool = key, Label = label };

    private static SmartPoint TaskKind(string kind, string label) => new() { Kind = SmartPointKind.Kind, TaskKind = kind, Label = label };

    public static readonly IReadOnlyList<SmartAction> Actions =
    [
        // ── Textos do card ────────────────────────────────────────────────────────────────────────
        new("pr-text", "textos", "Descrição do PR", "Texto do PR (bug e User Story) gerado na tela de PR e pela skill gerar-prmake.",
            [RunsScreen, RunsSkill],
            [
                Setting(Ai, "PromptBug", "Prompt do PR de bug", "Descrição do PR e o RCA (entre <RCA> e </RCA>)."),
                Setting(Ai, "PromptUS", "Prompt do PR de User Story"),
                Section("gerar-prmake", "3. Gerar o texto do PR seguindo o prompt", "Como a skill escreve o PR")
            ]),
        new("rca", "textos", "Texto do RCA (Root Cause)", "Orientação para montar o RCA — no PR, no fechamento do card, na US de RCA e no RCA em documento da Mesa.",
            [RunsScreen, RunsSkill, RunsExecutor],
            [
                Setting(Ai, "PromptBug", "Modelo do RCA (dentro do prompt do PR de bug)", "O bloco \"Modelo do RCA\" deste prompt define as seções que o rca_check.py exige."),
                Orientation("Texto do RCA (governança)", RcaSkills, "Orientação do RCA para todas as skills",
                    "Vale em todas as skills que escrevem RCA, além do modelo do prompt."),
                Section("gerar-prmake", "2b. Regras de negocio (Knowledge Center) — antes de escrever o RCA", "Regras de negócio antes do RCA"),
                Section("tarefas-de-gestao", "`rca-doc` — RCA em documento", "RCA em documento (Mesa de gestão)"),
                Tool("fechamento-rca-us", "Ferramenta: fechamento da US de RCA"),
                Tool("rca-pdf", "Ferramenta: RCA em PDF (Mesa de gestão)")
            ]),
        new("summary", "textos", "Resumo não técnico", "Resumo em linguagem simples (PT-BR + EN-US) postado na discussion do card.",
            [RunsScreen, RunsSkill, RunsExecutor],
            [
                Setting(Ai, AIConfigurationKeys.BugSummaryPrompt, "Prompt do resumo no DevOps"),
                Section("gerar-prmake", "4b. Gerar o resumo não-técnico (PT-BR + EN-US) para a discussion", "Como a skill escreve o resumo"),
                Tool("novo-resumo", "Ferramenta: novo resumo (bug)"),
                Tool("novo-resumo-us", "Ferramenta: novo resumo (User Story)")
            ]),
        new("card-brief", "textos", "Resumo do pedido", "O racional do card: o que pede ou reclama, o que fazer e o estado atual.",
            [RunsExecutor],
            [
                Tool("resumo-do-pedido", "Ferramenta: resumo do pedido"),
                TaskKind("card-brief", "Sub-tarefa: resumo do pedido"),
                Ref("executar-item-de-trabalho", "Guia por kind", "Guia de cada sub-tarefa (executar-item-de-trabalho)")
            ]),
        new("situation", "textos", "Situação atual", "O que o card espera agora, publicado na discussion e mostrado na Bancada.",
            [RunsSkill, RunsExecutor],
            [
                Orientation("Situação atual (governança)", SituationSkills, "Orientação da Situação atual",
                    "Vale para a análise, a correção, os itens de trabalho e o especialista do caso."),
                Ref("especialista-do-caso", "Plano atual (a pedido) — 0096", "Especialista: ajustar a situação a pedido"),
                Ref("analisar-bug", "8. Executar o plano de correcao", "Correção: situação ao entrar em espera", "references/correcao.md")
            ]),
        new("discussion", "textos", "Textos da discussion", "Comentários públicos no card do DevOps (situação, evidências, fechamento, Test in Production).",
            [RunsServer, RunsSkill, RunsExecutor],
            [
                Orientation("Textos da discussion (governança)", DiscussionSkills, "Orientação dos textos da discussion",
                    "Vale para toda skill que escreve na discussion do card."),
                Setting(Ai, AIConfigurationKeys.BugTestInProductionComment, "Comentário do Test in Production"),
                Section("validar-ambiente", "Comentario com as evidencias (sub-tarefa `evidence-comment`)", "Comentário com as evidências"),
                TaskKind("evidence-comment", "Sub-tarefa: comentário com as evidências"),
                Ref("analisar-bug", "Fechamento do card (devops)", "Fechamento do card", "references/catalogo-e-fechamento.md")
            ]),
        new("analysis-text", "textos", "Texto da análise", "Análise publicada na Timeline do card.",
            [RunsSkill, RunsExecutor],
            [
                Section("analisar-bug", "4. Montar o texto da analise", "Modelo do texto da análise", "references/analise-template.md"),
                Orientation("Texto da análise (governança)", ["analisar-bug", "analisar-us"], "Orientação do texto da análise")
            ]),
        new("handover", "textos", "Passagem de conhecimento", "Formulário de handover preenchido pela tela e pela skill gerar-handover.",
            [RunsScreen, RunsSkill],
            [
                Setting(Ai, "TemplatePassagemConhecimento", "Modelo do formulário"),
                Setting(Ai, AIConfigurationKeys.HandoverInstructions, "Instruções do pedido (tela)"),
                Section("gerar-handover", "3. Preencher o formulário", "Como a skill preenche")
            ]),
        new("text-regenerate", "textos", "Textos gerados: gerar de novo", "Reescrever um texto do card com IA na Central de textos.",
            [RunsScreen],
            [Setting(Ai, AIConfigurationKeys.TextRegenerateRules, "Regras do \"Gerar de novo com IA\"")]),

        // ── Especialistas ─────────────────────────────────────────────────────────────────────────
        new("specialist-case", "especialistas", "Especialista do caso", "A conversa do card na Bancada: responde, executa o que pedem e usa as ferramentas.",
            [RunsExecutor],
            [
                Setting(Sk, SkillsConfigurationKeys.SpecialistCaseInstructions, "Orientações a mais no pedido"),
                Section("especialista-do-caso", "Regras que nao mudam", "Regras que não mudam"),
                Section("especialista-do-caso", "Acoes a pedido (voce executa)", "Ações a pedido"),
                Section("especialista-do-caso", "Ferramentas (modelos prontos — use primeiro)", "Quando usar as ferramentas")
            ]),
        new("specialist-desk", "especialistas", "Especialista de gestão", "A conversa do épico na Mesa de gestão.",
            [RunsExecutor],
            [
                Setting(Sk, SkillsConfigurationKeys.SpecialistDeskInstructions, "Orientações a mais no pedido"),
                Section("especialista-de-gestao", "Regras que nao mudam", "Regras que não mudam"),
                Section("especialista-de-gestao", "Acoes a pedido (voce executa)", "Ações a pedido")
            ]),
        new("specialist-prmake", "especialistas", "Especialista do PRMake", "A conversa da Governança: conhece o PRMake e ajusta skills, ações e ferramentas.",
            [RunsExecutor],
            [
                Setting(Sk, SkillsConfigurationKeys.SpecialistPrmakeInstructions, "Orientações a mais no pedido"),
                Section("especialista-do-prmake", "Regras que nao mudam", "Regras que não mudam")
            ]),
        new("base-ask", "especialistas", "Pergunte da Base Solvace", "Respostas do Pergunte (pelo executor ou pelo provedor).",
            [RunsServer, RunsExecutor],
            [
                Setting(Sk, SkillsConfigurationKeys.BaseAskInstructions, "Orientações a mais nas respostas"),
                Ref("base-solvace", "Consultar (toda analise — e o que economiza tokens)", "Como as skills consultam a Base")
            ]),

        // ── Fluxos das skills ─────────────────────────────────────────────────────────────────────
        new("analysis-bug", "fluxos", "Análise de bug", "Triagem técnica do bug, causa raiz e plano de correção.",
            [RunsExecutor, RunsSkill],
            [
                Section("analisar-bug", "Regras que valem sempre", "Regras que valem sempre"),
                Section("analisar-bug", "Fluxo", "Fluxo da análise"),
                Setting(Sk, SkillsConfigurationKeys.AnalysisDefaultSteps, "Etapas padrão da análise")
            ]),
        new("analysis-us", "fluxos", "Análise de User Story", "Entendimento da US, solução e itens de implementação.",
            [RunsExecutor, RunsSkill],
            [
                Section("analisar-us", "Fluxo", "Fluxo da análise da US"),
                Setting(Sk, SkillsConfigurationKeys.UsAnalysisDefaultSteps, "Etapas padrão da análise da US")
            ]),
        new("work-items", "fluxos", "Execução dos itens de trabalho", "Como cada sub-tarefa é executada pelo executor.",
            [RunsExecutor],
            [
                Section("executar-item-de-trabalho", "Regras que nao mudam", "Regras que não mudam"),
                Section("executar-item-de-trabalho", "Guia por kind", "Guia de cada sub-tarefa")
            ]),
        new("env-validation", "fluxos", "Validação em ambiente", "Validar e reproduzir no ambiente com prints.",
            [RunsExecutor],
            [
                Section("validar-ambiente", "Regras que nao mudam", "Regras que não mudam"),
                Section("validar-ambiente", "Fluxo da sub-tarefa `env-validation`", "Fluxo da validação"),
                Tool("validar-em-ambiente", "Ferramenta: validar em ambiente"),
                Tool("reproduzir-bug-no-ambiente", "Ferramenta: reproduzir o bug no ambiente")
            ]),

        new("sentry", "fluxos", "Sentry (módulos revamp)", "Investigar o erro no Sentry e conferir depois do deploy (só leitura, token de cada pessoa).",
            [RunsExecutor, RunsSkill],
            [
                TaskKind("sentry", "Sub-tarefa: Sentry (investigar / conferir depois do deploy)"),
                Tool("investigar-no-sentry", "Ferramenta: investigar o erro no Sentry"),
                Tool("conferir-no-sentry", "Ferramenta: conferir o erro no Sentry depois do deploy")
            ]),

        // ── Servidor ──────────────────────────────────────────────────────────────────────────────
        new("promotion-parse", "servidor", "Leitura do pedido de promoção", "A IA lê a mensagem de promoção e monta a lista de PRs.",
            [RunsServer],
            [Setting(Ai, "PromotionParsePrompt", "Prompt da leitura da promoção")]),
        new("teams-approval", "servidor", "Pedido de aprovação no Teams", "Mensagem do pedido de aprovação de PR no Teams.",
            [RunsServer],
            [
                Setting("Teams Configurations", "MessageTitle", "Título da mensagem"),
                Setting("Teams Configurations", "MessageBody", "Corpo da mensagem")
            ]),
        new("provider", "servidor", "Instruções fixas do provedor", "System prompt enviado em toda chamada de IA ao provedor.",
            [RunsServer],
            [
                Setting("Claude Plugin", "SystemInstruction", "Instruções fixas do Claude"),
                Setting("Gemini Plugin", "SystemInstruction", "Instruções fixas do Gemini")
            ])
    ];

    public static readonly IReadOnlyDictionary<string, string> Groups = new Dictionary<string, string>
    {
        ["textos"] = "Textos do card",
        ["especialistas"] = "Especialistas e Pergunte",
        ["fluxos"] = "Fluxos das skills",
        ["servidor"] = "Servidor"
    };

    public static SmartAction? Find(string key) => Actions.FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Ponto pelo id (o primeiro com esse id — o mesmo ponto pode estar em mais de uma ação).</summary>
    public static SmartPoint? Point(string id) => Actions.SelectMany(a => a.Points).FirstOrDefault(p => p.Id == id);
}
