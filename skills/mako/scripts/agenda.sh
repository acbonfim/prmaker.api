#!/usr/bin/env bash
# 0124: agenda da pessoa nesta máquina (conector Calendário do Mako) — só leitura, eventos recorrentes EXPANDIDOS.
#   agenda.sh [dias] [início]      dias = 1 (padrão: hoje); início = AAAA-MM-DD (padrão: hoje)
#   agenda.sh check                 confere a permissão (imprime granted | denied | unavailable)
# Saída: JSON [{title, start, end, allDay, location, calendar, recurring}] em horário local, ordenado.
# macOS: Calendar.app por automação (a mesma permissão de "Automação → Calendário"; o AppleScript simples não expande
# recorrência — daily e stand-ups sumiam), recorrências expandidas no agenda_expand.py. Windows: Outlook (IncludeRecurrences).
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
DAYS="${1:-1}"; START="${2:-}"

if [ "$DAYS" = "check" ]; then
  case "$(uname -s)" in
    Darwin)
      if out=$(osascript -l JavaScript -e 'Application("Calendar").calendars().length' 2>&1); then echo granted
      elif echo "$out" | grep -qiE "not allowed|not authorized|-1743"; then echo denied; else echo unavailable; fi ;;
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
    osascript -l JavaScript "$HERE/agenda_dump.js" "$FROM" "$TO" | python3 "$HERE/agenda_expand.py" "$FROM" "$TO" ;;
  MINGW*|MSYS*|CYGWIN*)
    powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$HERE/agenda.ps1")" -Start "$START" -Days "$DAYS" ;;
  *) echo '[]' ;;
esac
