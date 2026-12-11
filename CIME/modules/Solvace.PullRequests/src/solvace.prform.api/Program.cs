using System.Reflection;
using Cime.BuildingBlocks.Cache;
using Cime.BuildingBlocks.CorsPolice;
using Cime.BuildingBlocks.RealTime;
using Cime.BuildingBlocks.ExceptionHandlerMiddleware;
using Cime.BuildingBlocks.Security;
using Cime.BuildingBlocks.Swagger;
using Cime.BuildingBlocks.GlobalExtensions;
using Microsoft.EntityFrameworkCore;
using solvace.prform.api.Auditing;
using solvace.prform.api.Startup;
using solvace.prform.Infra.Contexts;
using solvace.prform.Repositories;
using solvace.github.application.Extensions;
using solvace.azure.application.Extensions;
using solvace.ai.application.Extensions;
using solvace.prform.application;
using solvace.prform.application.Contracts;
using solvace.vacations.application.Contracts;
using solvace.vacations.infra.Extensions;
using solvace.timeline.infra.Extensions;
using solvace.executionplans.infra.Extensions;
using solvace.knowledge.infra.Extensions;
using solvace.governance.infra.Extensions;


var builder = WebApplication.CreateBuilder(args);

// Segredos de produção (0016): um único secret JSON por serviço no Secret Manager, montado pelo
// Cloud Run como arquivo (cabe na cota grátis). Tem precedência sobre appsettings e variáveis de
// ambiente; ausente no dev. SECRETS_FILE permite outro caminho (testes locais).
var secretsFile = Environment.GetEnvironmentVariable("SECRETS_FILE") ?? "/secrets/appsettings.secrets.json";
builder.Configuration.AddJsonFile(secretsFile, optional: true, reloadOnChange: false);

var assembly = Assembly.GetEntryAssembly();
var projectName = assembly?.GetName().Name;

builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<solvace.timeline.application.Contracts.IUserRepository, TimelineUserRepository>();
// Plano de execução (0024): PRs do card e marcos na Timeline, sobre os módulos GitHub e Timeline.
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IExecutionPullRequestSource, ExecutionPlanPullRequestSource>();
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IExecutionTimelineWriter, ExecutionPlanTimelineWriter>();
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IExecutionCardRegistrar, ExecutionPlanCardRegistrar>();
// 0091: entregas dos itens — PRs do card (do banco) e o compare do GitHub por repositório.
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IWorkDeliverableSources, solvace.prform.Execution.WorkDeliverableSources>();
builder.Services.AddScoped<solvace.prform.Execution.WorkDeliverableHooks>();
// Fila de execução e executores (0039): credencial do executor, binários publicados e a regra automática (WIQL).
builder.Services.AddSingleton<solvace.prform.Execution.ExecutorTokenIssuer>();
// 0130: chaves com validade — chaveiro (kid), fábrica, registro (auth.AccessKeys) para o handler e as chaves que a API emite.
builder.Services.AddSingleton(Cime.BuildingBlocks.Security.AccessKeys.SigningKeyRing.FromConfiguration(builder.Configuration));
builder.Services.AddSingleton<Cime.BuildingBlocks.Security.AccessKeys.AccessKeyTokens>();
builder.Services.AddScoped<solvace.prform.Security.AccessKeyRegistry>();
builder.Services.AddScoped<Cime.BuildingBlocks.Security.AccessKeys.IAccessKeyRegistry>(sp => sp.GetRequiredService<solvace.prform.Security.AccessKeyRegistry>());
builder.Services.AddScoped<solvace.prform.Security.AccessKeyIssuer>();
builder.Services.AddScoped<solvace.prform.Security.ClaudeOAuth>(); // 0131: login do Claude Code pelo navegador (OAuth do MCP)
builder.Services.AddScoped<solvace.prform.Execution.ExecutorPairingService>(); // 0132: máquina nova conectada pelo Permitir
builder.Services.AddSingleton<solvace.prform.Execution.LocalChannelTokens>(); // 0108: canal local tela ↔ executor (TimeProvider: AddGitHubModule)
builder.Services.AddSingleton<solvace.prform.Execution.CaseTokenIssuer>();  // 0080: token do Especialista do caso
builder.Services.AddSingleton<solvace.prform.Execution.BaseAskTokenIssuer>();  // 0102: token da pergunta da Base pelo executor
// 0111: ações de IA da tela pelo executor de quem pediu (o RoutedAIService do módulo de IA escolhe provedor ou executor).
builder.Services.AddScoped<solvace.ai.application.Contract.IAIExecutorRunner, solvace.prform.Execution.ExecutorAIRunner>();
builder.Services.AddSingleton<solvace.prform.Execution.ExecutionAgentCatalog>();
builder.Services.AddSingleton<solvace.executionplans.application.Contracts.IExecutionAgentInfo>(sp => sp.GetRequiredService<solvace.prform.Execution.ExecutionAgentCatalog>());
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IExecutionWorkItemSource, solvace.prform.Execution.ExecutionWorkItemSource>();
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IExecutionQueueSettings, solvace.prform.Execution.ExecutionQueueSettings>();
// 0041: REST e MCP com a mesma lógica (configuração das skills; ação do DevOps + Timeline).
builder.Services.AddScoped<solvace.prform.Skills.SkillsConfigService>();
// 0085: regras do PRMake calculadas para o card (GET Skills/rules, prmake_rules, contexto do especialista).
builder.Services.AddScoped<solvace.prform.Skills.SkillsRulesService>();
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IPrmakeRulesProvider>(sp => sp.GetRequiredService<solvace.prform.Skills.SkillsRulesService>());
// 0106: sinais de erro (cancelado logo depois, refeito, reaberto para refazer, pedido de mudanças) → lições da governança.
builder.Services.AddScoped<solvace.executionplans.application.Contracts.ILessonSignalSink, solvace.prform.Governance.LessonSignalSink>();
// 0106: PR do plano com pedido de mudanças novo → item "Atender o review do PR" + aviso na conversa + sinal.
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IPullRequestReviewHandler, solvace.prform.Execution.PullRequestReviewHandler>();
// 0085 r4: ferramentas (modelos) do card — catálogo, from-template, prmake_tools/prmake_tool_run — e os tipos de item.
builder.Services.AddScoped<solvace.prform.Skills.WorkItemToolsService>();
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IWorkItemTypeSource>(sp => sp.GetRequiredService<solvace.prform.Skills.WorkItemToolsService>());
builder.Services.AddScoped<solvace.prform.Promotion.PromotionService>();  // 0074: promoção de PRs em lote
builder.Services.AddScoped<solvace.prform.Promotion.PromotionParser>();
builder.Services.AddScoped<solvace.prform.AwsDeploy.AwsDeployService>();  // 0100: aba AWS (índice, retrato, fila de coleta da máquina)
builder.Services.AddScoped<solvace.prform.Vpn.VpnService>();  // 0121: VPN pela barra do topo (estado por executor + pedido conectar/desligar)
// 0118: Sentry (só leitura) com o token pessoal de quem pediu.
builder.Services.AddScoped<solvace.prform.Sentry.SentryService>();
builder.Services.AddHttpClient(solvace.prform.Sentry.SentryService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddScoped<solvace.prform.Home.HomeCardsService>();
// 0119: tradutor da barra do topo (Google Cloud Translation pela conta de serviço do Cloud Run; sem banco, sem IA).
builder.Services.Configure<solvace.prform.Translation.TranslationOptions>(builder.Configuration.GetSection(solvace.prform.Translation.TranslationOptions.SectionName));
builder.Services.AddSingleton<solvace.prform.Translation.GoogleTranslationCredential>();
builder.Services.AddScoped<solvace.prform.Translation.TranslationService>();
// 0120: limite do mês (Configurações → Tradutor) e o gasto somado no banco sem a tradução esperar.
Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(builder.Services, TimeProvider.System);
builder.Services.AddScoped<solvace.prform.Translation.ITranslationSettings, solvace.prform.Translation.PluginTranslationSettings>();
// 0125: sessão encerrada por inatividade + oferta da biometria (Configurações → Sessão e acesso).
builder.Services.AddScoped<solvace.prform.Session.ISessionSettings, solvace.prform.Session.PluginSessionSettings>();
builder.Services.AddScoped<solvace.prform.Translation.ITranslationUsageStore, solvace.prform.Translation.TranslationUsageStore>();
builder.Services.AddSingleton<solvace.prform.Translation.TranslationUsageMeter>();
builder.Services.AddSingleton<solvace.prform.Translation.ITranslationUsageMeter>(sp => sp.GetRequiredService<solvace.prform.Translation.TranslationUsageMeter>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<solvace.prform.Translation.TranslationUsageMeter>());
// 0135: uso por fora da tela (executor, MCP, skills, API) — somado em memória, gravado por hora a cada minuto.
builder.Services.AddScoped<solvace.prform.Usage.IExternalUsageStore, solvace.prform.Usage.ExternalUsageStore>();
builder.Services.AddSingleton<solvace.prform.Usage.ExternalUsageMeter>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<solvace.prform.Usage.ExternalUsageMeter>());
builder.Services.AddHttpClient(solvace.prform.Translation.TranslationService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10));
// 0099 (ajustes 2): acompanhamento do épico (PRs, DevOps, AWS em lote) e perfil de quem pede (papéis do schema auth).
builder.Services.AddScoped<solvace.prform.Execution.EpicMonitorService>();
builder.Services.AddScoped<solvace.prform.Execution.DeskProfileService>();
builder.Services.AddScoped<solvace.prform.Admin.CardResetService>();  // 0061: recomeçar um card
builder.Services.AddScoped<solvace.prform.Execution.DevOpsActionRunner>();
// 0099: Mesa de gestão — gravações no DevOps (Timeline + devopsCardsUpdated) e os pontos que o épico (B1) liga no Q1.
builder.Services.AddScoped<solvace.prform.Execution.DevOpsDeskRunner>();
builder.Services.AddScoped<solvace.prform.Execution.IEpicCardSource, solvace.prform.Execution.EpicCardSource>();
builder.Services.AddScoped<solvace.prform.Execution.IDevOpsCardCreatedHook, solvace.prform.Execution.EpicCardCreatedHook>();
builder.Services.AddScoped<solvace.prform.Execution.EpicStoryConverter>();  // 0099 ajustes 2: história do épico → card do DevOps
// Card 78525: imagens anexo: da especificação da US sobem como anexo do DevOps.
builder.Services.AddScoped<solvace.azure.application.Contract.ISpecImageSource, solvace.prform.Execution.SpecImageSource>();
builder.Services.AddScoped<solvace.prform.Execution.CodeCitationGate>();  // 0075: citações de código fotografadas
builder.Services.AddScoped<solvace.prform.Execution.EvidenceGate>();  // 0076: evidências do card abertas na análise
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IExecutionCardEvidenceSource, solvace.prform.Execution.ExecutionCardEvidenceSource>();
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IExecutionCardDevOps, solvace.prform.Execution.ExecutionCardDevOps>();  // 0075: Dev Test in QA, situação
builder.Services.AddScoped<solvace.executionplans.application.Contracts.ICardHandlingClosing, solvace.prform.Execution.CardHandlingClosing>();  // 0117: fechamento do card tratado pelos itens
builder.Services.AddMemoryCache();
// 0070: respostas comprimidas (documentos da engenharia reversa chegam a 1 MB de markdown; o export, a 8 MB).
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
    o.MimeTypes = Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes.Concat(["text/markdown", "application/problem+json"]);
});
// MCP remoto do PRMake (0039): /mcp, Streamable HTTP sem sessão (Cloud Run), autenticado pela x-api-key.
builder.Services.AddMcpServer(o =>
    {
        o.ServerInfo = new ModelContextProtocol.Protocol.Implementation { Name = "prmake", Version = "1.0.0" };
        o.ServerInstructions = solvace.prform.Execution.PrmakeMcpTools.Instructions;
    })
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<solvace.prform.Execution.PrmakeMcpTools>()
    // 0052: Base Solvace (engenharia reversa por item, seções, KC) pelo MCP — a análise consulta antes do código.
    .WithTools<solvace.prform.Execution.PrmakeBaseMcpTools>()
    // 0102: resposta da pergunta da Base Solvace pelo executor.
    .WithTools<solvace.prform.Execution.BaseAskMcpTools>()
    // 0080: Especialista do caso (conversa do card).
    .WithTools<solvace.prform.Execution.CaseChatMcpTools>()
    // 0085: regras do card e itens de trabalho.
    .WithTools<solvace.prform.Execution.WorkItemMcpTools>()
    // 0085 r5: arquivos do item de trabalho (gravar/listar/ler).
    .WithTools<solvace.prform.Execution.WorkItemFileMcpTools>()
    // 0085 r5: abrir PR pelo PRMake (skill e Especialista do caso, a pedido da pessoa).
    .WithTools<solvace.prform.Execution.PullRequestMcpTools>()
    // 0115: código pelo GitHub do PRMake (buscar, ler, fotografar) com a integração de quem pediu.
    .WithTools<solvace.prform.Execution.GitHubCodeMcpTools>()
    // 0101: padrões de banco e de aplicação (ler os do card e conferir antes de gravar).
    .WithTools<solvace.prform.Execution.StandardsMcpTools>()
    // 0099: épicos da Mesa de gestão e markdown → PDF nos arquivos do item.
    .WithTools<solvace.prform.Execution.EpicMcpTools>()
    // 0099: Azure DevOps da Mesa de gestão (metadados, consulta, ler/criar/editar/mover cards).
    .WithTools<solvace.prform.Execution.DevOpsMcpTools>()
    // 0099 (ajustes 2): histórias e bugs do épico (rascunhos no PRMake → card do DevOps a pedido).
    .WithTools<solvace.prform.Execution.EpicStoryMcpTools>()
    // 0099 (ajustes 2): acompanhamento das entregas do épico (prmake_epic_monitor).
    .WithTools<solvace.prform.Execution.EpicMonitorMcpTools>()
    // 0106: lições aprendidas (gravar/reforçar, sinais de erro) e o review dos PRs (ler, responder, pedir nova revisão).
    .WithTools<solvace.prform.Execution.LessonsMcpTools>()
    .WithTools<solvace.prform.Execution.GovernanceConfigMcpTools>()  // 0112: skills/ações/ferramentas sem deploy (Especialista do PRMake)
    .WithTools<solvace.prform.Execution.SentryMcpTools>()  // 0118: Sentry (só leitura) com o token de quem pediu
    .WithTools<solvace.prform.Execution.TeamsMcpTools>()  // 0122: grupos do Teams e envio a pedido de quem pediu
    .WithTools<solvace.prform.Execution.MakoMcpTools>()  // 0123: Mako — memória, feed, tarefas, permissões (só a dona)
    // 0096: mudanças do plano pelo Especialista do caso (pausa/retoma o tratamento, ator "a pedido de", cartão da ação).
    .WithRequestFilters(f =>
    {
        // 0098: governança primeiro (barra antes do especialista pausar o tratamento) e registra toda chamada.
        f.AddCallToolFilter(solvace.prform.Governance.GovernanceMcpFilter.Filter);
        f.AddCallToolFilter(solvace.prform.Execution.SpecialistPlanEdits.Filter);
        // 0102: a pergunta da Base só vê as ferramentas dela.
        f.AddListToolsFilter(solvace.prform.Execution.BaseAskMiddleware.ListFilter);
    });
