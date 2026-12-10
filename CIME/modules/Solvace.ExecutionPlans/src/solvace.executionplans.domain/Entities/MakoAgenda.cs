using System.Globalization;
using System.Text.Json;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.domain.Entities;

/// <summary>0126: uma ocorrência da agenda (o que o <c>agenda.sh</c> da máquina devolve). <c>Id</c> = evento + início da ocorrência.</summary>
public sealed class MakoAgendaEvent
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    public bool AllDay { get; set; }
    public string? Location { get; set; }
    public string? Calendar { get; set; }
    /// <summary>ok | cancelled.</summary>
    public string Status { get; set; } = "ok";

    public bool Cancelled => string.Equals(Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                             || Title.StartsWith("Cancelado:", StringComparison.OrdinalIgnoreCase)
                             || Title.StartsWith("Canceled:", StringComparison.OrdinalIgnoreCase)
                             || Title.StartsWith("Cancelled:", StringComparison.OrdinalIgnoreCase);
}

/// <summary>0126: a última foto da agenda (próximos 7 dias) que o vigia do executor mandou, e os avisos de "1 h antes" já dados.</summary>
public sealed class MakoAgendaState
{
    public DateTimeOffset? SyncedAt { get; set; }
    public string? Host { get; set; }
    public List<MakoAgendaEvent> Events { get; set; } = [];
    public List<string> Reminded { get; set; } = [];
    public string? Error { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset? ErrorAt { get; set; }
}

/// <summary>0126: uma mudança da agenda (vira aviso no feed).</summary>
public sealed record MakoAgendaChange(string Kind, MakoAgendaEvent Event, MakoAgendaEvent? Before);

/// <summary>
/// 0126: agenda ao vivo do Mako — sem IA. Compara a foto nova com a anterior (só o que ainda não acabou) e acha as reuniões que
/// começam em até 1 h e ainda não foram avisadas. A primeira foto não gera aviso (é a base).
/// </summary>
public static class MakoAgenda
{
    public const string Added = "added";
    public const string Removed = "removed";
    public const string Moved = "moved";
    public const string Renamed = "renamed";
    public const string Cancelled = "cancelled";

    /// <summary>Quanto antes avisar a reunião.</summary>
    public static readonly TimeSpan RemindBefore = TimeSpan.FromHours(1);
    /// <summary>Tamanho máximo da foto guardada.</summary>
    public const int MaxEvents = 400;
    /// <summary>De quanto em quanto tempo o vigia do executor confere a agenda.</summary>
    public const int SyncSeconds = 300;

    /// <summary>Normaliza a foto que chegou: sem id/título vazios, sem repetidos, ordenada, cortada.</summary>
    public static List<MakoAgendaEvent> Normalize(IEnumerable<MakoAgendaEvent>? events) =>
        (events ?? [])
            .Where(e => !string.IsNullOrWhiteSpace(e.Id) && e.End >= e.Start)
            .Select(e => new MakoAgendaEvent
            {
                Id = Clip(e.Id, 300), Title = Clip(string.IsNullOrWhiteSpace(e.Title) ? "(sem título)" : e.Title.Trim(), 200),
                Start = e.Start.ToUniversalTime(), End = e.End.ToUniversalTime(), AllDay = e.AllDay,
                Location = string.IsNullOrWhiteSpace(e.Location) ? null : Clip(e.Location.Trim(), 200),
                Calendar = string.IsNullOrWhiteSpace(e.Calendar) ? null : Clip(e.Calendar.Trim(), 100),
                Status = string.Equals(e.Status, "cancelled", StringComparison.OrdinalIgnoreCase) ? "cancelled" : "ok"
            })
            .DistinctBy(e => e.Id)
            .OrderBy(e => e.Start)
            .Take(MaxEvents)
            .ToList();

