using System.Globalization;
using solvace.executionplans.domain.Responses;

namespace solvace.executionplans.domain.Entities;

/// <summary>0114: unidades da recorrência de um item de trabalho.</summary>
public static class WorkRecurrenceUnit
{
    public const string Minute = "minute";
    public const string Hour = "hour";
    public const string Day = "day";
    public const string Week = "week";
    public const string Month = "month";

    public static readonly IReadOnlyList<string> All = [Minute, Hour, Day, Week, Month];

    /// <summary>Normaliza (aceita plural, pt-BR e abreviações). Inválida → <see cref="DomainException"/>.</summary>
    public static string Normalize(string? unit)
    {
        var u = (unit ?? string.Empty).Trim().ToLowerInvariant();
        return u switch
        {
            "minute" or "minutes" or "min" or "m" or "minuto" or "minutos" => Minute,
            "hour" or "hours" or "h" or "hora" or "horas" or "hourly" => Hour,
            "day" or "days" or "d" or "dia" or "dias" or "daily" or "diario" or "diaria" => Day,
            "week" or "weeks" or "w" or "semana" or "semanas" or "weekly" or "semanal" => Week,
            "month" or "months" or "mes" or "mês" or "meses" or "monthly" or "mensal" => Month,
            _ => throw new DomainException($"Unidade de recorrência inválida: '{unit}' (use minute, hour, day, week ou month)."),
        };
    }
}

/// <summary>
/// 0114: regra de recorrência de um item de trabalho — "a cada <see cref="Every"/> <see cref="Unit"/>", a partir do
/// horário da primeira execução (a âncora), com dias da semana opcionais (semana) e fim opcional (data ou número de
/// execuções). As ocorrências saem da âncora (sem acumular atraso): minuto/hora somam tempo; dia/semana/mês andam no
/// calendário de Brasília mantendo a hora da âncora (mês curto → último dia do mês).
/// </summary>
public sealed record WorkRecurrence
{
    /// <summary>Menor intervalo aceito — cada execução abre uma sessão no executor.</summary>
    public static readonly TimeSpan MinPeriod = TimeSpan.FromMinutes(5);
    public const int MaxEvery = 999;
    public const int MaxRunsLimit = 10_000;

    public string Unit { get; }
    public int Every { get; }
    /// <summary>Semana: dias em que roda (vazio = o dia da semana da âncora).</summary>
    public IReadOnlyList<DayOfWeek> Days { get; }
    /// <summary>Não roda depois disto (UTC). Null = sem fim.</summary>
    public DateTimeOffset? Until { get; }
    /// <summary>Encerra depois de tantas execuções. Null = sem limite.</summary>
    public int? MaxRuns { get; }

    public WorkRecurrence(string? unit, int every, IEnumerable<DayOfWeek>? days = null, DateTimeOffset? until = null, int? maxRuns = null)
    {
        Unit = WorkRecurrenceUnit.Normalize(unit);
        if (every < 1 || every > MaxEvery)
            throw new DomainException($"Informe de quanto em quanto tempo repete: de 1 a {MaxEvery}.");
        Every = every;
        if (Unit is WorkRecurrenceUnit.Minute && every < MinPeriod.TotalMinutes)
            throw new DomainException($"O menor intervalo é de {MinPeriod.TotalMinutes:0} minutos — cada execução abre uma sessão no executor.");
        Days = Unit == WorkRecurrenceUnit.Week
            ? (days ?? []).Distinct().OrderBy(d => ((int)d + 6) % 7).ToList()
            : [];
        Until = until?.ToUniversalTime();
        if (maxRuns is { } m && (m < 1 || m > MaxRunsLimit))
            throw new DomainException($"Número de execuções inválido: de 1 a {MaxRunsLimit}.");
        MaxRuns = maxRuns;
    }

    /// <summary>Regra a partir do que veio da tela/MCP (fim em ISO-8601; sem fuso = Brasília).</summary>
    public static WorkRecurrence From(Requests.WorkRecurrenceInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        var until = ScheduleTime.ParseRaw(input.Until, now);
        if (until is { } u && u < now)
            throw new DomainException($"O fim da recorrência ({ScheduleTime.Format(u)}) já passou.");
        return new WorkRecurrence(input.Unit, input.Every ?? 1, input.Days?.Where(d => !string.IsNullOrWhiteSpace(d)).Select(ParseDay),
            until, input.MaxRuns);
    }

