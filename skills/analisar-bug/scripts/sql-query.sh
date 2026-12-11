#!/usr/bin/env bash
# Wrapper SOMENTE LEITURA para consultar SQL Server (RDS) na analise de bugs.
# Repassa tudo para sql-query.py rodando no venv dedicado da skill.
#
# Exemplos:
#   sql-query.sh --host prod3 -d SolvaceDB -q "SELECT TOP 10 * FROM Users"
#   sql-query.sh --host prod -d SolvaceDB -f consulta.sql
#   sql-query.sh --host prod -d SolvaceDB --ping        # so testa o acesso (VPN/credencial) — inicio da analise
# Rode sempre com o caminho literal e num comando so (sem pipe, &&, ;): e assim que a regra de permissao do
# Claude Code (`prmake-skills.sh permissions`) libera a consulta sem prompt.
#
# Aliases de host: prod | prod3 | prod4 (ou o hostname completo).
# Credenciais: ~/.claude/sqlserver-credentials.json (nunca impressas).
# GARANTIA: a query e validada como read-only E executada em transacao com ROLLBACK.
set -euo pipefail
DIR="$(cd "$(dirname "$0")" && pwd)"
VENV="$DIR/../.venv/bin/python"
[[ -x "$VENV" ]] || [[ ! -x "$DIR/../.venv/Scripts/python.exe" ]] || VENV="$DIR/../.venv/Scripts/python.exe"  # Windows
export PYTHONUTF8=1
[[ -x "$VENV" ]] || { echo "ERRO[db-driver-missing]: falta o componente de banco desta máquina (ambiente Python da skill) — o PRMake instala pelo botão \"Instalar o componente de banco\" (ou: bash ~/.claude/skills/.prmake/prmake-skills.sh update --force analisar-bug)" >&2; exit 5; }
exec "$VENV" "$DIR/sql-query.py" "$@"