// 0085 r5: ações do Especialista do caso a pedido de uma pessoa (marca "via Especialista", cartão de ação na conversa).
builder.Services.AddScoped<solvace.prform.Execution.SpecialistActions>();
// 0099: PDF gerado no servidor para os arquivos do item (REST WorkItems/{n}/files/pdf e MCP prmake_pdf).
builder.Services.AddScoped<solvace.prform.Execution.WorkItemPdfService>();
// Skills do Claude Code publicadas pelo PRMake (0024): pasta skills/ copiada para a imagem.
builder.Services.AddSingleton<solvace.prform.Skills.SkillsCatalog>();
// 0112: skills vigentes (deploy + ajustes da governança sem deploy).
builder.Services.AddSingleton<solvace.prform.Skills.ISkillOverlay, solvace.prform.Skills.SkillOverlayProvider>();
builder.Services.AddSingleton<solvace.prform.Skills.SkillsService>();
builder.Services.AddScoped<solvace.prform.Governance.SkillsGovernanceService>();
builder.Services.AddScoped<solvace.prform.Governance.GovernanceCardScope>();
builder.Services.AddScoped<solvace.prform.Governance.SmartActionsService>();
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IPrmakeGovernanceContext, solvace.prform.Governance.PrmakeGovernanceContext>();
// Base de conhecimento Solvace (0033): configuração do KC vem do plugin "Knowledge Center Configurations".
builder.Services.AddScoped<solvace.knowledge.application.Contracts.IKnowledgeSettingsProvider, solvace.prform.Knowledge.PluginKnowledgeSettingsProvider>();
builder.Services.AddScoped<solvace.knowledge.application.Contracts.IReverseAccess, solvace.prform.Knowledge.HttpReverseAccess>();  // 0097: engenharia reversa lida por todo usuário autenticado (0074: só admin)
// Engenharia reversa por módulo (0052): aprovadores, documentos exigidos e trava vêm do "Skills Configurations".
builder.Services.AddScoped<solvace.knowledge.application.Contracts.IReverseSettingsProvider, solvace.prform.Knowledge.PluginReverseSettingsProvider>();
builder.Services.AddScoped<solvace.prform.Knowledge.ArchitectureChatService>();
builder.Services.AddScoped<solvace.prform.Knowledge.ArchitectureAskService>();
builder.Services.AddScoped<solvace.prform.Knowledge.ArchitectureGuideService>();
builder.Services.AddScoped<solvace.prform.Knowledge.ArchitectureLearnService>();
builder.Services.AddScoped<IFormApplication, FormApplication>();
builder.Services.AddScoped<IPullRequestApplication, PullRequestApplication>();
builder.Services.AddScoped<IHandoverApplication, HandoverApplication>();
builder.Services.AddScoped<IPluginApplication, PluginApplication>();
// 0086: configurações por seção — catálogo resolvido, PATCH só das chaves alteradas e histórico (também no PUT antigo).
builder.Services.AddScoped<solvace.prform.application.Contracts.IPluginSettingHistory, solvace.prform.PluginSettings.PluginSettingHistory>();
builder.Services.AddScoped<solvace.prform.PluginSettings.PluginSettingsService>();

