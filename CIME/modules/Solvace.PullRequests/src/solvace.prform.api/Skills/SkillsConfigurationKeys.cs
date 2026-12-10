namespace solvace.prform.Skills;

/// <summary>
/// Plugin "Skills Configurations" (feature 0030): regras que as skills do Claude seguem e que mudam sem
/// deploy — fluxo de branches por área, estratégia por tipo de repositório, padrões de nome/commit/título.
/// Semeado pela migração SeedSkillsConfigurations; o admin edita na tela de plugins.
/// </summary>
public static class SkillsConfigurationKeys
{
    public const string PluginName = "Skills Configurations";

    public const string BranchFlowByArea = "BranchFlowByArea";
    public const string BranchStrategy = "BranchStrategy";
    public const string BranchNamePattern = "BranchNamePattern";
    /// <summary>Nome da branch principal de User Story (<c>feature/{card}</c>) — User Story não é hotfix; o <c>BranchNamePattern</c> vale para Bug.</summary>
    public const string BranchNamePatternUserStory = "BranchNamePatternUserStory";
    public const string CommitMessagePattern = "CommitMessagePattern";
    public const string PrTitlePattern = "PrTitlePattern";
    public const string DefaultRepository = "DefaultRepository";
    public const string TicketSystem = "TicketSystem";
    /// <summary>0047: modelo do Claude Code na análise pelo executor (apelido = sempre a versão mais nova; vazio = padrão da máquina).</summary>
    public const string ExecutorAnalysisModel = "ExecutorAnalysisModel";
    /// <summary>0047: modelo do Claude Code na correção pelo executor.</summary>
    public const string ExecutorCorrectionModel = "ExecutorCorrectionModel";
    /// <summary>0049: a correção abre uma sessão nova do Claude (só o resumo da análise) em vez de retomar a da análise.</summary>
    public const string ExecutorCorrectionNewSession = "ExecutorCorrectionNewSession";
    /// <summary>0049: segundos de espera depois de um comentário. 0080: não é mais lida (o plano retoma na hora).</summary>
    public const string ExecutorNoteDelaySeconds = "ExecutorNoteDelaySeconds";
    /// <summary>0052: papéis que aprovam e publicam a engenharia reversa ("admin,gestor").</summary>
    public const string ReverseEngineeringApproverRoles = "ReverseEngineeringApproverRoles";
    /// <summary>0052: documentos exigidos para o módulo contar como completo.</summary>
    public const string ReverseEngineeringRequiredDocs = "ReverseEngineeringRequiredDocs";
    /// <summary>0052: etapa da analisar-bug que só conclui consultando/citando a engenharia reversa (vazio desliga).</summary>
    public const string ReverseEngineeringGateStep = "ReverseEngineeringGateStep";
    /// <summary>0052: cobertura mínima do inventário do código (0–1) — abaixo disso o revisor vê o aviso.</summary>
    public const string ReverseEngineeringMinCoverage = "ReverseEngineeringMinCoverage";
    /// <summary>0052: modelos que substituem os do código ({"funcional": "markdown"}; {} = os do código).</summary>
    public const string ReverseEngineeringTemplates = "ReverseEngineeringTemplates";
    /// <summary>0053: banco de referência da engenharia reversa (JSON: environment, host, global, locals) — a DEMO.</summary>
    public const string ReverseEngineeringReferenceDatabase = "ReverseEngineeringReferenceDatabase";
    /// <summary>0053: palavras genéricas de interface fora da cobertura de termos do glossário (JSON: lista).</summary>
    public const string ReverseEngineeringGlossaryExclusions = "ReverseEngineeringGlossaryExclusions";
    /// <summary>0054: seção antiga da Base Solvace → documentos da engenharia reversa que a substituem (JSON).</summary>
    public const string ReverseEngineeringSupersedes = "ReverseEngineeringSupersedes";
    /// <summary>0056: de onde vêm as traduções do glossário — o Multilingual do revamp (JSON; credencial só local).</summary>
    public const string ReverseEngineeringTranslations = "ReverseEngineeringTranslations";
    /// <summary>0058: etapa OPCIONAL de infra da engenharia reversa — contas/perfis/regiões da AWS que o CLI consulta (JSON; só leitura, sem segredo).</summary>
    public const string ReverseEngineeringInfra = "ReverseEngineeringInfra";
    /// <summary>0066: como a engenharia reversa gera — modelo dos subagentes, paralelismo, orçamento da área, checkpoint, idade do retrato (JSON).</summary>
    public const string ReverseEngineeringGeneration = "ReverseEngineeringGeneration";
    /// <summary>0097: a visão prática é sob demanda — sugerida quando o módulo tem ao menos N perguntas sem resposta no Pergunte (padrão 3).</summary>
    public const string ReverseEngineeringPracticalMinQuestions = "ReverseEngineeringPracticalMinQuestions";
    /// <summary>0063: etapas padrão do plano de análise da analisar-bug (JSON: [{key,title,description,kind?}]) — a skill usa quando o plano nasce.</summary>
    public const string AnalysisDefaultSteps = "AnalysisDefaultSteps";
    /// <summary>0069: testes locais da correção — "changed" (só os specs do que mudou, uma vez) ou "off" (só o CI do PR).</summary>
    public const string CorrectionLocalTests = "CorrectionLocalTests";
    /// <summary>0069: limite em segundos dos testes locais da correção (passou → segue para o PR; o CI valida).</summary>
    public const string CorrectionTestMaxSeconds = "CorrectionTestMaxSeconds";
    /// <summary>0074: perfis de destino da promoção em lote por tipo de repositório (JSON: {profiles: {kind: {label, targets: [{branch, draft?, mode?}]}}}); {version} = a versão do lote.</summary>
    public const string PromotionProfiles = "PromotionProfiles";
    /// <summary>0074: padrão do nome da branch do cherry-pick ({branch}, {target}; 0085: {suffix} = sufixo do destino no BranchSuffixByTarget).</summary>
    public const string PromotionBranchPattern = "PromotionBranchPattern";
    /// <summary>0075: linhas de contexto antes e depois do foco na fotografia do código citado (prmake-plan.sh coderef).</summary>
    public const string CodeRefContextLines = "CodeRefContextLines";
    /// <summary>0075: etapas da analisar-bug que só concluem com toda citação caminho:linha fotografada (lista; vazio desliga).</summary>
    public const string CodeRefGateSteps = "CodeRefGateSteps";
    /// <summary>0075: PR da branch de QA mesclado move o card para Dev Test in QA sozinho (true/false).</summary>
    public const string AutoDevTestInQa = "AutoDevTestInQa";
    /// <summary>0075: branches de destino que contam como QA (lista; "qa*" = prefixo).</summary>
    public const string QaBranchPattern = "QaBranchPattern";
    /// <summary>0075: o resumo da situação (chamado, PR, QA) vai sozinho para a discussion do card no DevOps (true/false).</summary>
    public const string SituationPostToDevOps = "SituationPostToDevOps";
    /// <summary>0076: etapas da analisar-bug que só concluem com as evidências do card (DevOps) importadas e abertas (lista; vazio desliga).</summary>
    public const string EvidenceGateSteps = "EvidenceGateSteps";
    /// <summary>0128: modelo do subagente leitor de evidências (vídeo, áudio, compactado, arquivo grande → texto).</summary>
    public const string EvidenceReaderModel = "EvidenceReaderModel";
    /// <summary>0128: quantos leitores de evidência a análise levanta ao mesmo tempo.</summary>
    public const string EvidenceReaderParallel = "EvidenceReaderParallel";
    /// <summary>0078: assistente do card (sugestões que não travam: estimativa, horas, publicação) ligado (true/false).</summary>
    public const string AssistantEnabled = "AssistantEnabled";
    /// <summary>0078: etapas que sugerem lançar horas ao concluir (lista; "corrigir-*" = prefixo).</summary>
    public const string AssistantHoursSteps = "AssistantHoursSteps";
    /// <summary>0078: horas sugeridas por etapa concluída.</summary>
    public const string AssistantHoursPerStep = "AssistantHoursPerStep";
    /// <summary>0078: média de horas do time por card (o assistente avisa quando passa).</summary>
    public const string AssistantAverageHours = "AssistantAverageHours";
    /// <summary>0085: média de horas do time por bug (vazio = AssistantAverageHours).</summary>
    public const string AssistantAverageHoursBug = "AssistantAverageHoursBug";
    /// <summary>0085: média de horas do time por User Story (vazio = AssistantAverageHours).</summary>
    public const string AssistantAverageHoursUserStory = "AssistantAverageHoursUserStory";
    /// <summary>0080: modelo do Especialista do caso nas respostas rápidas (apelido ou id; vazio = padrão da máquina).</summary>
    public const string SpecialistModel = "SpecialistModel";
    /// <summary>0080: modelo do Especialista do caso ao "investigar a fundo".</summary>
    public const string SpecialistDeepModel = "SpecialistDeepModel";
    /// <summary>79047: esforço (<c>--effort</c>) do especialista ao investigar a fundo — inclusive diagnóstico detectado (padrão high).</summary>
    public const string SpecialistDeepEffort = "SpecialistDeepEffort";
    /// <summary>0123: orientações a mais do Mako (vão no fim do pedido, como as dos especialistas).</summary>
    public const string MakoInstructions = "MakoInstructions";
    /// <summary>79047: esforço da análise pelo executor (padrão high).</summary>
    public const string ExecutorAnalysisEffort = "ExecutorAnalysisEffort";
    /// <summary>79047: esforço da correção (plano de correção) pelo executor (padrão medium).</summary>
    public const string ExecutorCorrectionEffort = "ExecutorCorrectionEffort";
    /// <summary>79047: esforço dos itens de trabalho (pesquisa, reprodução, validação e código; padrão high).</summary>
    public const string ExecutorWorkItemEffort = "ExecutorWorkItemEffort";
    /// <summary>0102: modelo do Claude Code nas perguntas da Base Solvace pelo executor (padrão sonnet).</summary>
    public const string BaseAskExecutorModel = "BaseAskExecutorModel";
    /// <summary>0102: esforço (<c>--effort</c>) nas perguntas da Base Solvace pelo executor (padrão low).</summary>
    public const string BaseAskExecutorEffort = "BaseAskExecutorEffort";
    /// <summary>0102: esforço no "Analisar a fundo" pelo executor (padrão medium).</summary>
    public const string BaseAskExecutorDeepEffort = "BaseAskExecutorDeepEffort";
    /// <summary>0111: modelo do Claude Code nas ações de IA da tela pelo executor (padrão sonnet).</summary>
    public const string AiExecutorModel = "AiExecutorModel";
    /// <summary>0111: esforço (<c>--effort</c>) nas ações de IA da tela pelo executor (padrão low).</summary>
    public const string AiExecutorEffort = "AiExecutorEffort";
    /// <summary>0111: quanto a tela espera o texto do executor, em segundos (padrão 180; 30 a 280 — o Cloud Run corta em 300).</summary>
    public const string AiExecutorTimeoutSeconds = "AiExecutorTimeoutSeconds";
    /// <summary>0085: etapas padrão do plano de análise de User Story (analisar-us; mesmo formato de AnalysisDefaultSteps).</summary>
    public const string UsAnalysisDefaultSteps = "UsAnalysisDefaultSteps";
    /// <summary>0085: sufixo da branch de trabalho por destino (JSON: {"release-version": "-rv", ...}) — hotfix/77434-rv.</summary>
    public const string BranchSuffixByTarget = "BranchSuffixByTarget";
    /// <summary>0085: tipos de sub-tarefa dos itens de trabalho (JSON: [{kind, label, icon, executor, params[{key,label}], undo}]).</summary>
    public const string WorkItemTaskKinds = "WorkItemTaskKinds";
    /// <summary>0085: modelos prontos de itens de trabalho (JSON: [{key, title, description, type?, tasks[{title, kind, executor?, params}]}]; marcadores {card}, {branch}, {suffix:destino}, {repository}, {flowTargets}).</summary>
    public const string WorkItemTemplates = "WorkItemTemplates";
    /// <summary>0085: itens de trabalho rodando ao mesmo tempo por máquina (fora do limite de execuções da pista principal).</summary>
    public const string WorkItemSlots = "WorkItemSlots";

