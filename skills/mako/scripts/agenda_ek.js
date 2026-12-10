// Agenda pelo EventKit (o motor do Calendário do macOS): só o intervalo pedido, recorrentes já expandidos, todas as contas
// (iCloud, Exchange/Outlook, Google) — segundos, mesmo com agendas grandes. argv: FROM TO [status|nowait]
//   status → só o estado da permissão; nowait → não pede permissão (sem aviso na tela).
// Saída: JSON [{title,start,end,allDay,location,calendar,recurring,status}] ou {error, status}.
ObjC.import('EventKit');
ObjC.import('Foundation');

function authStatus() {
  return Number($.EKEventStore.authorizationStatusForEntityType($.EKEntityTypeEvent));
}

// 0 = não perguntado, 1 = restrito, 2 = negado, 3 = liberado (acesso total), 4 = só escrita
function granted(st) { return st === 3; }

function requestAccess(store) {
  let done = false;
  const handler = function (ok, err) { done = true; };
  if (store.respondsToSelector('requestFullAccessToEventsWithCompletion:')) store.requestFullAccessToEventsWithCompletion(handler);
  else store.requestAccessToEntityTypeCompletion($.EKEntityTypeEvent, handler);
  const until = $.NSDate.dateWithTimeIntervalSinceNow(90);
  while (!done && $.NSDate.date.compare(until) < 0)
    $.NSRunLoop.currentRunLoop.runUntilDate($.NSDate.dateWithTimeIntervalSinceNow(0.25));
}

function iso(nsdate) {
  return new Date(Number(nsdate.timeIntervalSince1970) * 1000).toISOString();
}

function str(v) {
  const s = ObjC.unwrap(v);
  return typeof s === 'string' ? s : '';
}

function run(argv) {
  const mode = argv[2] || '';
  let st = authStatus();
  if (mode === 'status') return JSON.stringify({ status: st, granted: granted(st) });
  const store = $.EKEventStore.alloc.init;
  if (st === 0 && mode !== 'nowait') {
    requestAccess(store);
    st = authStatus();
  }
  if (!granted(st)) return JSON.stringify({ error: 'calendar-access', status: st });

  const from = $.NSDate.dateWithTimeIntervalSince1970(new Date(argv[0]).getTime() / 1000);
  const to = $.NSDate.dateWithTimeIntervalSince1970(new Date(argv[1]).getTime() / 1000);
  const pred = store.predicateForEventsWithStartDateEndDateCalendars(from, to, $());
  const evs = store.eventsMatchingPredicate(pred);
  const out = [];
  const n = Number(evs.count);
  for (let i = 0; i < n; i++) {
    const e = evs.objectAtIndex(i);
    out.push({
      // Ocorrência = o evento + o seu início (as ocorrências de um recorrente têm o mesmo eventIdentifier).
      id: str(e.eventIdentifier) + '@' + iso(e.occurrenceDate || e.startDate),
      title: str(e.title) || '(sem título)',
      start: iso(e.startDate),
      end: iso(e.endDate),
      allDay: !!e.allDay,
      location: str(e.location),
      calendar: str(e.calendar.title),
      recurring: !!e.hasRecurrenceRules,
      // 3 = cancelado no EventKit (EKEventStatusCanceled)
      status: Number(e.status) === 3 ? 'cancelled' : 'ok'
    });
  }
  return JSON.stringify(out);
}