builder.Services.AddSingleton<IPluginCacheManager, PluginCacheManager>();
// Integrações pessoais (feature 0002): segredos dos usuários criptografados com a chave de UserIntegrations.
builder.Services.Configure<solvace.prform.application.Security.UserIntegrationOptions>(
    builder.Configuration.GetSection(solvace.prform.application.Security.UserIntegrationOptions.SectionName));
builder.Services.AddSingleton<solvace.prform.application.Security.ISecretProtector, solvace.prform.application.Security.AesGcmSecretProtector>();
builder.Services.AddScoped<solvace.prform.application.UserIntegrations.IUserPluginConfigurationApplication, solvace.prform.application.UserIntegrations.UserPluginConfigurationApplication>();
builder.Services.AddScoped<solvace.prform.application.UserIntegrations.IPluginConfigurationResolver, solvace.prform.application.UserIntegrations.PluginConfigurationResolver>();
// Pedido de aprovação de PR no Teams via Workflow (feature 0007).
builder.Services.AddScoped<solvace.prform.application.Teams.ITeamsApprovalService, solvace.prform.application.Teams.TeamsApprovalService>();
var teamsWebhook = builder.Services.AddHttpClient(solvace.prform.application.Teams.TeamsApprovalService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15));
// 0122: e2e local — só em Development e com Teams:FakeWebhookBase, o POST ao Workflow vai para o servidor falso.
if (builder.Environment.IsDevelopment() && Uri.TryCreate(builder.Configuration["Teams:FakeWebhookBase"], UriKind.Absolute, out var fakeTeams))
    teamsWebhook.AddHttpMessageHandler(() => new solvace.prform.Teams.TeamsWebhookRedirectHandler(fakeTeams));