    /// <summary>0085 r4: tipos de item de trabalho (JSON: [{key, label, icon, color, description}]).</summary>
    public const string WorkItemTypes = "WorkItemTypes";

    /// <summary>0092: ambientes de validação (JSON: {environments: [{key, label, url, user?, kind?, readOnly?, database?}], plantAdminPattern, corporate, defaults}).</summary>
    public const string ValidationEnvironments = "ValidationEnvironments";

    /// <summary>0109: servidores de banco conhecidos para "Meus acessos" (JSON: [{alias, label, hosts?}]) — só nomes/hosts; senha só na máquina.</summary>
    public const string DatabaseServers = "DatabaseServers";

    /// <summary>
    /// 0110: repositórios que o executor clona adiantado (clone parcial em <c>~/.prmake/repos</c>, "gerenciados") depois da
    /// instalação, para a primeira análise não esperar o clone. Lista (vírgula ou linha); vazia = nenhum. O mapa da pessoa
    /// (clone próprio) sempre vence.
    /// </summary>
    public const string ManagedRepositoriesPrefetch = "ManagedRepositoriesPrefetch";

    /// <summary>0100: ambientes da aba AWS (JSON: [{key, label, host, tier?, order}]) — host do CloudFront de cada ambiente; tier fixo vence a descoberta.</summary>
    public const string AwsDeployEnvironments = "AwsDeployEnvironments";
    /// <summary>0100: deploy em andamento no retrato → nova coleta (mesma máquina) daqui a N minutos.</summary>
    public const string AwsDeployFollowMinutes = "AwsDeployFollowMinutes";
    /// <summary>0100: quantas coletas de acompanhamento no máximo por pedido.</summary>
    public const string AwsDeployFollowMax = "AwsDeployFollowMax";

    /// <summary>
    /// 0099 (ajustes 2): campos do card do DevOps para cada parte da história/bug escrita na Mesa de gestão (JSON:
    /// {"user-story": {type, description, acceptanceCriteria}, "bug": {type, description, reproSteps}}; priority/severity opcionais).
    /// </summary>
    public const string DeskStoryFieldMap = "DeskStoryFieldMap";

    /// <summary>
    /// 0112: orientações a mais (Governança → Ações inteligentes) acrescentadas no pedido de cada especialista e do Pergunte
    /// pelo executor/provedor. Vazio = só as instruções de sempre (o prompt do código e a skill).
    /// </summary>
    public const string SpecialistCaseInstructions = "SpecialistCaseInstructions";
    public const string SpecialistDeskInstructions = "SpecialistDeskInstructions";
    public const string SpecialistPrmakeInstructions = "SpecialistPrmakeInstructions";
    public const string BaseAskInstructions = "BaseAskInstructions";

    /// <summary>
    /// 0120: limite de caracteres por mês do tradutor da barra (o Google cobra o que passa de 500.000). Ausente = 500.000;
    /// 0 = tradutor desligado.
    /// </summary>
    public const string TranslatorMonthlyCharLimit = "TranslatorMonthlyCharLimit";
}
