using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using solvace.executionplans.domain.Requests;

namespace solvace.executionplans.domain.Entities;

/// <summary>
/// 0085: item de trabalho do card — uma entrega (PR para release-version, ajuste pós-QA...) com sub-tarefas ordenadas.
/// O <see cref="Number"/> vem da sequência global <c>execution.work_item_number_seq</c> (compartilhada com as
/// sub-tarefas): o número identifica item ou sub-tarefa sem ambiguidade. Só edita pendente (item e sub-tarefas).
/// </summary>
public partial class WorkItem
{
    public const int MaxTitleLength = 300;
    public const int MaxDescriptionLength = 50_000;
    public const int MaxTasks = 50;
    public const int MaxReasonLength = 1_000;
    public const int MaxTemplateKeyLength = 80;
    public const int MaxLinks = 50;
    public const int MaxLinkUrlLength = 1_000;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Guid Id { get; private set; }
    /// <summary>Número da sequência global (gerado pelo banco no insert).</summary>
    public long Number { get; private set; }
    public string CardNumber { get; private set; } = string.Empty;
    public string Type { get; private set; } = WorkItemType.Task;
    public string Title { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public string Status { get; private set; } = WorkItemStatus.Pending;
    public string Origin { get; private set; } = WorkItemOrigin.User;
    public string? TemplateKey { get; private set; }
    public Guid? PlanId { get; private set; }
    /// <summary>sha256 (hex) do tipo + tipos das sub-tarefas + parâmetros-chave — evita item repetido no card.</summary>
    public string Fingerprint { get; private set; } = string.Empty;
    public Guid? CreatedBy { get; private set; }
    public string CreatedByName { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public string? CancelReason { get; private set; }
    /// <summary>Pedido de execução ativo do item (work-item/work-item-undo) — null fora da fila.</summary>
    public Guid? ActiveRequestId { get; private set; }
    /// <summary>JSON (jsonb) de <see cref="WorkItemLink"/>.</summary>
    public string LinksJson { get; private set; } = "[]";
    /// <summary>
    /// 0100: a sub-tarefa <c>aws-deploy-map</c> já foi posta (sozinha ou pela pessoa) — se a pessoa tirar, não volta.
    /// </summary>
    public bool AwsDeployMapApplied { get; private set; }
    /// <summary>xmin.</summary>
    public uint Version { get; private set; }

    public List<WorkItemTask> Tasks { get; private set; } = [];
    /// <summary>Histórico — no rastreamento só os registros novos (a leitura é por consulta própria).</summary>
    public List<WorkItemLog> Logs { get; private set; } = [];

    protected WorkItem() { }

    public WorkItem(string cardNumber, string? type, string? title, string? description, string origin, string? templateKey,
        Guid? planId, IReadOnlyList<WorkTaskInput> tasks, Guid? createdBy, string createdByName, DateTimeOffset now)
    {
        var card = (cardNumber ?? string.Empty).Trim();
        if (card.Length == 0 || card.Length > 100)
            throw new DomainException("Informe o número do card.");
        var o = (origin ?? string.Empty).Trim().ToLowerInvariant();
        if (!WorkItemOrigin.All.Contains(o))
            throw new DomainException($"Origem de item inválida: '{origin}'.");

        Id = Guid.NewGuid();
        CardNumber = card;
        Type = WorkItemType.Normalize(type);
        Origin = o;
        TemplateKey = Clean(templateKey, MaxTemplateKeyLength);
        PlanId = planId;
        CreatedBy = createdBy;
        CreatedByName = Clean(createdByName, 200) ?? "Usuário";
        CreatedAt = now;
        UpdatedAt = now;
        SetTitle(title);
        SetDescription(description);
        ReplaceTasks(tasks, now);
        AddLog(null, CreatedByName, WorkItemLogKind.Created, $"Item criado ({OriginLabel(o)}) com {Tasks.Count} sub-tarefa(s).", now);
        StampSchedules(CreatedByName, createdBy, Tasks, now);
    }

    public IReadOnlyList<WorkItemLink> Links
    {
        get
        {
            if (string.IsNullOrWhiteSpace(LinksJson)) return [];
            try { return JsonSerializer.Deserialize<List<WorkItemLink>>(LinksJson, JsonOptions) ?? []; }
            catch (JsonException) { return []; }
        }
    }

    /// <summary>Pode editar: item pendente com todas as sub-tarefas pendentes.</summary>
    public bool Editable => Status == WorkItemStatus.Pending && Tasks.All(t => t.Status == WorkTaskStatus.Pending)
                            // 0114: recorrente parado entre execuções — a próxima já roda com o item editado.
                            || Status == WorkItemStatus.Recurring && !RunOpen && ActiveRequestId is null;

    public IEnumerable<WorkItemTask> OrderedTasks => Tasks.OrderBy(t => t.Order);

    // ---------------------------------------------------------------- edição

    /// <summary>
    /// Título e descrição mudam em qualquer item que não foi desfeito (o guardião do caso ajusta critério de aceite de um
    /// item já começado); a lista de sub-tarefas inteira só no item ainda pendente.
    /// </summary>
    public void Update(string? title, string? description, IReadOnlyList<WorkTaskInput>? tasks, string actor, DateTimeOffset now)
    {
        if (tasks is not null)
            EnsureEditable();
        else if (Status is WorkItemStatus.Reverting or WorkItemStatus.Reverted)
            throw new DomainException($"O item #{Number} foi desfeito — não dá para editar. Crie um novo a partir dele.");
        SetTitle(title);
        SetDescription(description);
        if (tasks is not null)
        {
            ReplaceTasks(tasks, now);
            StampSchedules(actor, null, Tasks, now);
        }
        UpdatedAt = now;
        AddLog(null, actor, WorkItemLogKind.Updated, "Item editado.", now);
    }

    public void EnsureEditable()
    {
        if (!Editable)
            throw new WorkItemNotEditableException(Number);
    }

    /// <summary>Copia como item novo (pendente), para "Criar novo a partir deste".</summary>
    public WorkItem Duplicate(Guid? createdBy, string createdByName, DateTimeOffset now)
    {
        var tasks = OrderedTasks.Select(t => new WorkTaskInput
        {
            Title = t.Title,
            Description = t.Description,
            Kind = t.Kind,
            Executor = t.Executor,
            Params = new Dictionary<string, string>(t.Params),
        }).ToList();
        var copy = new WorkItem(CardNumber, WorkItemType.MapLegacy(Type), Title, Description, WorkItemOrigin.User, TemplateKey, null, tasks,
            createdBy, createdByName, now);
        copy.AddLog(null, createdByName, WorkItemLogKind.Info, $"Criado a partir do item #{Number}.", now);
        return copy;
    }

    private void SetTitle(string? title)
    {
        var t = (title ?? string.Empty).Trim();
        if (t.Length == 0)
            throw new DomainException("O título do item é obrigatório.");
        Title = t.Length <= MaxTitleLength ? t : t[..MaxTitleLength];
    }

    private void SetDescription(string? description)
    {
        var d = description?.Trim();
        if (d is { Length: > MaxDescriptionLength })
            throw new DomainException($"A descrição do item pode ter no máximo {MaxDescriptionLength} caracteres.");
        Description = string.IsNullOrEmpty(d) ? null : d;
    }

    private void ReplaceTasks(IReadOnlyList<WorkTaskInput> inputs, DateTimeOffset now)
    {
        if (inputs.Count > MaxTasks)
            throw new DomainException($"Um item pode ter no máximo {MaxTasks} sub-tarefas.");
        var kept = new List<WorkItemTask>();
        var order = 1;
        foreach (var input in inputs)
        {
            var existing = input.Number is { } n && n > 0 ? Tasks.FirstOrDefault(t => t.Number == n) : null;
            if (existing is not null && !kept.Contains(existing))
            {
                existing.Reshape(order, input);
                kept.Add(existing);
            }
            else
            {
                kept.Add(new WorkItemTask(Id, order, input, now));
            }
            order++;
        }
        Tasks.RemoveAll(t => !kept.Contains(t));
        foreach (var t in kept.Where(t => !Tasks.Contains(t)))
            Tasks.Add(t);
        Fingerprint = ComputeFingerprint(Type, OrderedTasks.Select(t => (t.Kind, (IReadOnlyDictionary<string, string>)t.Params)));
        NoteAwsDeployMap();
    }

    /// <summary>0100: o item tem (ou teve) a sub-tarefa <c>aws-deploy-map</c> — se ela sair depois, a regra não põe de novo.</summary>
    private void NoteAwsDeployMap()
    {
        if (Tasks.Any(t => t.Kind == WorkTaskKind.AwsDeployMap))
            AwsDeployMapApplied = true;
    }

    // ---------------------------------------------------------------- plano → item

    /// <summary>Kind do plano de análise de User Story (a fila escolhe a skill analisar-us; o item da correção nasce implementation).</summary>
    public const string UserStoryPlanKind = "analisar-us";

    /// <summary>
    /// Item que espelha as etapas do plano (gerado do plano): origem análise/correção ligada ao plano — inclusive ainda
    /// sem sub-tarefas (a análise nasce antes das etapas) — ou todas as sub-tarefas com etapa.
    /// </summary>
    public bool MirrorsPlan =>
        PlanId is not null && Origin is WorkItemOrigin.Correction or WorkItemOrigin.Analysis
                           && (Tasks.Count == 0 || Tasks.Any(t => t.StepKey is not null))
        || Tasks.Count > 0 && Tasks.All(t => t.StepKey is not null);

    /// <summary>
    /// Título do item gerado do plano: a análise vira "Análise inicial do bug #card" / "Análise inicial da US #card"
    /// (pelo Kind do plano); a correção fica com o título do plano.
    /// </summary>
    public static string PlanItemTitle(string phase, string? planKind, string cardNumber, string planTitle) =>
        phase == ExecutionPhase.Analysis
            ? IsUserStoryPlan(planKind) ? $"Análise inicial da US #{cardNumber}" : $"Análise inicial do bug #{cardNumber}"
            : planTitle;

    public static bool IsUserStoryPlan(string? planKind) =>
        string.Equals(planKind?.Trim(), UserStoryPlanKind, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Acrescenta sub-tarefas para etapas novas do plano (por <c>StepKey</c>) enquanto o item não estiver fechado.
    /// Devolve as criadas.
    /// </summary>
    public List<WorkItemTask> AddStepTasks(IEnumerable<WorkTaskInput> steps, DateTimeOffset now)
    {
        var added = new List<WorkItemTask>();
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting) return added;
        var order = Tasks.Count == 0 ? 0 : Tasks.Max(t => t.Order);
        foreach (var s in steps)
        {
            if (string.IsNullOrWhiteSpace(s.StepKey) || Tasks.Any(t => t.StepKey == s.StepKey)) continue;
            if (Tasks.Count >= MaxTasks) break;
            var task = new WorkItemTask(Id, ++order, s, now);
            Tasks.Add(task);
            added.Add(task);
        }
        if (added.Count > 0)
        {
            Fingerprint = ComputeFingerprint(Type, OrderedTasks.Select(t => (t.Kind, (IReadOnlyDictionary<string, string>)t.Params)));
            UpdatedAt = now;
            NoteAwsDeployMap();
        }
        return added;
    }

    /// <summary>
    /// Reordena as sub-tarefas do plano pela ordem das etapas (as sem etapa ficam no fim, na ordem atual). Devolve se mudou
    /// (card 78680: a pessoa reordenou as etapas).
    /// </summary>
    public bool ReorderByStep(IReadOnlyDictionary<string, int> stepOrder)
    {
        var ordered = OrderedTasks
            .OrderBy(t => t.StepKey is not null && stepOrder.TryGetValue(t.StepKey, out var o) ? o : int.MaxValue)
            .ThenBy(t => t.Order).ToList();
        var changed = false;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Order == i + 1) continue;
            ordered[i].Order = i + 1;
            changed = true;
        }
        return changed;
    }

