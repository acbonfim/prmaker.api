using Microsoft.EntityFrameworkCore;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.infra.Contexts;

namespace solvace.executionplans.infra.Repositories;

/// <summary>0123: dados do Mako (schema <c>execution</c>, tabelas <c>Mako*</c>).</summary>
public class MakoRepository(ExecutionPlanContext context) : IMakoRepository
{
    public Task<MakoProfile?> GetProfileAsync(Guid userId, CancellationToken ct) =>
        context.MakoProfiles.FirstOrDefaultAsync(p => p.UserId == userId, ct);

    public void AddProfile(MakoProfile profile) => context.MakoProfiles.Add(profile);

    public Task<List<MakoMemory>> GetMemoriesAsync(Guid userId, CancellationToken ct) =>
        context.MakoMemories.Where(m => m.UserId == userId).OrderByDescending(m => m.Pinned).ThenByDescending(m => m.UpdatedAt).ToListAsync(ct);

    public Task<MakoMemory?> GetMemoryAsync(Guid userId, Guid id, CancellationToken ct) =>
        context.MakoMemories.FirstOrDefaultAsync(m => m.UserId == userId && m.Id == id, ct);

    public void AddMemory(MakoMemory memory) => context.MakoMemories.Add(memory);
    public void RemoveMemory(MakoMemory memory) => context.MakoMemories.Remove(memory);

    public Task<List<MakoFeedItem>> GetFeedAsync(Guid userId, int take, DateTimeOffset? before, CancellationToken ct)
    {
        var q = context.MakoFeedItems.AsNoTracking().Where(f => f.UserId == userId && f.DismissedAt == null);
        if (before is { } b) q = q.Where(f => f.BumpedAt < b);
        return q.OrderByDescending(f => f.BumpedAt).Take(take).ToListAsync(ct);
    }

    /// <summary>Itens do feed rastreados (para alterar em lote — o Mako tirando do feed por filtro).</summary>
    public Task<List<MakoFeedItem>> GetFeedForUpdateAsync(Guid userId, int take, CancellationToken ct) =>
        context.MakoFeedItems.Where(f => f.UserId == userId && f.DismissedAt == null)
            .OrderByDescending(f => f.BumpedAt).Take(take).ToListAsync(ct);

    public Task<List<MakoFeedItem>> GetOpenSuggestionsAsync(Guid userId, CancellationToken ct) =>
        context.MakoFeedItems.AsNoTracking()
            .Where(f => f.UserId == userId && f.Kind == MakoValues.FeedKind.Suggestion && f.Status == MakoValues.SuggestionStatus.Open)
            .OrderByDescending(f => f.CreatedAt).Take(50).ToListAsync(ct);

    public Task<MakoFeedItem?> GetFeedItemAsync(Guid userId, Guid id, CancellationToken ct) =>
        context.MakoFeedItems.FirstOrDefaultAsync(f => f.UserId == userId && f.Id == id, ct);

    public Task<int> CountFeedAfterAsync(Guid userId, DateTimeOffset? after, CancellationToken ct)
    {
        var q = context.MakoFeedItems.Where(f => f.UserId == userId && f.ReadAt == null && f.ResolvedAt == null);
        if (after is { } a) q = q.Where(f => f.BumpedAt > a);
        return q.CountAsync(ct);
    }

    public Task<int> MarkFeedReadAsync(Guid userId, IReadOnlyCollection<Guid>? ids, DateTimeOffset now, CancellationToken ct)
    {
        var q = context.MakoFeedItems.Where(f => f.UserId == userId && f.ReadAt == null);
        if (ids is { Count: > 0 }) q = q.Where(f => ids.Contains(f.Id));
        return q.ExecuteUpdateAsync(s => s.SetProperty(f => f.ReadAt, now), ct);
    }

    public Task<MakoFeedItem?> GetFeedBySignatureAsync(Guid userId, string signature, CancellationToken ct) =>
        context.MakoFeedItems.FirstOrDefaultAsync(f => f.UserId == userId && f.Signature == signature, ct);

    public Task<List<MakoFeedItem>> GetFeedOfTaskAsync(Guid userId, Guid taskId, CancellationToken ct) =>
        context.MakoFeedItems.Where(f => f.UserId == userId && f.TaskId == taskId && f.Signature != null).ToListAsync(ct);

