using solvace.executionplans.domain.Requests;

namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0122: com o envio automático ligado (Configurações → Teams, com grupo escolhido), cada sub-tarefa/etapa de PR ganha logo
/// depois a sub-tarefa <c>teams-message</c> "Pedir aprovação no Teams" — a mesma ação do botão, executada pelo servidor
/// assim que o PR abre (quando a sub-tarefa do PR termina). Uma por PR (uma por ambiente/destino).
/// <list type="bullet">
/// <item>Item avulso (tela, modelo, especialista): <see cref="Apply"/> nas sub-tarefas ao criar e acrescentar.</item>
/// <item>Item espelho do plano: a etapa <c>aprovacao-teams-*</c> entra no plano depois de cada etapa de PR
/// (<see cref="EnsurePlanSteps"/>); o item ganha a sub-tarefa pela sincronização. Etapa que a pessoa cancelou/pulou fica (conta
/// como existente) — não volta.</item>
/// </list>
/// </summary>
public static class WorkItemTeamsApprovalRule
{
    public const string StepKeyPrefix = "aprovacao-teams-";
    public const string TitlePrefix = "Pedir aprovação no Teams";
    /// <summary>Chave do modelo do pedido de aprovação (o layout fica nas Configurações → Teams).</summary>
    public const string Template = "pr-approval";

    public const string Instruction =
        "Enviada pelo PRMake (servidor) assim que o PR anterior abre: o pedido de aprovação do PR vai para o grupo do Teams " +
        "escolhido (Configurações → Teams, ou o grupo trocado nesta sub-tarefa). Não execute nem conclua esta etapa — o servidor " +
        "envia e conclui; se ela falhar, a pessoa troca o grupo ou clica em Tentar de novo.";

    private const int MaxKeyLength = 60;
    private const int MaxTitleLength = 200;

    /// <summary>Regra em vigor (lida da configuração pela aplicação).</summary>
    public sealed record Settings(bool Enabled, int? GroupId, string? GroupName)
    {
        public bool Active => Enabled && GroupId is > 0;
        public static readonly Settings Off = new(false, null, null);
    }

    public static WorkTaskInput NewTask(string? prTitle, Settings settings) => new()
    {
        Title = TitleFor(prTitle),
        Kind = WorkTaskKind.TeamsMessage,
        Executor = ExecutionExecutor.Claude,
        Description = Instruction,
        Params = ParamsFor(settings),
    };

    public static Dictionary<string, string> ParamsFor(Settings settings)
    {
        var p = new Dictionary<string, string> { ["template"] = Template };
        if (settings.GroupId is { } id) p["group"] = id.ToString();
        if (!string.IsNullOrWhiteSpace(settings.GroupName)) p["groupName"] = settings.GroupName!.Trim();
        return p;
    }

    /// <summary>
    /// Sub-tarefas com o pedido de aprovação logo depois de cada uma de PR (a lista original quando não se aplica: regra
    /// desligada, espelho do plano, PR já seguido do pedido, sem espaço até <see cref="WorkItem.MaxTasks"/>).
    /// </summary>
    public static IReadOnlyList<WorkTaskInput> Apply(IReadOnlyList<WorkTaskInput> tasks, Settings settings, int existingCount = 0)
    {
        if (!settings.Active || tasks.Count == 0) return tasks;
        if (tasks.Any(t => !string.IsNullOrWhiteSpace(t.StepKey))) return tasks;
        var result = new List<WorkTaskInput>(tasks.Count + 2);
        for (var i = 0; i < tasks.Count; i++)
        {
            result.Add(tasks[i]);
            if (!IsPr(tasks[i].Kind)) continue;
            var next = i + 1 < tasks.Count ? tasks[i + 1] : null;
            if (next is not null && IsApproval(next.Kind, next.Params)) continue;
            if (existingCount + result.Count + 1 > WorkItem.MaxTasks) break;
            result.Add(NewTask(tasks[i].Title, settings));
        }
        return result;
    }

