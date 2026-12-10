#!/usr/bin/env bash
# 0124: agenda da pessoa nesta máquina (conector Calendário do Mako) — só leitura, eventos recorrentes EXPANDIDOS.
#   agenda.sh [dias] [início]      dias = 1 (padrão: hoje); início = AAAA-MM-DD (padrão: hoje)
#   agenda.sh check                 confere a permissão (imprime granted | denied | unavailable)
# Saída: JSON [{title, start, end, allDay, location, calendar, recurring, status}] em horário local, ordenado — ou
# {"error": "...", "message": "..."} (diga a mensagem à pessoa; NÃO invente outra causa).
# macOS: EventKit (o motor do Calendário: só o intervalo, recorrentes expandidos, segundos — permissão "Calendários" pedida
# uma vez); reserva: Calendar.app por automação (lento em agendas grandes — com tempo-limite). Windows: Outlook.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
DAYS="${1:-1}"; START="${2:-}"

# Tempo-limite sem depender do coreutils (macOS não tem `timeout`).
limit() { local secs="$1"; shift; perl -e 'alarm shift @ARGV; exec @ARGV' "$secs" "$@"; }

if [ "$DAYS" = "check" ]; then
  case "$(uname -s)" in
    Darwin)
      st=$(limit 20 osascript -l JavaScript "$HERE/agenda_ek.js" 2000-01-01 2000-01-02 status 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin).get("status",-1))' 2>/dev/null || echo -1)
      case "$st" in
        3) echo granted ;;
        1|2) echo denied ;;
        0) echo prompt ;;
        *) echo unavailable ;;
      esac ;;
    MINGW*|MSYS*|CYGWIN*)
      powershell -NoProfile -Command '$o = New-Object -ComObject Outlook.Application; "granted"' 2>/dev/null || echo unavailable ;;
    *) echo unavailable ;;
  esac
  exit 0
fi

[ -n "$START" ] || START="$(date +%Y-%m-%d)"
case "$(uname -s)" in
  Darwin)
    FROM="$(date -j -f %Y-%m-%d "$START" +%Y-%m-%dT00:00:00)"
    TO="$(date -j -v+"${DAYS}"d -f %Y-%m-%d "$START" +%Y-%m-%dT00:00:00)"
    # 1) EventKit — rápido; na 1ª vez o macOS pede "Calendários" (até 90 s esperando o clique em Permitir).
    if out=$(limit 100 osascript -l JavaScript "$HERE/agenda_ek.js" "$FROM" "$TO" 2>/dev/null) && [ "${out:0:1}" = "[" ]; then
      printf '%s' "$out" | python3 "$HERE/agenda_expand.py" "$FROM" "$TO"
      exit 0
    fi
    st=$(printf '%s' "${out:-}" | python3 -c 'import json,sys
try: print(json.load(sys.stdin).get("status",-1))
except Exception: print(-1)' 2>/dev/null || echo -1)
    if [ "$st" = "0" ]; then
      echo '{"error":"permission-pending","message":"O macOS pediu acesso aos Calendários e ninguém respondeu: clique em Permitir no aviso (pode estar atrás de outra janela) ou ligue em Ajustes do Sistema → Privacidade e Segurança → Calendários e tente de novo."}'
      exit 0
    fi
    # 2) Reserva: Calendar.app por automação (negaram o EventKit, ou macOS antigo) — com tempo-limite.
    if out=$(limit 90 osascript -l JavaScript "$HERE/agenda_dump.js" "$FROM" "$TO" 2>/dev/null) && [ "${out:0:1}" = "[" ]; then
      printf '%s' "$out" | python3 "$HERE/agenda_expand.py" "$FROM" "$TO"
    elif [ "$st" = "1" ] || [ "$st" = "2" ]; then
      echo '{"error":"permission-denied","message":"O acesso aos Calendários está negado para o executor do PRMake: ligue em Ajustes do Sistema → Privacidade e Segurança → Calendários e tente de novo."}'
    else
      echo '{"error":"slow","message":"A agenda demorou demais para responder pelo app Calendário (agenda muito grande). Não é falta de permissão — tente de novo; se repetir, me avise."}'
    fi ;;
  MINGW*|MSYS*|CYGWIN*)
    powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$HERE/agenda.ps1")" -Start "$START" -Days "$DAYS" ;;
  *) echo '[]' ;;
esac
