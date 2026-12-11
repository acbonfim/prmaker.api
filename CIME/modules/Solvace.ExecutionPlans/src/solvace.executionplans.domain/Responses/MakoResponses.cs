using System.Text.Json;
using solvace.executionplans.domain.Entities;

namespace solvace.executionplans.domain.Responses;

/// <summary>0123: estado do botão do Mako (anima quando há novidade).</summary>
public sealed class MakoStateResponse
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = MakoValues.Name;
    /// <summary>Mensagens do Mako na conversa que a pessoa ainda não viu.</summary>
    public int Unread { get; set; }
    /// <summary>Itens do feed não lidos.</summary>
    public int FeedUnread { get; set; }
    public int SuggestionsOpen { get; set; }
    public bool Working { get; set; }
    /// <summary>O que o Mako está fazendo agora (rótulo do executor, ex.: "Lendo o calendário") — vai embaixo do mascote.</summary>
    public string? Activity { get; set; }
    public DateTimeOffset? LastMessageAt { get; set; }
    public string Profile { get; set; } = MakoCatalog.Dev;
    public List<string> Roles { get; set; } = [];
    public int ActiveTasks { get; set; }
    public DateTimeOffset? NextRunAt { get; set; }
}

public sealed record MakoFeedItemResponse(Guid Id, string Kind, string? Icon, string Title, string? Body, string? Card, string? Link,
    JsonElement? Widget, bool Liked, DateTimeOffset? ReadAt, string? Status, string? Action, Guid? TaskId, long? RunId, DateTimeOffset CreatedAt,
    int Priority, DateTimeOffset BumpedAt, int Bumps, DateTimeOffset? ResolvedAt, bool Dismissed, bool Highlight, string? Signature = null,
    string? Digest = null, bool DigestPending = false)
{
    public static MakoFeedItemResponse From(MakoFeedItem f) => From(f, DateTimeOffset.UtcNow);

    public static MakoFeedItemResponse From(MakoFeedItem f, DateTimeOffset now) => new(f.Id, f.Kind, f.Icon, f.Title, f.Body, f.Card, f.Link,
        ParseWidget(f.WidgetJson), f.Liked, f.ReadAt, f.Status, f.Action, f.TaskId, f.RunId, f.CreatedAt, f.Priority, f.BumpedAt, f.Bumps,
        f.ResolvedAt, f.DismissedAt is not null, f.IsHighlight(now), f.Signature, f.Digest, f.DigestPending(now));

    private static JsonElement? ParseWidget(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch (JsonException) { return null; }
    }
}

public sealed record MakoTaskRunResponse(long Id, Guid TaskId, string TaskTitle, string Trigger, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt,
    string Status, string? Summary, int Findings, Guid? RequestId, string? Model, decimal? CostUsd)
{
    public static MakoTaskRunResponse From(MakoTaskRun r) => new(r.Id, r.TaskId, r.TaskTitle, r.Trigger, r.StartedAt, r.FinishedAt, r.Status, r.Summary,
        r.Findings, r.RequestId, r.Model, r.CostUsd);
}

public sealed record MakoTaskResponse(Guid Id, string Title, string Instruction, string Kind, MakoSchedule Schedule, string Level, bool Enabled,
    DateTimeOffset? NextRunAt, DateTimeOffset? LastRunAt, string? LastStatus, int RunCount, string? TemplateKey, bool Running, bool ServerSide,
    string ScheduleText, DateTimeOffset CreatedAt, MakoTaskOptions Options, string? Filters = null)
{
    public static MakoTaskResponse From(MakoTask t) => new(t.Id, t.Title, t.Instruction, t.Kind, t.Schedule, t.Level, t.Enabled, t.NextRunAt,
        t.LastRunAt, t.LastStatus, t.RunCount, t.TemplateKey, t.ActiveRequestId is not null, t.Kind == MakoValues.TaskKind.Monitor,
        MakoScheduleText.Of(t), t.CreatedAt, t.Options(), t.Options().Describe());
}

public sealed record MakoTemplateResponse(string Key, string Icon, string Title, string Description, string Kind, string Every, string? Time,
    int? Hours, string Level, IReadOnlyList<string> Roles, bool Recommended, Guid? TaskId, bool Active, string ScheduleText);

public sealed class MakoSuggestionsResponse
{
    public List<MakoTemplateResponse> Templates { get; set; } = [];
    public List<MakoFeedItemResponse> Suggestions { get; set; } = [];
}

public sealed record MakoConnectorResponse(string Key, string Name, string Icon, string Description, bool Enabled, string Status,
    IReadOnlyList<string> Needs, DateTimeOffset? LastUsedAt, string? Detail = null, DateTimeOffset? SyncedAt = null);

public sealed record MakoMemoryResponse(Guid Id, string Text, string Kind, bool Pinned, string Source, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static MakoMemoryResponse From(MakoMemory m) => new(m.Id, m.Text, m.Kind, m.Pinned, m.Source, m.CreatedAt, m.UpdatedAt);
}

public sealed record MakoPermissionDefResponse(string Key, string Name, string Icon, string Scope, string Description);

public sealed record MakoPermissionValue(string Key, string State, DateTimeOffset ChangedAt);