    /// <summary>Intervalo aproximado (para a primeira execução padrão: daqui a um intervalo).</summary>
    public TimeSpan Period => Unit switch
    {
        WorkRecurrenceUnit.Minute => TimeSpan.FromMinutes(Every),
        WorkRecurrenceUnit.Hour => TimeSpan.FromHours(Every),
        WorkRecurrenceUnit.Day => TimeSpan.FromDays(Every),
        WorkRecurrenceUnit.Week => TimeSpan.FromDays(7 * Every),
        _ => TimeSpan.FromDays(30 * Every),
    };

    /// <summary>Primeira execução padrão: daqui a um intervalo (no máximo 1 dia), no minuto cheio.</summary>
    public DateTimeOffset DefaultFirst(DateTimeOffset now)
    {
        var at = now + (Period < TimeSpan.FromDays(1) ? Period : TimeSpan.FromDays(1));
        return new DateTimeOffset(at.Year, at.Month, at.Day, at.Hour, at.Minute, 0, at.Offset);
    }

    /// <summary>
    /// Primeira ocorrência no horário da âncora ou depois dele (com dias da semana, o primeiro dia marcado a partir da âncora,
    /// na hora dela).
    /// </summary>
    public DateTimeOffset First(DateTimeOffset anchor) => NextAfter(anchor, anchor - TimeSpan.FromSeconds(1));

    /// <summary>A próxima ocorrência estritamente depois de <paramref name="after"/>.</summary>
    public DateTimeOffset NextAfter(DateTimeOffset anchor, DateTimeOffset after)
    {
        var a = anchor.ToUniversalTime();
        switch (Unit)
        {
            case WorkRecurrenceUnit.Minute:
            case WorkRecurrenceUnit.Hour:
            {
                var step = Unit == WorkRecurrenceUnit.Minute ? TimeSpan.FromMinutes(Every) : TimeSpan.FromHours(Every);
                if (after < a) return a;
                var k = (long)Math.Floor((after - a).Ticks / (double)step.Ticks) + 1;
                var next = a + TimeSpan.FromTicks(step.Ticks * k);
                return next > after ? next : next + step;
            }
            case WorkRecurrenceUnit.Day:
            {
                var local = Local(a);
                if (after < a) return a;
                var days = (long)Math.Floor((Local(after).Date - local.Date).TotalDays / Every) * Every;
                for (var i = 0; i < 4; i++, days += Every)
                {
                    var candidate = Utc(local.AddDays(days));
                    if (candidate > after) return candidate;
                }
                return Utc(local.AddDays(days));
            }
            case WorkRecurrenceUnit.Week:
                return Days.Count == 0 ? NextWeekly(a, after) : NextOnDays(a, after);
            default:
            {
                var local = Local(a);
                if (after < a) return a;
                var la = Local(after);
                var months = Math.Max(0, ((la.Year - local.Year) * 12 + la.Month - local.Month) / Every * Every - Every);
                for (var i = 0; i < 6; i++, months += Every)
                {
                    var candidate = Utc(local.AddMonths(months));
                    if (candidate > after) return candidate;
                }
                return Utc(local.AddMonths(months));
            }
        }
    }

    private DateTimeOffset NextWeekly(DateTimeOffset a, DateTimeOffset after)
    {
        if (after < a) return a;
        var local = Local(a);
        var step = 7 * Every;
        var days = (long)Math.Floor((Local(after).Date - local.Date).TotalDays / step) * step;
        for (var i = 0; i < 4; i++, days += step)
        {
            var candidate = Utc(local.AddDays(days));
            if (candidate > after) return candidate;
        }
        return Utc(local.AddDays(days));
    }

    /// <summary>Semana com dias marcados: a cada <see cref="Every"/> semanas (contadas da semana da âncora, de segunda a domingo).</summary>
    private DateTimeOffset NextOnDays(DateTimeOffset a, DateTimeOffset after)
    {
        var local = Local(a);
        var anchorMonday = local.Date.AddDays(-(((int)local.DayOfWeek + 6) % 7));
        var from = after < a ? a : after;
        var day = Local(from).Date;
        // Pula direto para perto da data pedida e procura até 2 ciclos completos à frente.
        for (var i = 0; i < 7 * Every * 2 + 8; i++, day = day.AddDays(1))
        {
            if (!Days.Contains(day.DayOfWeek)) continue;
            var week = (long)Math.Floor((day - anchorMonday).TotalDays / 7);
            if (week < 0 || week % Every != 0) continue;
            var candidate = Utc(day + local.TimeOfDay);
            if (candidate >= a && candidate > after) return candidate;
        }
        throw new DomainException("Não achei a próxima data da recorrência — confira os dias da semana.");
    }

