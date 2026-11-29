using solvace.ai.application.Contract;
using solvace.ai.domain.Requests;
using solvace.ai.domain.Responses;
using solvace.prform.application.UserIntegrations;

namespace solvace.ai.application.Services;

/// <summary>
/// 0111: <see cref="IAIService"/> das ações de IA da tela — provedor (a chave de API, <see cref="PluginAIService"/>) ou executor
/// (o Claude Code da máquina de quem pediu), conforme <see cref="AIRunnerResolver"/>. Quem já tem a chave do provedor continua
/// exatamente no caminho de antes; sem chave e com executor, a ação roda na máquina da pessoa — nunca na chave de outra.
/// </summary>
public class RoutedAIService(IProviderAIService provider, AIRunnerResolver runner, IPluginConfigurationResolver resolver,
    IAIExecutorRunner? executor = null, IAIUsageRecorder? usage = null) : IAIService
{
    public Task<AIGenerateResponse?> GenerateContentAsync(string prompt, CancellationToken cancellationToken = default) =>
        GenerateContentAsync(prompt, [], cancellationToken);

    public async Task<AIGenerateResponse?> GenerateContentAsync(string prompt, IReadOnlyList<AIAttachment> attachments, CancellationToken cancellationToken = default)
    {
        var decision = await runner.ResolveAsync(cancellationToken);
        if (decision.Route == AIRoute.Provider || executor is null || resolver.CurrentUserExternalId is not { } user)
            return await provider.GenerateContentAsync(prompt, attachments, cancellationToken);
        if (attachments.Count > 0)
            return new AIGenerateResponse { Error = "A IA pelo executor não recebe anexos nesta ação — configure uma chave de IA para usar anexos.", Provider = AIRunner.ExecutorProvider };

        var started = System.Diagnostics.Stopwatch.StartNew();
        var result = await executor.GenerateAsync(user, prompt, cancellationToken);
        if (string.IsNullOrEmpty(result.Provider)) result.Provider = AIRunner.ExecutorProvider;
        if (usage is not null)
        {
            try { await usage.RecordAsync(result, started.Elapsed, CancellationToken.None); }
            catch { /* o registro de consumo nunca derruba a chamada de IA */ }
        }
        return result;
    }
}
