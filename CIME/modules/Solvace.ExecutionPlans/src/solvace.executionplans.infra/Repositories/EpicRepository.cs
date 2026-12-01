using Microsoft.EntityFrameworkCore;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;
using solvace.executionplans.infra.Contexts;

namespace solvace.executionplans.infra.Repositories;

/// <summary>0099: épicos da Mesa de gestão (schema <c>execution</c>).</summary>
public class EpicRepository(ExecutionPlanContext context) : IEpicRepository
{
    public void Add(Epic epic) => context.Epics.Add(epic);

    public async Task<List<(long Number, string Title)>> GetBusyWorkItemsAsync(string key, CancellationToken ct) =>
        (await context.WorkItems.AsNoTracking()
            .Where(i => i.CardNumber == key && (i.Status == WorkItemStatus.Running || i.Status == WorkItemStatus.Queued
                                                || i.Status == WorkItemStatus.Reverting))
            .OrderBy(i => i.Number)
            .Select(i => new { i.Number, i.Title })
            .ToListAsync(ct))
        .Select(i => (i.Number, i.Title)).ToList();

    /// <summary>
    /// 0115: tudo numa transação, direto no banco (as tabelas filhas têm FK em cascata: conteúdo dos arquivos, sub-tarefas,
    /// logs, execuções, arquivos e entregas dos itens; cards e histórias do épico). Os pedidos da fila ficam.
    /// </summary>
    public async Task<EpicDeleteResponse> PurgeAsync(Guid epicId, string key, CancellationToken ct)
    {
        var strategy = context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await context.Database.BeginTransactionAsync(ct);
            var result = new EpicDeleteResponse { Key = key };
            var itemNumbers = await context.WorkItems.Where(i => i.CardNumber == key).Select(i => i.Number).ToListAsync(ct);

            // 0116: a conversa principal (E123) e as a mais (E123~2…).
            var threads = key + ChatKey.Separator;
            result.Messages = await context.CaseMessages.Where(m => m.CardNumber == key || m.CardNumber.StartsWith(threads)).ExecuteDeleteAsync(ct);
            result.Files = await context.CaseFiles.Where(f => f.CardNumber == key || f.CardNumber.StartsWith(threads)).ExecuteDeleteAsync(ct);
            await context.CasePoints.Where(x => x.CardNumber == key || x.CardNumber.StartsWith(threads)).ExecuteDeleteAsync(ct);
            await context.CaseProposals.Where(x => x.CardNumber == key || x.CardNumber.StartsWith(threads)).ExecuteDeleteAsync(ct);
            await context.CaseActions.Where(x => x.CardNumber == key || x.CardNumber.StartsWith(threads)).ExecuteDeleteAsync(ct);
            await context.CaseReaders.Where(x => x.CardNumber == key || x.CardNumber.StartsWith(threads)).ExecuteDeleteAsync(ct);
            await context.CaseChats.Where(x => x.CardNumber == key || x.CardNumber.StartsWith(threads)).ExecuteDeleteAsync(ct);
            await context.CaseThreads.Where(t => t.CaseKey == key).ExecuteDeleteAsync(ct);

            await context.WorkItemRelateds.Where(r => r.CardNumber == key || itemNumbers.Contains(r.RelatedItemNumber)).ExecuteDeleteAsync(ct);
            await context.WorkItemDeliverables.Where(d => d.CardNumber == key).ExecuteDeleteAsync(ct);
            result.WorkItems = await context.WorkItems.Where(i => i.CardNumber == key).ExecuteDeleteAsync(ct);
            result.CodeRefs = await context.CodeRefs.Where(r => r.CardNumber == key).ExecuteDeleteAsync(ct);

            result.Cards = await context.EpicCards.CountAsync(c => c.EpicId == epicId, ct);
            result.Stories = await context.EpicStories.CountAsync(st => st.EpicId == epicId, ct);
            await context.Epics.Where(e => e.Id == epicId).ExecuteDeleteAsync(ct);

            await tx.CommitAsync(ct);
            return result;
        });
    }

    public Task<Epic?> GetByNumberAsync(long number, CancellationToken ct) =>
        context.Epics.Include(e => e.Cards).FirstOrDefaultAsync(e => e.Number == number, ct);

    public async Task<List<Epic>> ListAsync(IReadOnlyCollection<string>? statuses, string? query, Guid? createdBy, int limit, CancellationToken ct)
    {
        var q = context.Epics.AsNoTracking();
        if (statuses is { Count: > 0 })
            q = q.Where(e => statuses.Contains(e.Status));
        if (createdBy is { } me)
            q = q.Where(e => e.CreatedBy == me);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var text = query.Trim().TrimStart('#');
            if (EpicKey.TryParse(text, out var byKey))
                q = q.Where(e => e.Number == byKey);
            else if (long.TryParse(text, out var n))
            {
                var digits = text;
                q = q.Where(e => e.Number == n || e.Number.ToString().StartsWith(digits) || e.DevOpsCardId == digits);
            }
            else
            {
                // Texto: título ou tag. Tags são jsonb (lower() não se aplica): projeção leve e filtro em memória — épicos são
                // poucos; depois só os que casaram, inteiros.
                var lower = text.ToLowerInvariant();
                var heads = await q.Select(e => new { e.Id, e.Title, e.TagsJson }).ToListAsync(ct);
                var ids = heads.Where(h => h.Title.Contains(lower, StringComparison.OrdinalIgnoreCase)
                                           || h.TagsJson.Contains(lower, StringComparison.OrdinalIgnoreCase))
                    .Select(h => h.Id).ToList();
                q = context.Epics.AsNoTracking().Where(e => ids.Contains(e.Id));
            }
        }
        return await q.OrderByDescending(e => e.UpdatedAt).ThenByDescending(e => e.Number).Take(Math.Clamp(limit, 1, 1000)).ToListAsync(ct);
    }

    public Task<List<Epic>> ListByNumbersAsync(IReadOnlyCollection<long> numbers, CancellationToken ct) =>
        context.Epics.AsNoTracking().Where(e => numbers.Contains(e.Number)).OrderBy(e => e.Number).ToListAsync(ct);

    public Task<List<Epic>> GetByNumbersAsync(IReadOnlyCollection<long> numbers, CancellationToken ct) =>
        context.Epics.Include(e => e.Cards).Where(e => numbers.Contains(e.Number)).OrderBy(e => e.Number).ToListAsync(ct);

    public Task<List<string>> ListTagsJsonAsync(CancellationToken ct) =>
        context.Epics.AsNoTracking().Select(e => e.TagsJson).ToListAsync(ct);

    public Task<List<Epic>> ListByCardAsync(string card, CancellationToken ct) =>
        context.Epics.AsNoTracking()
            .Where(e => context.EpicCards.Any(c => c.EpicId == e.Id && c.CardNumber == card))
            .OrderByDescending(e => e.UpdatedAt)
            .ToListAsync(ct);

    public async Task<Dictionary<Guid, EpicCounts>> CountsAsync(IReadOnlyCollection<Epic> epics, CancellationToken ct)
    {
        var result = epics.ToDictionary(e => e.Id, _ => new EpicCounts());
        if (result.Count == 0) return result;
        var ids = result.Keys.ToList();
        var cards = await context.EpicCards.AsNoTracking()
            .Where(c => ids.Contains(c.EpicId))
            .GroupBy(c => c.EpicId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);
        foreach (var c in cards) result[c.Key].Cards = c.Count;

        var keys = epics.ToDictionary(e => EpicKey.Of(e.Number), e => e.Id);
        var keyList = keys.Keys.ToList();
        string[] closed = [WorkItemStatus.Completed, WorkItemStatus.Cancelled, WorkItemStatus.Reverted];
        var items = await context.WorkItems.AsNoTracking()
            .Where(i => keyList.Contains(i.CardNumber))
            .GroupBy(i => i.CardNumber)
            .Select(g => new { g.Key, Total = g.Count(), Open = g.Count(i => !closed.Contains(i.Status)) })
            .ToListAsync(ct);
        foreach (var i in items)
            if (keys.TryGetValue(i.Key, out var id))
            {
                result[id].Items = i.Total;
                result[id].OpenItems = i.Open;
            }
        return result;
    }

    public async Task SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            await AssignNumbersAsync(ct);
            await context.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw new ExecutionPlanConcurrencyException(e);
        }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // O mesmo card entrou no épico ao mesmo tempo por outro caminho — quem chama tenta de novo.
            throw new ExecutionPlanConcurrencyException(e);
        }
    }

    /// <summary>Número da sequência global para os épicos novos (o mesmo <c>nextval</c> dos itens), em ordem de criação.</summary>
    private async Task AssignNumbersAsync(CancellationToken ct)
    {
        var pending = context.ChangeTracker.Entries<Epic>()
            .Where(e => e.State == EntityState.Added && e.Entity.Number <= 0)
            .OrderBy(e => e.Entity.CreatedAt)
            .ToList();
        if (pending.Count == 0) return;
        var numbers = (await context.Database
                .SqlQueryRaw<long>($"SELECT nextval('{ExecutionPlanContext.Schema}.{ExecutionPlanContext.WorkItemNumberSequence}') AS \"Value\" FROM generate_series(1, {pending.Count})")
                .ToListAsync(ct))
            .Order().ToList();
        for (var i = 0; i < pending.Count; i++) pending[i].Entity.AssignNumber(numbers[i]);
    }

    public void Detach()
    {
        foreach (var entry in context.ChangeTracker.Entries().Where(e => e.Entity is Epic or EpicCard).ToList())
            entry.State = EntityState.Detached;
    }
}
