using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using solvace.prform.Translation;
using Xunit;

namespace solvace.prform.tests;

/// <summary>0120: limite do mês do tradutor (Configurações → Tradutor) e o gasto somado no banco.</summary>
public class Translation0120Tests
{
    // ---------------------------------------------------------------- limite na tradução

    [Fact]
    public async Task Only_what_goes_to_Google_counts()
    {
        var meter = new MemoryMeter();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var http = new Translation0119Tests.FakeGoogle();
        var s = Translation0119Tests.Service(http, cache, usage: meter);

        await s.TranslateAsync(new TranslateRequest("Good morning", null, "pt"), default);
        await s.TranslateAsync(new TranslateRequest("Good morning", null, "pt"), default); // cache
        await s.TranslateAsync(new TranslateRequest("Hello", "en", "en"), default);        // mesmo idioma
        Assert.Equal(12, meter.Characters);
        Assert.Equal(1, meter.Requests);

        // Português com destino automático: duas idas ao Google (detecta → inglês), as duas contam.
        await s.TranslateAsync(new TranslateRequest("Bom dia"), default);
        Assert.Equal(12 + 7 + 7, meter.Characters);
        Assert.Equal(3, meter.Requests);
    }

    [Fact]
    public async Task Limit_reached_stops_before_calling_Google()
    {
        var meter = new MemoryMeter { Characters = 499_995 };
        var http = new Translation0119Tests.FakeGoogle();
        var s = Translation0119Tests.Service(http, usage: meter);

        await s.TranslateAsync(new TranslateRequest("Hello", null, "pt"), default); // 499.995 + 5 = limite exato: passa
        var e = await Assert.ThrowsAsync<TranslationLimitException>(() =>
            s.TranslateAsync(new TranslateRequest("Hi", null, "pt"), default));
        Assert.Contains("500.000 de 500.000 caracteres", e.Message);
        Assert.Contains("Configurações → Tradutor", e.Message);
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task Repeated_translation_still_works_after_the_limit()
    {
        var meter = new MemoryMeter();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var s = Translation0119Tests.Service(new Translation0119Tests.FakeGoogle(), cache, settings: new FixedLimit(20), usage: meter);
        await s.TranslateAsync(new TranslateRequest("Good morning", null, "pt"), default);
        meter.Characters = 20;
        var r = await s.TranslateAsync(new TranslateRequest("Good morning", null, "pt"), default);
        Assert.Equal("[pt] Good morning", r.Text);
    }

    [Fact]
    public async Task Zero_turns_the_translator_off()
    {
        var http = new Translation0119Tests.FakeGoogle();
        var s = Translation0119Tests.Service(http, settings: new FixedLimit(0));
        var e = await Assert.ThrowsAsync<TranslationLimitException>(() =>
            s.TranslateAsync(new TranslateRequest("Hello", null, "pt"), default));
        Assert.Contains("desligado", e.Message);
        Assert.Empty(http.Requests);
    }

    [Theory]
    [InlineData("500000", 500_000L)]
    [InlineData(" 500.000 ", 500_000L)]
    [InlineData("1 000 000", 1_000_000L)]
    [InlineData("0", 0L)]
    [InlineData("", null)]
    [InlineData("-5", null)]
    [InlineData("muito", null)]
    public void Limit_setting_is_parsed(string raw, long? expected) => Assert.Equal(expected, PluginTranslationSettings.ParseLimit(raw));

    // ---------------------------------------------------------------- gasto do mês (memória + banco)

    [Fact]
    public async Task Meter_reads_the_month_and_saves_each_translation()
    {
        var (meter, store, _) = Meter();
        store.Rows["2026-12"] = (1_000, 4);

        Assert.Equal(new TranslationUsageSnapshot("2026-12", 1_000, 4), await meter.CurrentAsync(false, default));
        meter.Add(250);
        Assert.Equal(1_250, (await meter.CurrentAsync(false, default)).Characters); // na hora, sem esperar o banco
        await store.WaitForAsync("2026-12", 1_250);
        Assert.Equal((1_250L, 5L), store.Rows["2026-12"]);
        Assert.Equal(1, store.Reads); // dentro do minuto não relê
    }

    [Fact]
    public async Task Meter_rereads_after_a_minute_to_see_other_instances()
    {
        var (meter, store, clock) = Meter();
        await meter.CurrentAsync(false, default);
        store.Rows["2026-12"] = (9_000, 30); // outra instância
        Assert.Equal(0, (await meter.CurrentAsync(false, default)).Characters);
        clock.Advance(TranslationUsageMeter.ReloadEvery);
        Assert.Equal(9_000, (await meter.CurrentAsync(false, default)).Characters);
    }

    [Fact]
    public async Task Meter_starts_over_in_a_new_month()
    {
        var (meter, store, clock) = Meter();
        store.Rows["2026-12"] = (400_000, 900);
        await meter.CurrentAsync(false, default);
        clock.Advance(TimeSpan.FromDays(28)); // 2027-01-01
        var now = await meter.CurrentAsync(false, default);
        Assert.Equal(new TranslationUsageSnapshot("2027-01", 0, 0), now);
    }

    [Fact]
    public async Task Meter_keeps_what_failed_to_save_and_saves_it_later()
    {
        var (meter, store, _) = Meter();
        await meter.CurrentAsync(false, default);
        store.FailWrites = true;
        meter.Add(100);
        await store.WaitForFailureAsync();
        store.FailWrites = false;

        var fresh = await meter.CurrentAsync(true, default); // grava o pendente antes de ler
        Assert.Equal(100, fresh.Characters);
        Assert.Equal((100L, 1L), store.Rows["2026-12"]);
    }

    [Fact]
    public async Task Database_down_does_not_stop_the_translator()
    {
        var (meter, store, _) = Meter();
        store.FailReads = true;
        Assert.Equal(new TranslationUsageSnapshot("2026-12", 0, 0), await meter.CurrentAsync(false, default));
        meter.Add(10);
        Assert.Equal(10, (await meter.CurrentAsync(false, default)).Characters);
    }

    [Fact]
    public async Task Stopping_saves_what_is_left()
    {
        var (meter, store, _) = Meter();
        store.FailWrites = true;
        meter.Add(42);
        await store.WaitForFailureAsync();
        store.FailWrites = false;
        await meter.StopAsync(default);
        Assert.Equal((42L, 1L), store.Rows["2026-12"]);
    }

    private static (TranslationUsageMeter Meter, FakeStore Store, ManualClock Clock) Meter()
    {
        var store = new FakeStore();
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));
        var services = new ServiceCollection().AddSingleton<ITranslationUsageStore>(store).BuildServiceProvider();
        var meter = new TranslationUsageMeter(services.GetRequiredService<IServiceScopeFactory>(), clock,
            NullLogger<TranslationUsageMeter>.Instance);
        return (meter, store, clock);
    }

    // ---------------------------------------------------------------- dublês

    internal sealed class FixedLimit(long limit) : ITranslationSettings
    {
        public Task<long> MonthlyCharLimitAsync(CancellationToken ct) => Task.FromResult(limit);
    }

    internal sealed class MemoryMeter : ITranslationUsageMeter
    {
        public long Characters { get; set; }
        public long Requests { get; set; }

        public Task<TranslationUsageSnapshot> CurrentAsync(bool fresh, CancellationToken ct) =>
            Task.FromResult(new TranslationUsageSnapshot("2026-12", Characters, Requests));

        public void Add(int characters) { Characters += characters; Requests++; }
    }

    private sealed class FakeStore : ITranslationUsageStore
    {
        private readonly object _gate = new();
        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Dictionary<string, (long Characters, long Requests)> Rows { get; } = new();
        public int Reads { get; private set; }
        public bool FailReads { get; set; }
        public volatile bool FailWrites;
        private int _failures;

        public Task<(long Characters, long Requests)> GetAsync(string month, CancellationToken ct)
        {
            Reads++;
            if (FailReads) throw new InvalidOperationException("banco fora");
            lock (_gate) return Task.FromResult(Rows.GetValueOrDefault(month));
        }

        public Task AddAsync(string month, long characters, long requests, CancellationToken ct)
        {
            lock (_gate)
            {
                if (FailWrites) { _failures++; Signal(); throw new InvalidOperationException("banco fora"); }
                var r = Rows.GetValueOrDefault(month);
                Rows[month] = (r.Characters + characters, r.Requests + requests);
                Signal();
            }
            return Task.CompletedTask;
        }

        public async Task WaitForAsync(string month, long characters)
        {
            for (var i = 0; i < 100; i++)
            {
                Task wait;
                lock (_gate)
                {
                    if (Rows.GetValueOrDefault(month).Characters == characters) return;
                    wait = _changed.Task;
                }
                await Task.WhenAny(wait, Task.Delay(50));
            }
            throw new TimeoutException("o gasto não chegou ao banco");
        }

        public async Task WaitForFailureAsync()
        {
            for (var i = 0; i < 100; i++)
            {
                Task wait;
                lock (_gate)
                {
                    if (_failures > 0) break;
                    wait = _changed.Task;
                }
                await Task.WhenAny(wait, Task.Delay(50));
            }
            await Task.Delay(50); // o medidor devolve o pendente à fila logo depois da falha
        }

        private void Signal()
        {
            var old = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            old.TrySetResult();
        }
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
