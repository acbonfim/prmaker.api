using System.Collections;
using System.Reflection;
using Cime.BuildingBlocks.RealTime;
using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>
/// 0117 (card 79155): o card tratado só por itens de trabalho (análise feita fora; paliativo no banco + correção pontual) tem o
/// mesmo acompanhamento do plano — sem o botão de análise, com sugestões (estimativa, publicar a situação, horas, fechamento),
/// situação a partir dos itens e o contexto do tratamento inteiro para os textos do fechamento.
/// </summary>
public class CardHandling0117Tests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-02T12:00:00Z");

    // ─────────────────────────────────────────────── regra do item de tratamento

    [Theory]
    [InlineData(WorkItemType.Fix, WorkItemStatus.Completed, false, true)]
    [InlineData(WorkItemType.Data, WorkItemStatus.Waiting, false, true)]
    [InlineData(WorkItemType.Ticket, WorkItemStatus.Pending, false, true)]
    [InlineData(WorkItemType.Closing, WorkItemStatus.Running, false, true)]
    [InlineData(WorkItemType.Fix, WorkItemStatus.Cancelled, false, false)]     // descartado
    [InlineData(WorkItemType.Fix, WorkItemStatus.Completed, true, false)]      // espelho de plano
    [InlineData(WorkItemType.Analysis, WorkItemStatus.Completed, false, false)] // investigação (79047)
    [InlineData(WorkItemType.Text, WorkItemStatus.Completed, false, false)]     // resumo do pedido
    [InlineData(WorkItemType.Validation, WorkItemStatus.Completed, false, false)]
    public void Handling_items_are_the_ones_that_make_the_solution(string type, string status, bool mirror, bool expected) =>
        Assert.Equal(expected, CardHandlingRules.IsHandlingItem(type, status, mirror ? Guid.NewGuid() : null));

    [Theory]
    [InlineData("79155", true)]
    [InlineData("E123", false)]
    [InlineData("PRMAKE", false)]
    [InlineData("E123~2", false)]
    public void Only_devops_cards_have_handling(string card, bool expected) => Assert.Equal(expected, CardHandlingRules.IsDevOpsCard(card));

    // ─────────────────────────────────────────────── situação pelos itens

    [Fact]
    public void Situation_79155_waits_to_open_the_ticket_of_the_palliative()
    {
        var s = CardSituation.BuildFromItems("79155", Items79155());
        Assert.Equal(CardSituationKind.TicketToOpen, s.Kind);
        Assert.Equal("#1357 Abrir o chamado no sistema de chamados e anexar o link", s.StepTitle);
        Assert.Contains("#1359 Corrigir no revamp-Documents", s.Done);
        Assert.Contains("Aguardando abrir chamado", s.Markdown);
    }

    [Fact]
    public void Situation_with_the_ticket_open_waits_the_ticket()
    {
        var items = Items79155();
        var ticket = items[0].Tasks.Single(t => t.Number == 1357);
        ticket.Links = [new WorkTaskLinkResponse { Kind = ExecutionLinkKind.Ticket, Url = "https://chamados/123", Title = "CH-123", Status = ExecutionLinkStatus.Open }];
        var s = CardSituation.BuildFromItems("79155", items);
        Assert.Equal(CardSituationKind.Ticket, s.Kind);
        Assert.Contains("[CH-123](https://chamados/123)", s.Markdown);
        Assert.True(CardSituationKind.PostToDevOps(s, hasComment: false));
    }

    [Fact]
    public void Situation_with_everything_done_points_to_the_closing()
    {
        var items = Items79155();
        items[0].Status = WorkItemStatus.Completed;
        foreach (var t in items[0].Tasks) t.Status = WorkTaskStatus.Completed;
        var s = CardSituation.BuildFromItems("79155", items);
        Assert.Equal(CardSituationKind.None, s.Kind);
        Assert.StartsWith("Fechamento do card", s.Next);
    }

    [Fact]
    public void Situation_ignores_items_that_are_not_handling()
    {
        var s = CardSituation.BuildFromItems("1", [Item(1, WorkItemType.Analysis, WorkItemStatus.Waiting, Sub(2, WorkTaskKind.Manual, WorkTaskStatus.Waiting, user: true))]);
        Assert.Equal(CardSituationKind.None, s.Kind);
        Assert.Empty(s.Done);
    }

    // ─────────────────────────────────────────────── contexto do tratamento (textos do fechamento)

    [Fact]
    public void Handling_text_tells_every_item_with_results()
    {
        var h = new CardHandlingResponse
        {
            CardNumber = "79155", Started = true, StartedBy = "Alex", StartedAt = T0, Origin = CardHandlingOrigin.Manual,
            Note = "Análise feita fora: parâmetro ONLYOFFICE_CHATGPT ausente.", Items = Items79155(), CardType = "Bug", CardState = "Active",
            ClosingMissing = ["root cause", "Remaining zerado"],
            Situation = CardSituation.BuildFromItems("79155", Items79155()),
        };
        var md = CardHandlingText.Build(h);
        Assert.Contains("### #1353 Paliativo no banco", md);
        Assert.Contains("### #1359 Corrigir no revamp-Documents", md);
        Assert.Contains("resultado: 214 plantas sem a linha", md);
        Assert.Contains("[#88 revamp-Documents](https://github.com/electradv/revamp-Documents/pull/88)", md);
        Assert.Contains("Análise feita fora", md);
        Assert.Contains("Falta: root cause, Remaining zerado.", md);
        Assert.Contains("**faz parte da solução**", md);
    }

    [Fact]
    public void Suggestion_without_plan_is_valid()
    {
        var s = new ExecutionSuggestion(null, "79155", ExecutionSuggestionKind.Closing, ExecutionSuggestionKind.Closing, "Fechar o card pelo PRMake?", null,
            [new() { Key = "run", Label = "Fechar agora", Primary = true }], T0);
        Assert.Null(s.PlanId);
        Assert.Null(ExecutionSuggestionResponse.From(s).PlanId);
    }

    [Fact]
    public void Handling_keeps_the_context_and_the_published_comment()
    {
        var h = new CardHandling("79155", CardHandlingOrigin.Manual, Guid.NewGuid(), "Alex", "análise feita fora", T0);
        h.AddNote("paliativo + correção", T0);
        h.SetSituationPosted(42, "texto", "Alex", T0);
        Assert.Equal("análise feita fora\n\npaliativo + correção", h.Note);
        Assert.Equal((42, "texto"), (h.SituationCommentId, h.SituationPostedText));
        Assert.Throws<DomainException>(() => new CardHandling(" ", CardHandlingOrigin.Item, null, "x", null, T0));
    }

    // ─────────────────────────────────────────────── aplicação: sugestões sem plano

    [Fact]
    public async Task Card_handled_by_items_gets_the_start_suggestions_on_first_read()
    {
        var env = new Env("79155", Items79155());
        var list = await env.App.GetSuggestionsAsync("79155", default);
        Assert.Equal(["initial-estimate", "situation-auto-post"], list.Select(s => s.Kind).OrderBy(k => k));
        Assert.All(list, s => Assert.Null(s.PlanId));
        var handling = Assert.Single(env.Handlings.Values);
        Assert.Equal((CardHandlingOrigin.Legacy, "Alex Carlos"), (handling.Origin, handling.StartedBy));
        Assert.NotNull(handling.SuggestedAt);
    }

    [Fact]
    public async Task Completed_item_suggests_hours_and_all_done_suggests_the_closing()
    {
        var items = Items79155();
        items[0].Status = WorkItemStatus.Completed;
        foreach (var t in items[0].Tasks) t.Status = WorkTaskStatus.Completed;
        var env = new Env("70001", items);
        await env.App.OnWorkItemChangedAsync("70001", 1353, "status", default);
        var keys = env.Suggestions.Select(s => s.DedupKey).ToList();
        Assert.Contains("log-hours:item-1353", keys);
        Assert.Contains(ExecutionSuggestionKind.Closing, keys);
        var closing = env.Suggestions.Single(s => s.Kind == ExecutionSuggestionKind.Closing);
        Assert.Contains("#1353, #1359", closing.Text);
        Assert.Contains("root cause", closing.Text);
        Assert.Equal(["run", "create", "skip"], closing.Actions.Select(a => a.Key));
    }

    [Fact]
    public async Task No_closing_while_items_are_open_or_with_a_closing_item()
    {
        var open = new Env("70002", Items79155());
        await open.App.OnWorkItemChangedAsync("70002", 1359, "status", default);
        Assert.DoesNotContain(open.Suggestions, s => s.Kind == ExecutionSuggestionKind.Closing);

        var items = Items79155();
        items[0].Status = WorkItemStatus.Completed;
        items.Add(Item(1400, WorkItemType.Closing, WorkItemStatus.Pending, Sub(1401, WorkTaskKind.DevOpsAction, WorkTaskStatus.Pending)));
        var withClosing = new Env("70003", items);
        await withClosing.App.OnWorkItemChangedAsync("70003", 1353, "status", default);
        Assert.DoesNotContain(withClosing.Suggestions, s => s.Kind == ExecutionSuggestionKind.Closing);
    }

    [Fact]
    public async Task Card_with_plan_keeps_the_plan()
    {
        var env = new Env("70004", Items79155()) { PlanId = Guid.NewGuid() };
        await env.App.OnWorkItemChangedAsync("70004", 1359, "status", default);
        Assert.Empty(env.Handlings);
        Assert.Empty(env.Suggestions);
        await Assert.ThrowsAsync<DomainException>(() => env.App.StartHandlingAsync("70004", "x", Actor, default));
    }

    [Fact]
    public async Task Start_by_hand_registers_and_the_closing_suggestion_runs_the_tool()
    {
        var items = Items79155();
        items[0].Status = WorkItemStatus.Completed;
        var env = new Env("70005", items);
        var h = await env.App.StartHandlingAsync("70005", "análise feita fora", Actor, default);
        Assert.True(h.Started);
        Assert.Equal(CardHandlingOrigin.Manual, env.Handlings["70005"].Origin);
        Assert.Contains("## Itens de trabalho (2)", h.Markdown);

        await env.App.OnWorkItemChangedAsync("70005", 1353, "status", default);
        var closing = env.Suggestions.Single(s => s.Kind == ExecutionSuggestionKind.Closing);
        var acted = await env.App.ActOnSuggestionAsync(closing.Id, "run", Actor, default);
        Assert.Equal(ExecutionSuggestionStatus.Done, acted.Status);
        Assert.Equal([("70005", true)], env.ClosingCalls);
    }

    [Fact]
    public async Task Situation_and_auto_post_without_plan_come_from_the_items()
    {
        var env = new Env("70006", Items79155());
        var s = await env.App.GetSituationAsync("70006", false, default);
        Assert.Equal(CardSituationKind.TicketToOpen, s.Kind);
        Assert.Equal("global", s.AutoPostSource);

        await env.App.SetCardSituationAutoPostAsync("70006", true, Actor, default);
        Assert.True(env.Handlings["70006"].SituationAutoPost);
        Assert.Equal(42, env.Handlings["70006"].SituationCommentId);   // publicou sozinho (chamado por abrir é marco)
        var again = await env.App.GetSituationAsync("70006", false, default);
        Assert.Equal(("card", false), (again.AutoPostSource, again.PublishPending));
    }

    // ─────────────────────────────────────────────── apoio

    private static readonly ExecutionActor Actor = new(Guid.NewGuid(), "Alex Carlos", false);

    private static List<WorkItemResponse> Items79155() =>
    [
        Item(1353, WorkItemType.Data, WorkItemStatus.Waiting,
            Sub(1354, WorkTaskKind.SqlQuery, WorkTaskStatus.Completed, result: "214 plantas sem a linha ONLYOFFICE_CHATGPT."),
            Sub(1355, WorkTaskKind.SqlScript, WorkTaskStatus.Completed),
            Sub(1356, WorkTaskKind.Ticket, WorkTaskStatus.Completed),
            Sub(1357, WorkTaskKind.Ticket, WorkTaskStatus.Waiting, user: true, title: "Abrir o chamado no sistema de chamados e anexar o link"),
            Sub(1358, WorkTaskKind.SqlQuery, WorkTaskStatus.Pending)).Titled("Paliativo no banco: inserir ONLYOFFICE_CHATGPT"),
        Item(1359, WorkItemType.Fix, WorkItemStatus.Completed,
            Sub(1360, WorkTaskKind.Branch, WorkTaskStatus.Completed),
            Sub(1362, WorkTaskKind.PullRequest, WorkTaskStatus.Completed)).Titled("Corrigir no revamp-Documents"),
    ];

    private static WorkItemResponse Item(long number, string type, string status, params WorkTaskResponse[] tasks)
    {
        var item = new WorkItemResponse
        {
            Id = Guid.NewGuid(), Number = number, CardNumber = "79155", Type = type, Status = status, Title = $"Item {number}",
            Origin = WorkItemOrigin.Specialist, CreatedBy = Guid.NewGuid(), CreatedByName = "Alex Carlos", CreatedAt = T0, UpdatedAt = T0,
            Tasks = tasks.Select((t, i) => { t.Order = i + 1; return t; }).ToList(),
            Progress = new WorkItemProgress { Done = tasks.Count(t => t.Status == WorkTaskStatus.Completed), Total = tasks.Length },
        };
        if (number == 1359)
            item.Links = [new WorkItemLink { Kind = WorkItemLinkKind.PullRequest, Title = "#88 revamp-Documents", Url = "https://github.com/electradv/revamp-Documents/pull/88" }];
        return item;
    }

    private static WorkTaskResponse Sub(long number, string kind, string status, bool user = false, string? title = null, string? result = null) => new()
    {
        Id = Guid.NewGuid(), Number = number, Kind = kind, Status = status, Title = title ?? $"Sub-tarefa {number}", Result = result,
        Executor = user ? ExecutionExecutor.User : ExecutionExecutor.Claude, WaitingOn = status == WorkTaskStatus.Waiting && user ? "user" : null,
    };

    /// <summary>Aplicação com repositório, DevOps, itens e fechamento em memória.</summary>
    private sealed class Env
    {
        public readonly Dictionary<string, CardHandling> Handlings = [];
        public readonly List<ExecutionSuggestion> Suggestions = [];
        public readonly List<(string Card, bool Execute)> ClosingCalls = [];
        public Guid? PlanId;
        public readonly ExecutionPlanApplication App;

        public Env(string card, List<WorkItemResponse> items)
        {
            foreach (var i in items) i.CardNumber = card;
            var repo = Stub<IExecutionPlanRepository>((m, a) => m.Name switch
            {
                nameof(IExecutionPlanRepository.GetCurrentPlanIdAsync) or nameof(IExecutionPlanRepository.GetSituationPlanIdAsync) => System.Threading.Tasks.Task.FromResult(PlanId),
                nameof(IExecutionPlanRepository.FindCardHandlingAsync) => System.Threading.Tasks.Task.FromResult(Handlings.GetValueOrDefault((string)a![0]!)),
                nameof(IExecutionPlanRepository.AddCardHandling) => Do(() => Handlings[((CardHandling)a![0]!).CardNumber] = (CardHandling)a[0]!),
                nameof(IExecutionPlanRepository.SuggestionExistsAsync) => System.Threading.Tasks.Task.FromResult(Suggestions.Any(s => s.CardNumber == (string)a![0]! && s.DedupKey == (string)a[1]!)),
                nameof(IExecutionPlanRepository.AddSuggestion) => Do(() => Suggestions.Add((ExecutionSuggestion)a![0]!)),
                nameof(IExecutionPlanRepository.GetSuggestionsAsync) => System.Threading.Tasks.Task.FromResult(Suggestions.Where(s => s.CardNumber == (string)a![0]!).ToList()),
                nameof(IExecutionPlanRepository.FindSuggestionAsync) => System.Threading.Tasks.Task.FromResult(Suggestions.FirstOrDefault(s => s.Id == (Guid)a![0]!)),
                _ => Default(m.ReturnType),
            });
            var devOps = Stub<IExecutionCardDevOps>((m, _) => m.Name switch
            {
                nameof(IExecutionCardDevOps.GetAssistantSettingsAsync) => System.Threading.Tasks.Task.FromResult(ExecutionAssistantSettings.Default),
                nameof(IExecutionCardDevOps.GetQaSettingsAsync) => System.Threading.Tasks.Task.FromResult(ExecutionQaSettings.Default),
                nameof(IExecutionCardDevOps.GetEffortAsync) => System.Threading.Tasks.Task.FromResult<CardEffort?>(new CardEffort(null, 0m, 0m)),
                nameof(IExecutionCardDevOps.GetClosingPendenciesAsync) => System.Threading.Tasks.Task.FromResult<CardClosingPendencies?>(
                    new CardClosingPendencies("Bug", "Active", ["root cause", "Bug Type"])),
                nameof(IExecutionCardDevOps.UpsertCommentAsync) => System.Threading.Tasks.Task.FromResult(42),
                nameof(IExecutionCardDevOps.GetStateAsync) => System.Threading.Tasks.Task.FromResult<(string?, string?)>(("Active", "Doing")),
                _ => Default(m.ReturnType),
            });
            var workItems = Stub<IWorkItemApplication>((m, _) => m.Name == nameof(IWorkItemApplication.ListAsync)
                ? System.Threading.Tasks.Task.FromResult<IReadOnlyList<WorkItemResponse>>(items)
                : Default(m.ReturnType));
            var closing = Stub<ICardHandlingClosing>((_, a) =>
            {
                ClosingCalls.Add(((string)a![0]!, (bool)a[1]!));
                return System.Threading.Tasks.Task.FromResult((true, "Montei o fechamento no item #1500.", (long?)1500));
            });
            App = new ExecutionPlanApplication(repo, Stub<IRealTimeNotifier>((m, _) => Default(m.ReturnType)),
                Stub<IExecutionPullRequestSource>((m, _) => Default(m.ReturnType)), Stub<IExecutionTimelineWriter>((m, _) => Default(m.ReturnType)),
                devOps: devOps, workItems: workItems, closing: closing);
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
        if (type == typeof(Task)) return System.Threading.Tasks.Task.CompletedTask;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var inner = type.GetGenericArguments()[0];
            return typeof(Task).GetMethod(nameof(System.Threading.Tasks.Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, [Default(inner)]);
        }
        if (type == typeof(string)) return null;
        if (!type.IsInterface && !type.IsAbstract && typeof(IEnumerable).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
            return Activator.CreateInstance(type);
        if (type.IsInterface && type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
            return Activator.CreateInstance(typeof(List<>).MakeGenericType(type.GetGenericArguments()));
        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }
}

internal static class CardHandling0117TestExtensions
{
    public static WorkItemResponse Titled(this WorkItemResponse item, string title)
    {
        item.Title = title;
        return item;
    }
}
