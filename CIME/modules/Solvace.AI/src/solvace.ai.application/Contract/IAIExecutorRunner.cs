using solvace.ai.domain.Responses;

namespace solvace.ai.application.Contract;

/// <summary>0111: executores da pessoa para as ações de IA da tela (nome da máquina pronta, ou por que não há).</summary>
public sealed record AIExecutorStatus(bool HasExecutor, bool Online, string? WorkerName, string? Reason);

/// <summary>
/// 0111: gera o texto de uma ação de IA da tela pelo executor — o Claude Code da máquina DE QUEM PEDIU (card 78723: nunca a
/// de outra pessoa), sem chave de API. Implementado pelo host (fila de execução). A chamada espera o texto (com tempo
/// máximo) e devolve o erro com <see cref="AIGenerateResponse.ErrorCode"/> quando o executor não está disponível ou não
/// terminou a tempo.
/// </summary>
public interface IAIExecutorRunner
{
    Task<AIExecutorStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken);

    Task<AIGenerateResponse> GenerateAsync(Guid userId, string prompt, CancellationToken cancellationToken);
}

/// <summary>
/// 0111: só o provedor de IA do servidor (a chave de API) — para as ações que não vão ao executor: as administrativas da
/// Base Solvace (guia, aprender com card, chat de seção) e o Pergunte pelo provedor (o do executor tem pedido próprio, 0102).
/// </summary>
public interface IProviderAIService : IAIService;
