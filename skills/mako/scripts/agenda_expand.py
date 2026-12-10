#!/usr/bin/env python3
"""0124: expande as recorrências (RRULE do Calendar.app) dos eventos lidos pelo agenda_dump.js entre FROM e TO.

Entrada (stdin): JSON [{title, start, end, allDay, location, calendar, rrule?, excluded?}] com datas ISO em UTC.
Saída: JSON das ocorrências que tocam o intervalo, em horário local, ordenado. Cobre FREQ=DAILY|WEEKLY|MONTHLY|YEARLY com
INTERVAL, BYDAY (semanal e mensal "2MO"), BYMONTHDAY, UNTIL e COUNT; datas canceladas (excluded) ficam de fora.
"""
import json
import sys
from datetime import datetime, timedelta, timezone

DAYS = {"MO": 0, "TU": 1, "WE": 2, "TH": 3, "FR": 4, "SA": 5, "SU": 6}
MAX_STEPS = 20000


def parse(iso):
    iso = iso.replace("Z", "+00:00")
    d = datetime.fromisoformat(iso)
    return d if d.tzinfo else d.astimezone()


def parse_rule(rule):
    out = {}
    for part in rule.replace("RRULE:", "").split(";"):
        if "=" in part:
            k, v = part.split("=", 1)
            out[k.strip().upper()] = v.strip()
    return out


def parse_until(v, tz):
    v = v.strip()
    if len(v) == 8:
        return datetime.strptime(v, "%Y%m%d").replace(tzinfo=tz) + timedelta(days=1) - timedelta(seconds=1)
    if v.endswith("Z"):
        return datetime.strptime(v, "%Y%m%dT%H%M%SZ").replace(tzinfo=timezone.utc)
    return datetime.strptime(v, "%Y%m%dT%H%M%S").replace(tzinfo=tz)


def add_months(d, n):
    m = d.month - 1 + n
    y = d.year + m // 12
    m = m % 12 + 1
    for day in (d.day, 30, 29, 28):
        try:
            return d.replace(year=y, month=m, day=day)
        except ValueError:
            continue
    return d


def nth_weekday(year, month, weekday, nth, like):
    """nth = 1..5 ou -1 (último)."""
    first = like.replace(year=year, month=month, day=1)
    if nth > 0:
        d = first + timedelta(days=(weekday - first.weekday()) % 7 + 7 * (nth - 1))
        return d if d.month == month else None
    nxt = add_months(first, 1)
    last = nxt - timedelta(days=1)
    return last - timedelta(days=(last.weekday() - weekday) % 7)


def occurrences(start, rule, to):
    """Inícios das ocorrências (no fuso do evento) até `to`, na ordem."""
    local = start.astimezone()
    tz = local.tzinfo
    freq = rule.get("FREQ", "DAILY").upper()
    interval = max(1, int(rule.get("INTERVAL", "1") or 1))
    count = int(rule["COUNT"]) if rule.get("COUNT") else None
    until = parse_until(rule["UNTIL"], tz) if rule.get("UNTIL") else None
    byday = [d for d in rule.get("BYDAY", "").split(",") if d]
    produced = 0
    steps = 0

    def emit(d):
        nonlocal produced
        if d < local:
            return True
        if until and d > until:
            return False
        if count is not None and produced >= count:
            return False
        produced += 1
        return True

    if freq == "DAILY":
        d = local
        while d < to and steps < MAX_STEPS:
            steps += 1
            if byday and d.weekday() not in [DAYS[x[-2:]] for x in byday]:
                d += timedelta(days=interval)
                continue
            if not emit(d):
                return
            yield d
            d += timedelta(days=interval)
    elif freq == "WEEKLY":
        days = sorted({DAYS[x[-2:]] for x in byday}) if byday else [local.weekday()]
        week = local - timedelta(days=local.weekday())
        while week < to and steps < MAX_STEPS:
            steps += 1
            for wd in days:
                d = week + timedelta(days=wd)
                if d < local:
                    continue
                if d >= to:
                    return
                if not emit(d):
                    return
                yield d
            week += timedelta(weeks=interval)
    elif freq in ("MONTHLY", "YEARLY"):
        months = interval if freq == "MONTHLY" else 12 * interval
        cur = local
        i = 0
        while cur < to and steps < MAX_STEPS:
            steps += 1
            base = add_months(local, i * months)
            cands = []
            if byday and freq == "MONTHLY":
                for x in byday:
                    nth = int(x[:-2]) if len(x) > 2 else 1
                    c = nth_weekday(base.year, base.month, DAYS[x[-2:]], nth, local)
                    if c:
                        cands.append(c)
            elif rule.get("BYMONTHDAY"):
                for md in rule["BYMONTHDAY"].split(","):
                    try:
                        cands.append(base.replace(day=int(md)))
                    except ValueError:
                        pass
            else:
                cands.append(base)
            for d in sorted(cands):
                if d < local:
                    continue
                if d >= to:
                    return
                if not emit(d):
                    return
                yield d
            i += 1
            cur = add_months(local, i * months)


def expand(events, frm, to):
    out = []
    for ev in events:
        start, end = parse(ev["start"]), parse(ev["end"])
        dur = end - start
        base = {k: ev.get(k) for k in ("title", "allDay", "location", "calendar")}
        base["status"] = ev.get("status") or "ok"
        key = ev.get("id") or ev.get("title") or ""
        if not ev.get("rrule"):
            # EventKit já manda as ocorrências expandidas (com "recurring"); o dump do Calendar.app manda a regra.
            if end > frm and start < to:
                out.append(dict(base, id=ev.get("id") or f"{key}@{start.isoformat()}", start=start, end=end, recurring=bool(ev.get("recurring", False))))
            continue
        excluded = {parse(x).astimezone(timezone.utc).replace(second=0, microsecond=0) for x in ev.get("excluded") or []}
        for d in occurrences(start, parse_rule(ev["rrule"]), to):
            if d.astimezone(timezone.utc).replace(second=0, microsecond=0) in excluded:
                continue
            if d + dur > frm and d < to:
                out.append(dict(base, id=f"{key}@{d.astimezone(timezone.utc).isoformat()}", start=d, end=d + dur, recurring=True))
    out.sort(key=lambda e: e["start"])
    for e in out:
        e["start"] = e["start"].astimezone().isoformat(timespec="minutes")
        e["end"] = e["end"].astimezone().isoformat(timespec="minutes")
    return out


def main():
    frm = parse(sys.argv[1]).astimezone()
    to = parse(sys.argv[2]).astimezone()
    raw = sys.stdin.read().strip() or "[]"
    print(json.dumps(expand(json.loads(raw), frm, to), ensure_ascii=False))


if __name__ == "__main__":
    main()
