using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.application.Contracts;

/// <summary>0123: o pedido da conversa do Mako terminou — fecha as execuções das tarefas que rodaram nele.</summary>
public interface IMakoRunSink
{
    Task RequestFinishedAsync(ExecutionRequest request, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>
/// 0123: o que o pacote de contexto do Mako precisa do host (papéis no schema auth, uso no PRMake). Implementado no host;
/// sem ele, o contexto sai sem essas partes.
/// </summary>
public interface IMakoHostContext
{
    /// <summary>Papéis da pessoa (auth) — null se não deu para ler.</summary>
    Task<IReadOnlyList<string>?> RolesAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Uso agregado da pessoa no PRMake no dia (Brasília) de <paramref name="day"/>, em markdown curto.</summary>
    Task<string?> UsageMarkdownAsync(Guid userId, DateOnly day, CancellationToken cancellationToken);

    /// <summary>
    /// Integrações pessoais da pessoa ("Minhas integrações": DevOps, GitHub, Sentry…), lidas agora — o bloco "Seus acessos"
    /// do pacote do Mako sai daqui. null se não deu para ler.
    /// </summary>
    Task<IReadOnlyList<MakoIntegrationState>?> IntegrationsAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>
/// Estado de uma integração pessoal, sem segredo: <paramref name="Problem"/> = a conexão existe mas não serve agora
/// (renovação falhou, organização sem acesso).
/// </summary>
public sealed record MakoIntegrationState(string Name, bool Configured, bool Optional, string? Account, string? Problem);
