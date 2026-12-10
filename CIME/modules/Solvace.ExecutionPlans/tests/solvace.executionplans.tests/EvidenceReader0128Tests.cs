using System.Collections;
using System.Reflection;
using System.Text;
using Cime.BuildingBlocks.RealTime;
using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// 0128: evidência grande demais fica só no DevOps (registro sem conteúdo), vídeo/áudio/compactado e as remotas precisam
/// da LEITURA do leitor de evidências (texto gravado no plano) para a análise concluir, e o original passa em streaming.
/// </summary>
public class EvidenceReader0128Tests
{
    private const string Card = "80500";
    private const long Mb = 1024 * 1024;

    [Theory]
    [InlineData("tela.mp4", "video/mp4", true)]
    [InlineData("gravacao.MOV", "", true)]
    [InlineData("audio.m4a", "", true)]
    [InlineData("logs.zip", "application/zip", true)]
    [InlineData("pacote.7z", "", true)]
    [InlineData("qualquer", "video/webm", true)]
    [InlineData("print.png", "image/png", false)]
    [InlineData("relatorio.pdf", "application/pdf", false)]
    [InlineData("rede.har", "", false)]
    public void Media_and_archives_need_the_reader(string name, string type, bool expected) =>
        Assert.Equal(expected, EvidenceFormats.NeedsReader(name, type));

    [Fact]
    public void Reading_name_keeps_the_evidence_name_within_the_limit()
    {
        Assert.Equal("ev03-anexo-video.mp4.leitura.md", ExecutionArtifact.ReadingName("ev03-anexo-video.mp4"));
        var longName = "ev01-anexo-" + new string('a', 189);
        var reading = ExecutionArtifact.ReadingName(longName);
        Assert.Equal(ExecutionArtifact.MaxNameLength, reading.Length);
        Assert.EndsWith(".leitura.md", reading);
    }

    [Fact]
    public void Remote_evidence_keeps_no_content_only_the_original_size()
    {
        var a = new ExecutionArtifact(Guid.NewGuid(), "ev01-anexo-video.mp4", null, "Alex", DateTimeOffset.UtcNow, 1);
        a.MarkRemote(300 * Mb, "video/mp4", "Evidência do DevOps — anexo", DateTimeOffset.UtcNow);
        Assert.True(a.IsRemote);
        Assert.Equal(0, a.Size);
        Assert.Equal(300 * Mb, a.RemoteSize);
        Assert.Empty(a.Content!.Data);
    }

    [Fact]
    public async Task Large_evidence_is_registered_without_content_and_the_gate_asks_for_the_reading()
    {
        var env = new Env(
            (new CardEvidence("a1", "https://dev.azure.com/org/_apis/wit/attachments/a1", "gravacao.mp4", "anexo", null, null, 250 * Mb, null), null),
            (new CardEvidence("a2", "https://dev.azure.com/org/_apis/wit/attachments/a2", "print.png", "campo", "Repro Steps", null, 1200, null), Png()),
            (new CardEvidence("a3", "https://dev.azure.com/org/_apis/wit/attachments/a3", "curto.mp4", "discussion", "Ana", null, 2 * Mb, null), new byte[2 * Mb]));

        var result = await env.App.ImportEvidenceAsync(env.Plan.Id, env.Actor, default);

        Assert.Equal(3, result.Items.Count);
        var video = result.Items.Single(i => i.Name.EndsWith("gravacao.mp4"));
        Assert.True(video.Remote);
        Assert.True(video.NeedsReading);
        Assert.Equal(250 * Mb, video.Size);
        Assert.False(video.Readable);
        // não baixou o grande (o DevOps já disse o tamanho)
        Assert.DoesNotContain("a1", env.Downloads);
        var stored = env.Artifacts.Single(a => a.Name.EndsWith("gravacao.mp4"));
        Assert.Empty(stored.Content!.Data);

        var small = result.Items.Single(i => i.Name.EndsWith("curto.mp4"));
        Assert.False(small.Remote);
        Assert.True(small.NeedsReading);   // vídeo pequeno também vai ao leitor

        var print = result.Items.Single(i => i.Name.EndsWith("print.png"));
        Assert.False(print.NeedsReading);
        Assert.True(print.Readable);
        Assert.Equal(1, result.Unread);
        Assert.Equal(2, result.AwaitingReading);

        var gate = await env.App.CheckEvidenceAsync(env.Plan.Id, default);
        Assert.NotNull(gate);
        Assert.Contains("leitor de evidências", gate);
        Assert.Contains($"#{video.Number}", gate);
        Assert.Contains($"#{print.Number}", gate);
    }

