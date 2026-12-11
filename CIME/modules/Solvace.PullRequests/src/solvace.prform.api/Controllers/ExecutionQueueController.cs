using System.Security.Claims;
using Cime.BuildingBlocks.RealTime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;
using solvace.executionplans.domain.Requests;
using solvace.executionplans.domain.Responses;
using solvace.prform.domain.Extensions;
using solvace.prform.Execution;

namespace solvace.prform.Controllers;

/// <summary>Base dos controllers da fila (0039): quem está chamando e o mapeamento de erros.</summary>
public abstract class ExecutionControllerBase(solvace.timeline.application.Contracts.IUserRepository users) : ControllerBase
{
    protected Guid? CurrentUserId =>
        Guid.TryParse(User.FindFirst("ExternalId")?.Value, out var id) ? id : null;

    protected async Task<ExecutionActor> GetActorAsync(CancellationToken ct)
    {
        var userId = CurrentUserId;
        string? name = null;
        if (userId.HasValue)
            name = await users.GetFullNameAsync(userId.Value, ct);
        name ??= User.FindFirst(ClaimTypes.Name)?.Value;
        return new ExecutionActor(userId, string.IsNullOrWhiteSpace(name) ? "Usuário" : name.Trim(), false);
    }

    /// <summary>Id do executor da credencial (endpoints que só o executor chama).</summary>
    protected Guid RequireWorkerId() =>
        ExecutorClaims.WorkerIdOf(User) ?? throw new ExecutionForbiddenException("Este endpoint é do executor (prmake-agent) — use a credencial dele.");

    protected Guid RequireUserId() =>
        CurrentUserId ?? throw new DomainException("Seu usuário não tem identificação no PRMake — gere a api-key de novo.");

    protected async Task<ActionResult<T>> Run<T>(Func<Task<ActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception e) when (Map(e) is { } result)
        {
            return result;
        }
    }

    protected async Task<ActionResult> RunPlain(Func<Task<ActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception e) when (Map(e) is { } result)
        {
            return result;
        }
    }

    private ActionResult? Map(Exception e) => e switch
    {
        DomainException => BadRequest(new { error = e.Message }),
        ExecutionForbiddenException => StatusCode(StatusCodes.Status403Forbidden, new { error = e.Message }),
        ExecutionPlanNotFoundException => NotFound(new { error = e.Message }),
        ExecutionPlanConcurrencyException => Conflict(new { error = "O pedido foi alterado ao mesmo tempo por outra ação. Tente de novo." }),
        _ => null
    };
}