    // ---------------------------------------------------------------- execução

    /// <summary>Entrou na fila (pedido <c>work-item</c> ou retomada do plano).</summary>
    public void MarkQueued(Guid? requestId, string actor, DateTimeOffset now)
    {
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting)
            throw new DomainException($"O item #{Number} está {Status} — não dá para executar.");
        ActiveRequestId = requestId ?? ActiveRequestId;
        if (Status is WorkItemStatus.Pending or WorkItemStatus.Failed or WorkItemStatus.Recurring)
            Status = WorkItemStatus.Queued;
        UpdatedAt = now;
        AddLog(null, actor, WorkItemLogKind.Request, requestId is null ? "Execução pedida (retomando o plano)." : "Execução pedida (na fila).", now);
    }

    /// <summary>O pedido de execução do item mudou (fila → rodando → terminou). Devolve se mudou algo.</summary>
    public bool AttachRequest(Guid requestId, string requestStatus, DateTimeOffset now)
    {
        var changed = false;
        if (ExecutionRequestStatus.IsActive(requestStatus))
        {
            if (ActiveRequestId != requestId) { ActiveRequestId = requestId; changed = true; }
            if (requestStatus == ExecutionRequestStatus.Running && Status is WorkItemStatus.Queued or WorkItemStatus.Pending)
            {
                Status = WorkItemStatus.Running;
                StartedAt ??= now;
                changed = true;
            }
        }
        string? unfinished = null;
        if (!ExecutionRequestStatus.IsActive(requestStatus) && ActiveRequestId == requestId)
        {
            ActiveRequestId = null;
            changed = true;
            // Pedido terminou (done/failed/expired/cancelled) sem o item fechar e sem sub-tarefa esperando alguém: falhou —
            // a pessoa vê e decide (executar de novo, cancelar, desfazer). Desfazer que terminou ainda "reverting" idem.
            var waiting = Tasks.Any(t => t.Status == WorkTaskStatus.Waiting);
            // Card 78680: o executor fez o que podia e parou nas sub-tarefas pausadas — o item espera alguém continuar.
            if (Status is WorkItemStatus.Queued or WorkItemStatus.Running && !waiting && OnlyHeldLeft)
            {
                Status = WorkItemStatus.Pending;
                unfinished = "Parou nas sub-tarefas pausadas — continue uma delas para seguir.";
            }
            else if (Status is WorkItemStatus.Queued or WorkItemStatus.Running && !waiting)
            {
                Status = WorkItemStatus.Failed;
                unfinished = $"A execução terminou ({requestStatus}) sem concluir as sub-tarefas.";
            }
            else if (Status == WorkItemStatus.Reverting)
            {
                Status = WorkItemStatus.Failed;
                unfinished = $"O desfazer terminou ({requestStatus}) sem desfazer todas as sub-tarefas.";
            }
            else if (Status is WorkItemStatus.Queued or WorkItemStatus.Running && waiting)
                Status = WorkItemStatus.Waiting;
        }
        if (changed)
        {
            UpdatedAt = now;
            AddLog(null, "Fila", WorkItemLogKind.Request, $"Pedido de execução {requestStatus}.", now);
            if (unfinished is not null)
                AddLog(null, "Fila", WorkItemLogKind.Status, unfinished, now);
            // 0114: a execução do item recorrente terminou sem concluir (falhou ou parou nas pausadas) — vai para o histórico.
            if (unfinished is not null && RunOpen)
            {
                if (Status == WorkItemStatus.Pending) Status = WorkItemStatus.Failed;
                SettleRun("Fila", unfinished, now);
            }
        }
        return changed;
    }

    /// <summary>Ação sobre uma sub-tarefa (start/complete/fail/wait/skip/revert/cancel); recalcula o status do item.</summary>
    public WorkItemTask ApplyTaskAction(long taskNumber, string action, string? result, string? outputJson, WorkTaskUndo? undo,
        string actor, DateTimeOffset now)
    {
        var task = Tasks.FirstOrDefault(t => t.Number == taskNumber)
                   ?? throw new DomainException($"Sub-tarefa #{taskNumber} não é do item #{Number}.");
        var a = (action ?? string.Empty).Trim().ToLowerInvariant();
        if (!WorkTaskAction.All.Contains(a))
            throw new DomainException($"Ação inválida: '{action}' (use start, complete, fail, wait, skip, revert, cancel ou retry).");

        if (Status == WorkItemStatus.Reverting)
        {
            if (a is not (WorkTaskAction.Revert or WorkTaskAction.Fail))
                throw new DomainException($"O item #{Number} está sendo desfeito — use revert ou fail.");
        }
        else if (a == WorkTaskAction.Revert)
            throw new DomainException($"Só dá para desfazer sub-tarefa durante o desfazer do item (item #{Number} está {Status}).");
        else if (Status is WorkItemStatus.Cancelled or WorkItemStatus.Reverted)
            throw new DomainException($"O item #{Number} está {Status} — a sub-tarefa não pode mais mudar.");

        var undoFailed = Status == WorkItemStatus.Reverting && a == WorkTaskAction.Fail;
        if (undoFailed)
            task.NoteUndoFailure(result, now); // a sub-tarefa continua concluída: o que ela fez não foi desfeito
        else
            task.Apply(a, result, outputJson, undo, now);
        if (a is WorkTaskAction.Start)
            StartedAt ??= now;
        AddLog(task.Number, actor, WorkItemLogKind.Task, $"#{task.Number} {task.Title}: {task.Status}" +
            (string.IsNullOrWhiteSpace(result) ? string.Empty : $" — {Short(result!, 300)}"), now);
        Recalculate(actor, now, failedUndo: undoFailed);
        UpdatedAt = now;
        return task;
    }

    /// <summary>
    /// "Já resolvi" numa sub-tarefa do Claude que parou esperando a pessoa (sem acesso, falta decisão...): ela volta a
    /// pendente com a nota e o item volta a andar (quem chama pede a execução de novo). Sub-tarefa da própria pessoa se
    /// conclui pelo Concluir; chamado aberto se resolve pelo status do chamado.
    /// </summary>
    public WorkItemTask ResolveWaitingTask(long taskNumber, string? note, string actor, DateTimeOffset now)
    {
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting)
            throw new DomainException($"O item #{Number} está {Status} — não dá para retomar.");
        var task = Tasks.FirstOrDefault(t => t.Number == taskNumber)
                   ?? throw new DomainException($"Sub-tarefa #{taskNumber} não é do item #{Number}.");
        if (task.Executor == ExecutionExecutor.User)
            throw new DomainException($"A sub-tarefa #{taskNumber} é sua — use Concluir quando terminar.");
        if (WorkTaskTicket.Read(task) is { } ticket && ticket.Status == ExecutionLinkStatus.Open)
            throw new DomainException($"A sub-tarefa #{taskNumber} aguarda o chamado — marque o chamado como resolvido.");
        task.ResolveWait(actor, note, now);
        AddLog(task.Number, actor, WorkItemLogKind.Task, $"#{task.Number} {task.Title}: resolvido — volta para o Claude" +
            (string.IsNullOrWhiteSpace(note) ? "." : $" — {Short(note.Trim(), 300)}"), now);
        Recalculate(actor, now, failedUndo: false);
        UpdatedAt = now;
        return task;
    }

    /// <summary>Resultado, saídas e "como desfazer" sem mudar o status (sub-tarefa espelho do plano: o status vem da etapa).</summary>
    public void AnnotateTask(long taskNumber, string? result, string? outputJson, WorkTaskUndo? undo, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(result) && outputJson is null && undo is null) return;
        var task = Tasks.FirstOrDefault(t => t.Number == taskNumber)
                   ?? throw new DomainException($"Sub-tarefa #{taskNumber} não é do item #{Number}.");
        task.Annotate(result, outputJson, undo, now);
        UpdatedAt = now;
    }

    /// <summary>
    /// Espelha o status de uma etapa do plano na sub-tarefa (sem validar a transição — o plano é a fonte). Devolve se mudou.
    /// </summary>
    public bool SyncStep(string stepKey, string stepStatus, string? reason, string actor, DateTimeOffset now)
    {
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting) return false;
        var task = Tasks.FirstOrDefault(t => t.StepKey == stepKey);
        if (task is null) return false;
        var target = stepStatus switch
        {
            ExecutionStatus.Running => WorkTaskStatus.Running,
            ExecutionStatus.Waiting => WorkTaskStatus.Waiting,
            ExecutionStatus.Completed => WorkTaskStatus.Completed,
            ExecutionStatus.Failed => WorkTaskStatus.Failed,
            ExecutionStatus.Cancelled => WorkTaskStatus.Skipped,
            _ => WorkTaskStatus.Pending,
        };
        if (task.Status == target) return false;
        task.Force(target, reason, now);
        if (target is WorkTaskStatus.Running or WorkTaskStatus.Waiting) StartedAt ??= now;
        AddLog(task.Number, actor, WorkItemLogKind.Task, $"#{task.Number} {task.Title}: {task.Status} (etapa do plano)", now);
        Recalculate(actor, now, failedUndo: false);
        UpdatedAt = now;
        return true;
    }

    /// <summary>
    /// Tipo da sub-tarefa pendente da etapa acompanhando o plano (taskKind novo da skill, dedução melhor do PRMake). Só
    /// troca o tipo que o servidor deu (<paramref name="serverKinds"/>) — o escolhido pela pessoa na edição fica.
    /// </summary>
    public bool SyncStepKind(string stepKey, string kind, IReadOnlyCollection<string> serverKinds, DateTimeOffset now)
    {
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting) return false;
        var task = Tasks.FirstOrDefault(t => t.StepKey == stepKey);
        if (task is null || !serverKinds.Contains(task.Kind) || !task.FollowStepKind(kind, now)) return false;
        Fingerprint = ComputeFingerprint(Type, OrderedTasks.Select(t => (t.Kind, (IReadOnlyDictionary<string, string>)t.Params)));
        UpdatedAt = now;
        return true;
    }

    /// <summary>0113: executor da sub-tarefa ainda não terminada acompanhando a etapa corrigida. Devolve se mudou.</summary>
    public bool SyncStepExecutor(string stepKey, string executor, DateTimeOffset now)
    {
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting) return false;
        var task = Tasks.FirstOrDefault(t => t.StepKey == stepKey);
        if (task is null || !task.FollowStepExecutor(executor, now)) return false;
        UpdatedAt = now;
        return true;
    }

    /// <summary>0096: texto da sub-tarefa (pendente/em espera) da etapa acompanhando o plano ajustado. Devolve se mudou.</summary>
    public bool SyncStepText(string stepKey, string title, string? description, DateTimeOffset now)
    {
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting) return false;
        var task = Tasks.FirstOrDefault(t => t.StepKey == stepKey);
        if (task is null || !task.FollowStepText(title, description, now)) return false;
        UpdatedAt = now;
        return true;
    }

    /// <summary>
    /// 0096: versão nova do plano de correção — o item da versão anterior passa a espelhar a nova (nada de item igual ao
    /// lado). Sub-tarefas abertas de etapas que saíram do plano ficam puladas; as que seguem acompanham as etapas novas.
    /// </summary>
    public void AdoptPlan(Guid planId, IReadOnlyCollection<string> stepKeys, string version, string actor, DateTimeOffset now)
    {
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting)
            throw new DomainException($"O item #{Number} está {Status} — não segue a versão nova do plano.");
        PlanId = planId;
        foreach (var t in Tasks.Where(t => t.StepKey is not null && !stepKeys.Contains(t.StepKey) && WorkTaskStatus.IsOpen(t.Status)))
            t.Force(WorkTaskStatus.Skipped, "A etapa saiu do plano na versão nova", now);
        AddLog(null, actor, WorkItemLogKind.Updated, $"O item segue a {version} do plano (sem item novo).", now);
        Recalculate(actor, now, failedUndo: false);
        UpdatedAt = now;
    }

    /// <summary>
    /// Card 78728: o plano concluído voltou a rodar (etapas que tinham saído por engano voltaram) — o item espelho, fechado
    /// junto com o plano, reabre e as sub-tarefas voltam a acompanhar as etapas na sincronização.
    /// </summary>
    public bool ReopenWithPlan(IReadOnlyCollection<string> openStepKeys, string actor, DateTimeOffset now)
    {
        if (Status != WorkItemStatus.Completed || !MirrorsPlan) return false;
        if (!Tasks.Any(t => t.StepKey is not null && openStepKeys.Contains(t.StepKey) && t.Status == WorkTaskStatus.Skipped)) return false;
        SetStatus(WorkItemStatus.Running, actor, "Plano reaberto — o item volta a acompanhar as etapas.", now);
        UpdatedAt = now;
        return true;
    }

    /// <summary>Plano concluído/cancelado: fecha o item.</summary>
    public bool ClosePlan(string planStatus, string? reason, string actor, DateTimeOffset now)
    {
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting) return false;
        if (planStatus == ExecutionStatus.Completed)
        {
            foreach (var t in Tasks.Where(t => WorkTaskStatus.IsOpen(t.Status) || t.Status == WorkTaskStatus.Failed))
                t.Force(WorkTaskStatus.Skipped, "Plano concluído", now);
            SetStatus(WorkItemStatus.Completed, actor, "Plano concluído.", now);
            return true;
        }
        if (planStatus == ExecutionStatus.Cancelled)
        {
            Cancel(reason ?? "Plano cancelado", actor, now);
            return true;
        }
        return false;
    }

    /// <summary>Cancela o item e as sub-tarefas abertas.</summary>
    public void Cancel(string? reason, string actor, DateTimeOffset now)
    {
        if (Status is WorkItemStatus.Cancelled or WorkItemStatus.Reverted or WorkItemStatus.Reverting)
            throw new DomainException($"O item #{Number} já está {Status}.");
        if (Status == WorkItemStatus.Completed)
            throw new DomainException($"O item #{Number} já foi concluído — use desfazer.");
        var r = Clean(reason, MaxReasonLength);
        foreach (var t in Tasks.Where(t => WorkTaskStatus.IsOpen(t.Status)))
            t.Force(WorkTaskStatus.Cancelled, r ?? "Item cancelado", now);
        CancelReason = r;
        ActiveRequestId = null;
        ScheduledAt = null;
        Parked = false;
        if (IsRecurring)
        {
            RecurrenceEndedAt = now;
            RecurrenceEndedBy = Clean(actor, 200);
        }
        SetStatus(WorkItemStatus.Cancelled, actor, r is null ? "Item cancelado." : $"Item cancelado: {r}", now);
    }

    // ---------------------------------------------------------------- reabrir / sub-tarefa a mais (item avulso)

    /// <summary>Ligado ao plano (roda retomando o plano): reabrir/acrescentar é pelo plano, não pelo item.</summary>
    private bool FollowsPlan => PlanId is not null || MirrorsPlan;

    /// <summary>Sub-tarefa que dá para refazer ao reabrir o item (já saiu de pendente e não está rodando).</summary>
    private static bool CanRedo(string status) =>
        status is WorkTaskStatus.Completed or WorkTaskStatus.Skipped or WorkTaskStatus.Failed or WorkTaskStatus.Cancelled
            or WorkTaskStatus.Waiting;

    /// <summary>
    /// Reabre o item para refazer ou acrescentar trabalho. As sub-tarefas de <paramref name="redo"/> voltam a pendente (o
    /// motivo vai para o fim do resultado; arquivos e prints já gravados ficam no item) e, no item cancelado, as canceladas
    /// também. O item fica pendente (ou aguardando, se alguma sub-tarefa espera alguém) até ser executado de novo. Item que
    /// espelha o plano muda pelo plano; rodando, desfazendo ou desfeito não reabre. Devolve as sub-tarefas reabertas.
    /// </summary>
    public IReadOnlyList<WorkItemTask> Reopen(IReadOnlyCollection<long>? redo, string? reason, string actor, DateTimeOffset now)
    {
        if (FollowsPlan)
            throw new DomainException($"O item #{Number} é do plano — ele muda pelo plano (ajuste das etapas ou etapa a mais), não reabrindo o item.");
        if (Status is WorkItemStatus.Queued or WorkItemStatus.Running)
            throw new DomainException($"O item #{Number} está rodando — espere terminar (ou cancele) para reabrir.");
        if (Status is WorkItemStatus.Reverting or WorkItemStatus.Reverted)
            throw new DomainException($"O item #{Number} foi desfeito — não dá para reabrir. Crie um novo a partir dele.");

        var numbers = (redo ?? []).Distinct().ToList();
        var targets = new List<WorkItemTask>();
        foreach (var n in numbers)
        {
            var task = Tasks.FirstOrDefault(t => t.Number == n)
                       ?? throw new DomainException($"Sub-tarefa #{n} não é do item #{Number}.");
            if (task.Status == WorkTaskStatus.Pending) continue;
            if (!CanRedo(task.Status))
                throw new DomainException($"A sub-tarefa #{n} está {task.Status} — não dá para refazer.");
            targets.Add(task);
        }
        var cancelled = Status == WorkItemStatus.Cancelled;
        if (cancelled)
            targets.AddRange(Tasks.Where(t => t.Status == WorkTaskStatus.Cancelled && !targets.Contains(t)));
        if (!cancelled && Status != WorkItemStatus.Completed && targets.Count == 0)
            throw new DomainException($"O item #{Number} já está aberto ({Status}) — acrescente a sub-tarefa direto ou informe as sub-tarefas a refazer.");

        var r = Clean(reason, MaxReasonLength);
        foreach (var t in targets.OrderBy(t => t.Order))
        {
            t.Reopen(actor, r, now);
            AddLog(t.Number, actor, WorkItemLogKind.Task, $"#{t.Number} {t.Title}: reaberta — volta a pendente.", now);
        }
        CancelReason = null;
        ActiveRequestId = null;
        var redone = targets.Count == 0 ? string.Empty : $" Refazer: {string.Join(", ", targets.OrderBy(t => t.Order).Select(t => $"#{t.Number}"))}.";
        var text = $"Item reaberto{(r is null ? "." : $": {r}.")}{redone}";
        var next = Tasks.Any(t => t.Status == WorkTaskStatus.Waiting) ? WorkItemStatus.Waiting : WorkItemStatus.Pending;
        if (Status == next)
            AddLog(null, actor, WorkItemLogKind.Status, text, now);
        else
            SetStatus(next, actor, text, now);
        CompletedAt = null;
        UpdatedAt = now;
        return targets;
    }

    /// <summary>
    /// Acrescenta sub-tarefas a um item avulso ainda aberto (pendente, em espera ou com falha — concluído/cancelado: reabra
    /// antes). Entram antes da sub-tarefa pendente <paramref name="beforeTask"/> ou no fim. Item que espelha o plano ganha
    /// sub-tarefa pela etapa nova do plano. Devolve as criadas (o número vem do banco ao salvar).
    /// </summary>
    public IReadOnlyList<WorkItemTask> AddTasks(IReadOnlyList<WorkTaskInput> inputs, long? beforeTask, string actor, DateTimeOffset now,
        bool first = false, Guid? actorId = null)
    {
        if (FollowsPlan)
            throw new DomainException($"O item #{Number} é do plano — a sub-tarefa a mais entra como etapa nova do plano.");
        if (Status is WorkItemStatus.Completed or WorkItemStatus.Cancelled)
            throw new DomainException($"O item #{Number} está {Status} — reabra o item antes de acrescentar sub-tarefa.");
        if (Status is WorkItemStatus.Reverting or WorkItemStatus.Reverted)
            throw new DomainException($"O item #{Number} foi desfeito — não dá para acrescentar sub-tarefa. Crie um novo a partir dele.");
        if (inputs.Count == 0)
            throw new DomainException("Informe a sub-tarefa a acrescentar.");
        if (Tasks.Count + inputs.Count > MaxTasks)
            throw new DomainException($"Um item pode ter no máximo {MaxTasks} sub-tarefas.");

        // Card 78680: "no início" = antes da primeira ainda não feita.
        if (beforeTask is null && first && OrderedTasks.FirstOrDefault(t => !IsSettled(t)) is { } head)
            beforeTask = head.Number;
        int order;
        if (beforeTask is { } b)
        {
            var anchor = Anchor(b, actor, "uma sub-tarefa nova entrou antes dela", now);
            order = anchor.Order;
            foreach (var t in Tasks.Where(t => t.Order >= order))
                t.Order += inputs.Count;
        }
        else
        {
            order = Tasks.Count == 0 ? 1 : Tasks.Max(t => t.Order) + 1;
        }

        var added = new List<WorkItemTask>();
        foreach (var input in inputs)
        {
            input.Number = null;
            input.StepKey = null;
            var task = new WorkItemTask(Id, order++, input, now);
            Tasks.Add(task);
            added.Add(task);
            AddLog(null, actor, WorkItemLogKind.Updated, $"Sub-tarefa acrescentada: {task.Title}.", now);
        }
        Fingerprint = ComputeFingerprint(Type, OrderedTasks.Select(t => (t.Kind, (IReadOnlyDictionary<string, string>)t.Params)));
        NoteAwsDeployMap();
        StampSchedules(actor, actorId, added, now);
        Recalculate(actor, now, failedUndo: false);
        UpdatedAt = now;
        return added;
    }

    /// <summary>
    /// Sub-tarefa ainda não feita de um item avulso que outra vai antecipar (acrescentar/mover antes dela) ou que ganha
    /// instrução nova: pendente fica; em espera ou com falha volta a pendente (refaz depois, com o motivo no resultado) —
    /// rodando, feita ou pulada não serve.
    /// </summary>
    private WorkItemTask Anchor(long taskNumber, string actor, string why, DateTimeOffset now)
    {
        var task = Tasks.FirstOrDefault(t => t.Number == taskNumber)
                   ?? throw new DomainException($"Sub-tarefa #{taskNumber} não é do item #{Number}.");
        if (task.Status is WorkTaskStatus.Waiting or WorkTaskStatus.Failed)
        {
            task.Reopen(actor, why, now);
            AddLog(task.Number, actor, WorkItemLogKind.Task, $"#{task.Number} {task.Title}: volta a pendente — {why}.", now);
        }
        else if (task.Status == WorkTaskStatus.Running)
        {
            // Card 78680: com o executor no item, quem chama para a execução antes; parada, ela recomeça depois da nova.
            EnsureNotRunningLive(task, "pôr outra sub-tarefa antes dela");
            task.BackToPending(actor, $"Interrompida: {why}", now);
            AddLog(task.Number, actor, WorkItemLogKind.Task, $"#{task.Number} {task.Title}: interrompida — {why}.", now);
        }
        else if (task.Status != WorkTaskStatus.Pending)
            throw new DomainException($"A sub-tarefa #{taskNumber} está {task.Status} — já saiu da fila (para refazer, reabra o item com ela em redo).");
        return task;
    }

    /// <summary>Muda a ordem: para antes de <paramref name="beforeTask"/> (ainda não feita) ou para o fim (<see cref="MoveTaskTo"/>).</summary>
    public WorkItemTask MoveTask(long taskNumber, long? beforeTask, string actor, DateTimeOffset now) =>
        MoveTaskTo(taskNumber, beforeTask is null ? TaskPosition.Last : TaskPosition.Before, beforeTask, actor, now);

    /// <summary>
    /// Edita uma sub-tarefa ainda não feita de um item aberto (o item pode já ter começado): pendente, ou em espera/com
    /// falha — essas voltam a pendente para refazer com a instrução nova. Campos null ficam como estão. Sub-tarefa espelho
    /// do plano muda pelo plano.
    /// </summary>
    public WorkItemTask EditTask(long taskNumber, WorkTaskInput change, string actor, DateTimeOffset now)
    {
        if (WorkItemStatus.IsClosed(Status) || Status == WorkItemStatus.Reverting)
            throw new DomainException($"O item #{Number} está {Status} — reabra o item antes de editar a sub-tarefa.");
        var task = Tasks.FirstOrDefault(t => t.Number == taskNumber)
                   ?? throw new DomainException($"Sub-tarefa #{taskNumber} não é do item #{Number}.");
        if (task.StepKey is not null)
            throw new DomainException($"A sub-tarefa #{taskNumber} espelha uma etapa do plano — ela muda pelo plano.");
        Anchor(taskNumber, actor, "instrução nova", now);
        task.Reshape(task.Order, new WorkTaskInput
        {
            Title = change.Title ?? task.Title,
            Description = change.Description ?? task.Description,
            Kind = change.Kind ?? task.Kind,
            Executor = change.Executor ?? task.Executor,
            Params = change.Params ?? task.Params,
        });
        task.Touch(now);
        Fingerprint = ComputeFingerprint(Type, OrderedTasks.Select(t => (t.Kind, (IReadOnlyDictionary<string, string>)t.Params)));
        UpdatedAt = now;
        AddLog(task.Number, actor, WorkItemLogKind.Updated, $"#{task.Number} {task.Title}: sub-tarefa editada.", now);
        Recalculate(actor, now, failedUndo: false);
        return task;
    }

    /// <summary>Sub-tarefas concluídas que serão desfeitas (ordem reversa).</summary>
    public IReadOnlyList<WorkItemTask> TasksToUndo =>
        OrderedTasks.Where(t => t.Status == WorkTaskStatus.Completed).Reverse().ToList();

    /// <summary>Começa a desfazer (item cancelado, concluído ou falho). Sem nada a desfazer → já fica <c>reverted</c>.</summary>
    public void StartUndo(string actor, DateTimeOffset now)
    {
        if (Status is not (WorkItemStatus.Cancelled or WorkItemStatus.Completed or WorkItemStatus.Failed))
            throw new DomainException($"Só dá para desfazer item cancelado, concluído ou com falha (item #{Number} está {Status}).");
        if (TasksToUndo.Count == 0)
        {
            SetStatus(WorkItemStatus.Reverted, actor, "Nada a desfazer — item desfeito.", now);
            return;
        }
        SetStatus(WorkItemStatus.Reverting, actor, $"Desfazendo {TasksToUndo.Count} sub-tarefa(s).", now);
        AddLog(null, actor, WorkItemLogKind.Undo, "Desfazer pedido.", now);
    }

    public void AddLinks(IEnumerable<WorkItemLink>? links, DateTimeOffset now)
    {
        if (links is null) return;
        var list = Links.ToList();
        var changed = false;
        foreach (var l in links)
        {
            var url = l.Url?.Trim();
            if (string.IsNullOrEmpty(url) || url.Length > MaxLinkUrlLength) continue;
            if (list.Any(x => string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase))) continue;
            var kind = (l.Kind ?? string.Empty).Trim().ToLowerInvariant();
            list.Add(new WorkItemLink
            {
                Kind = WorkItemLinkKind.All.Contains(kind) ? kind : WorkItemLinkKind.Document,
                Title = Clean(l.Title, 300),
                Url = url,
            });
            changed = true;
        }
        if (!changed) return;
        LinksJson = JsonSerializer.Serialize(list.TakeLast(MaxLinks).ToList(), JsonOptions);
        UpdatedAt = now;
    }

    public void AddLog(long? taskNumber, string actor, string kind, string text, DateTimeOffset now) =>
        Logs.Add(new WorkItemLog(Id, taskNumber, actor, kind, text, now));

    private void Recalculate(string actor, DateTimeOffset now, bool failedUndo)
    {
        if (Status == WorkItemStatus.Reverting)
        {
            if (failedUndo)
            {
                SetStatus(WorkItemStatus.Failed, actor, "Falha ao desfazer.", now);
                return;
            }
            if (Tasks.All(t => t.Status != WorkTaskStatus.Completed))
            {
                ActiveRequestId = null;
                SetStatus(WorkItemStatus.Reverted, actor, "Item desfeito.", now);
            }
            return;
        }
        if (Status is WorkItemStatus.Cancelled or WorkItemStatus.Reverted) return;

        var live = Tasks.Where(t => t.Status is not (WorkTaskStatus.Cancelled or WorkTaskStatus.Reverted)).ToList();
        string next;
        if (live.Count > 0 && live.All(t => WorkTaskStatus.IsDone(t.Status))) next = WorkItemStatus.Completed;
        else if (live.Any(t => t.Status == WorkTaskStatus.Running && t.Executor != ExecutionExecutor.User)) next = WorkItemStatus.Running;
        // Card 78794 (#1077): a etapa da pessoa (abrir o chamado, validar...) começa "running" pelo advance do plano — é a
        // vez dela, não do Claude. Sem nada pronto para o Claude, o item aguarda você (não "Em andamento/Pensando").
        else if (live.Any(t => t.Status == WorkTaskStatus.Running))
            next = ClaudeHasReadyTask ? WorkItemStatus.Running : WorkItemStatus.Waiting;
        else if (live.Any(t => t.Status == WorkTaskStatus.Waiting)) next = WorkItemStatus.Waiting;
        else if (live.Any(t => t.Status == WorkTaskStatus.Failed)) next = WorkItemStatus.Failed;
        // Card 78720: item do plano já começado em que só sobrou a vez da pessoa (validar em QA, aprovar...) — o resto
        // depende dela. Não está "em andamento": aguarda você (a etapa do plano fica pendente, não em espera).
        else if (FollowsPlan && StartedAt is not null && OnlyPersonTurn) next = WorkItemStatus.Waiting;
        // Card 78680: só sobrou o que está pausado (ou preso a uma pausada) e ninguém executando — o item espera alguém continuar.
        else if (ActiveRequestId is null && !FollowsPlan && OnlyHeldLeft) next = WorkItemStatus.Pending;
        // 0103: item do plano em que só sobrou o que espera um horário agendado — não está "em andamento": espera o horário.
        else if (FollowsPlan && OnlyHeldLeft && NextTaskScheduleAt is not null) next = WorkItemStatus.Pending;
        // Card 78505 (#877): item avulso parado (sem pedido na fila) com parte feita e o resto pendente — pulou a sub-tarefa
        // em espera, acrescentou/mudou a ordem — não está "em andamento": fica pendente, com o Executar na Bancada.
        else if (live.Any(t => WorkTaskStatus.IsDone(t.Status)))
            next = FollowsPlan || ActiveRequestId is not null || Status is WorkItemStatus.Queued ? WorkItemStatus.Running : WorkItemStatus.Pending;
        else next = ActiveRequestId is not null ? WorkItemStatus.Queued
            : Status is WorkItemStatus.Queued ? WorkItemStatus.Queued : WorkItemStatus.Pending;
        SetStatus(RecurringStatus(next), actor, null, now);
    }

    private void SetStatus(string status, string actor, string? text, DateTimeOffset now)
    {
        if (Status == status) return;
        try { SetStatusCore(status, actor, text, now); }
        finally { SettleRun(actor, null, now); }
    }

    private void SetStatusCore(string status, string actor, string? text, DateTimeOffset now)
    {
        var previous = Status;
        Status = status;
        if (status is WorkItemStatus.Running or WorkItemStatus.Waiting) StartedAt ??= now;
        if (status is WorkItemStatus.Completed or WorkItemStatus.Cancelled or WorkItemStatus.Reverted)
            CompletedAt = now;
        else if (status is not WorkItemStatus.Failed)
            CompletedAt = null;
        if (status is WorkItemStatus.Completed or WorkItemStatus.Reverted or WorkItemStatus.Recurring)
            ActiveRequestId = null;
        UpdatedAt = now;
        AddLog(null, actor, WorkItemLogKind.Status, text ?? $"Status: {previous} → {status}.", now);
    }

    // ---------------------------------------------------------------- fingerprint

    /// <summary>Parâmetros que identificam o que a sub-tarefa faz (o resto — mensagem, descrição — não conta).</summary>
    public static readonly IReadOnlyList<string> FingerprintParams = ["repository", "source", "target", "branch"];
    private static readonly IReadOnlyList<string> TeamsFingerprintParams = ["group", "template", "title", "message"];

    /// <summary>
    /// sha256 (hex minúsculo) de <c>tipo|kind1,kind2|repository=..;source=..;target=..;branch=..|...</c>, tudo
    /// minúsculo e sem espaços nas pontas.
    /// </summary>
    public static string ComputeFingerprint(string type, IEnumerable<(string Kind, IReadOnlyDictionary<string, string> Params)> tasks)
    {
        var list = tasks.ToList();
        var sb = new StringBuilder();
        sb.Append(Norm(type)).Append('|');
        sb.Append(string.Join(',', list.Select(t => Norm(t.Kind))));
        foreach (var t in list)
        {
            sb.Append('|');
            var dict = t.Params.ToDictionary(p => Norm(p.Key), p => Norm(p.Value));
            sb.Append(string.Join(';', FingerprintParams.Select(k => $"{k}={(dict.TryGetValue(k, out var v) ? v : string.Empty)}")));
            // 0122: mensagens no Teams diferem pelo grupo, modelo e texto (senão toda mensagem do card seria "duplicada").
            if (WorkTaskKind.IsServerRun(t.Kind))
                sb.Append(';').Append(string.Join(';', TeamsFingerprintParams.Select(k => $"{k}={(dict.TryGetValue(k, out var v) ? v : string.Empty)}")));
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();

        static string Norm(string? s) => (s ?? string.Empty).Trim().ToLowerInvariant();
    }

    private static string OriginLabel(string origin) => origin switch
    {
        WorkItemOrigin.Specialist => "pelo especialista",
        WorkItemOrigin.Analysis => "pela análise",
        WorkItemOrigin.Correction => "pelo plano de correção",
        WorkItemOrigin.Template => "de um modelo",
        _ => "pelo usuário",
    };

    private static string Short(string s, int max)
    {
        var t = s.Trim().ReplaceLineEndings(" ");
        return t.Length <= max ? t : t[..max] + "…";
    }

    internal static string? Clean(string? value, int max)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        return v.Length <= max ? v : v[..max];
    }
}

/// <summary>0085: item iniciado/concluído — não edita (a tela oferece "Criar novo a partir deste").</summary>
public class WorkItemNotEditableException(long number)
    : DomainException($"O item #{number} já começou ou terminou — só dá para editar item pendente. Crie um novo a partir dele.")
{
    public long Number { get; } = number;
}

/// <summary>0085: já existe item igual (mesmo fingerprint) no card.</summary>
public class WorkItemDuplicateException(long number, string title, string status)
    : DomainException($"Já existe o item #{number} \"{title}\" ({status}) igual a este no card. Use o existente ou informe allowDuplicate com o motivo.")
{
    public long ExistingNumber { get; } = number;
    public string ExistingTitle { get; } = title;
    public string ExistingStatus { get; } = status;
}
