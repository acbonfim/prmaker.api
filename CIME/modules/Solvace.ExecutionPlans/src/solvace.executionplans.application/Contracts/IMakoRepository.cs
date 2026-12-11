using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.application.Contracts;

/// <summary>0123: dados do Mako (tudo por pessoa).</summary>
public interface IMakoRepository
{
    Task<MakoProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken);
    void AddProfile(MakoProfile profile);

    Task<List<MakoMemory>> GetMemoriesAsync(Guid userId, CancellationToken cancellationToken);
    Task<MakoMemory?> GetMemoryAsync(Guid userId, Guid id, CancellationToken cancellationToken);
    void AddMemory(MakoMemory memory);
    void RemoveMemory(MakoMemory memory);

    Task<List<MakoFeedItem>> GetFeedAsync(Guid userId, int take, DateTimeOffset? before, CancellationToken cancellationToken);
    Task<List<MakoFeedItem>> GetFeedForUpdateAsync(Guid userId, int take, CancellationToken cancellationToken);
    Task<List<MakoFeedItem>> GetOpenSuggestionsAsync(Guid userId, CancellationToken cancellationToken);
    Task<MakoFeedItem?> GetFeedItemAsync(Guid userId, Guid id, CancellationToken cancellationToken);
    Task<int> CountFeedAfterAsync(Guid userId, DateTimeOffset? after, CancellationToken cancellationToken);
    Task<int> MarkFeedReadAsync(Guid userId, IReadOnlyCollection<Guid>? ids, DateTimeOffset now, CancellationToken cancellationToken);
    Task<MakoFeedItem?> GetFeedBySignatureAsync(Guid userId, string signature, CancellationToken cancellationToken);
    /// <summary>Itens com assinatura que um monitor gerou (para voltar para a frente ou resolver).</summary>
    Task<List<MakoFeedItem>> GetFeedOfTaskAsync(Guid userId, Guid taskId, CancellationToken cancellationToken);
    /// <summary>Avisos esperando a leitura do Mako (pedidos depois de <paramref name="since"/>), os mais importantes primeiro.</summary>
    Task<List<MakoFeedItem>> GetPendingDigestsAsync(Guid userId, DateTimeOffset since, int take, CancellationToken cancellationToken);
    /// <summary>Alta/urgente sem resolver (candidatos a "Em destaque").</summary>
    Task<List<MakoFeedItem>> GetHighlightCandidatesAsync(Guid userId, CancellationToken cancellationToken);
    /// <summary>Reações recentes: sugestões decididas e itens curtidos (o Mako aprende com elas).</summary>
    Task<List<MakoFeedItem>> GetRecentReactionsAsync(Guid userId, int take, CancellationToken cancellationToken);
    void AddFeedItem(MakoFeedItem item);
    void RemoveFeedItem(MakoFeedItem item);

    Task<List<MakoTask>> GetTasksAsync(Guid userId, CancellationToken cancellationToken);
    Task<MakoTask?> GetTaskAsync(Guid userId, Guid id, CancellationToken cancellationToken);
    /// <summary>Tarefas devidas (ligadas, horário chegou, sem execução em andamento), as mais atrasadas primeiro.</summary>
    Task<List<MakoTask>> GetDueTasksAsync(DateTimeOffset now, int take, Guid? userId, bool? serverMonitors, CancellationToken cancellationToken);
    void AddTask(MakoTask task);
    void RemoveTask(MakoTask task);

    Task<List<MakoTaskRun>> GetRunsAsync(Guid userId, Guid? taskId, int take, CancellationToken cancellationToken);
    Task<List<MakoTaskRun>> GetOpenRunsByRequestAsync(Guid requestId, CancellationToken cancellationToken);
    Task<List<MakoTaskRun>> GetOpenRunsAsync(Guid userId, CancellationToken cancellationToken);
    void AddRun(MakoTaskRun run);

    Task<List<MakoConnector>> GetConnectorsAsync(Guid userId, CancellationToken cancellationToken);
    /// <summary>0126: conectores ligados de uma chave (de todo mundo) — os Calendários com agenda ao vivo.</summary>
    Task<List<MakoConnector>> GetEnabledConnectorsAsync(string key, int take, CancellationToken cancellationToken);
    /// <summary>0126: dono do executor (a credencial do executor manda a agenda da máquina da pessoa).</summary>
    Task<(Guid UserId, string Name)?> GetWorkerOwnerAsync(Guid workerId, CancellationToken cancellationToken);
    void AddConnector(MakoConnector connector);

    Task<List<MakoDevicePermission>> GetDevicesAsync(Guid userId, CancellationToken cancellationToken);
    void AddDevice(MakoDevicePermission device);

    /// <summary>Última resposta de texto do Mako num pedido (resumo da execução da tarefa).</summary>
    Task<string?> GetReplyTextAsync(string chatKey, Guid requestId, CancellationToken cancellationToken);

    /// <summary>0124: pedidos da conversa do Mako (consumo) desde a data — de uma pessoa ou de todas.</summary>
    Task<List<MakoUsageRow>> GetUsageAsync(Guid? userId, DateTimeOffset since, CancellationToken cancellationToken);

    // ── 0133: varredura do servidor (vigia do relay) ──────────────────────────────────────────
    /// <summary>Quem tem algum monitor ligado e não foi varrido desde <paramref name="cutoff"/> (os mais antigos primeiro).</summary>
    Task<List<MakoProfile>> GetSweepCandidatesAsync(DateTimeOffset cutoff, int take, CancellationToken cancellationToken);
    /// <summary>Marca a varredura da pessoa se ninguém marcou desde <paramref name="cutoff"/> (duas instâncias não varrem a mesma pessoa).</summary>
    Task<bool> ClaimSweepAsync(Guid userId, DateTimeOffset cutoff, DateTimeOffset now, CancellationToken cancellationToken);
    /// <summary>Login do GitHub de cada pessoa que já usou o Mako (para ligar o PR aberto direto no GitHub a quem abriu).</summary>
    Task<Dictionary<Guid, string>> GetGitHubLoginsAsync(CancellationToken cancellationToken);
    /// <summary>Monitores ligados de um modelo (de todo mundo).</summary>
    Task<List<MakoTask>> GetEnabledTasksOfTemplateAsync(string templateKey, CancellationToken cancellationToken);
    /// <summary>Lembretes com cartão ainda valendo (para resolver os que já passaram).</summary>
    Task<List<MakoFeedItem>> GetOpenRemindersAsync(Guid userId, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
    void ClearTracking();
}

/// <summary>0124: um pedido do Mako para o consumo (custo e tokens do executor).</summary>
public sealed record MakoUsageRow(Guid OwnerUserId, string OwnerName, DateTimeOffset CreatedAt, string Status, decimal? CostUsd,
    long? InputTokens, long? OutputTokens, string? Model, string? Route);