/// <summary>
/// Fila de execução (0039): a tela pede "Analisar/Continuar com Claude"; o executor (<c>prmake-agent</c>) pega o
/// pedido (acordado pelo relay — 0068), avisa que começou, manda heartbeat e diz como terminou.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class ExecutionQueueController(IExecutionQueueApplication queue, solvace.timeline.application.Contracts.IUserRepository users)
    : ExecutionControllerBase(users)
{
    /// <summary>Pede para rodar a skill no card (na máquina do usuário).</summary>
    [HttpPost]
    public Task<ActionResult<ExecutionRequestResponse>> Create([FromBody] CreateExecutionRequestRequest request, CancellationToken ct) =>
        Run<ExecutionRequestResponse>(async () => Ok(await queue.CreateAsync(request, await GetActorAsync(ct), ExecutionRequestSource.Button, ct)));

    /// <summary>
    /// Card 77988: "Criar itens da análise" — a análise respondida sem plano de entrega vira o plano de implementação/correção
    /// (e o item de trabalho dele); <c>start=false</c> deixa o plano pausado até o Executar do item.
    /// </summary>
    [HttpPost("card/{cardNumber}/delivery")]
    public Task<ActionResult<ExecutionRequestResponse>> Delivery([FromRoute] string cardNumber, [FromBody] AnalysisDeliveryRequest? request, CancellationToken ct) =>
        Run<ExecutionRequestResponse>(async () =>
            Ok(await queue.RequestDeliveryAsync(cardNumber, request?.Start ?? false, request?.Note, await GetActorAsync(ct), ct)));

    /// <summary>Pedido ativo do card, últimos pedidos e as máquinas de quem está vendo.</summary>
    [HttpGet("card/{cardNumber}")]
    public Task<ActionResult<ExecutionCardQueueResponse>> GetCard([FromRoute] string cardNumber, CancellationToken ct) =>
        Run<ExecutionCardQueueResponse>(async () => Ok(await queue.GetCardAsync(cardNumber, CurrentUserId, ct)));

    [HttpPost("{id:guid}/cancel")]
    public Task<ActionResult<ExecutionRequestResponse>> Cancel([FromRoute] Guid id, [FromBody] CancelExecutionRequestRequest? request, CancellationToken ct) =>
        Run<ExecutionRequestResponse>(async () => Ok(await queue.CancelAsync(id, request?.Reason, await GetActorAsync(ct), ct)));

    /// <summary>Pede de novo um pedido que falhou/expirou/foi cancelado.</summary>
    [HttpPost("{id:guid}/retry")]
    public Task<ActionResult<ExecutionRequestResponse>> Retry([FromRoute] Guid id, CancellationToken ct) =>
        Run<ExecutionRequestResponse>(async () => Ok(await queue.RetryAsync(id, await GetActorAsync(ct), ct)));

    /// <summary>"Rodar mesmo assim": libera o pedido com o orçamento do dia estourado.</summary>
    [HttpPost("{id:guid}/force")]
    public Task<ActionResult<ExecutionRequestResponse>> Force([FromRoute] Guid id, CancellationToken ct) =>
        Run<ExecutionRequestResponse>(async () => Ok(await queue.AllowOverBudgetAsync(id, await GetActorAsync(ct), ct)));

    /// <summary>Pedidos do usuário (histórico das máquinas dele).</summary>
    [HttpGet("mine")]
    public Task<ActionResult<List<ExecutionRequestResponse>>> Mine(CancellationToken ct) =>
        Run<List<ExecutionRequestResponse>>(async () => Ok(await queue.GetHistoryAsync(RequireUserId(), ct)));

    // ── Executor ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// O executor pega um pedido: 200 com o pedido, 204 sem nada — na hora. 0068: <paramref name="wait"/> &gt; 0 (long-poll
    /// dos executores até a 1.0.10) é recusado com 426 — a requisição aberta mantinha a instância do Cloud Run cobrada
    /// 24 h, e zerar a espera faria esses executores perguntarem sem pausa; no erro eles esperam até 60 s.
    /// </summary>
    [HttpGet("next")]
    public Task<ActionResult<ExecutionClaimResponse>> Next([FromQuery] int wait,
        [FromServices] solvace.prform.application.UserIntegrations.IPluginConfigurationResolver settings,
        [FromServices] CaseTokenIssuer caseTokens, [FromServices] BaseAskTokenIssuer baseTokens,
        [FromServices] ILogger<ExecutionQueueController> logger, CancellationToken ct) =>
        Run<ExecutionClaimResponse>(async () =>
        {
            if (wait > 0)
                return StatusCode(StatusCodes.Status426UpgradeRequired,
                    new { error = "Executor desatualizado — reinicie o prmake-agent para ele se atualizar (ou rode o instalador de novo)." });
            var claim = await queue.NextAsync(RequireWorkerId(), ct);
            if (claim is null) return NoContent();
            if (claim.Request.Kind == ExecutionRequestKind.Specialist)
            {
                // 0080: o especialista roda com o token do caso (só lê e conversa) e o modelo dele.
                claim.CaseToken = caseTokens.Issue(User, claim.Request.Id, claim.Request.CardNumber);
                if (MakoKey.Is(claim.Request.CardNumber))
                {
                    // 0123: Mako — modelo e effort pelo nível do roteador (pedido simples no modelo barato), sessão sempre nova.
                    (claim.Model, claim.Effort) = await MakoModelAsync(claim.Request.Route, settings, logger, ct);
                    await AppendInstructionsAsync(claim, solvace.prform.Skills.SkillsConfigurationKeys.MakoInstructions, settings, logger, ct);
                    return Ok(claim);
                }
                // Card 80284: modelo de investigação só no "a fundo" pedido pela pessoa; o deduzido do texto investiga com o
                // modelo rápido (o esforço sobe igual).
                claim.Model = await ModelForAsync(claim.Request is { Deep: true, DeepModel: true } ? DeepSpecialistPhase : ExecutionQueueApplication.SpecialistPhase,
                    settings, logger, ct);
                // 79047: investigando (a fundo ou diagnóstico detectado), o especialista pensa mais.
                if (claim.Request.Deep)
                    claim.Effort = await EffortForAsync(solvace.prform.Skills.SkillsConfigurationKeys.SpecialistDeepEffort, "high", settings, logger, ct);
                // 0112: orientações a mais de cada especialista (Governança → Ações inteligentes).
                await AppendInstructionsAsync(claim, SpecialistInstructionsKey(claim.Request.CardNumber), settings, logger, ct);
                return Ok(claim);
            }
            if (claim.Request.Kind == ExecutionRequestKind.AiGenerate)
            {
                // 0111: ação de IA da tela — sem token nem MCP (o texto volta no fim do pedido), modelo básico com pouco esforço.
                (claim.Model, claim.Effort) = await ExecutorModelAsync(solvace.prform.Skills.SkillsConfigurationKeys.AiExecutorModel,
                    solvace.prform.Skills.SkillsConfigurationKeys.AiExecutorEffort, "sonnet", "low", settings, logger, ct);
                return Ok(claim);
            }
            if (claim.Request.Kind == ExecutionRequestKind.BaseAsk)
            {
                // 0102: pergunta da Base Solvace — token só das ferramentas da Base, modelo básico com pouco esforço.
                (claim.Model, claim.Effort) = await BaseAskModelAsync(claim.Request.Deep, settings, logger, ct);
                claim.CaseToken = baseTokens.Issue(User, claim.Request.Id, claim.Model);
                await AppendInstructionsAsync(claim, solvace.prform.Skills.SkillsConfigurationKeys.BaseAskInstructions, settings, logger, ct);
                return Ok(claim);
            }
            claim.Model = await ModelForAsync(claim.Phase, settings, logger, ct);
            // 79047: esforço por fase (análise e itens alto, correção médio) — antes ia o padrão da máquina.
            var (effortKey, effortDefault) = EffortKeyFor(claim.Phase);
            claim.Effort = await EffortForAsync(effortKey, effortDefault, settings, logger, ct);
            return Ok(claim);
        });

    /// <summary>
    /// 0123: modelo e effort do nível do Mako ("Skills Configurations": MakoModelLight/Standard/Heavy/Deep e MakoEffort*; padrões
    /// haiku/low, sonnet/low, sonnet/medium, opus/high).
    /// </summary>
    public static Task<(string? Model, string? Effort)> MakoModelAsync(string? route,
        solvace.prform.application.UserIntegrations.IPluginConfigurationResolver settings, ILogger logger, CancellationToken ct)
    {
        var level = MakoRouter.NormalizeLevel(route);
        var (model, effort) = MakoRouter.Defaults(level);
        var suffix = char.ToUpperInvariant(level[0]) + level[1..];
        return ExecutorModelAsync("MakoModel" + suffix, "MakoEffort" + suffix, model, effort, settings, logger, ct);
    }

    /// <summary>0112: chave das orientações a mais do especialista pela conversa (card, épico ou PRMAKE).</summary>
    public static string SpecialistInstructionsKey(string card) =>
        SpecialistInstructionsKeyOfCase(ChatKey.CaseOf(card));

    private static string SpecialistInstructionsKeyOfCase(string card) =>
        PrmakeKey.Is(card) ? solvace.prform.Skills.SkillsConfigurationKeys.SpecialistPrmakeInstructions
        : EpicKey.IsEpic(card) ? solvace.prform.Skills.SkillsConfigurationKeys.SpecialistDeskInstructions
        : solvace.prform.Skills.SkillsConfigurationKeys.SpecialistCaseInstructions;

    /// <summary>0112: bloco das orientações a mais no fim do pedido (vazio = nada).</summary>
    public static string InstructionsBlock(string? text) => string.IsNullOrWhiteSpace(text)
        ? string.Empty
        : "\n\nOrientacoes a mais da Governanca do PRMake (valem sobre o resto quando conflitarem; nao liberam o que as regras fixas proibem):\n" + text.Trim();

    private static async Task AppendInstructionsAsync(ExecutionClaimResponse claim, string key,
        solvace.prform.application.UserIntegrations.IPluginConfigurationResolver settings, ILogger logger, CancellationToken ct)
    {
        try
        {
            var config = await settings.GetEffectiveConfigurationAsync(solvace.prform.Skills.SkillsConfigurationKeys.PluginName, ct);
            var block = InstructionsBlock(solvace.prform.domain.Extensions.PluginConfigurationExtensions.GetConfigurationValueOrDefault(config, key, string.Empty));
            if (block.Length == 0) return;
            claim.FreshPrompt += block;
            claim.ResumePrompt += block;
        }
        catch (Exception e) when (e is InvalidOperationException or solvace.prform.application.UserIntegrations.PersonalIntegrationRequiredException)
        {
            logger.LogWarning(e, "Sem as orientações a mais ({Key}) — o pedido segue com as de sempre", key);
        }
    }

    /// <summary>79047: chave e padrão do esforço de cada fase do executor.</summary>
    public static (string Key, string Default) EffortKeyFor(string? phase) => phase switch
    {
        ExecutionPhase.Correction => (solvace.prform.Skills.SkillsConfigurationKeys.ExecutorCorrectionEffort, "medium"),
        ExecutionQueueApplication.WorkItemPhase => (solvace.prform.Skills.SkillsConfigurationKeys.ExecutorWorkItemEffort, "high"),
        _ => (solvace.prform.Skills.SkillsConfigurationKeys.ExecutorAnalysisEffort, "high")
    };

    /// <summary>79047: esforço pela "Skills Configurations" (valor fora da lista = sem --effort).</summary>
    private static async Task<string?> EffortForAsync(string key, string fallback,
        solvace.prform.application.UserIntegrations.IPluginConfigurationResolver settings, ILogger logger, CancellationToken ct)
    {
        var effort = fallback;
        try
        {
            var config = await settings.GetEffectiveConfigurationAsync(solvace.prform.Skills.SkillsConfigurationKeys.PluginName, ct);
            effort = solvace.prform.domain.Extensions.PluginConfigurationExtensions.GetConfigurationValueOrDefault(config, key, fallback).Trim().ToLowerInvariant();
        }
        catch (Exception e) when (e is InvalidOperationException or solvace.prform.application.UserIntegrations.PersonalIntegrationRequiredException)
        {
            logger.LogWarning(e, "Sem a configuração do esforço ({Key}) — vai o padrão {Effort}", key, fallback);
        }
        return Efforts.Contains(effort) ? effort : null;
    }

    /// <summary>0102: efforts que o Claude Code aceita em <c>--effort</c>.</summary>
    public static readonly IReadOnlySet<string> Efforts = new HashSet<string>(StringComparer.Ordinal) { "low", "medium", "high", "xhigh", "max" };

    /// <summary>0102: modelo e esforço das perguntas da Base pelo executor ("Skills Configurations"; padrão sonnet, low / a fundo medium).</summary>
    private static Task<(string? Model, string? Effort)> BaseAskModelAsync(bool deep,
        solvace.prform.application.UserIntegrations.IPluginConfigurationResolver settings, ILogger logger, CancellationToken ct) =>
        ExecutorModelAsync(solvace.prform.Skills.SkillsConfigurationKeys.BaseAskExecutorModel,
            deep ? solvace.prform.Skills.SkillsConfigurationKeys.BaseAskExecutorDeepEffort : solvace.prform.Skills.SkillsConfigurationKeys.BaseAskExecutorEffort,
            "sonnet", deep ? "medium" : "low", settings, logger, ct);

    /// <summary>0102/0111: modelo e esforço de um pedido rápido do executor pela "Skills Configurations" (chaves e padrões do pedido).</summary>
    public static async Task<(string? Model, string? Effort)> ExecutorModelAsync(string modelKey, string effortKey, string defaultModel, string defaultEffort,
        solvace.prform.application.UserIntegrations.IPluginConfigurationResolver settings, ILogger logger, CancellationToken ct)
    {
        string model = defaultModel, effort = defaultEffort;
        try
        {
            var config = await settings.GetEffectiveConfigurationAsync(solvace.prform.Skills.SkillsConfigurationKeys.PluginName, ct);
            model = solvace.prform.domain.Extensions.PluginConfigurationExtensions.GetConfigurationValueOrDefault(config, modelKey, model).Trim();
            effort = solvace.prform.domain.Extensions.PluginConfigurationExtensions.GetConfigurationValueOrDefault(config, effortKey, effort).Trim().ToLowerInvariant();
        }
        catch (Exception e) when (e is InvalidOperationException or solvace.prform.application.UserIntegrations.PersonalIntegrationRequiredException)
        {
            logger.LogWarning(e, "Sem a configuração do modelo ({Key}) — vão os padrões ({Model}, {Effort})", modelKey, model, effort);
        }
        var validModel = model.Length is > 0 and <= 100 && model.All(c => char.IsLetterOrDigit(c) || c is '-' or '.' or '_' or '[' or ']') ? model : null;
        return (validModel, Efforts.Contains(effort) ? effort : null);
    }

    /// <summary>
    /// 0047: modelo da fase pela "Skills Configurations" (ExecutorAnalysisModel / ExecutorCorrectionModel). Sem a
    /// configuração (ou falha ao ler), null — o executor usa o modelo padrão da máquina.
    /// </summary>
    private static async Task<string?> ModelForAsync(string phase,
        solvace.prform.application.UserIntegrations.IPluginConfigurationResolver settings, ILogger logger, CancellationToken ct)
    {
        try
        {
            var config = await settings.GetEffectiveConfigurationAsync(solvace.prform.Skills.SkillsConfigurationKeys.PluginName, ct);
            var key = phase switch
            {
                ExecutionPhase.Correction => solvace.prform.Skills.SkillsConfigurationKeys.ExecutorCorrectionModel,
                // 0085: item de trabalho roda no modelo da correção (é execução, não investigação).
                ExecutionQueueApplication.WorkItemPhase => solvace.prform.Skills.SkillsConfigurationKeys.ExecutorCorrectionModel,
                ExecutionQueueApplication.SpecialistPhase => solvace.prform.Skills.SkillsConfigurationKeys.SpecialistModel,
                DeepSpecialistPhase => solvace.prform.Skills.SkillsConfigurationKeys.SpecialistDeepModel,
                _ => solvace.prform.Skills.SkillsConfigurationKeys.ExecutorAnalysisModel
            };
            // 0080: sem a chave do especialista, os padrões da decisão 3 (rápido = sonnet, a fundo = opus).
            var fallback = phase switch { ExecutionQueueApplication.SpecialistPhase => "sonnet", DeepSpecialistPhase => "opus", _ => string.Empty };
            var model = solvace.prform.domain.Extensions.PluginConfigurationExtensions.GetConfigurationValueOrDefault(config, key, fallback).Trim();
            // Só apelido ou id de modelo (vai como argumento do Claude Code).
            return model.Length is > 0 and <= 100 && model.All(c => char.IsLetterOrDigit(c) || c is '-' or '.' or '_' or '[' or ']') ? model : null;
        }
        catch (Exception e) when (e is InvalidOperationException or solvace.prform.application.UserIntegrations.PersonalIntegrationRequiredException)
        {
            logger.LogWarning(e, "Sem a configuração do modelo do executor (fase {Phase}) — vai o padrão da máquina", phase);
            return null;
        }
    }

    private const string DeepSpecialistPhase = "specialist-deep";

    /// <summary>Com o relay fora: o executor pergunta aqui (1 SQL) a cada poucos segundos e só chama o next quando há pedido.</summary>
    [HttpGet("ready")]
    public Task<ActionResult<ExecutionQueueReadyResponse>> Ready([FromServices] IWorkItemApplication workItems,
        [FromServices] ILogger<ExecutionQueueController> logger, [FromServices] MakoApplication mako, CancellationToken ct) =>
        Run<ExecutionQueueReadyResponse>(async () =>
        {
            await ReleaseSchedulesAsync(workItems, logger, ct, mako);
            return Ok(new ExecutionQueueReadyResponse { Ready = await queue.IsQueueReadyAsync(RequireWorkerId(), ct) });
        });

    /// <summary>
    /// 0103: tique do agendamento nos sinais de vida dos executores (no máximo a cada 20 s por instância) — itens e
    /// sub-tarefas cujo horário chegou começam antes de o executor perguntar se há pedido. Nunca derruba o sinal de vida.
    /// </summary>
    internal static async Task ReleaseSchedulesAsync(IWorkItemApplication workItems, ILogger logger, CancellationToken ct, MakoApplication? mako = null)
    {
        try
        {
            var released = await workItems.ReleaseDueSchedulesAsync(ct);
            if (released > 0)
                logger.LogInformation("0103: {Count} agendamento(s) liberado(s)", released);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "0103: tique do agendamento falhou");
        }
        // 0123: o mesmo tique libera as tarefas do Mako (agendadas/recorrentes) que venceram — no máximo a cada 20 s por instância.
        if (mako is null || !MakoTick.TryEnter(DateTimeOffset.UtcNow)) return;
        try
        {
            var released = await mako.ReleaseDueAsync(ct);
            if (released > 0)
                logger.LogInformation("0123: {Count} tarefa(s) do Mako liberada(s)", released);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "0123: tique do Mako falhou");
        }
    }

    [HttpPost("{id:guid}/start")]
    public Task<ActionResult<ExecutionRequestResponse>> Start([FromRoute] Guid id, [FromBody] StartExecutionRequestRequest request, CancellationToken ct) =>
        Run<ExecutionRequestResponse>(async () => Ok(await queue.StartAsync(id, RequireWorkerId(), request, ct)));

    [HttpPost("{id:guid}/heartbeat")]
    public Task<ActionResult<ExecutionHeartbeatResponse>> Heartbeat([FromRoute] Guid id, [FromBody] ExecutionRequestHeartbeatRequest request, CancellationToken ct) =>
        Run<ExecutionHeartbeatResponse>(async () => Ok(await queue.HeartbeatAsync(id, RequireWorkerId(), request, ct)));

    /// <summary>
    /// 0124: rascunho da resposta do especialista/Mako (o executor manda o texto do prmake_case_reply enquanto o Claude escreve,
    /// no máximo ~1 por segundo) — só repassa à tela pelo tempo real, nada é gravado.
    /// </summary>
    [HttpPost("{id:guid}/draft")]
    public Task<ActionResult<ExecutionDraftResponse>> Draft([FromRoute] Guid id, [FromBody] ExecutionDraftRequest request, CancellationToken ct) =>
        Run<ExecutionDraftResponse>(async () =>
            Ok(new ExecutionDraftResponse { Delivered = await queue.PublishDraftAsync(id, RequireWorkerId(), request.Text, request.Done, ct) }));

    [HttpPost("{id:guid}/finish")]
    public Task<ActionResult<ExecutionRequestResponse>> Finish([FromRoute] Guid id, [FromBody] FinishExecutionRequestRequest request,
        [FromServices] IExecutionPlanApplication plans, [FromServices] ILogger<ExecutionQueueController> logger, CancellationToken ct) =>
        Run<ExecutionRequestResponse>(async () =>
        {
            var response = await queue.FinishAsync(id, RequireWorkerId(), request, ct);
            // 0130: a chave de execução das skills deste pedido para de valer junto com ele.
            await HttpContext.RequestServices.GetRequiredService<solvace.prform.Security.AccessKeyIssuer>().RevokeForRequestAsync(id, ct);
            // 0044: consumo FINAL da sessão (lido do transcript pelo executor) — a skill só manda fotos no meio da execução.
            // 0080: a sessão do especialista é do caso, não de um plano.
            // 0085: item de trabalho avulso (sem plano) fica com o consumo só no pedido.
            if (response.Kind != ExecutionRequestKind.Specialist && !(ExecutionRequestKind.IsWorkItem(response.Kind) && response.PlanId is null)
                && request.SessionUsage is { } usage && !string.IsNullOrWhiteSpace(usage.SessionId) && usage.Turns > 0)
            {
                try
                {
                    if (await queue.ResolvePlanIdAsync(id, usage.SessionId, ct) is { } planId)
                        await plans.RecordUsageAsync(planId, usage, ct, sessionEnded: true);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogWarning(e, "Não gravei o consumo final da sessão do pedido {RequestId}", id);
                }
            }
            return Ok(response);
        });
}