    [Fact]
    public async Task Download_over_the_limit_also_becomes_remote()
    {
        // DevOps sem tamanho na lista: baixa e passa do limite no meio.
        var env = new Env((new CardEvidence("b1", "https://dev.azure.com/org/x/b1", "dump.log", "anexo", null, null, null, null), TooLarge: true));
        var result = await env.App.ImportEvidenceAsync(env.Plan.Id, env.Actor, default);
        var item = Assert.Single(result.Items);
        Assert.True(item.Remote);
        Assert.True(item.NeedsReading);
        Assert.Equal("imported", item.Status);
    }

    [Fact]
    public async Task Reading_is_saved_as_a_plan_file_linked_to_the_evidence_and_releases_the_gate()
    {
        var env = new Env((new CardEvidence("a1", "https://dev.azure.com/org/x/a1", "gravacao.mp4", "anexo", null, null, 90 * Mb, null), null));
        var imported = await env.App.ImportEvidenceAsync(env.Plan.Id, env.Actor, default);
        var number = imported.Items.Single().Number!.Value;

        await Assert.ThrowsAsync<DomainException>(() => env.App.SaveEvidenceReadingAsync(env.Plan.Id, number, "curto", env.Actor, default));

        var text = "# Leitura\n\n00:12 — tela de login mostra 'Usuário bloqueado'\n00:40 — erro 500 no console ao salvar a ordem 4411";
        var saved = await env.App.SaveEvidenceReadingAsync(env.Plan.Id, number, text, env.Actor, default);
        Assert.NotNull(saved.ReadingNumber);
        var reading = env.Artifacts.Single(a => a.ReadingOfId is not null);
        Assert.Equal("ev01-anexo-gravacao.mp4.leitura.md", reading.Name);
        Assert.Equal(ExecutionArtifactKind.Analysis, reading.Kind);
        Assert.Contains("erro 500", Encoding.UTF8.GetString(reading.Content!.Data));
        Assert.Null(await env.App.CheckEvidenceAsync(env.Plan.Id, default));

        // reenviar substitui a mesma leitura
        await env.App.SaveEvidenceReadingAsync(env.Plan.Id, number, text + "\n01:02 — volta para a lista", env.Actor, default);
        Assert.Single(env.Artifacts, a => a.ReadingOfId is not null);
        Assert.Contains("01:02", Encoding.UTF8.GetString(env.Artifacts.Single(a => a.ReadingOfId is not null).Content!.Data));
    }

    [Fact]
    public async Task Source_streams_the_remote_original_from_devops_and_the_stored_one_from_the_plan()
    {
        var big = Encoding.UTF8.GetBytes("conteudo do video grande");
        var env = new Env(
            (new CardEvidence("a1", "https://dev.azure.com/org/x/a1", "gravacao.mp4", "anexo", null, null, 90 * Mb, null), null),
            (new CardEvidence("a2", "https://dev.azure.com/org/x/a2", "print.png", "anexo", null, null, 1200, null), Png()));
        env.Streams["a1"] = big;
        var items = (await env.App.ImportEvidenceAsync(env.Plan.Id, env.Actor, default)).Items;

        var (name, remote) = await env.App.OpenEvidenceSourceAsync(Card, items.Single(i => i.Remote).Number!.Value, default);
        await using (remote)
        {
            Assert.Equal("gravacao.mp4", name);
            using var copy = new MemoryStream();
            await remote.Content.CopyToAsync(copy);
            Assert.Equal(big, copy.ToArray());
        }

        var (storedName, local) = await env.App.OpenEvidenceSourceAsync(Card, items.Single(i => !i.Remote).Number!.Value, default);
        await using (local)
        {
            Assert.Equal("anexo-print.png", storedName);
            Assert.Equal(Png().Length, local.Size);
        }
        await Assert.ThrowsAsync<ExecutionPlanNotFoundException>(() => env.App.OpenEvidenceSourceAsync(Card, 99, default));
    }

    [Fact]
    public async Task Devops_failure_on_the_source_becomes_a_clear_message()
    {
        var env = new Env((new CardEvidence("a1", "https://dev.azure.com/org/x/a1", "gravacao.mp4", "anexo", null, null, 90 * Mb, null), null));
        var items = (await env.App.ImportEvidenceAsync(env.Plan.Id, env.Actor, default)).Items;
        // sem stream cadastrado para a1: o stub lança KeyNotFoundException, como uma falha qualquer do DevOps
        var e = await Assert.ThrowsAsync<DomainException>(() => env.App.OpenEvidenceSourceAsync(Card, items.Single().Number!.Value, default));
        Assert.Contains("DevOps", e.Message);
    }