// 0122: grupos do Teams, modelos e o envio da sub-tarefa teams-message pelo servidor.
builder.Services.AddScoped<solvace.prform.Teams.TeamsGroupService>();
// 0123: Mako — radar dos monitores (DevOps/GitHub da pessoa, sem IA) e o que o pacote de contexto lê do host (papéis, uso).
builder.Services.AddScoped<solvace.prform.Mako.MakoHostContext>();
builder.Services.AddScoped<solvace.executionplans.application.Contracts.IMakoHostContext>(sp => sp.GetRequiredService<solvace.prform.Mako.MakoHostContext>());
builder.Services.AddScoped<solvace.executionplans.application.IMakoRadar, solvace.prform.Mako.MakoRadar>();
// 0133: caixa de PRs (barra do topo e monitor de PRs) e o vigia do relay (config + wake).
builder.Services.AddScoped<solvace.prform.Mako.PrInbox>();
builder.Services.AddSingleton<solvace.prform.Mako.MakoWatch>();
builder.Services.AddScoped<solvace.executionplans.application.Contracts.ITeamsTaskSender>(sp => sp.GetRequiredService<solvace.prform.Teams.TeamsGroupService>());
// 0098: governança — completa o lote da trilha (card/fase pelo plano ou item) e roda os gatilhos do servidor.
builder.Services.AddScoped<solvace.governance.application.Contracts.IGovernanceEventEnricher, solvace.prform.Governance.GovernanceEventEnricher>();
builder.Services.AddScoped<solvace.governance.application.Contracts.IGovernanceServerHookRunner, solvace.prform.Governance.GovernanceServerHookRunner>();
builder.Services.AddHttpClient(solvace.prform.Governance.GovernanceServerHookRunner.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddScoped<solvace.prform.Governance.GovernanceMetrics>();
builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(o => o.Filters.Add<solvace.prform.api.Filters.PersonalIntegrationExceptionFilter>());
// 0099: chave de épico (E123) nas rotas de card do DevOps → 404 limpo (a Mesa reaproveita componentes da Bancada).
builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(o => o.Filters.Add<solvace.prform.api.Filters.EpicKeyCardFilter>());
builder.Services.AddHostedService<PluginCacheHostedService>();
// Índice da engenharia reversa pronto antes da primeira pergunta (na instância nova a busca fria levava ~25 s).
builder.Services.AddSingleton<solvace.prform.Knowledge.ReverseIndexWarmup>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<solvace.prform.Knowledge.ReverseIndexWarmup>());