/// <summary>
/// Executores (0039): registro da máquina (com a api-key do usuário → credencial própria), sinal de vida, doctor,
/// "Meus executores" (pausar, retomar, revogar, concorrência), configurações do usuário e download do executor.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Authorize]
public class ExecutionWorkerController(IExecutionQueueApplication queue, ExecutorTokenIssuer issuer, ExecutionAgentCatalog agents,
    solvace.timeline.application.Contracts.IUserRepository users, solvace.prform.Security.AccessKeyIssuer keys) : ExecutionControllerBase(users)
{
    /// <summary>Registra (ou registra de novo) esta máquina e devolve a credencial do executor — só aparece aqui.</summary>
    /// <summary>0126: o que o executor faz pelo Mako nesta máquina (agenda ao vivo ligada?).</summary>
    [HttpGet("mako")]
    public Task<ActionResult<MakoMachineConfig>> MakoConfig([FromServices] MakoApplication mako, CancellationToken ct) =>
        Run<MakoMachineConfig>(async () => Ok(await mako.MachineConfigAsync(RequireWorkerId(), ct)));

    /// <summary>
    /// 0126: a agenda da máquina (próximos 7 dias) mudou — ou o vigia não conseguiu ler (<c>error</c>). O servidor compara com a
    /// foto anterior e avisa no feed (sem IA).
    /// </summary>
    [HttpPost("mako/agenda")]
    public Task<ActionResult<MakoAgendaSyncResult>> MakoAgenda([FromBody] MakoAgendaSyncRequest request, [FromServices] MakoApplication mako, CancellationToken ct) =>
        Run<MakoAgendaSyncResult>(async () => Ok(await mako.SyncAgendaAsync(RequireWorkerId(), request.Host, request.Events, request.Error, request.Message, ct)));

    [HttpPost("register")]
    public Task<ActionResult<ExecutionWorkerRegistrationResponse>> Register([FromBody] RegisterExecutionWorkerRequest request, CancellationToken ct) =>
        Run<ExecutionWorkerRegistrationResponse>(async () =>
        {
            if (ExecutorClaims.WorkerIdOf(User) is not null)
                throw new ExecutionForbiddenException("Registre a máquina com a api-key do usuário, não com a credencial de um executor.");
            var (worker, response) = await queue.RegisterWorkerAsync(request, await GetActorAsync(ct), ct);
            return Ok(new ExecutionWorkerRegistrationResponse { Worker = response, Token = await ExecutorTokenAsync(worker.Id, worker.CredentialId, worker.Name, ct) });
        });

    /// <summary>
    /// 0130: credencial do executor registrada e com validade. Registro de chaves indisponível (deploy da auth ainda
    /// sem a tabela) → credencial antiga, que o próprio executor troca depois (<c>credential/renew</c>).
    /// </summary>
    private async Task<string> ExecutorTokenAsync(Guid workerId, Guid credentialId, string machine, CancellationToken ct)
    {
        try
        {
            return (await keys.IssueExecutorAsync(User, workerId, credentialId, machine, ct)).Token;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            HttpContext.RequestServices.GetRequiredService<ILogger<ExecutionWorkerController>>()
                .LogWarning(e, "Registro de chaves indisponível — credencial antiga para o executor {WorkerId}", workerId);
            return issuer.Issue(User, workerId, credentialId);
        }
    }

    /// <summary>
    /// 0130: o executor troca a própria credencial (antiga → nova, ou renovação perto do vencimento). A anterior vale mais
    /// 10 min (o que já estava em voo não cai).
    /// </summary>
    [HttpPost("credential/renew")]
    public Task<ActionResult<IssuedKeyResponse>> RenewCredential(CancellationToken ct) =>
        Run<IssuedKeyResponse>(async () =>
        {
            var workerId = RequireWorkerId();
            var presented = Guid.TryParse(User.FindFirst(ExecutorClaims.CredentialId)?.Value, out var c) ? c : Guid.Empty;
            var worker = await queue.RotateWorkerCredentialAsync(workerId, presented, ct);
            // A anterior continua no registro (o banco do executor só a aceita até o fim da carência).
            var issued = await keys.IssueExecutorAsync(User, worker.Id, worker.CredentialId, worker.Name, ct);
            return Ok(new IssuedKeyResponse { Id = issued.Id, Token = issued.Token, ExpiresAt = issued.ExpiresAt });
        });

    /// <summary>
    /// 0130: chave curta das skills nesta máquina (<c>prmake-agent token</c>, 1 h) ou da execução de um pedido (até o
    /// limite de horas, revogada no fim do pedido). Nunca carrega as restrições da credencial do executor.
    /// </summary>
    [HttpPost("user-token")]
    public Task<ActionResult<IssuedKeyResponse>> UserToken([FromBody] UserTokenRequest? request, CancellationToken ct) =>
        Run<IssuedKeyResponse>(async () =>
        {
            var workerId = RequireWorkerId();
            var worker = await queue.GetWorkerAsync(workerId, ct);
            var issued = await keys.IssueJobAsync(User, workerId, request?.RequestId, worker.Name, ct);
            return Ok(new IssuedKeyResponse { Id = issued.Id, Token = issued.Token, ExpiresAt = issued.ExpiresAt });
        });

    /// <summary>0130: chave do Claude Code desta máquina (cabeçalho do MCP até o login pelo navegador); revoga a anterior.</summary>
    [HttpPost("claude-key")]
    public Task<ActionResult<IssuedKeyResponse>> ClaudeKey([FromBody] ClaudeKeyRequest? request, CancellationToken ct) =>
        Run<IssuedKeyResponse>(async () =>
        {
            var workerId = RequireWorkerId();
            var worker = await queue.GetWorkerAsync(workerId, ct);
            var issued = await keys.IssueClaudeKeyAsync(User, workerId, request?.PreviousId, worker.Name, ct);
            return Ok(new IssuedKeyResponse { Id = issued.Id, Token = issued.Token, ExpiresAt = issued.ExpiresAt });
        });

    /// <summary>Máquinas do usuário.</summary>
    [HttpGet("mine")]
    public Task<ActionResult<List<ExecutionWorkerResponse>>> Mine(CancellationToken ct) =>
        Run<List<ExecutionWorkerResponse>>(async () => Ok((await queue.GetWorkersAsync(RequireUserId(), ct)).Select(WithProfile).ToList()));

    /// <summary>O executor pergunta quem ele é (status, concorrência, versão publicada).</summary>
    [HttpGet("me")]
    public Task<ActionResult<ExecutionWorkerResponse>> Me(CancellationToken ct) =>
        Run<ExecutionWorkerResponse>(async () => Ok(await queue.GetWorkerAsync(RequireWorkerId(), ct)));

    /// <summary>Sinal de vida do executor com versões e capacidades; devolve o estado e os pedidos que o PRMake acha que estão com ele.</summary>
    [HttpPost("report")]
    public Task<ActionResult<ExecutionWorkerStateResponse>> Report([FromBody] ExecutionWorkerReportRequest request,
        [FromServices] RealTimeDeliveryHealth relay, [FromServices] IServiceProvider services, CancellationToken ct) =>
        Run<ExecutionWorkerStateResponse>(async () =>
        {
            await ExecutionQueueController.ReleaseSchedulesAsync(services.GetRequiredService<IWorkItemApplication>(),
                services.GetRequiredService<ILogger<ExecutionQueueController>>(), ct, services.GetService<MakoApplication>());
            var state = await queue.ReportWorkerAsync(RequireWorkerId(), request, ct);
            // Relay falhando: o executor não recebe o executionQueueReady e só acharia o pedido no próximo sinal de vida
            // (60 s; promoção, só na reserva de 10 min — a coleta da AWS já entra no queueReady). Volta mais cedo e o
            // queueReady cobre também a promoção.
            if (relay.FailedWithin(RelayDegradedWindow))
            {
                state.ReportEverySeconds = DegradedReportSeconds;
                if (!state.QueueReady && state.Status == ExecutionWorkerStatus.Active)
                    state.QueueReady = await services.GetRequiredService<solvace.prform.Promotion.PromotionService>()
                        .HasQueuedForOwnerAsync(RequireUserId(), ct);
            }
            return Ok(state);
        });

    private static readonly TimeSpan RelayDegradedWindow = TimeSpan.FromMinutes(10);
    private const int DegradedReportSeconds = 15;

    /// <summary>
    /// 0068: conexão do executor ao relay de tempo real (token curto, o grupo dos executores do dono e o evento que manda
    /// consultar a fila). Chamado a cada (re)conexão.
    /// </summary>
    [HttpGet("realtime")]
    public Task<ActionResult<ExecutionWorkerRealTimeResponse>> RealTime([FromServices] IRealTimeConnectionService connection, CancellationToken ct) =>
        Run<ExecutionWorkerRealTimeResponse>(async () =>
        {
            var worker = await queue.GetWorkerAsync(RequireWorkerId(), ct);
            var info = connection.GetConnectionInfo(worker.Id.ToString());
            return Ok(new ExecutionWorkerRealTimeResponse
            {
                Url = info.Url,
                AccessToken = info.AccessToken,
                ExpiresAt = info.ExpiresAt,
                Group = ExecutionPlanRealTimeEvents.WorkerGroup(worker.OwnerUserId),
                Event = ExecutionPlanRealTimeEvents.EventQueueReady
            });
        });

    [HttpPost("doctor")]
    public Task<ActionResult<ExecutionWorkerResponse>> Doctor([FromBody] ExecutionWorkerDoctorRequest request, CancellationToken ct) =>
        Run<ExecutionWorkerResponse>(async () => Ok(await queue.ReportDoctorAsync(RequireWorkerId(), request, ct)));

    [HttpPatch("{id:guid}")]
    public Task<ActionResult<ExecutionWorkerResponse>> Configure([FromRoute] Guid id, [FromBody] ConfigureExecutionWorkerRequest request, CancellationToken ct) =>
        Run<ExecutionWorkerResponse>(async () => Ok(WithProfile(await queue.ConfigureWorkerAsync(id, request, await GetActorAsync(ct), ct))));

    /// <summary>"Rodar diagnóstico agora": o executor roda o doctor no próximo sinal de vida (até 1 min).</summary>
    [HttpPost("{id:guid}/doctor-request")]
    public Task<ActionResult<ExecutionWorkerResponse>> RequestDoctor([FromRoute] Guid id, CancellationToken ct) =>
        Run<ExecutionWorkerResponse>(async () => Ok(WithProfile(await queue.RequestDoctorAsync(id, await GetActorAsync(ct), ct))));

    [HttpPost("{id:guid}/pause")]
    public Task<ActionResult<ExecutionWorkerResponse>> Pause([FromRoute] Guid id, CancellationToken ct) =>
        Run<ExecutionWorkerResponse>(async () => Ok(WithProfile(await queue.PauseWorkerAsync(id, await GetActorAsync(ct), ct))));

    [HttpPost("{id:guid}/resume")]
    public Task<ActionResult<ExecutionWorkerResponse>> Resume([FromRoute] Guid id, CancellationToken ct) =>
        Run<ExecutionWorkerResponse>(async () => Ok(WithProfile(await queue.ResumeWorkerAsync(id, await GetActorAsync(ct), ct))));

    [HttpPost("{id:guid}/revoke")]
    public Task<ActionResult<ExecutionWorkerResponse>> Revoke([FromRoute] Guid id, CancellationToken ct) =>
        Run<ExecutionWorkerResponse>(async () =>
        {
            var actor = await GetActorAsync(ct);
            var response = await queue.RevokeWorkerAsync(id, actor, ct);
            // 0130: as chaves da máquina (credencial, execuções, Claude Code) param junto.
            await keys.RevokeForWorkerAsync(id, actor.Name, ct);
            return Ok(WithProfile(response));
        });

    /// <summary>
    /// 0099 (ajustes 2): perfil do dono (quem chama é o dono — <c>mine</c> e as ações dele) e o que o doctor exige por perfil
    /// (<see cref="DoctorProfiles"/>): <c>profile</c>, <c>doctorRequiredFor</c>, <c>profileDoctorProblems</c>.
    /// </summary>
    private ExecutionWorkerResponse WithProfile(ExecutionWorkerResponse worker) =>
        DoctorProfiles.Apply(worker, DeskRoles.Profile(DeskRoles.Of(User)));

    /// <summary>Orçamento diário e regra automática do usuário.</summary>
    [HttpGet("settings")]
    public Task<ActionResult<ExecutionUserSettingsResponse>> GetSettings(CancellationToken ct) =>
        Run<ExecutionUserSettingsResponse>(async () => Ok(await queue.GetSettingsAsync(RequireUserId(), ct)));

    [HttpPut("settings")]
    public Task<ActionResult<ExecutionUserSettingsResponse>> UpdateSettings([FromBody] UpdateExecutionUserSettingsRequest request, CancellationToken ct) =>
        Run<ExecutionUserSettingsResponse>(async () => Ok(await queue.UpdateSettingsAsync(RequireUserId(), request, ct)));

    /// <summary>
    /// 0108: token curto (5 min) do canal local tela ↔ executor para UM propósito (ex.: <c>github</c>). Só a api-key da
    /// pessoa pede (nunca a credencial de um executor); o executor desta máquina confere em <c>local-token/verify</c>.
    /// </summary>
    [HttpPost("local-token")]
    public Task<ActionResult<LocalTokenResponse>> IssueLocalToken([FromBody] LocalTokenRequest request, [FromServices] LocalChannelTokens tokens) =>
        Run<LocalTokenResponse>(() =>
        {
            if (ExecutorClaims.WorkerIdOf(User) is not null)
                throw new ExecutionForbiddenException("O token local é pedido pela tela, com a api-key da pessoa — não pela credencial do executor.");
            var user = RequireUserId();
            if (!LocalChannelTokens.IsValidPurpose(request.Purpose))
                throw new DomainException("Propósito inválido (letras minúsculas, números e hífen).");
            var (token, expires) = tokens.Issue(user, request.Purpose!);
            return Task.FromResult<ActionResult>(Ok(new LocalTokenResponse { Token = token, Purpose = request.Purpose!, ExpiresAt = expires }));
        });

    /// <summary>
    /// 0108: o executor confere o token que a tela mandou para ele — vale só se for do DONO deste executor (78723) e do
    /// propósito pedido. 403 = recusado (o executor não atende a tela).
    /// </summary>
    [HttpPost("local-token/verify")]
    public Task<ActionResult<LocalTokenVerifyResponse>> VerifyLocalToken([FromBody] LocalTokenVerifyRequest request, [FromServices] LocalChannelTokens tokens) =>
        Run<LocalTokenVerifyResponse>(() =>
        {
            RequireWorkerId();
            var ticket = RequireLocalTicket(tokens, request.Token, request.Purpose);
            return Task.FromResult<ActionResult>(Ok(new LocalTokenVerifyResponse
            {
                Valid = true, Purpose = ticket.P, ExpiresAt = DateTimeOffset.FromUnixTimeSeconds(ticket.E)
            }));
        });

    /// <summary>
    /// 0108 (caminho B): o executor entrega o token do gh desta máquina direto à API (nunca pelo navegador), junto com o
    /// token local de quem pediu na tela. A API confere no GitHub (GET /user) e grava na integração pessoal do dono.
    /// </summary>
    [HttpPost("github-token")]
    public Task<ActionResult<solvace.github.domain.Responses.GitHubConnectionResponse>> GitHubToken([FromBody] ExecutorGitHubTokenRequest request,
        [FromServices] LocalChannelTokens tokens, [FromServices] solvace.github.application.Connection.IGitHubConnectionService connections,
        CancellationToken ct) =>
        Run<solvace.github.domain.Responses.GitHubConnectionResponse>(async () =>
        {
            RequireWorkerId();
            RequireLocalTicket(tokens, request.LocalToken, "github");
            try
            {
                return Ok(await connections.ConnectWithTokenAsync(RequireUserId(), request.Token ?? string.Empty,
                    solvace.github.application.Connection.GitHubMethods.Gh, ct));
            }
            catch (solvace.prform.domain.Entities.DomainException e)
            {
                return BadRequest(new { error = e.Message });
            }
        });

    /// <summary>
    /// 0110: o que o executor precisa para clonar sozinho o repositório que falta no mapa da máquina (repositórios
    /// gerenciados em <c>~/.prmake/repos</c>): organização e host do GitHub, padrões do <c>BranchStrategy</c> e os clones
    /// adiantados (<c>ManagedRepositoriesPrefetch</c>). Sem segredo — vale para a credencial do executor e para a api-key.
    /// </summary>
    [HttpGet("repositories")]
    public Task<ActionResult<ManagedRepositoriesResponse>> Repositories([FromServices] solvace.prform.application.UserIntegrations.IPluginConfigurationResolver resolver,
        [FromServices] solvace.github.application.Connection.IGitHubConnectionStore github, CancellationToken ct) =>
        Run<ManagedRepositoriesResponse>(async () =>
        {
            var user = RequireUserId();
            IDictionary<string, string>? values = null;
            try
            {
                var skills = await resolver.GetEffectiveConfigurationAsync(solvace.prform.Skills.SkillsConfigurationKeys.PluginName, ct);
                values = string.IsNullOrWhiteSpace(skills?.Options) ? null
                    : skills.Options.JsonToListOfDictionaries().FirstOrDefault();
            }
            catch (Exception e) when (e is InvalidOperationException or solvace.prform.application.UserIntegrations.PersonalIntegrationRequiredException)
            {
                // sem a configuração das skills: nada adiantado e sem padrões
            }
            string? V(string key) => values is not null && values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
            var settings = await github.GetSettingsAsync(user, ct);
            var connected = false;
            if (settings is { Personal: true })
                connected = !string.IsNullOrEmpty((await github.ReadAsync(user, fresh: false, ct)).Token);
            return Ok(new ManagedRepositoriesResponse
            {
                Owner = settings?.Owner is { Length: > 0 } owner ? owner : null,
                Host = ManagedRepositories.WebBase(settings?.ApiBase),
                Prefetch = ManagedRepositories.ParsePrefetch(V(solvace.prform.Skills.SkillsConfigurationKeys.ManagedRepositoriesPrefetch)),
                Patterns = ManagedRepositories.ParsePatterns(V(solvace.prform.Skills.SkillsConfigurationKeys.BranchStrategy)),
                GitHubConnected = connected
            });
        });

    /// <summary>
    /// 0110: token do GitHub do DONO deste executor (integração pessoal, renovado se for OAuth) para o git desta máquina
    /// clonar/atualizar os repositórios gerenciados quando o git/gh da pessoa não alcança — usado só naquele comando
    /// (credential helper do executor), nunca gravado em disco nem na configuração global do git. Só a credencial do
    /// executor pede (regra 78723: a máquina age com as credenciais do próprio dono).
    /// </summary>
    [HttpPost("git-credential")]
    public Task<ActionResult<ExecutorGitCredentialResponse>> GitCredential([FromServices] solvace.github.application.Connection.IGitHubConnectionStore github,
        [FromServices] solvace.github.application.Connection.IGitHubConnectionService connections,
        [FromServices] ILogger<ExecutionWorkerController> logger, CancellationToken ct) =>
        Run<ExecutorGitCredentialResponse>(async () =>
        {
            var worker = RequireWorkerId();
            var user = RequireUserId();
            var settings = await github.GetSettingsAsync(user, ct);
            var state = settings is { Personal: true } ? await github.ReadAsync(user, fresh: false, ct) : null;
            if (string.IsNullOrEmpty(state?.Token))
                return NotFound(new { error = "Sem GitHub conectado no PRMake (Minhas integrações → GitHub)." });
            var (token, _) = await connections.ResolveTokenAsync(user, state.Token, ct);
            Response.Headers.CacheControl = "no-store";
            logger.LogInformation("Executor {Worker}: token do GitHub entregue ao git da máquina (repositórios gerenciados)", worker);
            return Ok(new ExecutorGitCredentialResponse { Token = token, Login = state.Account, Method = state.Method });
        });

    private LocalChannelTokens.LocalTicket RequireLocalTicket(LocalChannelTokens tokens, string? token, string? purpose)
    {
        var ticket = tokens.Validate(token, purpose)
                     ?? throw new ExecutionForbiddenException("Token local inválido ou vencido — reabra a tela do PRMake e tente de novo.");
        // A credencial do executor carrega o ExternalId do dono: o token tem de ser da mesma pessoa.
        if (ticket.U != RequireUserId())
            throw new ExecutionForbiddenException("Este executor é de outra pessoa: ele só atende a tela do próprio dono.");
        return ticket;
    }

    /// <summary>Versão publicada do executor e os sistemas disponíveis.</summary>
    [HttpGet("agent")]
    public ActionResult<object> Agent() => Ok(new { version = agents.LatestVersion, rids = agents.Available() });

    /// <summary>Binário do executor para o sistema (osx-arm64, osx-x64, win-x64, linux-x64, linux-arm64).</summary>
    [HttpGet("agent/{rid}")]
    public ActionResult AgentBinary([FromRoute] string rid)
    {
        var path = agents.BinaryPath(rid);
        if (path is null)
            return NotFound(new { error = $"Executor para '{rid}' não publicado nesta versão do PRMake." });
        Response.Headers["X-Agent-Version"] = agents.LatestVersion ?? string.Empty;
        return PhysicalFile(path, "application/octet-stream", Path.GetFileName(path));
    }
}

