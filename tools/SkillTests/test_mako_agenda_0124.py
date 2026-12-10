"""0124: agenda do Mako — o Calendar.app devolve o evento recorrente só com a 1ª data e a regra (RRULE); sem expandir, a daily
de dias úteis não aparecia "hoje". agenda_expand.py expande e tira as datas canceladas.

Rodar: python3 -m unittest discover -s tools/SkillTests
"""
import json
import os
import subprocess
import unittest
from datetime import datetime, timedelta

HERE = os.path.dirname(os.path.abspath(__file__))
SCRIPT = os.path.join(HERE, "..", "..", "skills", "mako", "scripts", "agenda_expand.py")


def local(y, m, d, h=0, mi=0):
    return datetime(y, m, d, h, mi).astimezone()


def iso(dt):
    return dt.astimezone().isoformat()


def run(events, frm, to):
    out = subprocess.run(["python3", SCRIPT, iso(frm), iso(to)], input=json.dumps(events), capture_output=True, text=True, check=True)
    return json.loads(out.stdout)


class AgendaExpandTests(unittest.TestCase):
    # Quinta, 10/12/2026.
    day = local(2026, 12, 10)
    nxt = day + timedelta(days=1)

    def ev(self, title, start, minutes=30, **kw):
        return dict(title=title, start=iso(start), end=iso(start + timedelta(minutes=minutes)), allDay=False, location="", calendar="Trabalho", **kw)

    def test_daily_dias_uteis_desde_setembro_aparece_hoje(self):
        daily = self.ev("Daily - Sustain", local(2026, 9, 1, 10, 30), rrule="FREQ=WEEKLY;INTERVAL=1;BYDAY=MO,TU,WE,TH,FR")
        out = run([daily], self.day, self.nxt)
        self.assertEqual(len(out), 1)
        self.assertEqual(out[0]["title"], "Daily - Sustain")
        self.assertTrue(out[0]["start"].startswith("2026-12-10T10:30"))
        self.assertTrue(out[0]["recurring"])

    def test_fim_de_semana_sem_daily(self):
        daily = self.ev("Daily", local(2026, 9, 1, 10, 30), rrule="FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR")
        sab = local(2026, 12, 12)
        self.assertEqual(run([daily], sab, sab + timedelta(days=2)), [])

    def test_data_cancelada_fica_de_fora(self):
        start = local(2026, 9, 1, 10, 30)
        daily = self.ev("Daily", start, rrule="FREQ=DAILY", excluded=[iso(local(2026, 12, 10, 10, 30))])
        self.assertEqual(run([daily], self.day, self.nxt), [])
        self.assertEqual(len(run([daily], self.nxt, self.nxt + timedelta(days=1))), 1)

    def test_until_e_count(self):
        until = self.ev("Até novembro", local(2026, 9, 1, 9), rrule="FREQ=DAILY;UNTIL=20261130T235959Z")
        count = self.ev("Só 3 vezes", local(2026, 12, 8, 9), rrule="FREQ=DAILY;COUNT=3")
        out = run([until, count], self.day, self.nxt)
        self.assertEqual([e["title"] for e in out], ["Só 3 vezes"])
        self.assertEqual(run([count], self.nxt, self.nxt + timedelta(days=1)), [])

    def test_quinzenal_e_mensal(self):
        quinz = self.ev("Retro", local(2026, 11, 26, 17), rrule="FREQ=WEEKLY;INTERVAL=2;BYDAY=TH")
        mensal = self.ev("2a quinta", local(2026, 1, 8, 15), rrule="FREQ=MONTHLY;BYDAY=2TH")
        out = run([quinz, mensal], self.day, self.nxt)
        self.assertEqual(sorted(e["title"] for e in out), ["2a quinta", "Retro"])

    def test_evento_simples_no_intervalo_e_ordem(self):
        a = self.ev("Discovery", local(2026, 12, 10, 17))
        b = self.ev("Ontem", local(2026, 12, 9, 17))
        c = self.ev("Cedo", local(2026, 12, 10, 8))
        out = run([a, b, c], self.day, self.nxt)
        self.assertEqual([e["title"] for e in out], ["Cedo", "Discovery"])


class AgendaEventKitPassthroughTests(unittest.TestCase):
    """Mako (agenda lenta): o EventKit já manda as ocorrências expandidas (com recurring/status) — o expansor só filtra e ordena."""

    def test_ocorrencias_do_eventkit_passam_com_recorrente_e_cancelado(self):
        day = local(2026, 12, 10); nxt = day + timedelta(days=1)
        evs = [
            dict(title="Daily - Sustain", start=iso(local(2026, 12, 10, 10, 30)), end=iso(local(2026, 12, 10, 11)), allDay=False,
                 location="", calendar="Trabalho", recurring=True, status="ok"),
            dict(title="Cancelado: Retro", start=iso(local(2026, 12, 10, 17)), end=iso(local(2026, 12, 10, 18)), allDay=False,
                 location="", calendar="Trabalho", recurring=False, status="cancelled"),
        ]
        out = run(evs, day, nxt)
        self.assertEqual([(e["title"], e["recurring"], e["status"]) for e in out],
                         [("Daily - Sustain", True, "ok"), ("Cancelado: Retro", False, "cancelled")])


if __name__ == "__main__":
    unittest.main()