    /// <summary>
    /// Plano de correção: depois de cada etapa de PR sem a etapa de aprovação correspondente (em qualquer status), acrescenta
    /// <c>aprovacao-teams-*</c> logo depois dela, fixa no lugar. Devolve quantas acrescentou.
    /// </summary>
    public static int EnsurePlanSteps(ExecutionPlan plan, Settings settings, DateTimeOffset now)
    {
        var added = 0;
        foreach (var pr in MissingFor(plan, settings).ToList())
        {
            var key = StepKeyFor(pr.Key);
            var ordered = plan.Steps.OrderBy(s => s.Order).ToList();
            var index = ordered.FindIndex(s => s.Key == pr.Key);
            var anchor = ordered.Skip(index + 1).FirstOrDefault();
            var definition = new ExecutionStepDefinition
            {
                Key = key,
                Title = TitleFor(pr.Title),
                Description = Instruction,
                Executor = ExecutionExecutor.Claude,
                Kind = ExecutionStepKind.Task,
                TaskKind = WorkTaskKind.TeamsMessage,
                Repository = pr.Repository,
            };
            try
            {
                plan.AddStep(definition, anchor?.Key, now, anchor is null ? TaskPosition.Last : null);
                added++;
            }
            catch (DomainException) when (anchor is not null)
            {
                // Dependências/estado não deixam a etapa logo depois do PR: vai para o fim (a vez dela segue o PR, não a ordem).
                try
                {
                    plan.AddStep(definition, null, now, TaskPosition.Last);
                    added++;
                }
                catch (DomainException) { /* o PR fica sem o pedido automático */ }
            }
            catch (DomainException)
            {
                // Dependências/estado não deixam a etapa nessa posição: o PR fica sem o pedido automático.
            }
        }
        return added;
    }

    /// <summary>
    /// Há etapa de PR sem o pedido de aprovação (plano criado antes da regra, ou com o envio automático ligado depois) — sem
    /// mexer no plano (a aplicação só grava quando precisa).
    /// </summary>
    public static bool NeedsPlanSteps(ExecutionPlan plan, Settings settings) => MissingFor(plan, settings).Any();

    /// <summary>
    /// Etapas de PR sem a etapa de aprovação correspondente (em qualquer status). PR pulado/cancelado não pede; PR já concluído
    /// (mesclado) antes da regra existir ou ser ligada também não — não manda pedido atrasado.
    /// </summary>
    private static IEnumerable<ExecutionStep> MissingFor(ExecutionPlan plan, Settings settings)
    {
        if (!settings.Active || plan.Phase != ExecutionPhase.Correction || plan.IsFinished) yield break;
        foreach (var pr in plan.Steps.OrderBy(s => s.Order).ToList())
        {
            if (!IsPr(WorkTaskKind.FromStep(pr.Kind, pr.Executor, pr.Key, pr.Title, pr.TaskKind))) continue;
            if (ExecutionStatus.IsStepFinished(pr.Status)) continue;
            if (plan.Steps.Any(s => s.Key == StepKeyFor(pr.Key))) continue;
            yield return pr;
        }
    }

    /// <summary>Chave da etapa de aprovação do PR <paramref name="prKey"/> (<c>pr-master</c> → <c>aprovacao-teams-master</c>).</summary>
    public static string StepKeyFor(string prKey)
    {
        var k = (prKey ?? string.Empty).Trim().ToLowerInvariant();
        var suffix = k.StartsWith("pr-", StringComparison.Ordinal) && k.Length > 3 ? k[3..] : k;
        var key = StepKeyPrefix + suffix;
        return key.Length <= MaxKeyLength ? key : key[..MaxKeyLength].TrimEnd('-');
    }

    public static string TitleFor(string? prTitle)
    {
        var pr = prTitle?.Trim();
        var title = string.IsNullOrEmpty(pr) ? TitlePrefix : $"{TitlePrefix} — {pr}";
        return title.Length <= MaxTitleLength ? title : title[..MaxTitleLength];
    }

    public static bool IsPr(string? kind) => string.Equals(kind?.Trim(), WorkTaskKind.PullRequest, StringComparison.OrdinalIgnoreCase);

    /// <summary>Sub-tarefa de pedido de aprovação no Teams (modelo <c>pr-approval</c>).</summary>
    public static bool IsApproval(string? kind, IReadOnlyDictionary<string, string>? parameters) =>
        WorkTaskKind.IsServerRun(kind) && parameters is not null && parameters.TryGetValue("template", out var t)
        && string.Equals(t?.Trim(), Template, StringComparison.OrdinalIgnoreCase);
}