/// <summary>0108: pedido do token do canal local.</summary>
public sealed class LocalTokenRequest
{
    public string? Purpose { get; set; }
}

public sealed class LocalTokenResponse
{
    public string Token { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class LocalTokenVerifyRequest
{
    public string? Token { get; set; }
    public string? Purpose { get; set; }
}

public sealed class LocalTokenVerifyResponse
{
    public bool Valid { get; set; }
    public string Purpose { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>0108: token do gh entregue pelo executor (+ o token local de quem pediu na tela).</summary>
public sealed class ExecutorGitHubTokenRequest
{
    public string? Token { get; set; }
    public string? LocalToken { get; set; }
}

/// <summary>0123: o tique do Mako nos sinais de vida roda no máximo a cada 20 s por instância (cada executor manda sinal a cada poucos segundos).</summary>
internal static class MakoTick
{
    private static long _last;

    public static bool TryEnter(DateTimeOffset now)
    {
        var last = Interlocked.Read(ref _last);
        if (now.ToUnixTimeSeconds() - last < 20) return false;
        return Interlocked.CompareExchange(ref _last, now.ToUnixTimeSeconds(), last) == last;
    }
}

/// <summary>0124: rascunho da resposta (texto acumulado até agora; <c>Done</c> = a ferramenta terminou de escrever).</summary>
public sealed class ExecutionDraftRequest
{
    public string? Text { get; set; }
    public bool Done { get; set; }
}

public sealed class ExecutionDraftResponse
{
    public bool Delivered { get; set; }
}

/// <summary>0126: a foto da agenda que o vigia do executor manda.</summary>
public sealed class MakoAgendaSyncRequest
{
    public string? Host { get; set; }
    public List<solvace.executionplans.domain.Entities.MakoAgendaEvent>? Events { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
}

/// <summary>0130: chave emitida para o executor (o token só aparece aqui).</summary>
public class IssuedKeyResponse
{
    public Guid Id { get; set; }
    public string Token { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
}

public class UserTokenRequest
{
    public Guid? RequestId { get; set; }
}

public class ClaudeKeyRequest
{
    public Guid? PreviousId { get; set; }
}
