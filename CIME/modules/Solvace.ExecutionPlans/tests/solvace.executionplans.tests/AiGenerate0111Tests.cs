using System.Collections;
using System.Reflection;
using Cime.BuildingBlocks.RealTime;
using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Requests;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// 0111: ação de IA da tela pelo executor — vai SEMPRE para a máquina de quem pediu (card 78723: a de outra pessoa nunca pega),
/// na pista das perguntas (não espera a análise rodando), só executor ≥ 1.13.0; o prompt vai no claim; o texto volta no fim do
/// pedido (só o do executor que pegou); falha não volta para a fila; cancelar/terminar solta o prompt.
/// </summary>
public class AiGenerate0111Tests
{
    private static readonly Guid Alex = Guid.NewGuid();
    private static readonly Guid Wagner = Guid.NewGuid();
    private static readonly ExecutionActor AlexOnScreen = new(Alex, "Alex Carlos", false);
    private const string Prompt = "Gere a descrição do PR a partir destes commits:\n- fix: corrige o filtro da planta";

    private static ExecutionWorker Machine(Guid owner, string agentVersion = "1.13.0", bool online = true)
    {
        var w = new ExecutionWorker(owner, owner == Alex ? "Alex Carlos" : "Wagner Macedo", null, $"mac-{owner:N}"[..12], "macOS", DateTimeOffset.UtcNow.AddDays(-1));
        w.Report(agentVersion, "2.1.289", null, null, null, online ? DateTimeOffset.UtcNow : DateTimeOffset.UtcNow.AddHours(-2));
        return w;
    }

    private static (ExecutionQueueApplication App, FakeQueue Queue) Create(params ExecutionWorker[] workers)
    {
        var queue = FakeQueue.Create(workers);
        return (new ExecutionQueueApplication(queue.Repository, Fake<IExecutionPlanRepository>.Create(), Fake<IRealTimeNotifier>.Create()), queue);
    }

    [Fact]
    public async Task Generation_goes_to_the_machine_of_who_asked_in_the_base_lane()
    {
        var (app, queue) = Create(Machine(Alex), Machine(Wagner));

        var state = await app.RequestAiGenerationAsync(AlexOnScreen, Prompt, "pr:generate", CancellationToken.None);

        var request = Assert.Single(queue.Requests);
        Assert.Equal(ExecutionRequestKind.AiGenerate, request.Kind);
        Assert.Equal(ExecutionLane.Base, ExecutionLane.Of(request.Kind));
        Assert.Equal(ExecutionRequestSource.Ai, request.Source);
        Assert.Equal(Alex, request.OwnerUserId);
        Assert.True(AiGeneration.IsKey(state.Key));
        Assert.Equal(state.Key, request.CardNumber);
        Assert.Equal("pr:generate", Assert.Single(queue.Generations).Action);
        Assert.Equal(ExecutionRequestStatus.Queued, state.Status);
    }