// Provider de opções de tempo real: lê do plugin "Realtime Configurations" com fallback para o
// ambiente. Registrado antes de AddRealTimeService (que usa TryAdd) para prevalecer sobre o default.
builder.Services.AddSingleton<IRealTimeOptionsProvider, PluginRealTimeOptionsProvider>();

builder.Services
    .AddEndpointsApiExplorer()
    .AddSecurityAuth()
    .AddGlobalServices()
    .AddSwaggerConfig(projectName!)
    .AddCorsPolice()
    .AddRealTimeService(builder.Configuration)
    .AddCacheService()
    .AddGitHubModule(builder.Configuration)
    .AddAzureModule(builder.Configuration)
    .AddAIModule(builder.Configuration)
    .AddVacationModule(builder.Configuration)
    .AddTimelineModule(builder.Configuration)
    .AddExecutionPlanModule(builder.Configuration)
    .AddKnowledgeModule(builder.Configuration)
    .AddGovernanceModule(builder.Configuration);




// PostgreSQL (feature 0015): os contextos do host (prform, vacations, timeline, execution — 0023), cada um no seu
// schema. Chave nova de propósito: a versão anterior (MySQL) lia "DefaultConnection", que continua
// existindo para o rollback.
var connString = builder.Configuration.GetConnectionString("PrformDatabase");

// Auditoria automática (CreatedBy/UpdatedBy) a partir do usuário autenticado.
builder.Services.AddHttpContextAccessor();
// Consumo de IA por ação (0042): o PluginAIService chama o recorder a cada geração.
builder.Services.AddScoped<solvace.ai.application.Contract.IAIUsageRecorder, solvace.prform.AiUsage.AiUsageRecorder>();
builder.Services.AddScoped<AuditSaveChangesInterceptor>();

builder.Services.AddDbContext<DefaultContext>((sp, x) => x
    // Banco remoto (MonsterASP) via internet pública: habilita retry em falhas transitórias.
    .UseNpgsql(connString, npgsql => npgsql
        .MigrationsHistoryTable("__EFMigrationsHistory", DefaultContext.Schema)
        .EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorCodesToAdd: null))
    .AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>()));

