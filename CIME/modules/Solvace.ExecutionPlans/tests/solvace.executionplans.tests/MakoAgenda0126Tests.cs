using solvace.executionplans.domain.Entities;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>0126: agenda ao vivo do Mako — o que mudou entre duas fotos e os avisos de 1 h antes (sem IA).</summary>
public class MakoAgenda0126Tests
{
    // Quinta, 10/12/2026 09:00 em Brasília.
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-10T12:00:00Z");
    private static DateTimeOffset Br(string local) => DateTimeOffset.Parse(local + "-03:00").ToUniversalTime();

    private static MakoAgendaEvent Ev(string id, string title, string start, int minutes = 30, string status = "ok") => new()
    {
        Id = id, Title = title, Start = Br(start), End = Br(start).AddMinutes(minutes), Status = status, Location = "Teams"
    };

    [Fact]
    public void First_snapshot_is_the_baseline()
    {
        Assert.Empty(MakoAgenda.Diff(null, [Ev("a", "Daily", "2026-12-10T10:30:00")], Now));
    }

    [Fact]
    public void New_removed_renamed_and_cancelled()
    {
        var before = new List<MakoAgendaEvent>
        {
            Ev("d@1", "Daily - Sustain", "2026-12-10T10:30:00"),
            Ev("r@1", "Retro", "2026-12-11T17:00:00"),
            Ev("x@1", "Discovery", "2026-12-12T15:00:00"),
            Ev("p@1", "Planning", "2026-12-12T09:00:00"),
        };
        var after = new List<MakoAgendaEvent>
        {
            Ev("d@1", "Daily - Sustain", "2026-12-10T10:30:00"),
            Ev("r@1", "Retro", "2026-12-11T17:00:00", status: "cancelled"),
            Ev("p@1", "Planning da sprint", "2026-12-12T09:00:00"),
            Ev("n@1", "Kickoff Gerdau", "2026-12-11T14:00:00"),
        };
        var changes = MakoAgenda.Diff(before, after, Now);
        Assert.Equal(new[] { "added:Kickoff Gerdau", "cancelled:Retro", "renamed:Planning da sprint", "removed:Discovery" },
            changes.Select(c => $"{c.Kind}:{c.Event.Title}").ToArray());
    }

    [Fact]
    public void A_moved_occurrence_is_a_change_of_time_not_new_plus_removed()
    {
        // A ocorrência remarcada chega com outro id (o id leva o horário).
        var before = new List<MakoAgendaEvent> { Ev("d@1030", "Daily - Sustain", "2026-12-11T10:30:00") };
        var after = new List<MakoAgendaEvent> { Ev("d@1100", "Daily - Sustain", "2026-12-11T11:00:00") };
        var c = Assert.Single(MakoAgenda.Diff(before, after, Now));
        Assert.Equal(MakoAgenda.Moved, c.Kind);
        var (title, body, _, prio) = MakoAgenda.Describe(c, Now);
        Assert.Equal("Mudou de horário: Daily - Sustain", title);
        Assert.Equal("De amanhã às 10:30 para amanhã às 11:00 · Teams.", body);
        Assert.Equal(MakoPriority.High, prio);
    }

    [Fact]
    public void Past_meetings_are_ignored()
    {
        var before = new List<MakoAgendaEvent> { Ev("o@1", "Ontem", "2026-12-09T10:00:00") };
        Assert.Empty(MakoAgenda.Diff(before, [], Now));
    }

    [Fact]
    public void Remind_one_hour_before_once_and_not_cancelled_or_all_day()
    {
        var state = new MakoAgendaState
        {
            Events =
            [
                Ev("d@1", "Daily - Sustain", "2026-12-10T09:45:00"),
                Ev("c@1", "Cancelado: Sync", "2026-12-10T09:30:00"),
                Ev("l@1", "Mais tarde", "2026-12-10T11:30:00"),
                new MakoAgendaEvent { Id = "f@1", Title = "Feriado", Start = Br("2026-12-10T09:30:00"), End = Br("2026-12-10T23:59:00"), AllDay = true }
            ]
        };
        var due = MakoAgenda.DueReminders(state, Now);
        Assert.Equal(["d@1"], due.Select(e => e.Id).ToArray());
        state.Reminded.Add("d@1");
        Assert.Empty(MakoAgenda.DueReminders(state, Now));
    }

    [Fact]
    public void Normalize_drops_bad_rows_and_repeats()
    {
        var list = MakoAgenda.Normalize(
        [
            Ev("a", "B", "2026-12-11T10:00:00"), Ev("a", "B", "2026-12-11T10:00:00"), Ev("", "sem id", "2026-12-11T10:00:00"),
            Ev("z", "A", "2026-12-10T08:00:00")
        ]);
        Assert.Equal(new[] { "z", "a" }, list.Select(e => e.Id).ToArray());
    }

    [Fact]
    public void State_round_trips_as_json()
    {
        var s = new MakoAgendaState { SyncedAt = Now, Host = "mac-alex", Events = [Ev("a", "Daily", "2026-12-10T10:30:00")], Reminded = ["a"] };
        var back = MakoAgenda.Read(MakoAgenda.Write(s));
        Assert.Equal("mac-alex", back.Host);
        Assert.Equal("Daily", back.Events.Single().Title);
        Assert.Equal(["a"], back.Reminded);
        Assert.Empty(MakoAgenda.Read("lixo").Events);
    }
}
