#!/usr/bin/env bash
# Mako — o que ESTA máquina alcança, testado agora (fonte única do Mako para acessos da máquina). SÓ LEITURA.
#   acessos.sh                       resumo: banco (ambientes cadastrados), AWS (login), GitHub da linha de comando (login)
#   acessos.sh banco <ambiente> [db] testa a conexão de leitura a um banco (VPN, credencial, permissão) — default db master
# Uma linha por acesso: OK | FALTA | ERRO <acesso>: <detalhe>. O Mako só afirma o que saiu OK aqui (ou no bloco "Seus
# acessos" do contexto); FALTA/ERRO trazem o que a pessoa faz para liberar. Nenhuma senha é lida nem mostrada.
set -uo pipefail
SQL="$HOME/.claude/skills/analisar-bug/scripts/sql-query.sh"
SKILLS="$HOME/.claude/skills/.prmake/prmake-skills.sh"
CMD="${1:-resumo}"

# Ambientes de banco cadastrados nesta máquina (só os nomes — a lista do prmake-skills.sh não traz senha).
ambientes() {
  [ -f "$SKILLS" ] || return 0
  bash "$SKILLS" db-credentials list 2>/dev/null | awk -F'\t' '/^  /{ sub(/^  +/, "", $1); if ($1 != "") print $1 }'
}

banco_resumo() {
  if [ ! -f "$SQL" ]; then
    echo "FALTA banco: a consulta a banco não está instalada nesta máquina (vem com a análise de bug do PRMake)"; return
  fi
  local lista; lista=$(ambientes | paste -sd, - | sed 's/,/, /g')
  if [ -z "$lista" ]; then
    echo "FALTA banco: nenhum ambiente de banco cadastrado nesta máquina → a pessoa cadastra em PRMake → Meus acessos → Bancos"
  else
    echo "OK banco (só leitura): ambientes cadastrados: $lista — a conexão de cada um só está confirmada depois de 'acessos.sh banco <ambiente>'"
  fi
}

banco_teste() {
  local amb="${1:?informe o ambiente (ex.: qa)}" db="${2:-master}"
  [ -f "$SQL" ] || { echo "FALTA banco $amb: a consulta a banco não está instalada nesta máquina"; return; }
  if ! ambientes | grep -qixF -- "$amb"; then
    echo "FALTA banco $amb: sem credencial para '$amb' nesta máquina (cadastrados: $(ambientes | paste -sd, - | sed 's/,/, /g')) → a pessoa cadastra em PRMake → Meus acessos → Bancos"
    return
  fi
  local out
  if out=$(bash "$SQL" --host "$amb" -d "$db" --ping 2>&1); then
    echo "OK banco $amb/$db: leitura funcionando (testado agora)"
  else
    echo "ERRO banco $amb/$db: $(printf '%s' "$out" | head -1 | sed 's/^ERRO[^:]*: //') — sem VPN ou credencial vencida costuma ser a causa"
  fi
}

aws_resumo() {
  if ! command -v aws >/dev/null 2>&1; then
    echo "FALTA aws: a linha de comando da AWS não está instalada nesta máquina"; return
  fi
  local out
  if out=$(aws sts get-caller-identity --query Account --output text --cli-connect-timeout 5 --cli-read-timeout 10 2>&1); then
    echo "OK aws (só leitura: logs, esteiras, lambdas): conta $out"
  else
    echo "ERRO aws: sem login válido agora ($(printf '%s' "$out" | tr '\n' ' ' | cut -c1-140)) → a pessoa entra de novo na AWS no terminal dela"
  fi
}

gh_resumo() {
  if ! command -v gh >/dev/null 2>&1; then
    echo "FALTA github-cli: o gh não está instalado nesta máquina (código e PRs seguem pelo GitHub do PRMake)"; return
  fi
  local out user
  if out=$(gh auth status 2>&1); then
    user=$(printf '%s' "$out" | sed -n 's/.*account \([^ ]*\).*/\1/p; s/.*Logged in to [^ ]* as \([^ ]*\).*/\1/p' | head -1)
    echo "OK github-cli (só leitura): logado${user:+ como $user}"
  else
    echo "FALTA github-cli: o gh não está logado nesta máquina (código e PRs seguem pelo GitHub do PRMake)"
  fi
}

case "$CMD" in
  resumo) banco_resumo; aws_resumo; gh_resumo ;;
  banco) shift; banco_teste "$@" ;;
  *) echo "uso: acessos.sh [resumo] | banco <ambiente> [db]" >&2; exit 2 ;;
esac