    [Fact]
    public async Task Someone_elses_machine_never_takes_the_generation()
    {
        var wagner = Machine(Wagner);
        var (app, _) = Create(Machine(Alex), wagner);
        await app.RequestAiGenerationAsync(AlexOnScreen, Prompt, null, CancellationToken.None);

        Assert.Null(await app.NextAsync(wagner.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Without_an_online_active_executor_it_is_refused_and_nothing_is_queued()
    {
        // Wagner tem máquina online — não serve para o Alex.
        var (app, queue) = Create(Machine(Alex, online: false), Machine(Wagner));

        var e = await Assert.ThrowsAsync<AiExecutorUnavailableException>(() =>
            app.RequestAiGenerationAsync(AlexOnScreen, Prompt, null, CancellationToken.None));

        Assert.Contains("offline", e.Message);
        Assert.Contains("chave de IA", e.Message);
        Assert.Empty(queue.Requests);
        var none = await Create(Machine(Wagner)).App.GetAiExecutorAvailabilityAsync(Alex, CancellationToken.None);
        Assert.False(none.HasExecutor);
        Assert.Contains("Meus executores", none.Reason);
    }

    [Fact]
    public async Task Old_executor_does_not_take_it_and_the_wait_says_it_is_updating()
    {
        var alex = Machine(Alex, agentVersion: "1.12.0");
        var (app, queue) = Create(alex);
        await app.RequestAiGenerationAsync(AlexOnScreen, Prompt, null, CancellationToken.None);

        Assert.Null(await app.NextAsync(alex.Id, CancellationToken.None));
        Assert.Contains(ExecutionQueueApplication.AiGenerateAgentVersion, Assert.Single(queue.Requests).WaitReason);
    }

    [Fact]
    public async Task Claim_carries_the_prompt_and_does_not_wait_for_the_analysis_running()
    {
        var alex = Machine(Alex);
        var (app, queue) = Create(alex);
        queue.Busy[alex.Id] = 1; // pista principal cheia (uma análise rodando)
        await app.RequestAiGenerationAsync(AlexOnScreen, Prompt, null, CancellationToken.None);

        var claim = await app.NextAsync(alex.Id, CancellationToken.None);

        Assert.NotNull(claim);
        Assert.Equal(ExecutionRequestKind.AiGenerate, claim.Request.Kind);
        Assert.Equal(ExecutionQueueApplication.AiGeneratePhase, claim.Phase);
        Assert.Equal(Prompt, claim.FreshPrompt);
        Assert.Null(claim.Files);
    }

    [Fact]
    public async Task Text_comes_back_at_the_end_and_the_prompt_is_dropped()
    {
        var alex = Machine(Alex);
        var (app, queue) = Create(alex);
        var state = await app.RequestAiGenerationAsync(AlexOnScreen, Prompt, null, CancellationToken.None);
        var claim = await app.NextAsync(alex.Id, CancellationToken.None);

        await app.FinishAsync(claim!.Request.Id, alex.Id, new FinishExecutionRequestRequest
        {
            Outcome = "done", ResultText = "## Descrição\nCorrige o filtro.", InputTokens = 1200, OutputTokens = 300, Model = "claude-sonnet-5"
        }, CancellationToken.None);
        var done = await app.GetAiGenerationAsync(state.Id, Alex, CancellationToken.None);

        Assert.Equal(ExecutionRequestStatus.Done, done.Status);
        Assert.Equal("## Descrição\nCorrige o filtro.", done.Result);
        Assert.Equal(1200, done.InputTokens);
        Assert.Null(Assert.Single(queue.Generations).Prompt);
        await Assert.ThrowsAsync<ExecutionPlanNotFoundException>(() => app.GetAiGenerationAsync(state.Id, Wagner, CancellationToken.None));
    }

    [Fact]
    public async Task Done_without_text_is_a_failure_and_a_failure_does_not_go_back_to_the_queue()
    {
        var alex = Machine(Alex);
        var (app, _) = Create(alex);
        var s1 = await app.RequestAiGenerationAsync(AlexOnScreen, Prompt, null, CancellationToken.None);
        var c1 = await app.NextAsync(alex.Id, CancellationToken.None);
        await app.FinishAsync(c1!.Request.Id, alex.Id, new FinishExecutionRequestRequest { Outcome = "done" }, CancellationToken.None);
        var empty = await app.GetAiGenerationAsync(s1.Id, Alex, CancellationToken.None);
        Assert.Equal(ExecutionRequestStatus.Failed, empty.Status);
        Assert.Contains("sem devolver o texto", empty.Error);

        var s2 = await app.RequestAiGenerationAsync(AlexOnScreen, Prompt, null, CancellationToken.None);
        var c2 = await app.NextAsync(alex.Id, CancellationToken.None);
        await app.FinishAsync(c2!.Request.Id, alex.Id, new FinishExecutionRequestRequest { Outcome = "failed", Error = "rede caiu", Retryable = true },
            CancellationToken.None);
        var failed = await app.GetAiGenerationAsync(s2.Id, Alex, CancellationToken.None);
        Assert.Equal(ExecutionRequestStatus.Failed, failed.Status);
        Assert.Equal("rede caiu", failed.Error);
    }

    [Fact]
    public async Task Text_from_another_executor_is_ignored()
    {
        var alex = Machine(Alex);
        var other = Machine(Alex);
        var (app, queue) = Create(alex, other);
        var state = await app.RequestAiGenerationAsync(AlexOnScreen, Prompt, null, CancellationToken.None);
        var claim = await app.NextAsync(alex.Id, CancellationToken.None);

        await app.FinishAsync(claim!.Request.Id, other.Id, new FinishExecutionRequestRequest { Outcome = "done", ResultText = "intruso" }, CancellationToken.None);

        var current = await app.GetAiGenerationAsync(state.Id, Alex, CancellationToken.None);
        Assert.Null(current.Result);
        Assert.True(ExecutionRequestStatus.IsActive(current.Status));
        Assert.NotNull(Assert.Single(queue.Generations).Prompt);
    }

    [Fact]
    public async Task Giving_up_cancels_the_request_and_drops_the_prompt()
    {
        var alex = Machine(Alex);
        var (app, queue) = Create(alex);
        var state = await app.RequestAiGenerationAsync(AlexOnScreen, Prompt, null, CancellationToken.None);

        await app.CancelAiGenerationAsync(state.Id, new ExecutionActor(Wagner, "Wagner", false), "não é dele", CancellationToken.None);
        Assert.Equal(ExecutionRequestStatus.Queued, Assert.Single(queue.Requests).Status);

        await app.CancelAiGenerationAsync(state.Id, AlexOnScreen, "A tela desistiu de esperar (180 s)", CancellationToken.None);
        var cancelled = await app.GetAiGenerationAsync(state.Id, Alex, CancellationToken.None);

        Assert.Equal(ExecutionRequestStatus.Cancelled, cancelled.Status);
        Assert.Null(Assert.Single(queue.Generations).Prompt);
        Assert.Null(await app.NextAsync(alex.Id, CancellationToken.None));
    }

    private class FakeQueue : DispatchProxy
    {
        public List<ExecutionWorker> Workers { get; private set; } = [];
        public List<ExecutionRequest> Requests { get; } = [];
        public List<BaseQuestion> Questions { get; } = [];
        public List<AiGeneration> Generations { get; } = [];
        public Dictionary<Guid, int> Busy { get; } = [];
        public IExecutionQueueRepository Repository { get; private set; } = null!;

        public static FakeQueue Create(params ExecutionWorker[] workers)
        {
            var repository = DispatchProxy.Create<IExecutionQueueRepository, FakeQueue>();
            var fake = (FakeQueue)(object)repository;
            fake.Workers = workers.ToList();
            fake.Repository = repository;
            return fake;
        }

        private Dictionary<Guid, int> CountBusy(Guid owner, Func<ExecutionRequest, bool> kind) =>
            Requests.Where(r => r.OwnerUserId == owner && r.WorkerId is not null && kind(r)
                                && r.Status is ExecutionRequestStatus.Claimed or ExecutionRequestStatus.Running)
                .GroupBy(r => r.WorkerId!.Value).ToDictionary(g => g.Key, g => g.Count());

        private readonly Dictionary<string, int> _calls = [];
        public int Calls(string method) => _calls.GetValueOrDefault(method);

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            _calls[method!.Name] = _calls.GetValueOrDefault(method.Name) + 1;
            switch (method.Name)
            {
                case nameof(IExecutionQueueRepository.AddRequest):
                    Requests.Add((ExecutionRequest)args![0]!);
                    return null;
                case nameof(IExecutionQueueRepository.AddAiGeneration):
                    Generations.Add((AiGeneration)args![0]!);
                    return null;
                case nameof(IExecutionQueueRepository.GetAiGenerationAsync):
                    return Task.FromResult(Generations.FirstOrDefault(g => g.Id == (Guid)args![0]!));
                case nameof(IExecutionQueueRepository.GetAiGenerationByRequestAsync):
                    return Task.FromResult(Generations.FirstOrDefault(g => g.RequestId == (Guid)args![0]!));
                case nameof(IExecutionQueueRepository.AddBaseQuestion):
                    Questions.Add((BaseQuestion)args![0]!);
                    return null;
                case nameof(IExecutionQueueRepository.GetRequestAsync):
                    return Task.FromResult(Requests.FirstOrDefault(r => r.Id == (Guid)args![0]!));
                case nameof(IExecutionQueueRepository.GetBaseQuestionAsync):
                    return Task.FromResult(Questions.FirstOrDefault(q => q.Id == (Guid)args![0]!));
                case nameof(IExecutionQueueRepository.GetBaseQuestionByRequestAsync):
                    return Task.FromResult(Questions.FirstOrDefault(q => q.RequestId == (Guid)args![0]!));
                case nameof(IExecutionQueueRepository.GetWorkersByOwnerAsync):
                    return Task.FromResult(Workers.Where(w => w.OwnerUserId == (Guid)args![0]!).ToList());
                case nameof(IExecutionQueueRepository.GetWorkerAsync):
                    return Task.FromResult(Workers.FirstOrDefault(w => w.Id == (Guid)args![0]!));
                case nameof(IExecutionQueueRepository.GetQueuedForOwnerAsync):
                    return Task.FromResult(Requests.Where(r => r.OwnerUserId == (Guid)args![0]! && r.Status == ExecutionRequestStatus.Queued)
                        .OrderBy(r => r.CreatedAt).ToList());
                case nameof(IExecutionQueueRepository.CountActiveByWorkerAsync):
                    var main = CountBusy((Guid)args![0]!, r => ExecutionLane.Of(r.Kind) == ExecutionLane.Main);
                    foreach (var (k, v) in Busy) main[k] = Math.Max(main.GetValueOrDefault(k), v);
                    return Task.FromResult(main);
                case nameof(IExecutionQueueRepository.HasQueuedReadyAsync):
                    return Task.FromResult(Requests.Any(r => r.OwnerUserId == (Guid)args![0]! && r.Status == ExecutionRequestStatus.Queued
                                                             && (r.NotBefore is null || r.NotBefore <= (DateTimeOffset)args[1]!)));
                case nameof(IExecutionQueueRepository.CountActiveBaseAsksByWorkerAsync):
                    return Task.FromResult(CountBusy((Guid)args![0]!, r => ExecutionLane.Of(r.Kind) == ExecutionLane.Base));
            }
            return Fake.Default(method.ReturnType);
        }
    }

    private class Fake<T> : DispatchProxy where T : class
    {
        public static T Create() => DispatchProxy.Create<T, Fake<T>>();
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Fake.Default(method!.ReturnType);
    }

    private static class Fake
    {
        public static object? Default(Type type)
        {
            if (type == typeof(void)) return null;
            if (type == typeof(Task)) return Task.CompletedTask;
            if (type == typeof(ValueTask)) return ValueTask.CompletedTask;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var inner = type.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, [Default(inner)]);
            }
            if (type == typeof(string)) return null;
            if (!type.IsInterface && !type.IsAbstract && typeof(IEnumerable).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
                return Activator.CreateInstance(type);
            if (type.IsInterface && type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
            {
                var args = type.GetGenericArguments();
                var concrete = args.Length == 2 ? typeof(Dictionary<,>).MakeGenericType(args) : typeof(List<>).MakeGenericType(args);
                return Activator.CreateInstance(concrete);
            }
            return type.IsValueType ? Activator.CreateInstance(type) : null;
        }
    }
}
