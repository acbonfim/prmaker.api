namespace solvace.ai.application.Services;

/// <summary>Para onde vai uma ação de IA da tela (0111).</summary>
public enum AIRoute
{
    /// <summary>Provedor de IA do servidor, com a chave de API (como sempre foi).</summary>
    Provider,
    /// <summary>Executor: o Claude Code da máquina de quem pediu, pela assinatura.</summary>
    Executor
}

/// <summary>
/// 0111: quem roda as ações de IA da tela — chave pessoal <c>AiRunner</c> do "AI Configurations" (Minhas integrações):
/// <c>auto</c> (padrão), <c>provider</c> ou <c>executor</c>. Automático: com chave de provedor → provedor (quem já tinha tudo
/// configurado não muda nada); sem chave e com executor → executor; sem os dois → provedor (pede a chave, como hoje).
/// </summary>
public static class AIRunner
{
    public const string Key = "AiRunner";
    public const string Auto = "auto";
    public const string Provider = "provider";
    public const string Executor = "executor";

    /// <summary>Nome do "provedor" no consumo de IA (Meu consumo de IA mostra a origem).</summary>
    public const string ExecutorProvider = "Executor (Claude Code)";

    public const string ExecutorUnavailableCode = "AI_EXECUTOR_UNAVAILABLE";
    public const string ExecutorTimeoutCode = "AI_EXECUTOR_TIMEOUT";
    public const string ExecutorFailedCode = "AI_EXECUTOR_FAILED";

    public static string Normalize(string? value) =>
        (value ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "provider" or "provedor" or "api" or "servidor" => Provider,
            "executor" or "claude code" or "claude-code" or "maquina" or "máquina" => Executor,
            _ => Auto
        };

    /// <summary>A decisão (pura): modo escolhido, se há chave do provedor e se a pessoa tem executor (não revogado).</summary>
    public static AIRoute Decide(string mode, bool hasProviderKey, bool hasExecutor) => Normalize(mode) switch
    {
        Provider => AIRoute.Provider,
        Executor => AIRoute.Executor,
        _ => hasProviderKey ? AIRoute.Provider : hasExecutor ? AIRoute.Executor : AIRoute.Provider
    };
}
