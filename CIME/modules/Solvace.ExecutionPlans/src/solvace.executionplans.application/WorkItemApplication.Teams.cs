using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.RealTime;
using solvace.executionplans.domain.Requests;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.application;

/// <summary>
/// 0122: sub-tarefas executadas pelo servidor (mensagem no Teams). Rodam quando chega a vez delas — depois de concluir/pular
/// a anterior (<see cref="TaskActionAsync"/>), no Executar/agendamento/recorrência (<see cref="ExecuteCoreAsync"/>) e na
/// sincronização com o plano (espelho) — sem executor. Envio duplicado é evitado por instância (trava por sub-tarefa) e pelo
/// <c>output.teams.sentAt</c> já gravado.
/// </summary>
public partial class WorkItemApplication
{
    /// <summary>Dentro de um envio do servidor: as ações que ele dispara não começam outro (evita recursão).</summary>
    private static readonly AsyncLocal<bool> ServerRunActive = new();
    private static readonly ConcurrentDictionary<long, byte> ServerRunning = new();

    private ITeamsTaskSender? TeamsSender => (ITeamsTaskSender?)_services.GetService(typeof(ITeamsTaskSender));

    /// <summary>Regra do pedido de aprovação automático (desligada sem o host ou se a leitura falhar).</summary>
    private async Task<WorkItemTeamsApprovalRule.Settings> TeamsApprovalRuleAsync(CancellationToken ct)
    {
        if (TeamsSender is not { } sender) return WorkItemTeamsApprovalRule.Settings.Off;
        try { return await sender.GetApprovalRuleAsync(ct); }
        catch (Exception e) when (e is not OperationCanceledException) { return WorkItemTeamsApprovalRule.Settings.Off; }
    }

    public async Task<bool> RunServerTasksAsync(long number, ExecutionActor actor, CancellationToken ct)
    {
        if (ServerRunActive.Value || TeamsSender is null) return false;
        ServerRunActive.Value = true;
        var ran = false;
        try
        {
            for (var guard = 0; guard < WorkItem.MaxTasks; guard++)
            {
                _items.DetachWorkItems();
                var item = await _items.GetByNumberAsync(number, ct);
                if (item?.DueServerTask is not { } task) break;
                var moved = await RunTeamsTaskAsync(item, task, actor, ct);
                ran = true; // tentou (enviou, pulou ou marcou a falha): quem chamou relê o item
                if (!moved) break;
            }
            ran |= await SendLateApprovalsAsync(number, actor, ct);
        }
        finally
        {
            ServerRunActive.Value = false;
            _items.DetachWorkItems();
        }
        return ran;
    }

