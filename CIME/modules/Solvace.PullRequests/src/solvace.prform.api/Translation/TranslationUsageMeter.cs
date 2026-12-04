using System.Globalization;
using Microsoft.EntityFrameworkCore;
using solvace.prform.application.UserIntegrations;
using solvace.prform.domain.Extensions;
using solvace.prform.Infra.Contexts;
using solvace.prform.Skills;

namespace solvace.prform.Translation;

/// <summary>0120: limite do mês acabou ou o tradutor está desligado — 429 com a mensagem para a tela.</summary>
public sealed class TranslationLimitException(string message) : Exception(message);

/// <summary>Gasto do mês (UTC, <c>yyyy-MM</c>): caracteres enviados ao Google e traduções.</summary>
public sealed record TranslationUsageSnapshot(string Month, long Characters, long Requests);

public interface ITranslationUsageMeter
{
    /// <summary>Gasto do mês. <paramref name="fresh"/>: relê o banco agora (tela das Configurações).</summary>
    Task<TranslationUsageSnapshot> CurrentAsync(bool fresh, CancellationToken ct);

    /// <summary>Soma uma tradução feita no Google. Não espera o banco.</summary>
    void Add(int characters);
}

public interface ITranslationUsageStore
{
    Task<(long Characters, long Requests)> GetAsync(string month, CancellationToken ct);
    Task AddAsync(string month, long characters, long requests, CancellationToken ct);
}

public interface ITranslationSettings
{
    /// <summary>Limite de caracteres por mês; 0 = tradutor desligado.</summary>
    Task<long> MonthlyCharLimitAsync(CancellationToken ct);
}

/// <summary>
/// 0120: total do mês em memória, para conferir o limite sem ir ao banco a cada tradução (o banco fica em outra região).
/// Relê o banco a cada <see cref="ReloadEvery"/> (as outras instâncias também somam); a soma de cada tradução vai para o
/// banco sem a resposta esperar (upsert atômico) e o que faltar é gravado ao desligar. Banco fora do ar não impede a
/// tradução: segue com o total que tem.
/// </summary>
public sealed class TranslationUsageMeter(IServiceScopeFactory scopes, TimeProvider clock, ILogger<TranslationUsageMeter> logger)
    : ITranslationUsageMeter, IHostedService
{
    public static readonly TimeSpan ReloadEvery = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(15);

    private readonly object _gate = new();
    private readonly SemaphoreSlim _db = new(1, 1);
    private readonly Dictionary<string, (long Characters, long Requests)> _pending = new();
    private string _month = string.Empty;
    // Banco na última leitura + o que esta instância somou depois.
    private long _characters, _requests;
    private DateTimeOffset _loadedAt = DateTimeOffset.MinValue;
    private bool _flushing;

    public static string MonthOf(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public async Task<TranslationUsageSnapshot> CurrentAsync(bool fresh, CancellationToken ct)
    {
        var month = MonthOf(clock.GetUtcNow());
        lock (_gate)
        {
            if (!fresh && _month == month && clock.GetUtcNow() - _loadedAt < ReloadEvery)
                return new TranslationUsageSnapshot(month, _characters, _requests);
        }

        await _db.WaitAsync(ct);
        try
        {
            // O que ainda não foi gravado vai antes: a leitura já o inclui.
            await FlushCoreAsync(CancellationToken.None);
            (long Characters, long Requests) stored;
            try
            {
                stored = await WithStoreAsync(s => s.GetAsync(month, ct));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "Gasto do tradutor indisponível — segue com o total em memória");
                lock (_gate)
                {
                    if (_month != month) { _month = month; _characters = 0; _requests = 0; }
                    _loadedAt = clock.GetUtcNow() - ReloadEvery + RetryAfterFailure;
                    return new TranslationUsageSnapshot(month, _characters, _requests);
                }
            }

            lock (_gate)
            {
                var pending = _pending.GetValueOrDefault(month);
                _month = month;
                _characters = stored.Characters + pending.Characters;
                _requests = stored.Requests + pending.Requests;
                _loadedAt = clock.GetUtcNow();
                return new TranslationUsageSnapshot(month, _characters, _requests);
            }
        }
        finally
        {
            _db.Release();
        }
    }

    public void Add(int characters)
    {
        if (characters <= 0) return;
        var month = MonthOf(clock.GetUtcNow());
        lock (_gate)
        {
            if (_month == month) { _characters += characters; _requests++; }
            var p = _pending.GetValueOrDefault(month);
            _pending[month] = (p.Characters + characters, p.Requests + 1);
            if (_flushing) return;
            _flushing = true;
        }
        _ = Task.Run(FlushInBackgroundAsync);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Instância desligando: grava o que falta.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _db.WaitAsync(cancellationToken);
        try { await FlushCoreAsync(cancellationToken); }
        finally { _db.Release(); }
    }

    private async Task FlushInBackgroundAsync()
    {
        await _db.WaitAsync();
        try { await FlushCoreAsync(CancellationToken.None); }
        finally { _db.Release(); }
    }

    /// <summary>Só com <see cref="_db"/>. Grava até esvaziar; falhou → volta para a fila e espera a próxima soma/leitura.</summary>
    private async Task FlushCoreAsync(CancellationToken ct)
    {
        while (true)
        {
            KeyValuePair<string, (long Characters, long Requests)>[] batch;
            lock (_gate)
            {
                if (_pending.Count == 0) { _flushing = false; return; }
                batch = [.. _pending];
                _pending.Clear();
            }

            for (var i = 0; i < batch.Length; i++)
            {
                var (month, (characters, requests)) = (batch[i].Key, batch[i].Value);
                try
                {
                    await WithStoreAsync(s => s.AddAsync(month, characters, requests, ct));
                }
                catch (Exception e)
                {
                    logger.LogWarning(e, "Não gravei o gasto do tradutor ({Characters} caracteres) — tento de novo depois", characters);
                    lock (_gate)
                    {
                        foreach (var (m, v) in batch.Skip(i))
                        {
                            var p = _pending.GetValueOrDefault(m);
                            _pending[m] = (p.Characters + v.Characters, p.Requests + v.Requests);
                        }
                        _flushing = false;
                    }
                    return;
                }
            }
        }
    }

    private async Task<T> WithStoreAsync<T>(Func<ITranslationUsageStore, Task<T>> action)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ITranslationUsageStore>());
    }

    private async Task WithStoreAsync(Func<ITranslationUsageStore, Task> action)
    {
        await using var scope = scopes.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<ITranslationUsageStore>());
    }
}