    public Task<List<MakoFeedItem>> GetPendingDigestsAsync(Guid userId, DateTimeOffset since, int take, CancellationToken ct) =>
        context.MakoFeedItems.AsNoTracking()
            .Where(f => f.UserId == userId && f.DigestAskedAt != null && f.DigestAskedAt >= since && f.DismissedAt == null)
            .OrderByDescending(f => f.Priority).ThenByDescending(f => f.BumpedAt).Take(take).ToListAsync(ct);

    public Task<List<MakoFeedItem>> GetHighlightCandidatesAsync(Guid userId, CancellationToken ct) =>
        context.MakoFeedItems.AsNoTracking()
            .Where(f => f.UserId == userId && f.ResolvedAt == null && f.Priority >= MakoPriority.High)
            .OrderByDescending(f => f.Priority).ThenByDescending(f => f.BumpedAt).Take(30).ToListAsync(ct);

    public Task<List<MakoFeedItem>> GetRecentReactionsAsync(Guid userId, int take, CancellationToken ct) =>
        context.MakoFeedItems.AsNoTracking()
            .Where(f => f.UserId == userId && (f.Liked || (f.Kind == MakoValues.FeedKind.Suggestion && f.Status != MakoValues.SuggestionStatus.Open)))
            .OrderByDescending(f => f.ReadAt ?? f.BumpedAt).Take(take).ToListAsync(ct);

    public void AddFeedItem(MakoFeedItem item) => context.MakoFeedItems.Add(item);
    public void RemoveFeedItem(MakoFeedItem item) => context.MakoFeedItems.Remove(item);

    public Task<List<MakoTask>> GetTasksAsync(Guid userId, CancellationToken ct) =>
        context.MakoTasks.Where(t => t.UserId == userId).OrderBy(t => t.CreatedAt).ToListAsync(ct);

    public Task<MakoTask?> GetTaskAsync(Guid userId, Guid id, CancellationToken ct) =>
        context.MakoTasks.FirstOrDefaultAsync(t => t.UserId == userId && t.Id == id, ct);

    public Task<List<MakoTask>> GetDueTasksAsync(DateTimeOffset now, int take, Guid? userId, bool? serverMonitors, CancellationToken ct)
    {
        var q = context.MakoTasks.Where(t => t.Enabled && t.ActiveRequestId == null && t.NextRunAt != null && t.NextRunAt <= now);
        if (userId is { } u) q = q.Where(t => t.UserId == u);
        if (serverMonitors is { } server)
            q = server ? q.Where(t => t.Kind == MakoValues.TaskKind.Monitor) : q.Where(t => t.Kind != MakoValues.TaskKind.Monitor);
        return q.OrderBy(t => t.NextRunAt).Take(take).ToListAsync(ct);
    }

    public void AddTask(MakoTask task) => context.MakoTasks.Add(task);
    public void RemoveTask(MakoTask task) => context.MakoTasks.Remove(task);

    public Task<List<MakoTaskRun>> GetRunsAsync(Guid userId, Guid? taskId, int take, CancellationToken ct)
    {
        var q = context.MakoTaskRuns.AsNoTracking().Where(r => r.UserId == userId);
        if (taskId is { } t) q = q.Where(r => r.TaskId == t);
        return q.OrderByDescending(r => r.Id).Take(take).ToListAsync(ct);
    }

    public Task<List<MakoTaskRun>> GetOpenRunsByRequestAsync(Guid requestId, CancellationToken ct) =>
        context.MakoTaskRuns.Where(r => r.RequestId == requestId && r.FinishedAt == null).ToListAsync(ct);

    public Task<List<MakoTaskRun>> GetOpenRunsAsync(Guid userId, CancellationToken ct) =>
        context.MakoTaskRuns.Where(r => r.UserId == userId && r.FinishedAt == null).OrderBy(r => r.Id).ToListAsync(ct);

    public void AddRun(MakoTaskRun run) => context.MakoTaskRuns.Add(run);

    public Task<List<MakoConnector>> GetConnectorsAsync(Guid userId, CancellationToken ct) =>
        context.MakoConnectors.Where(c => c.UserId == userId).ToListAsync(ct);

    public void AddConnector(MakoConnector connector) => context.MakoConnectors.Add(connector);

    public Task<List<MakoConnector>> GetEnabledConnectorsAsync(string key, int take, CancellationToken ct) =>
        context.MakoConnectors.Where(c => c.Key == key && c.Enabled && c.StateJson != null).OrderBy(c => c.UserId).Take(take).ToListAsync(ct);