    /// <summary>Best-effort depois de uma ação: nunca quebra a operação que a originou.</summary>
    private async Task<bool> TryRunServerTasksAsync(long number, ExecutionActor actor, CancellationToken ct)
    {
        if (ServerRunActive.Value || TeamsSender is null) return false;
        try { return await RunServerTasksAsync(number, actor, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _items.DetachWorkItems();
            Log?.LogWarning(e, "0122: sub-tarefa do servidor do item #{Number} não rodou", number);
            return false;
        }
    }

    /// <summary>Envia a mensagem e conclui (ou marca a falha). Devolve se a sub-tarefa saiu da vez (para seguir para a próxima).</summary>
    private async Task<bool> RunTeamsTaskAsync(WorkItem item, WorkItemTask task, ExecutionActor actor, CancellationToken ct)
    {
        if (!ServerRunning.TryAdd(task.Number, 0)) return false;
        try
        {
            var sender = TeamsSender!;
            // Já enviada (outra chamada concluiu, mas o status ainda não chegou): só conclui.
            if (SentAt(task) is not null)
            {
                await TaskActionAsync(task.Number, WorkTaskAction.Complete, new WorkTaskActionRequest { Result = task.Result ?? "Mensagem enviada." }, actor, ct);
                return true;
            }
            var approval = WorkItem.IsTeamsApproval(task);
            var prs = approval ? await PullRequestsForAsync(item, task, ct) : [];
            // PR ainda não registrado (a sub-tarefa do PR espera outra coisa): o pedido espera o PR abrir.
            if (approval && prs.Count == 0 && item.PullRequestTaskFor(task) is { } prTask && !WorkItem.IsSettled(prTask))
                return false;
            if (task.Status == WorkTaskStatus.Pending)
            {
                try { await TaskActionAsync(task.Number, WorkTaskAction.Start, new WorkTaskActionRequest(), actor, ct); }
                catch (DomainException) { /* a etapa já estava em andamento (advance do plano) */ }
                _items.DetachWorkItems();
            }
            if (approval && prs.Count == 0)
            {
                await TaskActionAsync(task.Number, WorkTaskAction.Skip, new WorkTaskActionRequest
                {
                    Result = "Nenhum PR aberto na sub-tarefa do PR anterior — não há aprovação para pedir.",
                }, actor, ct);
                return true;
            }

            TeamsTaskSendResult result;
            try
            {
                result = await sender.SendAsync(new TeamsTaskSendRequest(item.CardNumber, item.Number, item.Title, task.Number, task.Title,
                    task.Params, approval, prs, actor.UserId, ActorDisplayName(actor, item)), ct);
            }
            catch (DomainException e)
            {
                await TaskActionAsync(task.Number, WorkTaskAction.Fail, new WorkTaskActionRequest
                {
                    Result = $"Não deu para enviar a mensagem no Teams: {e.Message} Troque o grupo nesta sub-tarefa ou clique em Tentar de novo.",
                }, actor, ct);
                return false;
            }

            var output = JsonSerializer.SerializeToElement(new
            {
                teams = new
                {
                    groupId = result.GroupId,
                    groupName = result.GroupName,
                    sentAt = DateTimeOffset.UtcNow,
                    prs = result.Prs.Select(p => new { repository = p.Repository, number = p.Number, url = p.Url }),
                },
            });
            await TaskActionAsync(task.Number, WorkTaskAction.Complete, new WorkTaskActionRequest { Result = result.Summary, Output = output }, actor, ct);
            return true;
        }
        finally
        {
            ServerRunning.TryRemove(task.Number, out _);
        }
    }

    /// <summary>
    /// PR aberto depois de o pedido de aprovação já ter saído (a etapa de PR abre um PR por destino, um de cada vez): cada PR novo
    /// da mesma sub-tarefa de PR ganha o pedido dele na hora, e a sub-tarefa de aprovação (já concluída) guarda o envio. Pedido
    /// que a pessoa pulou/cancelou não volta. Devolve se enviou (ou tentou).
    /// </summary>
    private async Task<bool> SendLateApprovalsAsync(long number, ExecutionActor actor, CancellationToken ct)
    {
        _items.DetachWorkItems();
        var item = await _items.GetByNumberAsync(number, ct);
        if (item is null || WorkItemStatus.IsClosed(item.Status) && item.Status != WorkItemStatus.Completed) return false;
        var tried = false;
        foreach (var task in item.Tasks.Where(t => t.Status == WorkTaskStatus.Completed && WorkItem.IsTeamsApproval(t)).ToList())
        {
            if (SentAt(task) is null) continue;
            var done = SentPrs(task);
            var missing = (await PullRequestsForAsync(item, task, ct)).Where(p => !done.Any(d => SamePr(d, p))).ToList();
            if (missing.Count == 0 || !ServerRunning.TryAdd(task.Number, 0)) continue;
            try
            {
                tried = true;
                string line;
                var sent = new List<TeamsTaskPr>();
                try
                {
                    var result = await TeamsSender!.SendAsync(new TeamsTaskSendRequest(item.CardNumber, item.Number, item.Title, task.Number,
                        task.Title, task.Params, true, missing, actor.UserId, ActorDisplayName(actor, item)), ct);
                    sent.AddRange(result.Prs);
                    line = result.Summary;
                }
                catch (DomainException e)
                {
                    // Não tenta de novo a cada mudança do item: o PR fica marcado e a pessoa usa o botão do PR.
                    sent.AddRange(missing);
                    line = $"Não deu para pedir a aprovação do PR {string.Join(", ", missing.Select(p => $"#{p.Number}"))} no Teams: {e.Message} " +
                           "Use \"Pedir aprovação no Teams\" no PR.";
                }
                var all = done.Concat(sent).DistinctBy(p => (p.Repository, p.Number, p.Url)).ToList();
                var output = JsonSerializer.Serialize(new
                {
                    teams = new
                    {
                        groupId = TeamsInt(task, "groupId"),
                        groupName = TeamsText(task, "groupName"),
                        sentAt = SentAt(task),
                        prs = all.Select(p => new { repository = p.Repository, number = p.Number, url = p.Url }),
                    },
                });
                var text = string.IsNullOrWhiteSpace(task.Result) ? line : $"{task.Result.Trim()}\n\n{line}";
                await MutateAsync(() => _items.GetByNumberAsync(number, ct), number,
                    i => i.AnnotateTask(task.Number, text, output, null, DateTimeOffset.UtcNow), ct);
                _items.DetachWorkItems();
            }
            finally
            {
                ServerRunning.TryRemove(task.Number, out _);
            }
        }
        return tried;
    }

    private static bool SameRepository(string a, string b) =>
        string.Equals(a.Trim().Split('/').Last(), b.Trim().Split('/').Last(), StringComparison.OrdinalIgnoreCase);

    private static bool SamePr(TeamsTaskPr a, TeamsTaskPr b) =>
        !string.IsNullOrWhiteSpace(a.Url) && string.Equals(a.Url, b.Url, StringComparison.OrdinalIgnoreCase)
        || a.Number is not null && a.Number == b.Number
           && string.Equals(a.Repository ?? string.Empty, b.Repository ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    /// <summary>PRs que o pedido de aprovação já cobriu (<c>output.teams.prs</c>).</summary>
    private static List<TeamsTaskPr> SentPrs(WorkItemTask task)
    {
        var list = new List<TeamsTaskPr>();
        try
        {
            var o = task.OutputElement;
            if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("teams", out var t) || t.ValueKind != JsonValueKind.Object
                || !t.TryGetProperty("prs", out var prs) || prs.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var p in prs.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Object) continue;
                string? S(string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                int? number = p.TryGetProperty("number", out var nv) && nv.ValueKind == JsonValueKind.Number && nv.TryGetInt32(out var x) ? x : null;
                list.Add(new TeamsTaskPr(S("repository"), number, S("url")));
            }
        }
        catch (Exception e) when (e is InvalidOperationException or JsonException) { }
        return list;
    }

    private static string? TeamsText(WorkItemTask task, string name)
    {
        try
        {
            var o = task.OutputElement;
            return o.ValueKind == JsonValueKind.Object && o.TryGetProperty("teams", out var t) && t.ValueKind == JsonValueKind.Object
                   && t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (Exception e) when (e is InvalidOperationException or JsonException) { return null; }
    }

    private static int? TeamsInt(WorkItemTask task, string name)
    {
        try
        {
            var o = task.OutputElement;
            return o.ValueKind == JsonValueKind.Object && o.TryGetProperty("teams", out var t) && t.ValueKind == JsonValueKind.Object
                   && t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;
        }
        catch (Exception e) when (e is InvalidOperationException or JsonException) { return null; }
    }

    /// <summary>Nome de quem pede o envio (sem o "(agendado)" do agendamento; executor/plano → quem criou o item).</summary>
    private static string ActorDisplayName(ExecutionActor actor, WorkItem item)
    {
        var name = (actor.Name ?? string.Empty).Replace(" (agendado)", string.Empty).Trim();
        return name.Length == 0 || name is "Plano" or "Executor" or "PRMake" ? item.CreatedByName ?? "PRMake" : name;
    }

    private static DateTimeOffset? SentAt(WorkItemTask task)
    {
        try
        {
            var o = task.OutputElement;
            return o.ValueKind == JsonValueKind.Object && o.TryGetProperty("teams", out var t) && t.ValueKind == JsonValueKind.Object
                   && t.TryGetProperty("sentAt", out var s) && s.TryGetDateTimeOffset(out var at) ? at : null;
        }
        catch (Exception e) when (e is InvalidOperationException or JsonException) { return null; }
    }

    /// <summary>PRs abertos pela sub-tarefa do PR anterior: entregas gravadas e, na falta, as saídas dela (pr/number/repository).</summary>
    private async Task<IReadOnlyList<TeamsTaskPr>> PullRequestsForAsync(WorkItem item, WorkItemTask task, CancellationToken ct)
    {
        if (item.PullRequestTaskFor(task) is not { } prTask) return [];
        var list = new List<TeamsTaskPr>();
        if (_services.GetService(typeof(IWorkItemDeliverableApplication)) is IWorkItemDeliverableApplication deliverables)
        {
            try
            {
                var prs = (await deliverables.ListAsync(item, ct)).Where(d => d.Kind == WorkDeliverableKind.PullRequest && !d.Reverted).ToList();
                foreach (var d in prs.Where(d => d.TaskNumber == prTask.Number))
                    list.Add(new TeamsTaskPr(d.Repository, d.Number, d.Url));
                // Card 80291: PR aberto enquanto outra sub-tarefa (não de PR) estava em andamento ficou registrado nela — conta como
                // do PR do mesmo repositório.
                if (list.Count == 0)
                {
                    var repository = prTask.Params.GetValueOrDefault("repository");
                    foreach (var d in prs.Where(d => item.Tasks.FirstOrDefault(t => t.Number == d.TaskNumber) is { } owner
                                                     && !WorkItemTeamsApprovalRule.IsPr(owner.Kind)
                                                     && (string.IsNullOrWhiteSpace(repository) || string.IsNullOrWhiteSpace(d.Repository)
                                                         || SameRepository(repository, d.Repository))))
                        list.Add(new TeamsTaskPr(d.Repository, d.Number, d.Url));
                }
            }
            catch (Exception e) when (e is not OperationCanceledException) { /* segue com as saídas */ }
        }
        if (list.Count == 0)
        {
            var o = prTask.OutputElement;
            if (o.ValueKind == JsonValueKind.Object)
            {
                var url = Str(o, "pr") ?? Str(o, "url");
                int? number = o.TryGetProperty("number", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var v) ? v
                    : int.TryParse(Str(o, "number"), out var parsed) ? parsed : null;
                if (url is not null || number is not null)
                    list.Add(new TeamsTaskPr(Str(o, "repository"), number, url));
            }
        }
        return list.DistinctBy(p => (p.Repository, p.Number, p.Url)).ToList();

        static string? Str(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
    }

    public async Task<WorkItemResponse> UpdateTeamsTaskAsync(long taskNumber, WorkTaskTeamsRequest req, ExecutionActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var owner = await _items.GetByTaskNumberAsync(taskNumber, ct)
                    ?? throw new ExecutionPlanNotFoundException($"Sub-tarefa #{taskNumber} não encontrada.");
        var changes = new Dictionary<string, string?>();
        if (req.Group is not null)
        {
            changes["group"] = req.Group;
            changes["groupName"] = req.GroupName ?? string.Empty;
        }
        if (req.Template is not null) changes["template"] = req.Template;
        if (req.Title is not null) changes["title"] = req.Title;
        if (req.Message is not null) changes["message"] = req.Message;
        if (changes.Count == 0) throw new DomainException("Nada a mudar na mensagem.");

        var item = await MutateAsync(() => _items.GetByTaskNumberAsync(taskNumber, ct), owner.Number,
            i => i.SetTeamsParams(taskNumber, changes, actor.Name, DateTimeOffset.UtcNow), ct);
        await NotifyAsync(item, ExecutionPlanRealTimeEvents.WorkItemActions.Updated, taskNumber, ct);
        // Falhou antes: com o grupo/texto novo, tenta de novo (o retry dispara o envio se for a vez dela).
        if (item.Tasks.First(t => t.Number == taskNumber).Status == WorkTaskStatus.Failed)
            return await TaskActionAsync(taskNumber, WorkTaskAction.Retry, new WorkTaskActionRequest(), actor, ct);
        return (await ToResponsesAsync([item], ct))[0];
    }

    public async Task<IReadOnlyList<TeamsGroupUsage>> TeamsGroupUsageAsync(int groupId, CancellationToken ct)
    {
        var id = groupId.ToString();
        var list = new List<TeamsGroupUsage>();
        foreach (var item in await _items.ListOpenWithTaskKindAsync(WorkTaskKind.TeamsMessage, ct))
        {
            foreach (var t in item.Tasks.Where(t => WorkTaskKind.IsServerRun(t.Kind)).OrderBy(t => t.Order))
            {
                if (!t.Params.TryGetValue("group", out var g) || g?.Trim() != id) continue;
                // Recorrente ativo: a mensagem volta a cada execução, mesmo com a sub-tarefa concluída na última.
                var recurring = item.IsRecurring && item.RecurrenceEndedAt is null && !WorkItemStatus.IsClosed(item.Status);
                if (!recurring && WorkItem.IsSettled(t)) continue;
                list.Add(new TeamsGroupUsage(item.CardNumber, item.Number, t.Number, t.Title, t.Status,
                    t.ScheduledAt ?? item.ScheduledAt, recurring));
            }
        }
        return list;
    }
}