    /// <summary>
    /// O que mudou entre a foto anterior e a nova (só reuniões que ainda não acabaram). Sem foto anterior → nada (é a base).
    /// O mesmo evento recorrente remarcado chega com outro id: casa pelo título no mesmo dia (vira "mudou de horário").
    /// </summary>
    public static List<MakoAgendaChange> Diff(IReadOnlyList<MakoAgendaEvent>? before, IReadOnlyList<MakoAgendaEvent> after, DateTimeOffset now)
    {
        if (before is null) return [];
        var old = before.Where(e => e.End > now).ToDictionary(e => e.Id, StringComparer.Ordinal);
        var cur = after.Where(e => e.End > now).ToList();
        var changes = new List<MakoAgendaChange>();
        var matched = new HashSet<string>(StringComparer.Ordinal);
        var unmatched = new List<MakoAgendaEvent>();
        foreach (var e in cur)
        {
            if (!old.TryGetValue(e.Id, out var o)) { unmatched.Add(e); continue; }
            matched.Add(e.Id);
            if (e.Cancelled && !o.Cancelled) changes.Add(new MakoAgendaChange(Cancelled, e, o));
            else if (e.Start != o.Start || e.End != o.End) changes.Add(new MakoAgendaChange(Moved, e, o));
            else if (!string.Equals(e.Title, o.Title, StringComparison.Ordinal) && !e.Cancelled) changes.Add(new MakoAgendaChange(Renamed, e, o));
        }
        var gone = old.Values.Where(o => !matched.Contains(o.Id)).ToList();
        foreach (var e in unmatched)
        {
            // Ocorrência remarcada (o id leva o horário): mesmo título, mesmo dia → mudou de horário, não "nova + removida".
            var twin = gone.FirstOrDefault(o => string.Equals(o.Title, e.Title, StringComparison.Ordinal)
                                                && Local(o.Start).Date == Local(e.Start).Date);
            if (twin is not null)
            {
                gone.Remove(twin);
                changes.Add(new MakoAgendaChange(Moved, e, twin));
            }
            else if (!e.Cancelled)
                changes.Add(new MakoAgendaChange(Added, e, null));
        }
        foreach (var o in gone.Where(o => o.Start > now && !o.Cancelled))
            changes.Add(new MakoAgendaChange(Removed, o, null));
        return changes.OrderBy(c => c.Event.Start).ToList();
    }

    /// <summary>Reuniões que começam em até <see cref="RemindBefore"/> e ainda não foram avisadas (nem o dia todo, nem canceladas).</summary>
    public static List<MakoAgendaEvent> DueReminders(MakoAgendaState state, DateTimeOffset now) =>
        state.Events.Where(e => !e.AllDay && !e.Cancelled && e.Start > now && e.Start - now <= RemindBefore && !state.Reminded.Contains(e.Id))
            .OrderBy(e => e.Start).ToList();

    /// <summary>Texto da mudança (título, corpo e ícone do aviso).</summary>
    public static (string Title, string Body, string Icon, int Priority) Describe(MakoAgendaChange c, DateTimeOffset now)
    {
        var e = c.Event;
        var soon = e.Start - now <= TimeSpan.FromHours(24);
        var prio = soon ? MakoPriority.High : MakoPriority.Normal;
        return c.Kind switch
        {
            Added => ($"Reunião nova: {e.Title}", $"{When(e, now)}{Where(e)}.", "event_available", prio),
            Removed => ($"Saiu da agenda: {e.Title}", $"Estava marcada para {When(e, now)}.", "event_busy", prio),
            Cancelled => ($"Cancelada: {Clean(e.Title)}", $"Era {When(e, now)}.", "event_busy", prio),
            Moved => ($"Mudou de horário: {e.Title}", $"De {When(c.Before!, now)} para {When(e, now)}{Where(e)}.", "update", MakoPriority.High),
            Renamed => ($"Reunião renomeada: {e.Title}", $"Antes \"{c.Before!.Title}\" · {When(e, now)}.", "edit_calendar", MakoPriority.Normal),
            _ => (e.Title, When(e, now), "event", prio)
        };
    }

    /// <summary>"hoje às 10:30", "amanhã às 08:00", "sex 12/12 às 17:00" (Brasília).</summary>
    public static string When(MakoAgendaEvent e, DateTimeOffset now)
    {
        var s = Local(e.Start);
        var today = Local(now).Date;
        var day = s.Date == today ? "hoje" : s.Date == today.AddDays(1) ? "amanhã"
            : s.ToString("ddd dd/MM", new CultureInfo("pt-BR")).Replace(".", string.Empty);
        return e.AllDay ? $"{day} (dia todo)" : $"{day} às {s:HH\\:mm}";
    }

    private static string Where(MakoAgendaEvent e) => string.IsNullOrWhiteSpace(e.Location) ? string.Empty : $" · {e.Location}";

    private static string Clean(string title)
    {
        foreach (var p in new[] { "Cancelado:", "Canceled:", "Cancelled:" })
            if (title.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return title[p.Length..].Trim();
        return title;
    }

    private static DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, CardSituation.Brasilia);

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    public static MakoAgendaState Read(string? json)
    {
        if (string.IsNullOrEmpty(json)) return new MakoAgendaState();
        try { return JsonSerializer.Deserialize<MakoAgendaState>(json, Json) ?? new MakoAgendaState(); }
        catch (JsonException) { return new MakoAgendaState(); }
    }

    public static string Write(MakoAgendaState state) => JsonSerializer.Serialize(state, Json);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}