    public async Task<(Guid UserId, string Name)?> GetWorkerOwnerAsync(Guid workerId, CancellationToken ct)
    {
        var w = await context.Workers.AsNoTracking().Where(x => x.Id == workerId).Select(x => new { x.OwnerUserId, x.OwnerName }).FirstOrDefaultAsync(ct);
        return w is null ? null : (w.OwnerUserId, w.OwnerName);
    }

    public Task<List<MakoDevicePermission>> GetDevicesAsync(Guid userId, CancellationToken ct) =>
        context.MakoDevicePermissions.Where(d => d.UserId == userId).OrderByDescending(d => d.SeenAt).ToListAsync(ct);

    public void AddDevice(MakoDevicePermission device) => context.MakoDevicePermissions.Add(device);

    public async Task<string?> GetReplyTextAsync(string chatKey, Guid requestId, CancellationToken ct) =>
        await context.CaseMessages.AsNoTracking()
            .Where(m => m.CardNumber == chatKey && m.RequestId == requestId && m.DeletedAt == null && m.Kind == CaseMessageKind.Text)
            .OrderByDescending(m => m.Number).Select(m => m.Text).FirstOrDefaultAsync(ct);

    public Task<List<MakoUsageRow>> GetUsageAsync(Guid? userId, DateTimeOffset since, CancellationToken ct)
    {
        var q = context.Requests.AsNoTracking()
            .Where(r => r.Kind == ExecutionRequestKind.Specialist && r.CardNumber.StartsWith(MakoKey.Prefix) && r.CreatedAt >= since);
        if (userId is { } u) q = q.Where(r => r.OwnerUserId == u);
        return q.OrderBy(r => r.CreatedAt)
            .Select(r => new MakoUsageRow(r.OwnerUserId, r.OwnerName, r.CreatedAt, r.Status, r.CostUsd, r.InputTokens, r.OutputTokens, r.Model, r.Route))
            .Take(20_000).ToListAsync(ct);
    }

    public async Task SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            await context.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw new ExecutionPlanConcurrencyException(e);
        }
    }

    public void ClearTracking() => context.ChangeTracker.Clear();

    // ── 0133: varredura do servidor ──────────────────────────────────────────────────────────────

    public Task<List<MakoProfile>> GetSweepCandidatesAsync(DateTimeOffset cutoff, int take, CancellationToken ct) =>
        context.MakoProfiles.AsNoTracking()
            .Where(p => (p.SweptAt == null || p.SweptAt < cutoff)
                        && context.MakoTasks.Any(t => t.UserId == p.UserId && t.Enabled && t.Kind == MakoValues.TaskKind.Monitor))
            .OrderBy(p => p.SweptAt.HasValue).ThenBy(p => p.SweptAt).Take(take).ToListAsync(ct);

    public async Task<bool> ClaimSweepAsync(Guid userId, DateTimeOffset cutoff, DateTimeOffset now, CancellationToken ct) =>
        await context.MakoProfiles.Where(p => p.UserId == userId && (p.SweptAt == null || p.SweptAt < cutoff))
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.SweptAt, now), ct) == 1;

    public async Task<Dictionary<Guid, string>> GetGitHubLoginsAsync(CancellationToken ct) =>
        (await context.MakoProfiles.AsNoTracking().Where(p => p.GitHubLogin != null).Select(p => new { p.UserId, p.GitHubLogin }).ToListAsync(ct))
        .ToDictionary(p => p.UserId, p => p.GitHubLogin!);

    public Task<List<MakoTask>> GetEnabledTasksOfTemplateAsync(string templateKey, CancellationToken ct) =>
        context.MakoTasks.AsNoTracking().Where(t => t.TemplateKey == templateKey && t.Enabled).OrderByDescending(t => t.LastRunAt).Take(500).ToListAsync(ct);

    public Task<List<MakoFeedItem>> GetOpenRemindersAsync(Guid userId, CancellationToken ct) =>
        context.MakoFeedItems.Where(f => f.UserId == userId && f.Kind == MakoValues.FeedKind.Reminder && f.ResolvedAt == null
                                         && f.DismissedAt == null && f.WidgetJson != null)
            .OrderByDescending(f => f.BumpedAt).Take(100).ToListAsync(ct);
}
