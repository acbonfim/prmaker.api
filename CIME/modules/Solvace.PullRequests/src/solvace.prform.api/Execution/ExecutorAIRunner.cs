using System.Security.Claims;
using solvace.ai.application.Contract;
using solvace.ai.application.Services;
using solvace.ai.domain.Responses;
using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.prform.application.UserIntegrations;

namespace solvace.prform.Execution;

/// <summary>
/// 0111: ação de IA da tela pelo executor — vira um pedido <c>ai-generate</c> na fila da máquina DE QUEM PEDIU (o dono do pedido
/// é a pessoa logada; card 78723) e a requisição espera o texto consultando o banco (o fim chega por qualquer instância), até
/// <c>AiExecutorTimeoutSeconds</c>. Tempo esgotado ou a tela desistiu → o pedido é cancelado (o executor encerra o Claude no
/// próximo sinal de vida).
/// </summary>
public sealed class ExecutorAIRunner(IExecutionQueueApplication queue, IHttpContextAccessor http,
    solvace.timeline.application.Contracts.IUserRepository users, IPluginConfigurationResolver settings, ILogger<ExecutorAIRunner> logger)
    : IAIExecutorRunner
{
    public const int DefaultTimeoutSeconds = 180;
    public const int MinTimeoutSeconds = 30;
    /// <summary>O Cloud Run corta a requisição em 300 s — sobra tempo para responder o erro.</summary>
    public const int MaxTimeoutSeconds = 280;

    public async Task<AIExecutorStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken)
    {
        var a = await queue.GetAiExecutorAvailabilityAsync(userId, cancellationToken);
        return new AIExecutorStatus(a.HasExecutor, a.Online, a.WorkerName, a.Reason);
    }

    public async Task<AIGenerateResponse> GenerateAsync(Guid userId, string prompt, CancellationToken cancellationToken)
    {
        var actor = new ExecutionActor(userId, await NameAsync(userId, cancellationToken), false);
        var action = solvace.prform.AiUsage.AiUsageRecorder.Action(http.HttpContext).Action;
        var timeout = TimeSpan.FromSeconds(await TimeoutSecondsAsync(cancellationToken));
        AiGenerationState state;
        try
        {
            state = await queue.RequestAiGenerationAsync(actor, prompt, action, cancellationToken);
        }
        catch (AiExecutorUnavailableException e)
        {
            return Error(e.Message, AIRunner.ExecutorUnavailableCode);
        }

        var started = DateTimeOffset.UtcNow;
        var delay = TimeSpan.FromMilliseconds(400);
        try
        {
            while (!state.IsFinished)
            {
                if (DateTimeOffset.UtcNow - started >= timeout)
                {
                    await queue.CancelAiGenerationAsync(state.Id, actor, $"A tela desistiu de esperar ({timeout.TotalSeconds:0} s)", CancellationToken.None);
                    var where = state.WorkerName is { Length: > 0 } w ? $"O executor de {w}" : "Seu executor";
                    var why = state.Status == ExecutionRequestStatus.Queued
                        ? $" — o pedido nem começou ({state.WaitReason ?? "na fila"})"
                        : string.Empty;
                    return Error($"{where} não terminou em {timeout.TotalSeconds:0} s{why}. Tente de novo; se a máquina estiver ocupada, " +
                                 "configure uma chave de IA em Minhas integrações.", AIRunner.ExecutorTimeoutCode, state.Model);
                }
                await Task.Delay(delay, cancellationToken);
                if (delay < TimeSpan.FromMilliseconds(1500)) delay += TimeSpan.FromMilliseconds(200);
                state = await queue.GetAiGenerationAsync(state.Id, userId, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A tela fechou/abortou: o Claude não precisa terminar.
            try { await queue.CancelAiGenerationAsync(state.Id, actor, "A tela desistiu da ação de IA", CancellationToken.None); }
            catch (Exception e) { logger.LogWarning(e, "Não cancelei a geração {Key} abandonada pela tela", state.Key); }
            throw;
        }

        if (state.Status == ExecutionRequestStatus.Done && !string.IsNullOrWhiteSpace(state.Result))
            return new AIGenerateResponse
            {
                Content = state.Result,
                Provider = AIRunner.ExecutorProvider,
                Model = state.Model,
                InputTokens = Clamp(state.InputTokens),
                OutputTokens = Clamp(state.OutputTokens),
                TokensUsed = Clamp((state.InputTokens ?? 0) + (state.OutputTokens ?? 0))
            };
        var failed = Error(state.Error ?? "O executor não conseguiu gerar o texto.", AIRunner.ExecutorFailedCode, state.Model);
        failed.InputTokens = Clamp(state.InputTokens);
        failed.OutputTokens = Clamp(state.OutputTokens);
        return failed;
    }

    private static AIGenerateResponse Error(string message, string code, string? model = null) =>
        new() { Error = message, ErrorCode = code, Provider = AIRunner.ExecutorProvider, Model = model };

    private static int? Clamp(long? value) => value is { } v ? (int)Math.Min(int.MaxValue, Math.Max(0, v)) : null;

    private async Task<string> NameAsync(Guid userId, CancellationToken cancellationToken)
    {
        string? name = null;
        try { name = await users.GetFullNameAsync(userId, cancellationToken); }
        catch (Exception e) when (e is not OperationCanceledException) { logger.LogDebug(e, "Sem o nome do usuário {User}", userId); }
        name ??= http.HttpContext?.User.FindFirst(ClaimTypes.Name)?.Value;
        return string.IsNullOrWhiteSpace(name) ? "Usuário" : name.Trim();
    }

    /// <summary>"Skills Configurations" → AiExecutorTimeoutSeconds (padrão 180, entre 30 e 280).</summary>
    private async Task<int> TimeoutSecondsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var config = await settings.GetEffectiveConfigurationAsync(solvace.prform.Skills.SkillsConfigurationKeys.PluginName, cancellationToken);
            var raw = solvace.prform.domain.Extensions.PluginConfigurationExtensions.GetConfigurationValueOrDefault(config,
                solvace.prform.Skills.SkillsConfigurationKeys.AiExecutorTimeoutSeconds, DefaultTimeoutSeconds.ToString());
            return ClampTimeout(int.TryParse(raw?.Trim(), out var s) ? s : DefaultTimeoutSeconds);
        }
        catch (Exception e) when (e is InvalidOperationException or PersonalIntegrationRequiredException)
        {
            return DefaultTimeoutSeconds;
        }
    }

    public static int ClampTimeout(int seconds) => Math.Clamp(seconds, MinTimeoutSeconds, MaxTimeoutSeconds);
}
