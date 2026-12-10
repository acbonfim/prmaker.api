#!/usr/bin/env bash
# 0124: e-mail da pessoa nesta máquina (conector E-mail do Mako) — SÓ LEITURA.
#   mail.sh check                  granted | denied | unavailable (sem conta de e-mail no app)
#   mail.sh list [n=20] [busca]    últimos n da caixa de entrada (todas as contas), filtrando assunto/remetente pela busca
#   mail.sh read <id>              texto de um e-mail (cortado em 6000 caracteres)
# macOS: app Mail (a conta da empresa entra por Ajustes do Sistema → Contas de Internet → Exchange/Microsoft, com "Mail" ligado —
# a mesma que já aparece no Calendário). O app Outlook para Mac pode ser bloqueado pela licença da empresa e o Outlook na Web
# não é legível pelo executor. Windows: Outlook (COM).
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
CMD="${1:-list}"; shift || true

case "$(uname -s)" in
  Darwin)
    case "$CMD" in
      check)
        if out=$(osascript -l JavaScript -e 'Application("Mail").accounts().length' 2>&1); then
          [ "${out:-0}" -gt 0 ] 2>/dev/null && echo granted || echo unavailable
        elif echo "$out" | grep -qiE "not allowed|not authorized|-1743"; then echo denied; else echo unavailable; fi ;;
      list) osascript -l JavaScript "$HERE/mail_mac.js" list "${1:-20}" "${2:-}" ;;
      read) osascript -l JavaScript "$HERE/mail_mac.js" read "${1:?informe o id}" ;;
      *) echo "uso: mail.sh check | list [n] [busca] | read <id>" >&2; exit 2 ;;
    esac ;;
  MINGW*|MSYS*|CYGWIN*)
    powershell -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$HERE/mail.ps1")" -Cmd "$CMD" -Arg1 "${1:-}" -Arg2 "${2:-}" ;;
  *) echo unavailable ;;
esac