/// <summary>0120: <c>prform."TranslationUsage"</c> — uma linha por mês, somada sem ler antes (várias instâncias).</summary>
public sealed class TranslationUsageStore(DefaultContext db) : ITranslationUsageStore
{
    public async Task<(long Characters, long Requests)> GetAsync(string month, CancellationToken ct)
    {
        var row = await db.TranslationUsages.AsNoTracking()
            .Where(x => x.Month == month)
            .Select(x => new { x.Characters, x.Requests })
            .FirstOrDefaultAsync(ct);
        return row is null ? (0, 0) : (row.Characters, row.Requests);
    }

    public Task AddAsync(string month, long characters, long requests, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO prform."TranslationUsage" ("Month", "Characters", "Requests", "UpdatedAt")
            VALUES ({month}, {characters}, {requests}, {DateTimeOffset.UtcNow})
            ON CONFLICT ("Month") DO UPDATE SET
                "Characters" = "TranslationUsage"."Characters" + EXCLUDED."Characters",
                "Requests" = "TranslationUsage"."Requests" + EXCLUDED."Requests",
                "UpdatedAt" = EXCLUDED."UpdatedAt"
            """, ct);
}

/// <summary>0120: limite do mês em "Skills Configurations" (Configurações → Tradutor); ausente/inválido = o padrão.</summary>
public sealed class PluginTranslationSettings(IPluginConfigurationResolver resolver, ILogger<PluginTranslationSettings> logger)
    : ITranslationSettings
{
    public async Task<long> MonthlyCharLimitAsync(CancellationToken ct)
    {
        try
        {
            var config = await resolver.GetEffectiveConfigurationAsync(SkillsConfigurationKeys.PluginName, ct);
            var values = (string.IsNullOrWhiteSpace(config.Options) ? null : config.Options.JsonToListOfDictionaries().FirstOrDefault())
                         ?? new Dictionary<string, string>();
            var raw = values.FirstOrDefault(kv => kv.Key.Equals(SkillsConfigurationKeys.TranslatorMonthlyCharLimit, StringComparison.OrdinalIgnoreCase));
            if (raw.Key is not null && ParseLimit(raw.Value) is { } limit) return limit;
        }
        catch (Exception e) when (e is InvalidOperationException or PersonalIntegrationRequiredException)
        {
            logger.LogWarning("Plugin {Plugin} indisponível: {Error} — tradutor com o limite padrão.", SkillsConfigurationKeys.PluginName, e.Message);
        }
        return TranslationService.DefaultMonthlyCharLimit;
    }

    /// <summary>"500000", "500.000", "500 000" → 500000; vazio, negativo ou texto → null (vale o padrão). Público para teste.</summary>
    public static long? ParseLimit(string? value)
    {
        var digits = (value ?? string.Empty).Trim().Replace(".", "").Replace(",", "").Replace(" ", "").Replace("_", "");
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
