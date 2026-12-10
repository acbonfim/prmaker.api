// 0124: lê os eventos do Calendar.app (todas as contas: iCloud, Exchange/Outlook, Google) entre FROM e TO — os simples que caem
// no intervalo e TODOS os recorrentes que começaram antes do fim (a regra é expandida no agenda_expand.py). Leitura em lote
// (uma chamada por propriedade por calendário) para não levar minutos em agendas grandes.
function run(argv) {
  const from = new Date(argv[0]), to = new Date(argv[1]);
  const Cal = Application('Calendar');
  const out = [];
  for (const c of Cal.calendars()) {
    let name = '', evs, s, e, t, r, l, a;
    try {
      name = c.name(); evs = c.events;
      s = evs.startDate(); e = evs.endDate(); t = evs.summary(); r = evs.recurrence(); l = evs.location(); a = evs.alldayEvent();
    } catch (err) { continue; }
    for (let i = 0; i < s.length; i++) {
      const st = s[i], en = e[i], rec = r[i] || '';
      if (!(st instanceof Date) || !(en instanceof Date)) continue;
      const base = { title: t[i] || '(sem título)', start: st.toISOString(), end: en.toISOString(), allDay: !!a[i], location: l[i] || '', calendar: name };
      if (!rec) {
        if (en > from && st < to) out.push(base);
      } else if (st < to) {
        let ex = [];
        try { ex = (evs[i].excludedDates() || []).map(d => d.toISOString()); } catch (err) { ex = []; }
        out.push(Object.assign(base, { rrule: rec, excluded: ex }));
      }
    }
  }
  return JSON.stringify(out);
}