    private static byte[] Png() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    /// <summary>Aplicação com plano, arquivos e DevOps em memória.</summary>
    private sealed class Env
    {
        public readonly ExecutionPlan Plan = new(Card, "analisar-bug", "Análise 80500", null, Guid.NewGuid(), "Alex", DateTimeOffset.UtcNow);
        public readonly List<ExecutionArtifact> Artifacts = [];
        public readonly List<string> Downloads = [];
        public readonly Dictionary<string, byte[]> Streams = [];
        public readonly ExecutionActor Actor = new(Guid.NewGuid(), "Executor", true);
        public readonly ExecutionPlanApplication App;

        public Env(params (CardEvidence Evidence, byte[]? Data)[] evidences) : this(evidences.Select(e => (e.Evidence, e.Data, false)).ToArray()) { }

        public Env((CardEvidence Evidence, bool TooLarge) evidence) : this([(evidence.Evidence, (byte[]?)null, evidence.TooLarge)]) { }

        private Env((CardEvidence Evidence, byte[]? Data, bool TooLarge)[] evidences)
        {
            var repo = Stub<IExecutionPlanRepository>((m, a) => m.Name switch
            {
                nameof(IExecutionPlanRepository.GetPlanWithStepsAsync) => Task.FromResult<ExecutionPlan?>(Plan),
                nameof(IExecutionPlanRepository.GetCurrentPlanIdAsync) => Task.FromResult<Guid?>(Plan.Id),
                nameof(IExecutionPlanRepository.GetCardArtifactsAsync) => Task.FromResult(Artifacts.ToList()),
                nameof(IExecutionPlanRepository.GetArtifactsAsync) => Task.FromResult(Artifacts.Where(x => x.PlanId == (Guid)a![0]!).ToList()),
                nameof(IExecutionPlanRepository.GetMaxArtifactNumberAsync) => Task.FromResult(Artifacts.Count == 0 ? 0 : Artifacts.Max(x => x.Number)),
                nameof(IExecutionPlanRepository.GetArtifactsSizeAsync) => Task.FromResult(Artifacts.Sum(x => x.Size)),
                nameof(IExecutionPlanRepository.AddArtifact) => Do(() => Artifacts.Add((ExecutionArtifact)a![0]!)),
                nameof(IExecutionPlanRepository.FindArtifactWithContentAsync) => Task.FromResult(Artifacts.FirstOrDefault(x => x.Id == (Guid)a![1]!)),
                nameof(IExecutionPlanRepository.GetArtifactContentAsync) => Task.FromResult(Artifacts.FirstOrDefault(x => x.Id == (Guid)a![0]!)?.Content?.Data),
                _ => Default(m.ReturnType),
            });
            var source = Stub<IExecutionCardEvidenceSource>((m, a) => m.Name switch
            {
                nameof(IExecutionCardEvidenceSource.ListAsync) => Task.FromResult<IReadOnlyList<CardEvidence>>(evidences.Select(e => e.Evidence).ToList()),
                nameof(IExecutionCardEvidenceSource.DownloadAsync) => Download((CardEvidence)a![0]!, (long)a[1]!, evidences),
                nameof(IExecutionCardEvidenceSource.OpenAsync) => Task.FromResult(new CardEvidenceStream(
                    new MemoryStream(Streams[((CardEvidence)a![0]!).Key]), "video/mp4", Streams[((CardEvidence)a[0]!).Key].LongLength)),
                _ => Default(m.ReturnType),
            });
            App = new ExecutionPlanApplication(repo, Stub<IRealTimeNotifier>((m, _) => Default(m.ReturnType)),
                Stub<IExecutionPullRequestSource>((m, _) => Default(m.ReturnType)), Stub<IExecutionTimelineWriter>((m, _) => Default(m.ReturnType)),
                evidence: source);
        }

        private Task<CardEvidenceFile> Download(CardEvidence e, long max, (CardEvidence Evidence, byte[]? Data, bool TooLarge)[] all)
        {
            Downloads.Add(e.Key);
            var found = all.Single(x => x.Evidence.Key == e.Key);
            if (found.TooLarge || (found.Data?.LongLength ?? 0) > max)
                return Task.FromResult(new CardEvidenceFile([], "application/octet-stream", true, null));
            return Task.FromResult(new CardEvidenceFile(found.Data!, "application/octet-stream", false, found.Data!.LongLength));
        }

        private static object? Do(Action action)
        {
            action();
            return null;
        }
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, StubProxy>();
        ((StubProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    public class StubProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
    }

    private static object? Default(Type type)
    {
        if (type == typeof(void)) return null;
        if (type == typeof(Task)) return Task.CompletedTask;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var inner = type.GetGenericArguments()[0];
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, [Default(inner)]);
        }
        if (type == typeof(string)) return null;
        if (!type.IsInterface && !type.IsAbstract && typeof(IEnumerable).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
            return Activator.CreateInstance(type);
        if (type.IsInterface && type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
            return Activator.CreateInstance(typeof(List<>).MakeGenericType(type.GetGenericArguments()));
        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }
}
