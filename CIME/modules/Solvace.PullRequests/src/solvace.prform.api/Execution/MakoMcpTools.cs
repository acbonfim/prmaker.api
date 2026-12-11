using System.ComponentModel;
using System.Security.Claims;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using solvace.executionplans.application;
using solvace.executionplans.application.Contracts;
using solvace.executionplans.domain.Entities;
using solvace.executionplans.domain.Responses;
using solvace.prform.Mako;

namespace solvace.prform.Execution;

/// <summary>
/// 0123: ferramentas do Mako (assistente pessoal) — memória, feed, tarefas, permissões, histórico sob demanda e o resultado
/// das tarefas agendadas. Valem para a dona: com o token do Mako, a dona da conversa do token; sem ele (MCP pessoal), quem chama.
/// Token de outro caso (especialista de card/épico) é recusado.
/// </summary>
[McpServerToolType]
public class MakoMcpTools(MakoApplication mako, IHttpContextAccessor http, IServiceProvider services)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [McpServerTool(Name = "prmake_mako_memory")]
    [Description("Memoria do Mako sobre a pessoa. action: list | save | delete | import. save: text (uma frase), kind (preference|routine|responsibility|fact), " +
                 "pinned (so o que vale sempre), id (para editar). Grave so o que e duradouro e util; nao repita o que ja existe. " +
                 "import (Importar memoria, depois que a pessoa confirmou a lista): items = JSON [{\"text\":\"...\",\"kind\":\"preference\",\"pinned\":false}] — grava tudo de uma vez (max 80).")]
    public Task<string> Memory(string action, string? text = null, string? kind = null, bool? pinned = null, Guid? id = null, string? items = null,
        CancellationToken ct = default) =>
        Safe(async () =>
        {
            var owner = Owner();
            switch ((action ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "list":
                    return Serialize((await mako.MemoriesAsync(Actor(owner), ct)).Select(m => new { m.Id, m.Text, m.Kind, m.Pinned, m.Source }));
                case "save":
                    var source = CaseClaims.RequestOf(User) is null ? MakoValues.MemorySource.Person : MakoValues.MemorySource.Mako;
                    return Serialize(await mako.SaveMemoryAsync(owner, id, text, kind, pinned, source, ct));
                case "delete":
                    await mako.DeleteMemoryAsync(owner, id ?? throw new DomainException("Informe o id."), ct);
                    return "Apagada.";
                case "import":
                    return Serialize(await mako.ImportMemoriesAsync(owner, ParseImportItems(items), ct));
                default:
                    throw new DomainException("action: list | save | delete | import.");
            }
        });

    [McpServerTool(Name = "prmake_mako_feed")]
    [Description("Feed do Mako (o que a pessoa ve na aba Feed e no botao). action: post | bump | resolve | list | dismiss | digest. " +
                 "digest: id + body = o resumo em portugues de um aviso do bloco 'Avisos para ler' (o que estao pedindo/questionando e o que a " +
                 "pessoa faz; body vazio = nao deu para ler). " +
                 "list: os itens que estao no feed (id, title, card, signature, taskId, readAt, priority) — use antes de limpar. " +
                 "dismiss: tira do feed (como o x da pessoa; item de monitor nao volta) por ids (lista separada por virgula), card, " +
                 "signaturePrefix (ex.: 'unassigned:' = todos os cards sem dono) ou taskId — confirme com a pessoa antes de tirar mais de 5. post: kind (notice|reminder|suggestion|insight|card), " +
                 "title, body (markdown curto), icon (Material icon), card, link, priority (0 baixa, 1 normal, 2 alta, 3 urgente), actionText (o que vai para a " +
                 "conversa ao aceitar uma sugestao / Discutir), signature (o mesmo assunto com a mesma assinatura ATUALIZA o item e o traz para a frente " +
                 "em vez de duplicar), widget (JSON do cartao: {\"type\":\"countdown\",\"at\":\"ISO\",\"title\":\"...\",\"subtitle\":\"...\"} " +
                 "para prazo/reuniao, {\"type\":\"card\",\"card\":\"123\"} para card). bump: id (+ priority) — traz de volta para a frente o que ainda importa. resolve: id — deixou de valer.")]
    public Task<string> Feed(string action, string? kind = null, string? title = null, string? body = null, string? icon = null, string? card = null,
        string? link = null, int? priority = null, string? actionText = null, string? signature = null, string? widget = null, Guid? id = null,
        string? ids = null, string? signaturePrefix = null, Guid? taskId = null, int? take = null, CancellationToken ct = default) =>
        Safe(async () =>
        {
            var owner = Owner();
            switch ((action ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "post":
                    return Serialize(await mako.PostFeedAsync(owner, kind ?? MakoValues.FeedKind.Insight, title ?? throw new DomainException("Informe o title."),
                        body, icon, card, link, ParseWidget(widget), actionText, null, null, signature, ct, MakoPriority.Clamp(priority)));
                case "bump":
                    return Serialize(await mako.BumpFeedAsync(owner, id ?? throw new DomainException("Informe o id."), priority, ct));
                case "resolve":
                    return Serialize(await mako.ResolveFeedAsync(owner, id ?? throw new DomainException("Informe o id."), ct));
                case "list":
                    return Serialize((await mako.ListFeedForMakoAsync(owner, take ?? 60, ct)).Select(f => new
                    {
                        f.Id, f.Title, f.Card, f.Signature, f.TaskId, f.Kind, f.Priority, f.ReadAt, f.ResolvedAt, f.BumpedAt
                    }));
                case "dismiss":
                {
                    var list = (ids ?? string.Empty).Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
                        .Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToList();
                    if (id is { } one) list.Add(one);
                    var n = await mako.DismissFeedWhereAsync(owner, list, card, signaturePrefix, taskId, ct);
                    return n == 0 ? "Nada a tirar com esse filtro." : $"Tirei {n} item(ns) do feed.";
                }
                case "digest":
                    return Serialize(await mako.SetDigestAsync(owner, id ?? throw new DomainException("Informe o id do aviso."), body, ct));
                default:
                    throw new DomainException("action: post | bump | resolve | list | dismiss | digest.");
            }
        });

    [McpServerTool(Name = "prmake_mako_tasks")]
    [Description("Tarefas do Mako (agendadas, recorrentes, monitores). action: list | templates | authors | create | update | enable | disable | delete | run | skip. " +
                 "create/update: title, instruction (o que voce vai fazer quando chegar a hora — completo, com o texto colado pela pessoa), " +
                 "kind (once = uma vez em 'at' | recurring = repete; roda no executor), at (ISO-8601 com fuso; sem fuso = Brasilia; ou +2h30m, +1d), " +
                 "every (daily|weekdays|weekly|hours), time (HH:mm Brasilia), weekdays ('1,3,5' — 0 domingo), hours (a cada N horas), " +
                 "level (light|standard|heavy — o modelo da execucao; padrao standard). template: ativa uma tarefa pronta pela chave (ver templates). " +
                 "options (JSON) — filtros dos monitores do servidor (sem dono, aguardando, parados, mencoes, SLA): {\"areaPath\":\"Projeto\\\\Time\", " +
                 "\"boardLane\":\"squad sustain\",\"boardColumn\":\"...\",\"tags\":[\"...\"]}; no de PRs: {\"prAuthors\":[userId],\"prAuthorLogins\":[login do GitHub]} — " +
                 "a pessoa fala NOMES: chame action=authors (todas as pessoas que abrem PR no time: name, userId, login, PRs abertos), ache cada " +
                 "nome ali (com userId -> prAuthors; sem userId -> prAuthorLogins), mande a lista COMPLETA (substitui a anterior) e diga quem " +
                 "nao achou — nunca chute nem peca GUID a pessoa. " +
                 "Para ESTREITAR um monitor (ex.: so a lane X), use update com options no monitor que ja existe — nao desligue o monitor " +
                 "nem crie tarefa de IA no lugar. update nao muda o ligado/desligado (use enable/disable). " +
                 "Confirme com a pessoa o horario antes de criar.")]
    public Task<string> Tasks(string action, Guid? id = null, string? title = null, string? instruction = null, string? kind = null, string? at = null,
        string? every = null, string? time = null, string? weekdays = null, int? hours = null, string? level = null, string? template = null,
        string? options = null, CancellationToken ct = default) =>
        Safe(async () =>
        {
            var owner = Owner();
            var actor = Actor(owner);
            var opts = ParseOptions(options);
            switch ((action ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "list":
                    return Serialize(await mako.TasksAsync(actor, ct));
                case "authors":
                    return Serialize(await services.GetRequiredService<solvace.prform.Mako.PrInbox>().AuthorsAsync(owner, ct));
                case "templates":
                    return Serialize((await mako.SuggestionsAsync(actor, ct)).Templates.Select(t => new { t.Key, t.Title, t.Description, t.ScheduleText, t.Active, t.Recommended }));
                case "create" when !string.IsNullOrWhiteSpace(template):
                {
                    var activated = await mako.ActivateTemplateAsync(actor, template, ct);
                    return Serialize(opts is null ? activated : await mako.SetTaskOptionsAsync(actor, activated.Id, opts, ct));
                }
                case "update" when opts is not null && title is null && instruction is null && kind is null && at is null && every is null
                                   && time is null && weekdays is null && hours is null && level is null:
                    return Serialize(await mako.SetTaskOptionsAsync(actor, id ?? throw new DomainException("Informe o id."), opts, ct));
                case "create":
                case "update":
                {
                    var now = DateTimeOffset.UtcNow;
                    MakoSchedule? schedule = at is null && every is null && time is null && weekdays is null && hours is null
                        ? null
                        : new MakoSchedule { At = ScheduleTime.ParseRaw(at, now), Every = every, Time = time, Weekdays = weekdays, Hours = hours };
                    var isCreate = action.Trim().Equals("create", StringComparison.OrdinalIgnoreCase);
                    var input = new MakoTaskInput { Title = title, Instruction = instruction, Kind = kind ?? (at is not null ? MakoValues.TaskKind.Once : null),
                        Schedule = schedule, Level = level, Enabled = isCreate ? true : null };
                    if (action.Trim().Equals("create", StringComparison.OrdinalIgnoreCase))
                    {
                        input.Kind ??= MakoValues.TaskKind.Recurring;
                        if (input.Schedule is null) throw new DomainException("Informe quando: at (uma vez) ou every/time (recorrente).");
                    }
                    var saved = await mako.SaveTaskAsync(actor, action.Trim().Equals("update", StringComparison.OrdinalIgnoreCase) ? id ?? throw new DomainException("Informe o id.") : null, input, ct);
                    return Serialize(opts is null ? saved : await mako.SetTaskOptionsAsync(actor, saved.Id, opts, ct));
                }
                case "enable":
                case "disable":
                    return Serialize(await mako.ToggleTaskAsync(actor, id ?? throw new DomainException("Informe o id."), action.Trim().Equals("enable", StringComparison.OrdinalIgnoreCase), ct));
                case "delete":
                    await mako.DeleteTaskAsync(actor, id ?? throw new DomainException("Informe o id."), ct);
                    return "Apagada.";
                case "skip":
                    return Serialize(await mako.SkipTaskAsync(actor, id ?? throw new DomainException("Informe o id."), ct));
                case "run":
                    return Serialize(await mako.RunNowAsync(actor, id ?? throw new DomainException("Informe o id."), services.GetService<IMakoRadar>(), ct));
                default:
                    throw new DomainException("action: list | templates | create | update | enable | disable | delete | run | skip.");
            }
        });

    [McpServerTool(Name = "prmake_mako_task_result")]
    [Description("Registra o resultado de uma tarefa agendada que voce acabou de fazer (run = o numero da execucao no contexto, summary = o que foi feito em 1-3 linhas).")]
    public Task<string> TaskResult(long run, string summary, CancellationToken ct = default) =>
        Safe(async () => Serialize(await mako.TaskResultAsync(Owner(), run, summary, ct)));

    [McpServerTool(Name = "prmake_mako_history", ReadOnly = true)]
    [Description("Mensagens antigas da conversa do Mako (o contexto so traz as ultimas). before = numero da mensagem (le as anteriores a ela), take ate 40.")]
    public Task<string> History(int? before = null, int take = 20, CancellationToken ct = default) =>
        Safe(() => mako.HistoryMarkdownAsync(Owner(), before, take, ct));

    [McpServerTool(Name = "prmake_mako_permissions")]
    [Description("Permissoes dos dispositivos da pessoa. action: list | report. report (so para a MAQUINA do executor, depois de conferir de verdade): " +
                 "device (nome da maquina), label, permissions = JSON {\"calendar\":\"granted|denied|prompt|unavailable\", \"contacts\":..., \"outlook\":..., " +
                 "\"files-machine\":..., \"browser\":...}. Nunca marque 'granted' sem ter conseguido ler.")]
    public Task<string> Permissions(string action, string? device = null, string? label = null, string? permissions = null, CancellationToken ct = default) =>
        Safe(async () =>
        {
            var owner = Owner();
            switch ((action ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "list":
                    return Serialize(await mako.PermissionsAsync(owner, ct));
                case "report":
                    var map = string.IsNullOrWhiteSpace(permissions)
                        ? throw new DomainException("Informe as permissions (JSON).")
                        : JsonSerializer.Deserialize<Dictionary<string, string>>(permissions) ?? [];
                    return Serialize(await mako.ReportPermissionsAsync(owner, device ?? throw new DomainException("Informe o device."),
                        MakoValues.PermissionScope.Machine, label ?? device, map.Select(p => (p.Key, p.Value)).ToList(), ct));
                default:
                    throw new DomainException("action: list | report.");
            }
        });

    [McpServerTool(Name = "prmake_mako_connectors", ReadOnly = true)]
    [Description("Conectores do Mako (Outlook, Calendario, Contatos, Navegador): quais a pessoa ligou e se a permissao da maquina ja foi dada. " +
                 "So use um conector ligado; desligado ou sem permissao = diga como ligar (aba Conectores / Permissoes do Mako).")]
    public Task<string> Connectors(CancellationToken ct = default) =>
        Safe(async () => Serialize(await mako.ConnectorsAsync(Actor(Owner()), ct)));

    // ── Internos ─────────────────────────────────────────────────────────────────────────────────

    private ClaimsPrincipal User => http.HttpContext?.User ?? new ClaimsPrincipal();

    /// <summary>A dona: a do token do Mako; sem token de caso, quem chama; token de outro caso → recusado.</summary>
    private Guid Owner()
    {
        if (CaseClaims.CardOf(User) is { } card)
            return MakoKey.TryParse(card, out var owner)
                ? owner
                : throw new ExecutionForbiddenException("As ferramentas do Mako são da conversa do Mako.");
        return Guid.TryParse(User.FindFirst("ExternalId")?.Value, out var me) && me != Guid.Empty
            ? me
            : throw new ExecutionForbiddenException("Sem usuário identificado.");
    }

    private MakoActor Actor(Guid owner) =>
        new(owner, User.FindFirst(ClaimTypes.Name)?.Value ?? "Usuário", DeskRoles.Of(User));

    private static async Task<string> Safe(Func<Task<string>> body)
    {
        try
        {
            return await body();
        }
        catch (Exception e) when (e is DomainException or ExecutionPlanNotFoundException or ExecutionForbiddenException or ExecutionPlanConcurrencyException
                                       or JsonException or MakoRadarException)
        {
            throw new McpException(e.Message, e);
        }
    }

    private static JsonElement? ParseWidget(string? widget)
    {
        if (string.IsNullOrWhiteSpace(widget)) return null;
        using var doc = JsonDocument.Parse(widget);
        return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : throw new DomainException("widget precisa ser um objeto JSON.");
    }

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);

    /// <summary>Opções da tarefa em JSON (filtros do monitor); null quando não veio.</summary>
    private static MakoTaskOptions? ParseOptions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<MakoTaskOptions>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new MakoTaskOptions(); }
        catch (JsonException e) { throw new DomainException($"options inválido: {e.Message}"); }
    }

    /// <summary>0129: a lista do import (JSON de objetos {text, kind, pinned} ou de textos).</summary>
    internal static List<(string? Text, string? Kind, bool Pinned)> ParseImportItems(string? items)
    {
        if (string.IsNullOrWhiteSpace(items)) throw new DomainException("Informe items (a lista que a pessoa confirmou).");
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(items);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) throw new DomainException("items deve ser uma lista JSON.");
            var list = new List<(string?, string?, bool)>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind == System.Text.Json.JsonValueKind.String) { list.Add((e.GetString(), null, false)); continue; }
                if (e.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                string? Str(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
                var pin = e.TryGetProperty("pinned", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.True;
                list.Add((Str("text"), Str("kind"), pin));
            }
            return list;
        }
        catch (System.Text.Json.JsonException) { throw new DomainException("items não é um JSON válido."); }
    }
}