public sealed record MakoDeviceResponse(string Device, string Scope, string Label, List<MakoPermissionValue> Permissions, DateTimeOffset SeenAt);

public sealed class MakoPermissionsResponse
{
    public List<MakoPermissionDefResponse> Catalog { get; set; } = [];
    public List<MakoDeviceResponse> Devices { get; set; } = [];
}

/// <summary>0123: o que o Mako acompanha — tarefas ativas, últimas execuções e o uso agregado (markdown do host).</summary>
public sealed class MakoTrackingResponse
{
    public List<MakoTaskResponse> Tasks { get; set; } = [];
    public List<MakoTaskRunResponse> Runs { get; set; } = [];
    public List<MakoUsageDay> Days { get; set; } = [];
}

public sealed class MakoUsageDay
{
    public string Day { get; set; } = string.Empty;
    public List<MakoUsageCount> Screens { get; set; } = [];
    public List<MakoUsageCount> Actions { get; set; } = [];
    public List<string> Cards { get; set; } = [];
    public int ActiveMinutes { get; set; }
}

public sealed record MakoUsageCount(string Name, int Count);

/// <summary>
/// 0123: achado de um monitor (servidor, sem IA). Assinatura = o que torna o achado único (o mesmo achado não vira outro item:
/// o existente volta para a frente). <paramref name="Widget"/>: cartão próprio (ex.: o PR com repositório/número/destino).
/// </summary>
/// <param name="Revision">Versão do achado (ex.: o comentário da menção). Mudou → é novidade: o item volta para a frente, não lido.</param>
/// <param name="At">Quando a versão aconteceu: revisão mais antiga que a última volta do item não traz o item de novo.</param>
/// <param name="Event">
/// Acontecimento (menção, resposta, card de retorno), não situação: entra uma vez e só volta com revisão nova — nunca pelo
/// tempo da prioridade.
/// </param>
public sealed record MakoFinding(string Signature, string Card, string Title, string? Detail, int Priority = MakoPriority.Normal,
    object? Widget = null, string? Link = null, string? Action = null, string? Revision = null, DateTimeOffset? At = null,
    bool Event = false);

/// <summary>0123: o feed — "Em destaque" (o que importa agora) e o resto pela ordem de entrada/volta.</summary>
public sealed class MakoFeedResponse
{
    public List<MakoFeedItemResponse> Highlights { get; set; } = [];
    public List<MakoFeedItemResponse> Items { get; set; } = [];
}

/// <summary>0123: agenda em texto ("Dias úteis às 08:30", "A cada 2 h", "Amanhã 08:00").</summary>
public static class MakoScheduleText
{
    private static readonly string[] Days = ["dom", "seg", "ter", "qua", "qui", "sex", "sáb"];

    public static string Of(MakoTask t) => t.IsDigest ? "Quando chega um aviso de card ou PR" : t.Kind == MakoValues.TaskKind.Once
        ? t.At is { } at ? "Uma vez, " + ScheduleTime.Format(at) : "Uma vez"
        : Of(t.Every, t.Time, t.Weekdays, t.Hours);

    public static string Of(string? every, string? time, string? weekdays, int? hours) => every switch
    {
        MakoValues.Every.Hours => hours == 1 ? "A cada 1 hora" : $"A cada {hours} horas",
        MakoValues.Every.Weekdays => $"Dias úteis às {time}",
        MakoValues.Every.Weekly => $"Toda {string.Join(", ", (weekdays ?? "1").Split(',').Select(d => int.TryParse(d, out var n) && n is >= 0 and <= 6 ? Days[n] : d))} às {time}",
        MakoValues.Every.Daily => $"Todo dia às {time}",
        _ => "—"
    };
}

/// <summary>0124: consumo do Mako (pedidos do executor na conversa MAKO-…): total, por dia, por nível, por modelo e — na Governança — por pessoa.</summary>
public sealed class MakoUsageResponse
{
    public int Days { get; set; }
    public decimal TotalUsd { get; set; }
    public int Requests { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public List<MakoUsageBucket> ByDay { get; set; } = [];
    public List<MakoUsageBucket> ByLevel { get; set; } = [];
    public List<MakoUsageBucket> ByModel { get; set; } = [];
    public List<MakoUsagePerson> People { get; set; } = [];
}

public sealed record MakoUsageBucket(string Key, decimal Usd, int Requests, long InputTokens, long OutputTokens);

public sealed record MakoUsagePerson(Guid UserId, string Name, decimal Usd, int Requests, long InputTokens, long OutputTokens, DateTimeOffset LastAt);

/// <summary>
/// 0124: de quem receber os PRs para revisar — quem abriu PR pelo PRMake, os autores dos PRs abertos agora nos repositórios do
/// time (inclusive direto no GitHub) e as pessoas com login do GitHub conhecido. <c>UserId</c> null = só o login (o PRMake não
/// sabe quem é): o filtro vai em <c>prAuthorLogins</c>. <c>Open</c> = PRs abertos agora; <c>Prs</c> = pelo PRMake em 90 dias.
/// </summary>
public sealed record MakoPrAuthor(Guid? UserId, string? Login, string Name, int Prs, int Open, DateTimeOffset? LastAt);