    /// <summary>Acabou: a ocorrência passou do fim ou já fez as execuções combinadas.</summary>
    public bool Ended(DateTimeOffset occurrence, int runs) =>
        Until is { } u && occurrence > u || MaxRuns is { } m && runs >= m;

    /// <summary>"A cada 2 horas", "Todo dia às 08:00", "Toda seg, qua e sex às 08:00", "Todo mês no dia 5 às 08:00".</summary>
    public string Describe(DateTimeOffset anchor)
    {
        var local = Local(anchor.ToUniversalTime());
        var hm = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        var text = Unit switch
        {
            WorkRecurrenceUnit.Minute => $"A cada {Every} minutos",
            WorkRecurrenceUnit.Hour => Every == 1 ? "A cada hora" : $"A cada {Every} horas",
            WorkRecurrenceUnit.Day => Every == 1 ? $"Todo dia às {hm}" : $"A cada {Every} dias às {hm}",
            WorkRecurrenceUnit.Week when Days.Count > 0 && IsWeekdays(Days) && Every == 1 => $"Todo dia útil às {hm}",
            WorkRecurrenceUnit.Week when Days.Count > 0 =>
                (Every == 1 ? "Toda " : $"A cada {Every} semanas, ") + JoinDays(Days) + $" às {hm}",
            WorkRecurrenceUnit.Week => (Every == 1 ? $"Toda {DayName(local.DayOfWeek)}" : $"A cada {Every} semanas ({DayName(local.DayOfWeek)})") + $" às {hm}",
            _ => (Every == 1 ? "Todo mês" : $"A cada {Every} meses") + $" no dia {local.Day} às {hm}",
        };
        if (MaxRuns is { } m) text += $", {m} {(m == 1 ? "vez" : "vezes")}";
        if (Until is { } u) text += $", até {ScheduleTime.Format(u)}";
        return text;
    }

    private static bool IsWeekdays(IReadOnlyList<DayOfWeek> days) =>
        days.Count == 5 && !days.Contains(DayOfWeek.Saturday) && !days.Contains(DayOfWeek.Sunday);

    private static string JoinDays(IReadOnlyList<DayOfWeek> days)
    {
        var names = days.Select(DayName).ToList();
        return names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " e " + names[^1];
    }

    public static string DayName(DayOfWeek d) => d switch
    {
        DayOfWeek.Monday => "seg",
        DayOfWeek.Tuesday => "ter",
        DayOfWeek.Wednesday => "qua",
        DayOfWeek.Thursday => "qui",
        DayOfWeek.Friday => "sex",
        DayOfWeek.Saturday => "sáb",
        _ => "dom",
    };

    /// <summary>"mon"/"seg"/"1" → dia da semana (0/7 = domingo).</summary>
    public static DayOfWeek ParseDay(string? value)
    {
        var v = (value ?? string.Empty).Trim().ToLowerInvariant().TrimEnd('.');
        return v switch
        {
            "mon" or "monday" or "seg" or "segunda" or "segunda-feira" or "1" => DayOfWeek.Monday,
            "tue" or "tuesday" or "ter" or "terca" or "terça" or "terça-feira" or "terca-feira" or "2" => DayOfWeek.Tuesday,
            "wed" or "wednesday" or "qua" or "quarta" or "quarta-feira" or "3" => DayOfWeek.Wednesday,
            "thu" or "thursday" or "qui" or "quinta" or "quinta-feira" or "4" => DayOfWeek.Thursday,
            "fri" or "friday" or "sex" or "sexta" or "sexta-feira" or "5" => DayOfWeek.Friday,
            "sat" or "saturday" or "sab" or "sáb" or "sabado" or "sábado" or "6" => DayOfWeek.Saturday,
            "sun" or "sunday" or "dom" or "domingo" or "0" or "7" => DayOfWeek.Sunday,
            _ => throw new DomainException($"Dia da semana inválido: '{value}' (use mon, tue, wed, thu, fri, sat, sun)."),
        };
    }

    /// <summary>Código curto gravado/devolvido ("mon").</summary>
    public static string DayCode(DayOfWeek d) => d.ToString()[..3].ToLowerInvariant();

    private static DateTime Local(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, CardSituation.Brasilia).DateTime;

    private static DateTimeOffset Utc(DateTime local)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, CardSituation.Brasilia.GetUtcOffset(unspecified)).ToUniversalTime();
    }
}
