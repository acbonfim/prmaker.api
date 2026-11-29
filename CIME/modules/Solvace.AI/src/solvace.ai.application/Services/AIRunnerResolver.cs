using solvace.ai.application.Contract;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Entities;
using solvace.prform.domain.Extensions;

namespace solvace.ai.application.Services;

/// <summary>0111: a decisão de para onde vai a IA da tela desta pessoa (e o porquê, para a tela).</summary>
public sealed record AIRunnerDecision(string Mode, AIRoute Route, string? Provider, bool HasProviderKey, AIExecutorStatus? Executor)
{
    public bool IsExecutor => Route == AIRoute.Executor;
}

/// <summary>
/// 0111: resolve o modo da IA da tela (chave <c>AiRunner</c>), se a pessoa tem a chave do provedor escolhido e se tem executor.
/// Não lança: a falta de integração pessoal só pesa no caminho do provedor (o <see cref="PluginAIService"/> lança como sempre).
/// </summary>
public class AIRunnerResolver(IPluginConfigurationResolver resolver, IAIExecutorRunner? executor = null)
{
    private const string AIConfigurationsPlugin = "AI Configurations";

    public async Task<AIRunnerDecision> ResolveAsync(CancellationToken cancellationToken)
    {
        PluginConfiguration? ai = null;
        try
        {
            ai = await resolver.GetEffectiveConfigurationAsync(AIConfigurationsPlugin, cancellationToken);
        }
        catch (Exception e) when (e is PersonalIntegrationRequiredException or InvalidOperationException)
        {
            // AI Configurations ainda não preenchido: sem provedor escolhido (modo automático).
        }
        var mode = AIRunner.Normalize(ai?.GetConfigurationValue(AIRunner.Key));
        var provider = ai?.GetConfigurationValue("Provider")?.Trim();
        if (string.IsNullOrWhiteSpace(provider)) provider = null;

        var hasKey = false;
        if (mode != AIRunner.Executor && provider is not null)
        {
            try
            {
                var config = await resolver.GetEffectiveConfigurationAsync($"{provider} Plugin", cancellationToken);
                hasKey = !string.IsNullOrWhiteSpace(config.GetConfigurationValue("ApiKey"));
            }
            catch (Exception e) when (e is PersonalIntegrationRequiredException or InvalidOperationException)
            {
                hasKey = false;
            }
        }

        // Card 78723: só os executores de QUEM PEDIU contam; fora de uma requisição autenticada, o provedor (como sempre).
        AIExecutorStatus? status = null;
        if (executor is not null && resolver.CurrentUserExternalId is { } user && mode != AIRunner.Provider && !(mode == AIRunner.Auto && hasKey))
            status = await executor.GetStatusAsync(user, cancellationToken);
        var route = resolver.CurrentUserExternalId is null || executor is null
            ? AIRoute.Provider
            : AIRunner.Decide(mode, hasKey, status?.HasExecutor == true);
        return new AIRunnerDecision(mode, route, provider, hasKey, status);
    }
}