// Usuários da Cime.Auth (schema "auth"), no mesmo database dos módulos do host (0016).
builder.Services.AddDbContext<AuthenticationContext>(x => x.UseNpgsql(
    connString,
    npgsql => npgsql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorCodesToAdd: null)));


var app = builder.Build();
// Migrações fora do startup (0018): o pipeline roda esta mesma imagem com "--migrate" (Cloud Run
// Job) antes de publicar a revisão; se falhar, o deploy não acontece. Subindo normalmente, a API
// não migra (cold start menor). Localmente: dotnet run -- --migrate.
if (args.Contains("--migrate"))
{
    // Migrations de todos os contexts, protegidas por advisory lock do PostgreSQL. Falha => exit 1 na
    // hora (o pipeline para). Não depende da exceção "não tratada": no teste o processo ficou vivo.
    try
    {
        await app.MigratePostgresWithLockAsync();
    }
    catch (Exception ex)
    {
        app.Logger.LogCritical(ex, "Falha ao aplicar as migrations.");
        Environment.Exit(1);
    }
    return;
}



// 0070: Server-Timing + log de requisição lenta; compressão fora do MCP (Streamable HTTP) e do hub de tempo real.
EfCommandObserver.Start();
app.UseMiddleware<RequestTimingMiddleware>();
var realTimeHubPath = builder.Configuration.GetSection("RealTime")["HubPath"] ?? "/ws";
app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments("/mcp") && !ctx.Request.Path.StartsWithSegments(realTimeHubPath),
    branch => branch.UseResponseCompression());

app.UseHttpsRedirection()
    .UseSwaggerConfig(projectName!)
    .UseCors("CorsPolicy")
    .UseMiddleware<ExceptionHandlerMiddleware>()
    // 0135: uso por fora da tela (executor, MCP, skills, API), separado do uso real em tela.
    .UseMiddleware<solvace.prform.Usage.ExternalUsageMiddleware>()
    // 0130: o que cada permissão da chave libera (skills, somente leitura, Base).
    .UseMiddleware<solvace.prform.Security.AccessKeyScopeMiddleware>()
    // 0039: credencial do executor só na fila/plano/skills/MCP e revogável na hora.
    .UseMiddleware<solvace.prform.Execution.ExecutorCredentialMiddleware>()
    // 0080: o que o token do Especialista do caso pode fazer (0096: inclusive ajustar o plano atual a pedido).
    .UseMiddleware<solvace.prform.Execution.CaseSpecialistMiddleware>()
    // 0102: o token da pergunta da Base só usa o MCP da Base (e a resposta).
    .UseMiddleware<solvace.prform.Execution.BaseAskMiddleware>()
    // 0098: regras da governança e trilha de toda gravação HTTP (depois de saber quem é o especialista/executor).
    .UseMiddleware<solvace.prform.Governance.GovernanceMiddleware>();

// Gate de api-key + mapeamento do hub. Antes do MapControllers para garantir que o middleware
// rode cedo no pipeline (antes da execução dos endpoints).
app.UseRealTimeService();

app.MapControllers();
// 0070: memória viva depois de uma coleta completa — só no Development (medição local antes/depois)
if (app.Environment.IsDevelopment())
    app.MapGet("/debug/memory", () =>
    {
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        var info = GC.GetGCMemoryInfo();
        return Results.Ok(new { liveMb = GC.GetTotalMemory(false) / 1048576, heapMb = info.HeapSizeBytes / 1048576, committedMb = info.TotalCommittedBytes / 1048576,
            rssMb = Environment.WorkingSet / 1048576 });
    }).AllowAnonymous();
app.MapMcp("/mcp").RequireAuthorization();
// 0131: descoberta, autorização, token, registro e revogação do OAuth do MCP + a tela de consentimento.
solvace.prform.Security.OAuthEndpoints.MapOAuth(app);
// 0132: instalador público, binário do executor com sha256 e pareamento da máquina (Permitir).
solvace.prform.Execution.ExecutorPairingEndpoints.MapExecutorPairing(app);
app.AddHealthCheckEndpoint(projectName!);

app.Run();