#!/usr/bin/env bash
# Plano de execucao no PRMake (feature 0023): a skill registra o plano do card, manda o andamento em
# pedacos, envia os arquivos e respeita pausar/continuar/cancelar feitos na tela do card.
#
# Uso: prmake-plan.sh <comando> <card> [args...]
#   start       <card> [titulo] [etapas.json|-] [--new]  cria o plano de ANALISE ou RETOMA o plano aberto do card
#   correction  <card> <titulo> <etapas.json|->           cria o plano de CORRECAO ligado a analise (passa a ser o ativo)
#   use         <card> analysis|correction                escolhe em qual plano os comandos agem
#   steps       <card> <etapas.json|->                   define/refina as etapas (upsert pela key, na ordem)
#   step        <card> <key> <status> [motivo]           status da etapa: running|completed|failed|cancelled|pending|waiting
#   block       <card> <key> <o que o usuario faz|STDIN> ETAPA TRAVADA esperando o usuario (0037): permissao negada no
#                                                        Claude Code, VPN, credencial, acesso — a tela mostra "Aguardando
#                                                        voce" com o texto e o botao "Ja resolvi" (o vigia acorda)
#   unblock     <card> <key>                             a pendencia foi resolvida: etapa volta a running
#   advance     <card> <key-feita> <proxima|-> [mensagem] [kind=progress] [--result arquivo.md]
#                                                        conclui a etapa (log opcional) e inicia a proxima — 1 chamada.
#                                                        --result: o RESULTADO da etapa (markdown rico) que aparece na hora
#                                                        na sub-tarefa do item (card 78505); sem ele, vale a mensagem
#   result      <card> <key> <arquivo.md|->            completa/troca o resultado de uma etapa (ja concluida ou nao)
#   activity    <card> <key> <texto>                     o que esta fazendo agora na etapa (uma linha)
#   log         <card> <key|-> [kind] [mensagem|STDIN]   pedaco de andamento (kind: info|progress|finding|decision|warning|error|divergence)
#   checkpoint  <card> <key> [texto|STDIN]               onde parou (para retomar a etapa)
#   coderef     <card> <ref> --repo <r> --file <caminho> --lines A[-B] [--change change|create|remove|suspect|read]
#                 [--title ...] [--why ...] [--after <trecho-novo|->] [--notes <notas.json>] [--dir <pasta>] [--context N]
#                                                        0075: FOTOGRAFIA do codigo citado (o link [texto](ref:<ref>) e as
#                                                        citacoes caminho:linha abrem o popover com o codigo real, o diff
#                                                        proposto e as notas). Le na copia da master (ou --dir); --after =
#                                                        so as linhas novas que substituem A-B (o script faz o diff).
#                                                        Card sem plano (itens avulsos): grava a fotografia no card
#   evidencias  <card> [--skip "motivo"]               0076: importa para o plano as EVIDENCIAS do card no DevOps (anexos, prints
#                                                        da descricao e da discussion) e lista (#n, origem, aberta?); abra
#                                                        cada uma com `attachment <card> "#n"` + Read. --skip = seguir sem
#                                                        elas, so com o ok do usuario (motivo)
#   handoff     <card> [texto|STDIN]                    0075: contexto da passagem ao entrar em ESPERA (chamado, PR, QA): o que
#                                                        foi feito, o que se espera e de quem, riscos, como retomar — vai no
#                                                        resumo "Situacao atual" do card e no handover (vazio limpa)
#   situation   <card>                                   0075: a situacao atual do card (o que esta sendo aguardado), em markdown
#   handling    <card>                                   0117: o tratamento do card inteiro (planos, TODOS os itens, situacao, fechamento) em markdown
#   coderef     <card> <ref> --implemented <sha> --file <caminho> --dir <worktree>
#                                                        0075 (correcao): grava o diff REAL do commit na ref
#   upload      <card> <arquivo> [kind] [key] [descricao] envia um arquivo (kind: script|analysis|data|image|attachment)
#   sync        <card> [key]                             envia o que mudou em scripts/ analises/ dados/ imagens/ anexos/
#   status      <card> <running|completed|failed|paused|cancelled> [motivo] [resumo.md]
#   ask         <card> <perguntas.json|->                pergunta ao usuario (responde no PRMake ou aqui); "replaces": [n]
#                                                        na pergunta revisada cancela/supera as antigas
#   cancel-questions <card> <n,...> "motivo"            cancela perguntas abertas que perderam o sentido
#   answers     <card>                                   perguntas e respostas do plano
#   wait-answers <card> [segundos=540]                   espera as respostas; exit 0 = respondidas, 10 = ainda nao, 11 = parar
#   answer      <card> <n|id> [texto|STDIN]              grava a resposta dada no terminal (via claude)
#   link        <card> <key> <url> [titulo] [--blocks] [--kind ticket|pr|doc|other]
#   pr-text     <card> <repo> <branch>                   prompt configurado (layout padrao do PRMake) + diff da branch
#                                                        em $CARD_DIR/pr/<repo>/ (via gerar-prmake/prmake-fetch.sh)
#   save-pr-text <card> <descricao.md> [rca.md] [key]    salva descricao e root cause no card do PRMake (reuso no
#                                                        "Abrir PR" e na gerar-prmake) e guarda os arquivos no plano
#   devops      <card> <acao> [arquivo]                  fechamento do card no DevOps (via PRMake), qualquer tratamento:
#                 config · rootcause <rca.md> · spec <especificacao.md> (US) · summary <resumo-pt-en.md> · classifications · bug-types ·
#                 classify <opcao|-> [bug type] (Bug Type = um valor de bug-types; '-' grava so o Bug Type) ·
#                 zero-remaining · dev-test-in-qa · ready-for-qa · test-in-production · initial-estimate ·
#                 comment <texto.md> [--image <arquivo>]... [--task <n>] (comentario NOVO na discussion, sem registro
#                 de PR no PRMake; imagens png/jpg/gif/webp viram anexos do DevOps no fim do texto)
#                 (tudo gravado pelo PRMake; estados, areas, estimativa, prompt do resumo e opcoes de
#                 classificacao vem da configuracao do usuario no PRMake — `config`/`classifications`)
#   settings    <card>                                   configuracao das skills no PRMake (Skills Configurations +
#                                                        prompts + campos do DevOps): salva em $CARD_DIR/.prmake-settings.json
#   branches    <card> <repo> [--flow producao|release] [--base <branch>]
#                                                        plano de branches/PRs do repositorio conforme a configuracao
#                                                        (fluxo pela area do card, base, cherry-picks, titulos, comandos);
#                                                        exit 3 = precisa perguntar (fluxo ou base) ao usuario
#   notes       <card> [n]                               comentarios do usuario no plano (card inteiro, 0031) com os anexos
#                                                        baixados em $CARD_DIR/anexos-prmake/ (abra com Read); marca os novos
#   attachment  <card> <ref>                             baixa um arquivo do card por referencia: "#12", "12", "anexo 12",
#                                                        "imagem 2", nome ou parte do nome (qualquer plano do card)
#   note        <card> <texto|-> [arquivo...] [--step <key>]  o Claude comenta no plano (com anexos)
#   open-pr     <card> <repo> <branch> <destino> [titulo] [descricao.md] [--item <n>] [--task <n>]
#                                                        abre o PR pelo PRMake (registra no card) — NUNCA faz merge;
#                                                        descricao OBRIGATORIA (desc.md do pr-text; sem o arquivo, so com
#                                                        a salva no card pelo save-pr-text — senao o PR nao abre);
#                                                        --item = PR de um item de trabalho (0085): nao exige plano nem
#                                                        anexa a etapa de PR do plano (o PR vai no output da sub-tarefa);
#                                                        --task = sub-tarefa que abriu o PR (0091: vira entrega dela; sem
#                                                        ele, a sub-tarefa de PR em andamento no card)
#   deliver-code <card> <repo> [--task <n> | --step <key>] [--item <n>] [--dir <pasta>] [--base <branch>]
#                                                        0091: registra o CODIGO ALTERADO na sub-tarefa/etapa (branch, base,
#                                                        commits e o diff completo desde a base) — rode no fim de cada etapa
#                                                        ou sub-tarefa de codigo/branch/cherry-pick; o diff vai direto do
#                                                        worktree para o PRMake (nao passa pelo chat). Sem --task/--step =
#                                                        a etapa em andamento do plano
#   rules       <card> [--refresh] [--skill <nome>]      0085: regras do PRMake para o card (fluxo, base, NOME DE BRANCH
#                                                        POR DESTINO, padroes de commit/titulo, itens) em
#                                                        $CARD_DIR/dados/regras.md (cache de 10 min); 0106: --skill traz as
#                                                        licoes aprendidas da skill e os sinais de erro do card no fim
#   standards   <card> [--repo <r>] [--refresh]          0101: PADROES de banco e de aplicacao que valem para o card (nomes
#                                                        de tabela/chave/indice/procedure/view, scripts, camadas/pastas) em
#                                                        $CARD_DIR/dados/padroes.md (cache de 10 min) — leia antes de
#                                                        escrever script SQL, migracao ou objeto de banco
#   standards-check <card> <arquivo> [--target sql|migration|code] [--repo <r>]
#                                                        0101: confere o arquivo nos padroes (POST Governance/standards/check)
#                                                        e imprime os achados (codigo, linha, dica); exit 3 = efeito block
#                                                        (corrija antes de gravar), 0 = ok/aviso ou PRMake fora (nao trava).
#                                                        O upload/sync de .sql ja confere antes de enviar
#   work-items  <card> [numero]                        0085: itens de trabalho do card (lista resumida com fingerprint e
#                                                        sub-tarefas) ou o detalhe de um item (params, output, undo, logs)
#   work-task   <card> <sub-tarefa> <start|complete|fail|skip> [resultado|-] [--output <json>] [--undo <json>]
#                                                        0085 (reserva do MCP prmake_work_task): muda a sub-tarefa
#   close-pr    <card> <repo> <numero>                   0085 (desfazer): fecha o PR pelo PRMake (sem merge); exit 5 = ja
#                                                        mesclado (nao desfaz — pergunte), 0 = fechado ou ja estava
#   delete-branch <card> <repo> <branch>                 0085 (desfazer): apaga a branch remota criada por um item — so
#                                                        branch de trabalho (com "/"), sem PR mesclado nem aberto (exit 5)
#   worktree    <card> <pasta|repo> <branch> <base> [--item <n>]
#                                                        worktree do card (ou do item de trabalho, 0085) com a branch a
#                                                        partir de origin/<base>; imprime o caminho
#   test        <card> <worktree> [<base-ref>]           testes da correcao (0069): so o que mudou, uma vez, com o limite
#                                                        do PRMake (CorrectionLocalTests/CorrectionTestMaxSeconds); exit
#                                                        do test-changed.sh (0 ok, 1 falhou, 124 lento, 3 sem runner)
#   control     <card>                                   heartbeat; exit 0 = seguir, 10 = pausado, 11 = parar
#   wait        <card> [segundos=540]                    espera sair da pausa; exit 0 = continuar, 10 = ainda pausado, 11 = parar
#   watch       <card> [segundos=28800]                  VIGIA (rode em segundo plano): termina quando algo muda no PRMake
#                                                        (etapa/chamado/PR/resposta/pausa/conclusao); exit 0 = mudou,
#                                                        11 = plano cancelado/concluido, 10 = nada mudou no prazo
#   resume-info <card>                                   etapas, checkpoints e arquivos do plano atual
#   pull        <card>                                   baixa os arquivos do plano para a pasta do card
#   flush       <card>                                   reenvia a fila local (envios que falharam)
#   contexto-correcao <card>                             0049: correcao numa sessao nova (executor) — resumo da analise,
#                                                        respostas, comentarios e arquivos (sem a conversa da analise)
#   contexto    <card> [titulo]                          CONTEXTO INICIAL NUM COMANDO (0033): card + repro steps, plano
#                                                        criado/retomado, comentarios/anexos novos, sync do KC e da Base
#                                                        Solvace e os projetos/artigos relacionados ao card (campos do card
#                                                        em dados/card-resumo.txt — o card.json bruto nao precisa ser lido)
#   usage       <card>                                   custo desta sessao do Claude no plano (tokens/turnos do transcript)
#                                                        — enviado sozinho ao mudar o status do plano
# Sessao (0033): com CLAUDE_CODE_SESSION_ID no ambiente, o plano guarda a sessao/maquina/pasta — o PRMake e o
# prmake-card.sh retomam exatamente esta conversa (claude --resume) sem copiar comando.
#
# Etapas (JSON): [{"key":"investigar-codigo","title":"Investigar o codigo","description":"...",
#                  "executor":"claude|user","kind":"task|code|pr|ticket|question|validation",
#                  "repository":"edv-solvace","dependsOn":["outra-key"]}]
# Perguntas (JSON): [{"stepKey":"propor-solucoes","text":"...","options":[{"label":"A","description":"...","recommended":true}],"allowFreeText":true}]
# Estado local: $CARDS_DIR/<card>/.prmake-plan.json (id do plano) e .prmake-outbox.jsonl (fila).
# Nunca derruba a skill por falha de rede: o envio vai para a fila e e reenviado na proxima chamada.
# Env: PRMAKE_TOKEN (token), PRMAKE_API_BASE (default https://api.softhouse.app.br/api/v1), CARDS_DIR,
#      PRMAKE_PLAN_KIND (0085: analisar-bug|analisar-us; sem ele, User Story no card = analisar-us).
# Executor (0039): com PRMAKE_EXECUTOR=1 (sessao aberta pelo prmake-agent, sem terminal) wait/watch/wait-answers
# saem na hora (exit 12): a skill registra o que espera e encerra a vez — o PRMake retoma sozinho quando a pessoa agir.
set -uo pipefail
# Windows/Git Bash (0035): jq sem CRLF e python3 de verdade, mesmo sem os atalhos de ~/bin no PATH.
case "$(uname -s 2>/dev/null)" in MINGW*|MSYS*|CYGWIN*)
  export PATH="$HOME/bin:$PATH" PYTHONUTF8=1
  if [[ "$(jq -rn '"x"' 2>/dev/null)" == $'x\r' ]]; then
    if [[ "$(command jq -b -rn '"x"' 2>/dev/null)" == x ]]; then jq() { command jq -b "$@"; }; else jq() { command jq "$@" | tr -d '\r'; }; fi
  fi
  if ! python3 -c '' >/dev/null 2>&1; then
    if py -3 -c '' >/dev/null 2>&1; then python3() { py -3 "$@"; }; elif python -c '' >/dev/null 2>&1; then python3() { python "$@"; }; fi
  fi ;;
esac

BASE="${PRMAKE_API_BASE:-https://api.softhouse.app.br/api/v1}"
# 0046: a pasta dos cards saiu de ~/.claude/cards — o Claude Code protege ~/.claude e nega gravar ali (o executor, em
# dontAsk, nao conseguia salvar scripts/analises; nem regra Write(~/.claude/cards/**) libera). Sem CARDS_DIR, o card
# que ainda estiver na pasta antiga vem para a nova (mv; se as duas existirem, copia o que falta sem sobrescrever).
LEGACY_CARDS_ROOT="$HOME/.claude/cards"
migrate_card_dir() { # <raiz> <card>
  local root="$1" card="$2" old="$LEGACY_CARDS_ROOT/$2"
  [[ -z "${CARDS_DIR:-}" && -d "$old" && "$root/$card" != "$old" ]] || return 0
  mkdir -p "$root"
  if [[ ! -e "$root/$card" ]]; then
    mv "$old" "$root/$card" 2>/dev/null || cp -R "$old" "$root/$card"
  else
    cp -R -n "$old/." "$root/$card/" 2>/dev/null || true
  fi
}
CARDS_ROOT="${CARDS_DIR:-$HOME/.prmake/cards}"
# 0048: ferramenta das skills (mapa de repositorios da maquina: repos path).
SKILLS_TOOL="${PRMAKE_SKILLS_TOOL:-$HOME/.claude/skills/.prmake/prmake-skills.sh}"
CMD="${1:-}"; shift || true
CARD="${1:-}"; shift || true

die() { echo "ERRO: $*" >&2; exit 1; }
warn() { echo "AVISO: $*" >&2; }

[[ -n "$CMD" && -n "$CARD" ]] || die "uso: prmake-plan.sh <comando> <card> [args] (veja o cabecalho do script)"
command -v jq >/dev/null || die "jq nao encontrado"

CARD_DIR="$CARDS_ROOT/$CARD"
migrate_card_dir "$CARDS_ROOT" "$CARD"
mkdir -p "$CARD_DIR"
STATE="$CARD_DIR/.prmake-plan.json"
OUTBOX="$CARD_DIR/.prmake-outbox.jsonl"
TMP="$(mktemp -d "${TMPDIR:-/tmp}/prmake-plan.XXXXXX")"
trap 'rm -rf "$TMP"' EXIT

resolve_token() {
  if [[ -n "${PRMAKE_TOKEN:-}" ]]; then printf '%s' "$PRMAKE_TOKEN"; return; fi
  # 0130: chave curta do executor desta máquina (prmake-agent token, com validade); o arquivo abaixo é o antigo, sem validade.
  local _pa="${PRMAKE_AGENT_HOME:-$HOME/.prmake-agent}/bin/prmake-agent" _pt; [[ -x "$_pa" ]] || _pa="$_pa.exe"
  if [[ -x "$_pa" ]]; then _pt="$("$_pa" token 2>/dev/null)" || _pt=""; _pt="${_pt//[$'\r\n']/}"; [[ -n "$_pt" ]] && { printf '%s' "$_pt"; return; }; fi
  local f
  for f in "$HOME/.claude/prmake-token.txt" "${CLAUDE_PROJECT_DIR:-}/.claude/prmake-token.txt" \
           "$(git rev-parse --show-toplevel 2>/dev/null)/.claude/prmake-token.txt"; do
    [[ -f "$f" ]] && { tr -d '\r\n' < "$f"; return; }
  done
  die "token nao encontrado (defina PRMAKE_TOKEN ou crie ~/.claude/prmake-token.txt)"
}
TOKEN="$(resolve_token)"

# uuidgen nao existe no Git Bash (Windows): cai no python3 ou em /dev/urandom.
new_id() {
  if command -v uuidgen >/dev/null; then uuidgen | tr 'A-Z' 'a-z'; return; fi
  python3 -c 'import uuid; print(uuid.uuid4())' 2>/dev/null | tr -d '\r' && return
  od -An -N16 -tx1 /dev/urandom | tr -d ' \n' | sed -E 's/^(.{8})(.{4})(.{4})(.{4})(.{12}).*/\1-\2-\3-\4-\5/'
}
sha256() { if command -v shasum >/dev/null; then shasum -a 256 "$1" | cut -d' ' -f1; else sha256sum "$1" | cut -d' ' -f1; fi; }

plan_id() { [[ -f "$STATE" ]] && jq -r '.planId // empty' "$STATE"; }
state_get() { [[ -f "$STATE" ]] && jq -r --arg k "$1" '.[$k] // empty' "$STATE"; }
# Grava o estado local: plano ativo + os dois planos (analise/correcao).
save_state() { # <ativo> <analise> <correcao>
  jq -n --arg id "$1" --arg a "${2:-}" --arg c "${3:-}" --arg card "$CARD" \
    '{planId:$id, card:$card} + (if $a != "" then {analysisPlanId:$a} else {} end) + (if $c != "" then {correctionPlanId:$c} else {} end)' > "$STATE"
}
# Plano indisponivel (API sem o recurso ou fora do ar no start): os comandos viram no-op e a skill segue.
require_plan() {
  if [[ -f "$STATE" ]] && jq -e '.offline == true' "$STATE" >/dev/null 2>&1; then
    [[ "$CMD" == "control" ]] && echo "continue"
    echo "(plano de execucao indisponivel neste card — ignorado; rode 'start' de novo para tentar)" >&2
    exit 0
  fi
  PLAN="$(plan_id)"; [[ -n "$PLAN" ]] || die "nenhum plano para o card $CARD (rode: prmake-plan.sh start $CARD)"
  register_session
}

# Sessao do Claude Code no plano (0033): 1 chamada por (plano, sessao); guarda desde quando a sessao trabalha
# neste plano (o custo conta so dai em diante — a mesma sessao pode ter atendido outro card antes).
SESSION_HOST="$( (hostname -s 2>/dev/null || hostname) | tr -d '\r')"
register_session() {
  local sid="${CLAUDE_CODE_SESSION_ID:-}" mark
  [[ -n "$sid" && -n "${PLAN:-}" ]] || return 0
  mark="$CARD_DIR/.session-$PLAN"
  [[ -f "$mark" && "$(cut -d'|' -f1 "$mark")" == "$sid" ]] && return 0
  jq -n --arg s "$sid" --arg h "$SESSION_HOST" --arg c "$PWD" '{sessionId:$s, host:$h, cwd:$c}' > "$TMP/session.json"
  local code; code="$(curl -s --max-time 20 -o /dev/null -w '%{http_code}' -X PUT "$BASE/ExecutionPlan/$PLAN/session" \
    -H "x-api-key: $TOKEN" -H 'content-type: application/json' -H 'X-Execution-Client: skill' --data-binary "@$TMP/session.json" 2>/dev/null)"
  [[ "$code" =~ ^2 ]] && printf '%s|%s' "$sid" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > "$mark"
  return 0
}

# Custo da sessao neste plano (0033): soma o usage das respostas do transcript (sem repetir a mesma mensagem).
send_usage() { # [--quiet]
  local sid="${CLAUDE_CODE_SESSION_ID:-}" mark="$CARD_DIR/.session-${PLAN:-x}" since transcript
  [[ -n "$sid" ]] || { [[ "${1:-}" == "--quiet" ]] || echo "(fora de uma sessao do Claude Code — sem custo para enviar)"; return 0; }
  since="$( [[ -f "$mark" ]] && cut -d'|' -f2 "$mark")"
  transcript="$(find "${CLAUDE_CONFIG_DIR:-$HOME/.claude}/projects" -maxdepth 2 -name "$sid.jsonl" 2>/dev/null | head -1)"
  [[ -n "$transcript" ]] || { [[ "${1:-}" == "--quiet" ]] || echo "(transcript da sessao nao encontrado)"; return 0; }
  # 0055: o leitor do transcript (tokens, MCP x script, por modelo e DE ONDE LEU: engenharia reversa x base x codigo)
  # fica em usage_scan.py — o executor (Cime.ExecutionAgent/TranscriptUsage.cs) segue as mesmas regras.
  python3 "$(cd "$(dirname "$0")" && pwd)/usage_scan.py" "$transcript" "${since:-}" "$sid" "$SESSION_HOST" > "$TMP/usage.json" || return 0
  local code; code="$(curl -s --max-time 20 -o /dev/null -w '%{http_code}' -X PUT "$BASE/ExecutionPlan/$PLAN/usage" \
    -H "x-api-key: $TOKEN" -H 'content-type: application/json' -H 'X-Execution-Client: skill' --data-binary "@$TMP/usage.json" 2>/dev/null)"
  [[ "${1:-}" == "--quiet" ]] || jq -r --arg c "$code" '"custo desta sessao no plano: \(.turns) turnos · saida \(.outputTokens) · cache lido \(.cacheReadTokens) · cache escrito \(.cacheWriteTokens) (HTTP \($c))",
    (if ((.sources // []) | map(.tokens) | add // 0) > 0 then "leitura: " + ([.sources[] | select(.calls > 0) | "\(.key) \(.calls)× ~\(.tokens) tok"] | join(" · ")) else empty end)' "$TMP/usage.json"
}
go_offline() { # <motivo>
  jq -n --arg card "$CARD" --arg why "$1" '{planId:null, card:$card, offline:true, reason:$why}' > "$STATE"
  echo "PLANO INDISPONIVEL ($1) — a analise segue sem o plano de execucao; os comandos do plano serao ignorados."
  exit 0
}

# --- HTTP ------------------------------------------------------------------------------------------
# api <METHOD> <path> [json-body-file] -> corpo em $TMP/resp, retorna o HTTP code em $CODE.
# 3 tentativas com espera (rede/5xx/409). Code 000 = sem conexao.
api() {
  local method="$1" path="$2" body="${3:-}" attempt
  local args=(-s --max-time 60 -o "$TMP/resp" -w '%{http_code}' -X "$method" "$BASE/ExecutionPlan$path"
              -H "x-api-key: $TOKEN" -H 'accept: application/json' -H 'X-Execution-Client: skill')
  [[ -n "$body" ]] && args+=(-H 'content-type: application/json' --data-binary "@$body")
  for attempt in 1 2 3; do
    CODE="$(curl "${args[@]}" 2>/dev/null)"; CODE="${CODE:-000}"
    [[ "$CODE" =~ ^(000|5..|409|429)$ ]] || return 0
    [[ $attempt -lt 3 ]] && sleep $((attempt * 2))
  done
  return 0
}

api_upload() { # <path> <file> <kind> <stepKey> <description>
  local path="$1" file="$2" kind="$3" key="$4" desc="$5" attempt
  local args=(-s --max-time 120 -o "$TMP/resp" -w '%{http_code}' -X POST "$BASE/ExecutionPlan$path"
              -H "x-api-key: $TOKEN" -H 'X-Execution-Client: skill' -F "file=@$file")
  [[ -n "$kind" ]] && args+=(-F "kind=$kind")
  [[ -n "$key" ]] && args+=(-F "stepKey=$key")
  [[ -n "$desc" ]] && args+=(-F "description=$desc")
  for attempt in 1 2 3; do
    CODE="$(curl "${args[@]}" 2>/dev/null)"; CODE="${CODE:-000}"
    [[ "$CODE" =~ ^(000|5..|409|429)$ ]] || return 0
    [[ $attempt -lt 3 ]] && sleep $((attempt * 2))
  done
  return 0
}

# 0085: chamada a outro controller do PRMake (WorkItems, Skills, PullRequest...): <METHOD> <caminho> [corpo.json]
# -> corpo em $TMP/resp, HTTP em $CODE (2 tentativas em rede/5xx).
prmake_req() {
  local args=(-s --max-time 60 -o "$TMP/resp" -w '%{http_code}' -X "$1" "$BASE/$2" -H "x-api-key: $TOKEN"
              -H 'accept: application/json' -H 'X-Execution-Client: skill') attempt
  [[ -n "${3:-}" ]] && args+=(-H 'content-type: application/json' --data-binary "@$3")
  for attempt in 1 2; do
    CODE="$(curl "${args[@]}" 2>/dev/null)"; CODE="${CODE:-000}"
    [[ "$CODE" =~ ^(000|5..)$ ]] || return 0
    [[ $attempt -lt 2 ]] && sleep 2
  done
  return 0
}

is_transient() { [[ "$CODE" =~ ^(000|5..|409|429)$ ]]; }
resp_error() { jq -r '.error // .message // .' "$TMP/resp" 2>/dev/null | head -c 500; }

# --- Comentarios e anexos do usuario (0031) --------------------------------------------------------
REFS_DIR="$CARD_DIR/anexos-prmake"
NOTES_SEEN="$CARD_DIR/.prmake-notes-seen"
human_size() { awk -v b="$1" 'BEGIN{ if (b<1024) printf "%d B", b; else if (b<1048576) printf "%.0f KB", b/1024; else printf "%.1f MB", b/1048576 }'; }
# Baixa um arquivo do plano (se ainda nao estiver igual) e imprime o caminho local.
fetch_artifact() { # <planId> <artifactId> <numero> <nome> <sha256>
  mkdir -p "$REFS_DIR"
  local target="$REFS_DIR/$3-$4"
  if [[ ! -f "$target" || "$(sha256 "$target")" != "$5" ]]; then
    curl -s --max-time 120 -H "x-api-key: $TOKEN" -H 'X-Execution-Client: skill' -o "$target" "$BASE/ExecutionPlan/$1/artifacts/$2/content?download=true" \
      || { warn "falha ao baixar $4"; return 1; }
  fi
  printf '%s' "$target"
}
# Todos os arquivos do card (todos os planos) em $TMP/card-artifacts.json: [{planId,id,number,name,kind,contentType,size,sha256,noteId}]
card_artifacts() {
  api GET "/card/$CARD"
  [[ "$CODE" == "200" ]] || die "HTTP $CODE ao listar os planos do card: $(resp_error)"
  echo '[]' > "$TMP/card-artifacts.json"
  for pid in $(jq -r '.[].id' "$TMP/resp"); do
    api GET "/$pid"
    [[ "$CODE" == "200" ]] || continue
    jq -s '.[0] + [.[1].artifacts[] | {planId: (.planId // $pid), id, number, name, kind, contentType, size, sha256, noteId}]' \
      --arg pid "$pid" "$TMP/card-artifacts.json" "$TMP/resp" > "$TMP/ca.json" && mv "$TMP/ca.json" "$TMP/card-artifacts.json"
  done
}

# Configuracao das skills (0030): GET Skills/config — regras de branch, padroes, prompts e campos do DevOps.
# Tudo o que pode mudar fica no PRMake (tela de plugins), nunca fixo na skill.
SETTINGS="$CARD_DIR/.prmake-settings.json"
load_settings() {
  local code
  code="$(curl -s --max-time 30 -o "$TMP/settings" -w '%{http_code}' -H "x-api-key: $TOKEN" "$BASE/Skills/config" 2>/dev/null)"
  if [[ "$code" =~ ^2 ]] && jq -e '.available' "$TMP/settings" >/dev/null 2>&1; then
    cp "$TMP/settings" "$SETTINGS"
  elif [[ -s "$SETTINGS" ]]; then
    warn "PRMake indisponivel (HTTP ${code:-000}): usando a ultima configuracao salva ($SETTINGS)"
  else
    die "configuracao das skills indisponivel (HTTP ${code:-000}; plugin 'Skills Configurations' ausente?) — avise o usuario"
  fi
}
# RCA no padrao da aplicacao: o "Modelo do RCA" do prompt de Bug configurado no PRMake (o mesmo da gerar-prmake),
# conferido antes de gravar — com ou sem codigo. RCA_CHECK=0 pula (so com o usuario pedindo).
check_rca() { # <rca.md>
  [[ "${RCA_CHECK:-1}" == "0" ]] && return 0
  local checker prompt="$CARD_DIR/analises/rca-prompt.txt"
  checker="$(cd "$(dirname "$0")/../.." && pwd)/gerar-prmake/scripts/rca_check.py"
  [[ -f "$checker" ]] || checker="$HOME/.claude/skills/gerar-prmake/scripts/rca_check.py"
  [[ -f "$checker" ]] || { warn "rca_check.py ausente (skill gerar-prmake): formato do RCA nao conferido"; return 0; }
  (load_settings) >/dev/null 2>&1 || true
  mkdir -p "$CARD_DIR/analises"
  jq -r '.prompts.bug // empty' "$SETTINGS" 2>/dev/null > "$prompt" || true
  [[ -s "$prompt" ]] || { warn "prompt de Bug nao configurado no PRMake: formato do RCA nao conferido"; return 0; }
  python3 "$checker" "$prompt" "$1" "$CARD" || die "RCA fora do padrao — reescreva $1 seguindo o Modelo do RCA de $prompt (ingles, um titulo por secao) e grave de novo"
}
setting() { jq -r --arg k "$1" '.settings[$k] // empty | if type == "string" then . else tojson end' "$SETTINGS"; }
# 0085: sufixo da branch por destino (Skills Configurations -> BranchSuffixByTarget, ex.: {"release-version":"-rv"}).
target_suffix() { # <destino>
  jq -r --arg t "$1" '(.settings.BranchSuffixByTarget // {}) | (if type == "string" then (fromjson? // {}) else . end)
    | (.[$t] // (to_entries | map(select((.key | ascii_downcase) == ($t | ascii_downcase))) | .[0].value) // empty)' "$SETTINGS" 2>/dev/null
}
# Preenche {card}, {summary}, {target}, {TARGET} num padrao.
fill_pattern() { # <padrao> [target] [summary]
  local t="${2:-}" up
  up="$(printf '%s' "$t" | tr '[:lower:]' '[:upper:]')"
  printf '%s' "$1" | sed -e "s|{card}|$CARD|g" -e "s|{TARGET}|$up|g" -e "s|{target}|$t|g" -e "s|{summary}|${3:-<resumo>}|g"
}

# Envio que nao pode se perder: se falhar por rede/servidor, vai para a fila local.
send_or_queue() { # <METHOD> <path> <json-body-file>
  local method="$1" path="$2" body="$3"
  flush_quiet
  api "$method" "$path" "$body"
  if [[ "$CODE" =~ ^2 ]]; then return 0; fi
  if is_transient; then
    jq -cn --arg m "$method" --arg p "$path" --slurpfile b "$body" '{m:$m,p:$p,b:$b[0]}' >> "$OUTBOX"
    warn "PRMake indisponivel (HTTP $CODE): envio guardado na fila local ($OUTBOX)"
    return 0
  fi
  die "HTTP $CODE em $method $path: $(resp_error)"
}

upload_or_queue() { # <file> <kind> <key> <desc>
  local file="$1" kind="$2" key="$3" desc="$4"
  # 0101: script SQL passa pelos padroes antes de subir (efeito block = nao envia; PRMake fora = segue).
  if [[ "$(printf '%s' "$file" | tr 'A-Z' 'a-z')" == *.sql ]]; then
    standards_check_file "$file" sql || die "padrao com efeito block em $(basename "$file") — corrija os achados acima e envie de novo"
  fi
  flush_quiet
  api_upload "/$PLAN/artifacts" "$file" "$kind" "$key" "$desc"
  if [[ "$CODE" =~ ^2 ]]; then echo "   enviado: $(basename "$file") ($(jq -r '.kind' "$TMP/resp"), $(jq -r '.size' "$TMP/resp") bytes)"; return 0; fi
  if is_transient; then
    jq -cn --arg p "/$PLAN/artifacts" --arg f "$file" --arg k "$kind" --arg s "$key" --arg d "$desc" \
      '{m:"UPLOAD",p:$p,f:$f,kind:$k,stepKey:$s,description:$d}' >> "$OUTBOX"
    warn "PRMake indisponivel (HTTP $CODE): arquivo $(basename "$file") guardado na fila local"
    return 0
  fi
  die "HTTP $CODE ao enviar $(basename "$file"): $(resp_error)"
}

# Reenvia a fila na ordem; para no primeiro que ainda falhar (preserva a ordem dos pedacos).
flush_outbox() {
  [[ -s "$OUTBOX" ]] || return 0
  local total sent=0 line m p
  total=$(wc -l < "$OUTBOX" | tr -d ' ')
  : > "$TMP/rest"
  local failed=0
  while IFS= read -r line; do
    [[ -z "$line" ]] && continue
    if [[ $failed -eq 1 ]]; then echo "$line" >> "$TMP/rest"; continue; fi
    m=$(jq -r '.m' <<<"$line"); p=$(jq -r '.p' <<<"$line")
    if [[ "$m" == "UPLOAD" ]]; then
      local f; f=$(jq -r '.f' <<<"$line")
      [[ -f "$f" ]] || { sent=$((sent + 1)); continue; }
      api_upload "$p" "$f" "$(jq -r '.kind' <<<"$line")" "$(jq -r '.stepKey' <<<"$line")" "$(jq -r '.description' <<<"$line")"
    else
      # Arquivo proprio: o corpo do envio atual ($TMP/body) nao pode ser sobrescrito pela fila.
      jq -c '.b' <<<"$line" > "$TMP/queued-body"
      api "$m" "$p" "$TMP/queued-body"
    fi
    if [[ "$CODE" =~ ^2 ]] || ! is_transient; then
      [[ "$CODE" =~ ^2 ]] || warn "descartado da fila (HTTP $CODE): $m $p — $(resp_error)"
      sent=$((sent + 1))
    else
      failed=1; echo "$line" >> "$TMP/rest"
    fi
  done < "$OUTBOX"
  mv "$TMP/rest" "$OUTBOX"
  [[ -s "$OUTBOX" ]] || rm -f "$OUTBOX"
  [[ $sent -gt 0 ]] && echo "   fila local: $sent de $total reenviado(s)" >&2
  return 0
}
flush_quiet() { [[ -s "$OUTBOX" ]] && flush_outbox; return 0; }

# 0085: tipo do plano — analisar-us quando o card e User Story (o PRMake escolhe a skill da fila por ele).
# PRMAKE_PLAN_KIND > System.WorkItemType do card ja lido (dados/card.json do contexto) > analisar-bug.
plan_kind() {
  if [[ -n "${PRMAKE_PLAN_KIND:-}" ]]; then printf '%s' "$PRMAKE_PLAN_KIND"; return; fi
  if [[ -s "$CARD_DIR/dados/card.json" ]] \
     && [[ "$(jq -r '.fields["System.WorkItemType"] // ""' "$CARD_DIR/dados/card.json" 2>/dev/null)" == "User Story" ]]; then
    printf 'analisar-us'; return
  fi
  printf 'analisar-bug'
}

# r5 (0085): como chamar a fase de entrega nas mensagens — US = implementacao, Bug = correcao (a fase no PRMake e "correction").
delivery_name() { [[ "$(plan_kind)" == analisar-us ]] && printf 'implementacao' || printf 'correcao'; }

default_steps() {
  # 0063: as etapas padrao vem do PRMake (Skills Configurations -> AnalysisDefaultSteps); o texto abaixo e so a reserva
  # para quando a configuracao nao responde. Titulos/descricoes aparecem na tela do card (por isso com acentuacao).
  [[ -s "$SETTINGS" ]] || (load_settings) >/dev/null 2>&1 || true
  local cfg
  if [[ "$(plan_kind)" == analisar-us ]]; then
    # 0085: analise de User Story — sem causa raiz/RCA (UsAnalysisDefaultSteps no PRMake; abaixo, a reserva).
    cfg="$( [[ -s "$SETTINGS" ]] && setting UsAnalysisDefaultSteps 2>/dev/null)"
    if [[ -n "$cfg" ]] && jq -e 'type == "array" and length > 0 and all(.[]; .key and .title)' <<<"$cfg" >/dev/null 2>&1; then
      printf '%s\n' "$cfg"; return
    fi
    cat <<'EOF'
[
 {"key":"identificar-card","title":"Identificar a US","description":"Descobrir o número do card (branch feature/us ou informado) e criar a pasta de artefatos."},
 {"key":"coletar-dados","title":"Ler a US","description":"Título, estado, descrição, critérios de aceite, discussion e anexos da User Story no PRMake/Azure DevOps."},
 {"key":"entender-us","title":"Entender a US","description":"Objetivo, quem usa, regras e critérios de aceite numerados (CA-1, CA-2...); o que está claro e o que é dúvida."},
 {"key":"consultar-base","title":"Consultar a Base Solvace","description":"Engenharia reversa do módulo (prmake_base_search/get com o card, termos em português e inglês), armadilhas e Knowledge Center. Conclui citando os itens usados (módulo#ID) ou “lacuna: o que a base não cobre”."},
 {"key":"mapear-codigo","title":"Mapear no código onde a US entra","description":"Confirmar no código os “Onde:” dos itens usados e levantar os pontos de alteração (telas, APIs, tabelas) por repositório."},
 {"key":"desenhar-solucao","title":"Desenhar a solução","description":"Opções de solução com o impacto na base (prmake_base_impact), os critérios de aceite que cada uma cobre, riscos e esforço."},
 {"key":"montar-analise","title":"Montar a análise da US","description":"Escrever a análise em markdown: entendimento, critérios de aceite, solução proposta, impacto e entregas."},
 {"key":"publicar","title":"Publicar na timeline","description":"Postar a análise completa na Timeline do card."},
 {"key":"propor-solucoes","title":"Propor a solução e decidir com você","kind":"question","description":"Apresentar as opções (prós, contras, riscos, entregas) e perguntar o que for preciso — responda no PRMake ou no Claude. Com as respostas, nasce o plano de implementação e os itens de trabalho."}
]
EOF
    return
  fi
  cfg="$( [[ -s "$SETTINGS" ]] && setting AnalysisDefaultSteps 2>/dev/null)"
  if [[ -n "$cfg" ]] && jq -e 'type == "array" and length > 0 and all(.[]; .key and .title)' <<<"$cfg" >/dev/null 2>&1; then
    printf '%s\n' "$cfg"; return
  fi
  cat <<'EOF'
[
 {"key":"identificar-card","title":"Identificar o card","description":"Descobrir o número do card (branch hotfix/bugfix ou informado) e criar a pasta de artefatos."},
 {"key":"coletar-dados","title":"Ler o card","description":"Buscar título, estado, tipo e repro steps do card no PRMake/Azure DevOps."},
 {"key":"consultar-base","title":"Consultar a Base Solvace","description":"Engenharia reversa do módulo (itens do contexto; prmake_base_search/get com o card, termos em português e inglês), armadilhas e Knowledge Center. Conclui citando os itens usados (módulo#ID) ou “lacuna: o que a base não cobre”."},
 {"key":"consultar-sentry","title":"Consultar o Sentry","description":"Módulo revamp com erro relatado: a issue do Sentry no ambiente e no dia do relato ±1 — onde acontece (frames do nosso código), desde quando, quais clientes/ambientes e os logs antes do erro; o stacktrace aponta onde olhar no código. Legado, só dados ou pedido de melhoria: cancelar com o motivo."},
 {"key":"investigar-codigo","title":"Confirmar no código","description":"Confirmar no código os “Onde:” dos itens usados e reconstruir o fluxo até o erro; arquivo sem item que o cite: buscar na base antes de abrir."},
 {"key":"consultar-ambiente","title":"Consultar dados e ambiente","description":"Quando necessário: Cognito (usuário/ambiente) e SQL Server somente leitura."},
 {"key":"causa-raiz","title":"Levantar a causa raiz","description":"Hipóteses priorizadas e pontos suspeitos (caminho:linha); o que é confirmado e o que é hipótese."},
 {"key":"montar-analise","title":"Montar a análise e os scripts","description":"Escrever a análise em markdown e, se houver, os scripts (ex.: SQL de correção e rollback)."},
 {"key":"publicar","title":"Publicar na timeline","description":"Postar a análise completa na Timeline do card."},
 {"key":"propor-solucoes","title":"Propor soluções e decidir com você","kind":"question","description":"Apresentar as opções de solução (prós, contras, riscos) e perguntar o que for preciso — responda no PRMake ou no Claude. Com as respostas, nasce o plano de correção."}
]
EOF
}

read_steps_arg() { # <arg> -> json array em $TMP/steps
  local src="${1:-}"
  if [[ -z "$src" ]]; then default_steps > "$TMP/steps"
  elif [[ "$src" == "-" ]]; then cat > "$TMP/steps"
  else [[ -f "$src" ]] || die "arquivo de etapas nao encontrado: $src"; cp "$src" "$TMP/steps"; fi
  jq -e 'type == "array" and length > 0' "$TMP/steps" >/dev/null || die "etapas devem ser um array JSON nao vazio"
}

print_plan() { # imprime o plano em $TMP/resp
  jq -r '"PLANO \(.id)  [\(.status)]  (\(.phase // "analysis"))  \(.title)",
         (.steps[] | "  [\(.status)] \(.key) — \(.title)"
            + (if (.executor // "claude") == "user" then "  (usuario)" else "" end)
            + (if .repository then "  repo=\(.repository)" else "" end)
            + (if ((.dependsOn // []) | length) > 0 then "  depende de: \(.dependsOn | join(","))" else "" end)
            + (if .held then "  PAUSADA por \(.heldBy // "uma pessoa") (nao comece)" else "" end)
            + (if .checkpoint then "\n      checkpoint: \(.checkpoint | gsub("\n"; " | "))" else "" end)
                                                          + (if .statusReason then "\n      motivo: \(.statusReason)" else "" end)),
         (if (.artifacts | length) > 0 then "  arquivos: " + ([.artifacts[] | "\(.kind)/\(.name)"] | join(", ")) else empty end),
         (if ((.questions // []) | length) > 0 then "  perguntas: " + ([.questions[] | "[\(.status)] \(.text | .[0:60])" + (if .answer then " => \(.answer | .[0:60])" else "" end)] | join(" | ")) else empty end),
         (if ((.links // []) | length) > 0 then "  links: " + ([.links[] | "\(.stepKey): \(.title // .url) [\(.status // "-")]"] | join(" | ")) else empty end)' "$TMP/resp"
}

print_questions() { # perguntas do plano em $TMP/resp, pelo numero (order) — substituida/cancelada aparece como tal
  jq -r '.questions // [] | sort_by(.order)[] | "\(.order). [\(.status)] \(.text)"
      + (if (.options | length) > 0 and .status != "cancelled" then "\n   opcoes:" + ([.options[] | "\n   - " + .label + (if .description then " — " + .description else "" end) + (if .recommended then " (recomendada)" else "" end)] | join("")) else "" end)
      + (if .answer then "\n   RESPOSTA (\(.answeredVia), \(.answeredBy)): \(.answer)" else "" end)
      + (if .replacedBy then "\n   SUBSTITUIDA pela pergunta \(.replacedBy)" + (if .answer then " — esta resposta NAO vale mais; vale a da \(.replacedBy)" else "" end) else "" end)
      + (if .status == "cancelled" and .cancelReason and (.replacedBy | not) then "\n   CANCELADA: \(.cancelReason)" else "" end)
      + "\n   id: \(.id)"' "$TMP/resp"
}

# Baixa para a pasta do card os arquivos da skill de um plano (anexos de comentario ficam em anexos-prmake/ — comando notes).
pull_plan() { # <planId>
  api GET "/$1"
  [[ "$CODE" == "200" ]] || die "HTTP $CODE: $(resp_error)"
  jq -r '.artifacts[] | select(.noteId == null) | "\(.id)\t\(.kind)\t\(.name)\t\(.sha256)"' "$TMP/resp" > "$TMP/list"
  while IFS=$'\t' read -r aid kind name sha; do
    case "$kind" in script) d=scripts;; analysis) d=analises;; data) d=dados;; image) d=imagens;; *) d=anexos;; esac
    mkdir -p "$CARD_DIR/$d"; target="$CARD_DIR/$d/$name"
    [[ -f "$target" && "$(sha256 "$target")" == "$sha" ]] && continue
    curl -s --max-time 120 -H "x-api-key: $TOKEN" -o "$target" "$BASE/ExecutionPlan/$1/artifacts/$aid/content?download=true" \
      && echo "   baixado: $d/$name"
  done < "$TMP/list"
}

executor_mode() { [[ "${PRMAKE_EXECUTOR:-0}" == 1 ]]; }
executor_exit() { # <o que esperaria>
  echo "MODO EXECUTOR: nao espere ($1). Registre no plano o que falta (etapa waiting/pergunta) e ENCERRE A VEZ —"
  echo "o PRMake retoma esta sessao sozinho quando a pessoa responder, concluir a etapa ou o PR for mesclado."
  exit 12
}

# --- Padroes de banco e de aplicacao (0101) ----------------------------------------------------------
# A conferencia e do PRMake (POST Governance/standards/check: efeito e modo de cada padrao, achados na trilha); aqui so
# o envio e a impressao. Nunca trava por rede: PRMake fora/sem o recurso = segue com um AVISO.
STANDARDS_MAX_BYTES=204800
standards_target_for() { # <arquivo> -> sql | migration | code
  local lower; lower="$(printf '%s' "$1" | tr '\\' '/' | tr 'A-Z' 'a-z')"
  case "$lower" in *.sql) echo sql ;; */migrations/*|migrations/*) echo migration ;; *) echo code ;; esac
}
standards_source() {
  if [[ "${PRMAKE_SPECIALIST:-0}" == 1 ]]; then echo specialist
  elif [[ "${PRMAKE_EXECUTOR:-0}" == 1 ]]; then echo executor
  else echo skill; fi
}
# Nome do repositorio pelo remote origin da pasta do arquivo (vazio fora de um repositorio).
standards_repo_of() { # <arquivo>
  local url; url="$(git -C "$(dirname "$1")" remote get-url origin 2>/dev/null | tr -d '\r')"
  [[ -n "$url" ]] || return 0
  url="${url%/}"; url="${url##*/}"; url="${url##*:}"; printf '%s' "${url%.git}"
}
# Confere um arquivo: imprime os achados; retorno 0 = ok/aviso/monitorar ou PRMake fora, 3 = efeito block.
standards_check_file() { # <arquivo> <target> [repo]
  local f="$1" target="$2" repo="${3:-}" src="$TMP/std-text" code bom
  [[ -f "$f" ]] || { warn "arquivo nao encontrado: $f"; return 0; }
  # Script salvo pelo SSMS costuma vir em UTF-16 (BOM FF FE / FE FF): converte para UTF-8 antes de mandar.
  bom="$(head -c 2 "$f" | od -An -tx1 | tr -d ' \n')"
  if [[ "$bom" == fffe || "$bom" == feff ]] && command -v iconv >/dev/null 2>&1; then
    iconv -f UTF-16 -t UTF-8 "$f" 2>/dev/null | head -c "$STANDARDS_MAX_BYTES" > "$src"
  else
    head -c "$STANDARDS_MAX_BYTES" "$f" > "$src"
  fi
  [[ -n "$repo" ]] || repo="$(standards_repo_of "$f")"
  jq -n --rawfile t "$src" --arg target "$target" --arg path "$(basename "$f")" --arg repo "$repo" --arg card "$CARD" \
    --arg s "$(standards_source)" \
    '{text:$t, target:$target, path:$path, source:$s} + (if $repo != "" then {repository:$repo} else {} end)
      + (if ($card | test("^[0-9]+$")) then {card:($card | tonumber)} else {} end)' > "$TMP/std-body.json" || return 0
  code="$(curl -s --max-time 20 -o "$TMP/std-resp" -w '%{http_code}' -X POST "$BASE/Governance/standards/check" \
    -H "x-api-key: $TOKEN" -H 'accept: application/json' -H 'content-type: application/json' -H 'X-Execution-Client: skill' \
    --data-binary "@$TMP/std-body.json" 2>/dev/null)"; code="${code:-000}"
  if [[ ! "$code" =~ ^2 ]] || ! jq -e 'type == "object"' "$TMP/std-resp" >/dev/null 2>&1; then
    warn "padroes (0101): nao conferi $(basename "$f") (HTTP $code) — segue sem a conferencia; diga isso no resultado"
    return 0
  fi
  jq -r --arg f "$(basename "$f")" '
    "padroes (0101) em \($f): decisao \(.decision // "allow") (modo \(.mode // "?")"
      + (if (.wouldDecide // "") != "" and .wouldDecide != .decision then ", no enforce seria \(.wouldDecide)" else "" end)
      + ") — \((.findings // []) | length) achado(s)",
    ((.findings // [])[:20][] | "  - \(.code // .key) [\(.effect // "monitor")] linha \(.line // "-"): \(.title // "")"
      + (if (.excerpt // "") != "" then "\n      trecho: \(.excerpt | gsub("\n"; " ") | .[0:160])" else "" end)
      + (if (.hint // "") != "" then "\n      dica: \(.hint)" else "" end)),
    (if ((.findings // []) | length) > 20 then "  ... e mais \((.findings | length) - 20)" else empty end)' "$TMP/std-resp"
  [[ "$(jq -r '.decision // "allow"' "$TMP/std-resp" | tr 'A-Z' 'a-z')" == block ]] && return 3
  return 0
}

case "$CMD" in
  start)
    TITLE=""; STEPS_ARG=""; FORCE_NEW=0
    for a in "$@"; do
      if [[ "$a" == "--new" ]]; then FORCE_NEW=1
      elif [[ -z "$TITLE" ]]; then TITLE="$a"
      else STEPS_ARG="$a"; fi
    done
    [[ -n "$TITLE" ]] || { [[ "$(plan_kind)" == analisar-us ]] && TITLE="Análise da US $CARD" || TITLE="Análise do bug $CARD"; }
    flush_quiet
    if [[ $FORCE_NEW -eq 0 ]]; then
      api GET "/card/$CARD/current"
      if [[ "$CODE" == "200" ]] && ! jq -e '.status == "completed" or .status == "cancelled"' "$TMP/resp" >/dev/null; then
        PLAN=$(jq -r '.id' "$TMP/resp")
        if jq -e '.phase == "correction"' "$TMP/resp" >/dev/null; then
          save_state "$PLAN" "$(jq -r '.parentPlanId' "$TMP/resp")" "$PLAN"
        else
          save_state "$PLAN" "$PLAN" ""
        fi
        if ! jq -e '.status == "running"' "$TMP/resp" >/dev/null; then
          jq -n '{status:"running", reason:"Retomado pela skill"}' > "$TMP/body"
          api POST "/$PLAN/status" "$TMP/body"
        fi
        register_session
        api GET "/$PLAN"
        echo "RETOMADO — continue da primeira etapa nao concluida, usando o checkpoint:"
        print_plan
        exit 0
      fi
      # Analise ja concluida e ainda sem plano de correcao (inclusive a feita na versao anterior da skill,
      # que parava em "publicar"): continua dela — nao refaz a analise.
      if [[ "$CODE" == "200" ]] && jq -e '.phase == "analysis" and .status == "completed"' "$TMP/resp" >/dev/null; then
        PLAN=$(jq -r '.id' "$TMP/resp")
        save_state "$PLAN" "$PLAN" ""
        if ! jq -e '[.steps[] | select(.key == "propor-solucoes")] | length > 0' "$TMP/resp" >/dev/null; then
          default_steps | jq '[.[] | select(.key == "propor-solucoes")]' > "$TMP/new-step.json"
          jq --slurpfile extra "$TMP/new-step.json" '{steps: ([.steps | sort_by(.order)[] | {key, title}] + $extra[0])}' "$TMP/resp" > "$TMP/body"
          api PUT "/$PLAN/steps" "$TMP/body"
          [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao acrescentar a etapa propor-solucoes: $(resp_error)"
          echo "ANALISE CONCLUIDA NA VERSAO ANTERIOR DA SKILL — acrescentei a etapa propor-solucoes."
          echo "Continue pelo passo 6 (propor solucoes e perguntar) usando a analise ja publicada: $CARD_DIR/analises/analise-inicial.md"
          echo "(pasta do card vazia? rode: prmake-plan.sh pull $CARD). Para refazer a analise do zero: start $CARD --new"
        else
          echo "ANALISE CONCLUIDA — ainda sem plano de $(delivery_name). Continue pelo passo 6 (perguntas sem resposta?) ou pelo passo 7"
          echo "(montar o plano de $(delivery_name) com as respostas: prmake-plan.sh answers $CARD). Para refazer do zero: start $CARD --new"
        fi
        register_session
        api GET "/$PLAN"
        print_plan
        exit 0
      fi
      [[ "$CODE" == "000" ]] && go_offline "PRMake inacessivel"
      [[ "$CODE" =~ ^(404|405)$ ]] && go_offline "API sem o recurso de plano de execucao (HTTP $CODE)"
      [[ "$CODE" =~ ^(401|403)$ ]] && die "HTTP $CODE: chave do PRMake recusada ou vencida (PRMAKE_TOKEN, prmake-agent token ou ~/.claude/prmake-token.txt) — se continuar, refaça a instalação pela tela Skills"
      [[ "$CODE" =~ ^5 ]] && go_offline "PRMake com erro (HTTP $CODE)"
      [[ "$CODE" =~ ^(200|204)$ ]] || die "HTTP $CODE ao buscar o plano do card: $(resp_error)"
    fi
    read_steps_arg "$STEPS_ARG"
    jq -n --arg card "$CARD" --arg title "$TITLE" --arg kind "$(plan_kind)" --slurpfile steps "$TMP/steps" \
      '{cardNumber:$card, kind:$kind, title:$title, steps:$steps[0]}' > "$TMP/body"
    api POST "" "$TMP/body"
    [[ "$CODE" == "000" ]] && go_offline "PRMake inacessivel"
    [[ "$CODE" =~ ^(404|405)$ ]] && go_offline "API sem o recurso de plano de execucao (HTTP $CODE)"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao criar o plano: $(resp_error)"
    PLAN=$(jq -r '.id' "$TMP/resp")
    save_state "$PLAN" "$PLAN" ""
    rm -f "$OUTBOX"
    register_session
    echo "NOVO PLANO criado:"
    print_plan
    ;;

  steps)
    require_plan; read_steps_arg "${1:--}"
    # Card 78728: lista parcial so muda as enviadas; STEPS_REPLACE=1 = a lista e o plano inteiro (pendentes omitidas saem).
    jq -n --slurpfile steps "$TMP/steps" --arg r "${STEPS_REPLACE:-}" '{steps:$steps[0], replace:($r == "1")}' > "$TMP/body"
    send_or_queue PUT "/$PLAN/steps" "$TMP/body" && echo "OK etapas"
    ;;

  step)
    require_plan; KEY="${1:?key}"; ST="${2:?status}"; REASON="${3:-}"
    # 0052: STEP_MESSAGE = resumo do advance (a trava da engenharia reversa procura os itens citados nele).
    STEP_RESULT=""; [[ -n "${STEP_RESULT_FILE:-}" ]] && STEP_RESULT="$(cat "$STEP_RESULT_FILE")"
    jq -n --arg s "$ST" --arg r "$REASON" --arg m "${STEP_MESSAGE:-}" --arg res "$STEP_RESULT" \
      '{status:$s} + (if $r != "" then {reason:$r} else {} end) + (if $m != "" then {message:$m} else {} end)
       + (if $res != "" then {result:$res} else {} end)' > "$TMP/body"
    send_or_queue PATCH "/$PLAN/steps/$KEY" "$TMP/body" && echo "OK $KEY -> $ST"
    ;;

  block)
    # 0037: nunca deixe uma etapa "em andamento" parada por algo que so o usuario resolve. O texto diz exatamente o que
    # ele precisa fazer (o que liberar, o comando, a alternativa) — e o que aparece no PRMake e no sino do topo.
    require_plan; KEY="${1:?key}"; TEXT="${2:-}"
    [[ -n "$TEXT" ]] || TEXT="$(cat)"
    [[ -n "${TEXT// /}" ]] || die "diga o que o usuario precisa fazer para destravar a etapa"
    TEXT="${TEXT:0:1000}"
    jq -n --arg r "$TEXT" '{status:"waiting", waitingOn:"user", reason:$r}' > "$TMP/body"
    send_or_queue PATCH "/$PLAN/steps/$KEY" "$TMP/body"
    jq -n --arg k "$KEY" --arg m "Aguardando voce: $TEXT" --arg cid "$(new_id)" \
      '{logs:[{clientId:$cid, stepKey:$k, kind:"warning", message:$m}]}' > "$TMP/body"
    send_or_queue POST "/$PLAN/logs" "$TMP/body"
    echo "OK $KEY -> aguardando o usuario. Diga o mesmo no chat e rode o vigia em segundo plano: prmake-plan.sh watch $CARD"
    ;;

  unblock)
    require_plan; KEY="${1:?key}"
    jq -n '{status:"running"}' > "$TMP/body"
    send_or_queue PATCH "/$PLAN/steps/$KEY" "$TMP/body" && echo "OK $KEY -> running"
    ;;

  advance)
    # Fecha uma etapa e abre a proxima numa chamada so (menos turnos = menos contexto relido).
    require_plan; ADV=(); RES_FILE=""
    while [[ $# -gt 0 ]]; do
      case "$1" in --result) RES_FILE="${2:?--result sem arquivo}"; shift 2 ;; *) ADV+=("$1"); shift ;; esac
    done
    FROM="${ADV[0]:?etapa que terminou}"; TO="${ADV[1]:--}"; MSG="${ADV[2]:-}"; KIND="${ADV[3]:-progress}"
    if [[ -n "$RES_FILE" ]]; then
      [[ "$RES_FILE" == "-" ]] && { cat > "$TMP/result.md"; RES_FILE="$TMP/result.md"; }
      [[ -s "$RES_FILE" ]] || die "resultado vazio: $RES_FILE"
      RES_FILE="$(cd "$(dirname "$RES_FILE")" && pwd)/$(basename "$RES_FILE")"
    fi
    STEP_MESSAGE="$MSG" STEP_RESULT_FILE="$RES_FILE" bash "$0" step "$CARD" "$FROM" completed >/dev/null || exit $?
    if [[ -n "$MSG" ]]; then bash "$0" log "$CARD" "$FROM" "$KIND" "$MSG" >/dev/null || exit $?; fi
    if [[ "$TO" != "-" ]]; then bash "$0" step "$CARD" "$TO" running >/dev/null || exit $?; fi
    if [[ "$TO" != "-" ]]; then echo "OK $FROM -> completed · $TO -> running"; else echo "OK $FROM -> completed"; fi
    ;;

  result)
    # Card 78505: o resultado da etapa na sub-tarefa do item (markdown rico). Para completar o de uma etapa ja concluida.
    require_plan; KEY="${1:?key}"; F="${2:--}"
    if [[ "$F" == "-" ]]; then cat > "$TMP/result.md"; F="$TMP/result.md"; fi
    [[ -s "$F" ]] || die "resultado vazio: $F"
    jq -n --rawfile res "$F" '{result:$res}' > "$TMP/body"
    send_or_queue PATCH "/$PLAN/steps/$KEY" "$TMP/body" && echo "OK resultado de $KEY"
    ;;

  activity)
    require_plan; KEY="${1:?key}"; TEXT="${2:?texto}"
    jq -n --arg a "$TEXT" '{activity:$a}' > "$TMP/body"
    send_or_queue PATCH "/$PLAN/steps/$KEY" "$TMP/body" && echo "OK"
    ;;

  log)
    require_plan; KEY="${1:--}"; KIND="${2:-info}"; MSG="${3:-}"
    [[ -n "$MSG" ]] || MSG="$(cat)"
    [[ -n "$MSG" ]] || die "mensagem vazia"
    [[ "$KEY" == "-" ]] && KEY=""
    # Mensagens longas viram varios pedacos (limite da API: 20 000 caracteres por registro).
    printf '%s' "$MSG" > "$TMP/msg"
    jq -Rs --arg k "$KEY" --arg kind "$KIND" --arg cid "$(new_id)" '
      [ . as $m | range(0; ($m | length); 18000) as $i
        | {clientId: "\($cid)-\($i)", kind: $kind, message: $m[$i:$i+18000]}
        + (if $k != "" then {stepKey: $k} else {} end) ] | {logs: .}' "$TMP/msg" > "$TMP/body"
    send_or_queue POST "/$PLAN/logs" "$TMP/body" && echo "OK log"
    ;;

  checkpoint)
    require_plan; KEY="${1:?key}"; TEXT="${2:-}"
    [[ -n "$TEXT" ]] || TEXT="$(cat)"
    jq -n --arg c "$TEXT" '{checkpoint:$c}' > "$TMP/body"
    send_or_queue PATCH "/$PLAN/steps/$KEY" "$TMP/body" && echo "OK checkpoint $KEY"
    ;;

  coderef)
    # 0075: fotografia do codigo citado — o Claude indica arquivo/linhas/trecho novo, o script le e faz o diff.
    # Card sem plano (itens de trabalho avulsos, sem .prmake-plan.json ou com o plano indisponivel): grava pelo card
    # (PUT/PATCH ExecutionPlan/card/<card>/code-refs/<ref>) — o PRMake usa o plano do card se houver, senao a
    # fotografia fica no card. Com plano: a rota do plano, como sempre.
    # 0115: o Especialista (token do caso) grava sempre pelo card — a fotografia fica na conversa do caso.
    PLAN="$( [[ -n "${PRMAKE_SPECIALIST:-}" ]] || plan_id)"
    if [[ -n "$PLAN" ]] && ! { [[ -f "$STATE" ]] && jq -e '.offline == true' "$STATE" >/dev/null 2>&1; }; then
      register_session; CR_ROUTE="/$PLAN"
    else
      CR_ROUTE="/card/$CARD"
    fi
    REF="${1:?ref (ex.: sa3-init)}"; shift
    CR_REPO=""; CR_DIR=""; CR_FILE=""; CR_SHA=""; CR_CTX=""; CR_ARGS=()
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --repo) CR_REPO="${2:?}"; shift 2 ;;
        --dir) CR_DIR="${2:?}"; shift 2 ;;
        --file) CR_FILE="${2:?}"; shift 2 ;;
        --implemented) CR_SHA="${2:?}"; shift 2 ;;
        --context) CR_CTX="${2:?}"; shift 2 ;;
        --lines|--change|--title|--why|--after|--notes|--branch) CR_ARGS+=("$1" "${2:?$1 sem valor}"); shift 2 ;;
        *) die "coderef: opcao desconhecida '$1'" ;;
      esac
    done
    [[ -n "$CR_FILE" ]] || die "coderef: informe --file <caminho relativo ao repositorio>"
    if [[ -z "$CR_DIR" ]]; then
      [[ -n "$CR_REPO" ]] || die "coderef: informe --repo <repositorio> (ou --dir <pasta>)"
      CR_DIR="$(bash "$(dirname "$0")/revamp-repos.sh" master "$CR_REPO")" || die "coderef: repositorio '$CR_REPO' nao encontrado (revamp-repos.sh where)"
      CR_ARGS+=(--branch master)
    fi
    [[ -n "$CR_REPO" ]] || CR_REPO="$(basename "$(git -C "$CR_DIR" remote get-url origin 2>/dev/null | sed 's/\.git$//')" 2>/dev/null)"
    if [[ -n "$CR_SHA" ]]; then
      python3 "$(dirname "$0")/coderef.py" implemented --dir "$CR_DIR" --file "$CR_FILE" --sha "$CR_SHA" > "$TMP/body" || exit 1
      api PATCH "$CR_ROUTE/code-refs/$REF" "$TMP/body"
    else
      if [[ -z "$CR_CTX" ]]; then
        [[ -s "$SETTINGS" ]] || (load_settings) >/dev/null 2>&1 || true
        CR_CTX="$( [[ -s "$SETTINGS" ]] && setting CodeRefContextLines 2>/dev/null)"
      fi
      [[ "$CR_CTX" =~ ^[0-9]+$ ]] || CR_CTX=30
      python3 "$(dirname "$0")/coderef.py" snapshot --dir "$CR_DIR" --file "$CR_FILE" --repo "$CR_REPO" --context "$CR_CTX" \
        ${CR_ARGS[@]+"${CR_ARGS[@]}"} > "$TMP/body" || exit 1
      api PUT "$CR_ROUTE/code-refs/$REF" "$TMP/body"
    fi
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE em coderef $REF: $(resp_error)"
    jq -r '"OK coderef \(.ref) \(.change) \(.path):\(.startLine)-\(.endLine)\(if .hasProposal then " +proposta" else "" end)\(if .hasImplemented then " +feito" else "" end) — cite com [texto](ref:\(.ref))"' "$TMP/resp"
    ;;

  evidencias)
    require_plan
    if [[ "${1:-}" == "--skip" ]]; then
      jq -n --arg r "${2:?motivo (o que o usuario autorizou)}" '{reason:$r}' > "$TMP/body"
      api POST "/$PLAN/evidence/skip" "$TMP/body"
    else
      api POST "/$PLAN/evidence/import"
    fi
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE em evidencias: $(resp_error)"
    jq -r '
      (if .error then "ERRO ao ler o DevOps: \(.error)" else empty end),
      (if .skipReason then "Seguindo sem as evidencias: \(.skipReason)" else empty end),
      (if (.items | length) == 0 then "Nenhuma evidencia no card (sem anexos nem imagens na descricao/discussion)."
       else "\(.items | length) evidencia(s) do card no DevOps (guardadas nos arquivos do plano):" end),
      (.items[] | if .number then
          "  #\(.number) \(.name)\(if .remote then " (so no DevOps, \((.size // 0) / 1048576 | floor) MB)" else "" end) — \(.sourceDetail // .source) · \(if .readingNumber then "leitura #\(.readingNumber)" elif .needsReading then "PRECISA DE LEITURA (leitor-de-evidencias)" elif .readAt then "aberta" else "NAO ABERTA" end)"
        else "  (nao importada) \(.name) — \(.source)\(if .sourceDetail then " (\(.sourceDetail))" else "" end): \(.error // "")" end),
      (if ([.items[] | select(.number and .readable and (.needsReading | not) and (.readAt | not))] | length) > 0
       then "Abra TODAS as NAO ABERTAS antes da causa raiz: prmake_attachment(card, #n) ou bash $PLAN attachment <card> #n + Read (Office/e-mail: evidence-text.py)." else empty end),
      (if ([.items[] | select(.number and .needsReading and (.readingNumber | not))] | length) > 0
       then "As PRECISA DE LEITURA: um subagente leitor-de-evidencias por evidencia, em paralelo (ele baixa o original e grava a leitura) — veja Leitor de evidencias na SKILL.md." else empty end)
    ' "$TMP/resp" | sed "s|\$PLAN|$0|"
    ;;

  handoff)
    require_plan; TEXT="${1:-}"
    [[ -n "$TEXT" ]] || TEXT="$(cat)"
    jq -n --arg t "$TEXT" '{text:$t}' > "$TMP/body"
    api PUT "/$PLAN/handoff" "$TMP/body"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE em handoff: $(resp_error)"
    jq -r '"OK handoff — situacao: \(.icon) \(.title)\(if .next then " · proximo: \(.next)" else "" end)"' "$TMP/resp"
    ;;

  handling)
    # 0117: o tratamento do card inteiro (planos, TODOS os itens, situacao, pendencias do fechamento) — contexto dos textos.
    api GET "/card/$CARD/handling"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE em handling: $(resp_error)"
    mkdir -p "$CARD_DIR/analises"
    jq -r '.markdown' "$TMP/resp" | tee "$CARD_DIR/analises/tratamento.md"
    ;;

  situation)
    api GET "/card/$CARD/situation"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE em situation: $(resp_error)"
    jq -r '.markdown' "$TMP/resp"
    ;;

  upload)
    require_plan; FILE="${1:?arquivo}"; [[ -f "$FILE" ]] || die "arquivo nao encontrado: $FILE"
    FILE="$(cd "$(dirname "$FILE")" && pwd)/$(basename "$FILE")"
    upload_or_queue "$FILE" "${2:-}" "${3:-}" "${4:-}"
    ;;

  sync)
    require_plan; KEY="${1:-}"
    flush_quiet
    api GET "/$PLAN"
    [[ "$CODE" == "200" ]] && jq -r '.artifacts[] | "\(.kind)/\(.name) \(.sha256)"' "$TMP/resp" > "$TMP/remote" || : > "$TMP/remote"
    # Anexos que o usuario pos nos comentarios (qualquer plano do card) nunca sobem de novo como arquivo da skill.
    [[ "$CODE" == "200" ]] && jq -r '[.notes[]?.attachments[]?.sha256] | .[]' "$TMP/resp" > "$TMP/user-shas" || : > "$TMP/user-shas"
    count=0; skipped=0
    for pair in "scripts:script" "analises:analysis" "dados:data" "imagens:image" "anexos:attachment"; do
      dir="$CARD_DIR/${pair%%:*}"; kind="${pair##*:}"
      [[ -d "$dir" ]] || continue
      while IFS= read -r -d '' f; do
        name="$(basename "$f")"
        # Imagem dentro de outra pasta continua sendo imagem (a tela mostra a previa).
        k="$kind"; case "$(printf '%s' "${name##*.}" | tr 'A-Z' 'a-z')" in png|jpg|jpeg|gif|webp|bmp|svg) k="image";; esac
        # 0050: texto do chamado tem tipo proprio (so no plano de correcao).
        [[ "$k" == "analysis" && "$(printf '%s' "$name" | tr 'A-Z' 'a-z')" == chamado*.md ]] && k="ticket"
        remote_sha=$(awk -v n="$k/$name" '$1 == n {print $2}' "$TMP/remote")
        local_sha="$(sha256 "$f")"
        [[ "$remote_sha" == "$local_sha" ]] && continue
        grep -qx "$local_sha" "$TMP/user-shas" && continue
        # 0050: arquivo recusado pela regra (ex.: script que altera dados no plano de analise) nao para o sync.
        if ! ( upload_or_queue "$f" "$k" "$KEY" "" ); then
          skipped=$((skipped + 1)); continue
        fi
        count=$((count + 1))
      done < <(find "$dir" -maxdepth 1 -type f ! -name '.*' -print0 | sort -z)
    done
    echo "OK sync ($count arquivo(s) enviado(s))"
    [[ $skipped -gt 0 ]] && warn "$skipped arquivo(s) recusado(s) neste plano — veja o motivo acima (script de alteracao e chamado vao no plano de correcao)"
    :
    ;;

  status)
    require_plan; ST="${1:?status}"; REASON="${2:-}"; SUMMARY_FILE="${3:-}"
    if [[ -n "$SUMMARY_FILE" && -f "$SUMMARY_FILE" ]]; then
      jq -n --arg s "$ST" --arg r "$REASON" --rawfile sum "$SUMMARY_FILE" \
        '{status:$s, summary:$sum} + (if $r != "" then {reason:$r} else {} end)' > "$TMP/body"
    else
      jq -n --arg s "$ST" --arg r "$REASON" '{status:$s} + (if $r != "" then {reason:$r} else {} end)' > "$TMP/body"
    fi
    send_or_queue POST "/$PLAN/status" "$TMP/body" && echo "OK plano -> $ST"
    send_usage --quiet
    ;;

  usage)
    require_plan; send_usage
    ;;

  contexto)
    # 0033: tudo o que a analise precisa no inicio, num turno so (economiza tokens).
    SELF="$0"; SCRIPTS="$(cd "$(dirname "$0")" && pwd)"; SK="${BASE_SOLVACE_SCRIPTS:-$HOME/.claude/skills/base-solvace/scripts}"
    CARDS_DIR="$CARDS_ROOT" bash "$SCRIPTS/card-init.sh" "$CARD" >/dev/null
    echo "=== CARD $CARD (pasta: $CARD_DIR)"
    MANIFEST_OUT="$(OUTDIR="$CARD_DIR/dados" bash "$SCRIPTS/bug-fetch.sh" "$CARD" 2>&1)" || warn "nao consegui ler o card: $MANIFEST_OUT"
    grep -E "^(workItemType|fluxo)=" <<<"$MANIFEST_OUT"
    CTITLE="$(sed -n 's/^title=//p' <<<"$MANIFEST_OUT")"
    RESUMO="$CARD_DIR/dados/card-resumo.txt"
    if [[ -s "$RESUMO" ]]; then
      echo "--- campos do card (o card.json bruto nao precisa ser aberto)"; head -c 2500 "$RESUMO"; echo
    else
      grep -E "^(state|area|title)=" <<<"$MANIFEST_OUT"
    fi
    CMOD="$(sed -n 's/^Module: //p' "$RESUMO" 2>/dev/null | head -1)"
    DESC="$CARD_DIR/dados/description.txt"
    if [[ -s "$DESC" ]]; then
      echo "--- repro steps/descricao ($(wc -c < "$DESC" | tr -d ' ') bytes; inteiro em $DESC)"
      head -c 4000 "$DESC"; [[ $(wc -c < "$DESC") -gt 4000 ]] && echo "…(cortado — leia o arquivo se precisar)"; echo
    fi
    if [[ "$(plan_kind)" == analisar-us ]]; then
      # 0085: User Story — criterios de aceite (bug-fetch.sh) e plano analisar-us (sem causa raiz/RCA).
      CA="$CARD_DIR/dados/criterios-aceite.txt"
      if [[ -s "$CA" ]]; then
        echo "--- criterios de aceite ($(wc -c < "$CA" | tr -d ' ') bytes; inteiros em $CA)"
        head -c 3000 "$CA"; [[ $(wc -c < "$CA") -gt 3000 ]] && echo "…(cortado — leia o arquivo se precisar)"; echo
      else
        echo "--- criterios de aceite: (o card nao tem — pergunte ou derive da descricao e diga isso na analise)"
      fi
      echo; echo "=== PLANO (User Story — analisar-us: siga a skill analisar-us)"
      bash "$SELF" start "$CARD" "${1:-Analise da US $CARD${CTITLE:+: ${CTITLE:0:120}}}" 2>&1
    else
      echo; echo "=== PLANO"
      bash "$SELF" start "$CARD" "${1:-Analise do bug $CARD${CTITLE:+: ${CTITLE:0:120}}}" 2>&1
    fi
    echo; echo "=== COMENTARIOS E ANEXOS DO USUARIO"
    bash "$SELF" notes "$CARD" 2>&1
    echo
    # 0076: tudo o que o card tem de evidencia (anexos, prints da descricao e da discussion) vai para o plano agora.
    echo "=== EVIDENCIAS DO CARD (DevOps)"
    bash "$SELF" evidencias "$CARD" 2>&1 || echo "(nao deu para importar — veja o erro acima; a analise nao conclui sem as evidencias)"
    DISC="$CARD_DIR/dados/discussion.txt"
    if [[ -s "$DISC" ]]; then
      echo; echo "=== DISCUSSION DO CARD ($(grep -c '^--- ' "$DISC") comentario(s); inteira em $DISC)"
      head -c 3500 "$DISC"; [[ $(wc -c < "$DISC") -gt 3500 ]] && echo "…(cortado — leia o arquivo inteiro)"; echo
    fi
    echo
    # 0052: engenharia reversa do modulo do card — os itens que casam com o titulo/repro ja vem com o texto, e o card
    # fica registrado (a etapa investigar-codigo so conclui consultando/citando a base quando o modulo esta completo).
    RE_Q="${CTITLE:-} $(head -c 600 "$DESC" 2>/dev/null | tr '\n\r\t' '   ')"
    RE_OUT="$(curl -s --max-time 90 -G "$BASE/ReverseEngineering/for-card/$CARD" -H "x-api-key: $TOKEN" \
      --data-urlencode "module=$CMOD" --data-urlencode "q=${RE_Q:0:900}" -w '\n%{http_code}' 2>/dev/null)"
    if [[ "${RE_OUT##*$'\n'}" =~ ^2 ]]; then
      printf '%s\n\n' "${RE_OUT%$'\n'*}"
    else
      echo "=== ENGENHARIA REVERSA indisponivel (HTTP ${RE_OUT##*$'\n'}) — use prmake_base_search (MCP) ou kb.sh"; echo
    fi
    if [[ -f "$SK/kb.sh" ]]; then
      bash "$SK/kc.sh" sync --quiet 2>/dev/null || true
      bash "$SK/kb.sh" sync --quiet 2>/dev/null || true
      echo "=== BASE SOLVACE (projetos ligados ao card — legado edv-solvace = legado-*, nova = revamp-* · ficha: kb.sh show <projeto> · secao: kb.sh show <projeto> <secao> · outros: kb.sh index <termos>)"
      bash "$SK/kb.sh" index "${CTITLE:-${1:-}} $CMOD" --max 3 2>/dev/null || echo "(indice indisponivel)"
      echo "(ANTES de qualquer busca no codigo: a engenharia reversa acima e prmake_base_search/prmake_base_get (MCP, com o card); sem item: kb.sh show <projeto do mundo certo> modulos. Base sem o caso → busca so na pasta do modulo e registre a lacuna)"
      echo; echo "=== KNOWLEDGE CENTER (regras de negocio relacionadas — kc.sh article <n> para o texto inteiro)"
      bash "$SK/kc.sh" search "${CTITLE:-${1:-$CARD}} $CMOD" --limit 3 2>/dev/null || echo "(KC indisponivel)"
    else
      echo "(skill base-solvace nao instalada — rode: bash ~/.claude/skills/.prmake/prmake-skills.sh update base-solvace)"
    fi
    # 0085: regras do PRMake para o card ja no cache (dados/regras.md) — branches por destino para a correcao/itens.
    bash "$SELF" rules "$CARD" --skill "$(plan_kind)" >/dev/null 2>&1 || true
    # 0037: o usuario precisa saber logo se o Claude consegue ler o banco do cliente (nunca mostra senha).
    echo; echo "=== ACESSO AOS BANCOS DOS CLIENTES (somente leitura)"
    CREDS="${SQLSERVER_CREDENTIALS:-$HOME/.claude/sqlserver-credentials.json}"
    if [[ -s "$CREDS" ]] && jq -e '(.servers // []) | length > 0' "$CREDS" >/dev/null 2>&1; then
      jq -r '"servidores com credencial nesta maquina: " + ([.servers[] | (.alias // "?") + " (" + ((.hosts // []) | join(", ")) + ")"] | join("; "))' "$CREDS"
      echo "(teste o do cliente antes de investigar: sql-query.sh --host <alias> -d <banco> --ping)"
    else
      echo "SEM CREDENCIAIS DE BANCO nesta maquina ($CREDS) — voce NAO consegue ler o banco do cliente."
      echo "Se o card depende de dados, diga isso ao usuario JA, de forma clara, e oriente (sem pedir a senha no chat):"
      echo "  pela tela: PRMake → Meus acessos → Bancos (na maquina dele: cadastra servidor, usuario e senha e testa — a senha vai"
      echo "  direto para o executor dessa maquina, nunca passa pelo PRMake);"
      echo "  ou no terminal DELE (nao aqui): bash ~/.claude/skills/.prmake/prmake-skills.sh db-credentials"
      echo "  — pergunta servidor, usuario e senha (oculta), grava so na maquina dele com acesso restrito e testa a conexao."
    fi
    ;;

  contexto-correcao)
    # 0049: correcao numa sessao nova (executor) — so o que a correcao precisa, sem a conversa da analise: o resumo que
    # a analise deixou no checkpoint de propor-solucoes, as respostas, os comentarios e os arquivos dos planos.
    SELF="$0"; SCRIPTS="$(cd "$(dirname "$0")" && pwd)"
    CARDS_DIR="$CARDS_ROOT" bash "$SCRIPTS/card-init.sh" "$CARD" >/dev/null
    MANIFEST_OUT="$(OUTDIR="$CARD_DIR/dados" bash "$SCRIPTS/bug-fetch.sh" "$CARD" 2>&1)" || warn "nao consegui ler o card: $MANIFEST_OUT"
    FASE="$(delivery_name | tr '[:lower:]' '[:upper:]')"
    echo "=== CARD $CARD (pasta: $CARD_DIR) — FASE DE $FASE"
    grep -E "^(workItemType|fluxo|state|area|title)=" <<<"$MANIFEST_OUT"
    echo "(campos e textos inteiros do card em $CARD_DIR/dados/ — abra so se a $(delivery_name) precisar)"
    echo; echo "=== PLANO"
    bash "$SELF" start "$CARD" 2>&1
    # 0076: evidencia nova no card depois da analise (print na discussion) entra no plano.
    echo; echo "=== EVIDENCIAS DO CARD (DevOps)"
    bash "$SELF" evidencias "$CARD" 2>&1 || true
    ANALYSIS="$(state_get analysisPlanId)"
    if [[ -n "$ANALYSIS" ]]; then
      pull_plan "$ANALYSIS" >/dev/null 2>&1 || true
      api GET "/$ANALYSIS"
      if [[ "$CODE" == "200" ]]; then
        echo; echo "=== RESUMO PARA A $FASE (deixado pela analise — base desta sessao; nao refaca a investigacao)"
        jq -r '[.steps[] | select(.key == "propor-solucoes")][0].checkpoint // empty' "$TMP/resp" > "$TMP/handoff"
        if [[ -s "$TMP/handoff" ]]; then cat "$TMP/handoff"
        else
          echo "(a analise nao deixou o resumo — use as conclusoes abaixo e, so se faltar algo, os arquivos:"
          echo " $CARD_DIR/analises/analise-inicial.md e analises/solucoes.md — leia so a secao que precisar)"
          jq -r '.steps[] | select(.status == "completed" and .checkpoint) | "  \(.key): \(.checkpoint | gsub("\n"; " | ") | .[0:600])"' "$TMP/resp"
        fi
        echo; echo "=== PERGUNTAS DA ANALISE E RESPOSTAS"
        print_questions
      fi
    fi
    CURRENT="$(plan_id)"
    [[ -n "$CURRENT" && "$CURRENT" != "$ANALYSIS" ]] && { pull_plan "$CURRENT" >/dev/null 2>&1 || true; }
    # 0085: itens de trabalho do card (o plano de correcao vira item; entregas separadas = itens novos, sem repetir)
    # e as regras do PRMake em cache (nome de branch por destino, padroes) — so o caminho, leia a secao que precisar.
    echo; echo "=== ITENS DE TRABALHO DO CARD"
    { bash "$SELF" work-items "$CARD" 2>/dev/null || echo "(itens de trabalho indisponiveis no PRMake agora)"; } | head -40
    bash "$SELF" rules "$CARD" --skill "$(plan_kind)" >/dev/null 2>&1 \
      && echo "(regras do PRMake para o card em $CARD_DIR/dados/regras.md — nome de branch por destino, padroes de commit/titulo)"
    echo; echo "=== ARQUIVOS NA PASTA DO CARD (dos planos)"
    (cd "$CARD_DIR" && find analises scripts -maxdepth 1 -type f 2>/dev/null | sort | head -30) || true
    echo; echo "=== COMENTARIOS E ANEXOS DO USUARIO"
    bash "$SELF" notes "$CARD" 2>&1
    ;;

  control)
    require_plan; flush_quiet
    api POST "/$PLAN/control"
    if [[ ! "$CODE" =~ ^2 ]]; then warn "sem resposta do PRMake (HTTP $CODE) — seguindo"; echo "continue"; exit 0; fi
    ACTION=$(jq -r '.action' "$TMP/resp")
    CANCELLED=$(jq -r '.cancelledSteps | join(",")' "$TMP/resp")
    echo "$ACTION"
    [[ -n "$CANCELLED" ]] && echo "etapas canceladas (pular): $CANCELLED"
    READY=$(jq -r '(.readySteps // []) | join(",")' "$TMP/resp"); [[ -n "$READY" ]] && echo "prontas para comecar: $READY"
    YOURS=$(jq -r '[(.steps // [])[] | select(.status == "waiting" and .waitingOn == "user") | .key] | join(",")' "$TMP/resp")
    [[ -n "$YOURS" ]] && echo "aguardando o usuario (block — siga quando ele clicar \"Ja resolvi\" ou resolver no chat): $YOURS"
    WAITING=$(jq -r '[(.steps // []) as $s | (.waitingSteps // [])[] | . as $k | select(([$s[] | select(.key == $k and .waitingOn == "user")] | length) == 0)] | join(",")' "$TMP/resp")
    [[ -n "$WAITING" ]] && echo "aguardando (resposta/chamado/merge — nao mexer): $WAITING"
    UP=$(jq -r '.userPending // 0' "$TMP/resp")
    [[ "$UP" != "0" ]] && echo "pendencias do usuario no PRMake: $UP — $(jq -r '[(.userActions // [])[] | (if .type == "question" then "pergunta" elif .type == "unblock" then "destravar \(.stepKey)" else "etapa dele \(.stepKey)" end)] | join("; ")' "$TMP/resp")"
    OPENQ=$(jq -r '.openQuestions // 0' "$TMP/resp"); [[ "$OPENQ" != "0" ]] && echo "perguntas sem resposta: $OPENQ (rode: prmake-plan.sh wait-answers $CARD)"
    case "$ACTION" in
      wait) echo "PAUSADO por $(jq -r '.statusChangedBy // "?"' "$TMP/resp")$(jq -r 'if .statusReason then ": " + .statusReason else "" end' "$TMP/resp") — rode: prmake-plan.sh wait $CARD"; exit 10;;
      stop) echo "PARAR: plano $(jq -r '.status' "$TMP/resp") por $(jq -r '.statusChangedBy // "?"' "$TMP/resp")"; exit 11;;
    esac
    exit 0
    ;;

  wait)
    require_plan
    if executor_mode; then
      api POST "/$PLAN/control"
      [[ "$CODE" =~ ^2 ]] && [[ "$(jq -r '.action' "$TMP/resp")" == continue ]] && { echo "continue"; exit 0; }
      [[ "$CODE" =~ ^2 ]] && [[ "$(jq -r '.action' "$TMP/resp")" == stop ]] && { echo "stop — plano $(jq -r '.status' "$TMP/resp")"; exit 11; }
      executor_exit "plano pausado — o 'Continuar' da tela retoma"
    fi
    MAX="${1:-540}"; waited=0; delay=5
    while [[ $waited -lt $MAX ]]; do
      api POST "/$PLAN/control"
      if [[ "$CODE" =~ ^2 ]]; then
        ACTION=$(jq -r '.action' "$TMP/resp")
        case "$ACTION" in
          continue) echo "continue — retomado por $(jq -r '.statusChangedBy // "?"' "$TMP/resp")"
                    C=$(jq -r '.cancelledSteps | join(",")' "$TMP/resp"); [[ -n "$C" ]] && echo "etapas canceladas (pular): $C"
                    exit 0;;
          stop) echo "stop — plano $(jq -r '.status' "$TMP/resp")"; exit 11;;
        esac
      fi
      sleep "$delay"; waited=$((waited + delay)); [[ $delay -lt 15 ]] && delay=$((delay + 5))
    done
    echo "ainda pausado apos ${MAX}s — rode 'prmake-plan.sh wait $CARD' de novo ou encerre e retome depois com /analisar-bug $CARD"
    exit 10
    ;;

  watch)
    # O PRMake nao consegue chamar esta sessao: quem acorda o Claude e este comando, rodando em segundo plano.
    # Cada consulta ao control tambem sincroniza os PRs com o GitHub. Termina quando o estado muda.
    require_plan
    executor_mode && executor_exit "vigia em segundo plano"
    MAX="${1:-28800}"; waited=0
    fingerprint() { jq -c '{s:.status, q:(.openQuestions // 0), n:(.lastUserNoteNumber // 0), nc:(.userNotesChangedAt // ""), steps:[(.steps // [])[] | [.key, .status, (.waitingOn // "")]]}' "$TMP/resp"; }
    api POST "/$PLAN/control"
    [[ "$CODE" =~ ^2 ]] || { sleep 20; api POST "/$PLAN/control"; }
    [[ "$CODE" =~ ^2 ]] || die "sem resposta do PRMake (HTTP $CODE) — tente de novo"
    fingerprint > "$TMP/fp0"; cp "$TMP/resp" "$TMP/ctl0"
    [[ "$(jq -r '.action' "$TMP/resp")" == "stop" ]] && { echo "PLANO JA TERMINADO ($(jq -r '.status' "$TMP/resp"))"; exit 11; }
    while [[ $waited -lt $MAX ]]; do
      # 20 s nos primeiros 10 min (resposta rapida), depois 60 s (espera longa, ex.: merge).
      if [[ $waited -lt 600 ]]; then delay=20; else delay=60; fi
      sleep "$delay"; waited=$((waited + delay))
      api POST "/$PLAN/control"
      [[ "$CODE" =~ ^2 ]] || continue
      fingerprint > "$TMP/fp1"
      cmp -s "$TMP/fp0" "$TMP/fp1" && continue
      echo "MUDOU NO PRMAKE (plano $(jq -r '.status' "$TMP/resp")):"
      jq -r --slurpfile old "$TMP/ctl0" '
        ($old[0].steps // [] | map({(.key): .status}) | add // {}) as $before
        | ($old[0].steps // [] | map({(.key): (.waitingOn // "")}) | add // {}) as $beforeOn
        | (if $old[0].status != .status then "  plano: \($old[0].status) -> \(.status)" + (if .statusReason then " (\(.statusReason))" else "" end) + (if .statusChangedBy then " por \(.statusChangedBy)" else "" end) else empty end),
          ((.steps // [])[] | select($before[.key] != .status or ($beforeOn[.key] // "") != (.waitingOn // ""))
            | if $before[.key] == "waiting" and $beforeOn[.key] == "user" and .status == "running"
              then "  PENDENCIA RESOLVIDA pelo usuario\(if .changedBy then " (\(.changedBy))" else "" end): etapa \(.key) — tente de novo o que estava travado"
              elif .status == "waiting" and .waitingOn == "user"
              then "  etapa \(.key): aguardando o usuario — \(.reason // "")"
              else "  etapa \(.key): \($before[.key] // "nova") -> \(.status)" + (if .executor == "user" then " (etapa do usuario)" else "" end) end),
          (if ($old[0].openQuestions // 0) != (.openQuestions // 0) then "  perguntas sem resposta: \($old[0].openQuestions // 0) -> \(.openQuestions // 0)" else empty end),
          (if ($old[0].lastUserNoteNumber // 0) != (.lastUserNoteNumber // 0) or ($old[0].userNotesChangedAt // "") != (.userNotesChangedAt // "")
             then "  comentarios do usuario no plano mudaram (ultimo #\(.lastUserNoteNumber // 0)) — rode: prmake-plan.sh notes '"$CARD"' e leia os anexos" else empty end),
          (if ((.readySteps // []) | length) > 0 then "  prontas para comecar: \(.readySteps | join(","))" else empty end),
          ([(.steps // [])[] | select(.status == "waiting" and .waitingOn != "user") | .key] as $ext
            | if ($ext | length) > 0 then "  aguardando (resposta/chamado/merge): \($ext | join(","))" else empty end)' "$TMP/resp"
      [[ "$(jq -r '.action' "$TMP/resp")" == "stop" ]] && exit 11
      exit 0
    done
    echo "nada mudou em ${MAX}s — rode 'prmake-plan.sh watch $CARD' de novo para continuar vigiando"
    exit 10
    ;;

  resume-info)
    require_plan; flush_quiet
    api GET "/$PLAN"
    [[ "$CODE" == "200" ]] || die "HTTP $CODE: $(resp_error)"
    print_plan
    ;;

  pull)
    require_plan
    pull_plan "$PLAN"
    echo "OK pull"
    ;;

  correction)
    require_plan
    ANALYSIS="$(state_get analysisPlanId)"; [[ -n "$ANALYSIS" ]] || ANALYSIS="$PLAN"
    TITLE="${1:?titulo do plano de correcao/implementacao}"; read_steps_arg "${2:--}"
    api GET "/$ANALYSIS"
    [[ "$CODE" == "200" ]] || die "HTTP $CODE ao ler o plano de analise: $(resp_error)"
    jq -e '.phase == "analysis"' "$TMP/resp" >/dev/null || die "o plano ativo nao e de analise (use: prmake-plan.sh use $CARD analysis)"
    # 0085: a correcao herda o tipo da analise (analisar-us = User Story); o PRMake cria o item de trabalho do plano.
    PKIND="$(jq -r '.kind // empty' "$TMP/resp")"; PKIND="${PKIND:-$(plan_kind)}"
    jq -n --arg card "$CARD" --arg title "$TITLE" --arg parent "$ANALYSIS" --arg kind "$PKIND" --slurpfile steps "$TMP/steps" \
      '{cardNumber:$card, kind:$kind, title:$title, phase:"correction", parentPlanId:$parent, steps:$steps[0]}' > "$TMP/body"
    api POST "" "$TMP/body"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao criar o plano de $( [[ "$PKIND" == analisar-us ]] && echo implementacao || echo correcao): $(resp_error)"
    CORR=$(jq -r '.id' "$TMP/resp")
    save_state "$CORR" "$ANALYSIS" "$CORR"
    PLAN="$CORR"; register_session
    echo "PLANO DE $( [[ "$PKIND" == analisar-us ]] && echo IMPLEMENTACAO || echo CORRECAO) criado (agora e o plano ativo; titulo: $(jq -r '.title // empty' "$TMP/resp")):"
    print_plan
    ;;

  use)
    WHICH="${1:?analysis ou correction}"
    case "$WHICH" in
      analysis|analise) ID="$(state_get analysisPlanId)" ;;
      correction|correcao) ID="$(state_get correctionPlanId)" ;;
      *) die "use: analysis ou correction" ;;
    esac
    if [[ -z "$ID" ]]; then
      # 0041: plano criado pelo MCP (prmake_correction) nao passa pelo estado local — busca no PRMake.
      PH="$([[ "$WHICH" == correction || "$WHICH" == correcao ]] && echo correction || echo analysis)"
      api GET "/card/$CARD"
      [[ "$CODE" == "200" ]] && ID="$(jq -r --arg p "$PH" '[.[] | select(.phase == $p)][0].id // empty' "$TMP/resp")"
      if [[ -n "$ID" ]]; then
        A="$(state_get analysisPlanId)"; C="$(state_get correctionPlanId)"
        [[ "$PH" == correction ]] && C="$ID" || A="$ID"
        save_state "$ID" "$A" "$C"; echo "plano ativo: $WHICH ($ID)"; exit 0
      fi
    fi
    [[ -n "$ID" ]] || die "este card ainda nao tem plano de $WHICH"
    save_state "$ID" "$(state_get analysisPlanId)" "$(state_get correctionPlanId)"
    echo "plano ativo: $WHICH ($ID)"
    ;;

  ask)
    require_plan
    SRC="${1:--}"; if [[ "$SRC" == "-" ]]; then cat > "$TMP/q.json"; else cp "$SRC" "$TMP/q.json"; fi
    jq -e 'type == "array" and length > 0' "$TMP/q.json" >/dev/null || die "perguntas devem ser um array JSON nao vazio"
    jq '{questions: .}' "$TMP/q.json" > "$TMP/body"
    flush_quiet
    api POST "/$PLAN/questions" "$TMP/body"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao perguntar: $(resp_error)"
    echo "PERGUNTAS publicadas no PRMake — o usuario pode responder la ou aqui no terminal:"
    jq -r '.[] | "\(.order). \(.text)" + (if (.options | length) > 0 then "\n   opcoes:" + ([.options[] | "\n   - " + .label + (if .description then " — " + .description else "" end) + (if .recommended then " (recomendada)" else "" end)] | join("")) else "" end)' "$TMP/resp"
    NEW_IDS=$(jq -c 'map(.id)' "$TMP/resp")
    api GET "/$PLAN"
    if [[ "$CODE" == "200" ]]; then
      jq -r '[.questions[] | select(.replacedBy != null)] | sort_by(.order)[] | "substituida: \(.order) -> \(.replacedBy) [\(.status)]"' "$TMP/resp"
      OPEN_OLD=$(jq -r --argjson n "$NEW_IDS" '[.questions[] | select(.status == "open" and (.id as $i | $n | index($i) | not))] | sort_by(.order)[] | "  \(.order). \(.text | split("\n")[0] | .[0:140])"' "$TMP/resp")
      if [[ -n "$OPEN_OLD" ]]; then
        echo "ATENCAO: perguntas anteriores ainda abertas — cancele as que perderam o sentido: prmake-plan.sh cancel-questions $CARD <n,...> \"motivo\""
        echo "$OPEN_OLD"
      fi
    fi
    echo "(respostas: prmake-plan.sh wait-answers $CARD — ou, se responderem aqui: prmake-plan.sh answer $CARD <n> \"texto\")"
    ;;

  cancel-questions)
    # Nova rodada da analise: cancela as perguntas abertas que perderam o sentido (o motivo aparece na tela e na Timeline).
    require_plan; NUMS="${1:?numeros das perguntas, ex.: 1,3}"; REASON="${2:?motivo}"
    jq -n --arg n "$NUMS" --arg r "$REASON" '{numbers: ($n | split(",") | map(gsub("[ #]"; "") | select(length > 0) | tonumber)), reason: $r}' > "$TMP/body" \
      || die "numeros invalidos: $NUMS (ex.: 1,3)"
    api POST "/$PLAN/questions/cancel" "$TMP/body"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao cancelar: $(resp_error)"
    jq -r '.[] | "\(.order). [\(.status)]" + (if .cancelReason then " — \(.cancelReason)" else "" end)' "$TMP/resp"
    ;;

  answers)
    require_plan; api GET "/$PLAN"
    [[ "$CODE" == "200" ]] || die "HTTP $CODE: $(resp_error)"
    print_questions
    ;;

  wait-answers)
    require_plan
    if executor_mode; then
      api GET "/$PLAN"
      if [[ "$CODE" == "200" ]] && jq -e '[.questions[]? | select(.status == "open")] | length == 0' "$TMP/resp" >/dev/null; then
        echo "RESPOSTAS:"; print_questions; exit 0
      fi
      executor_exit "respostas pela tela"
    fi
    MAX="${1:-540}"; waited=0; delay=5
    while [[ $waited -lt $MAX ]]; do
      api POST "/$PLAN/control"
      if [[ "$CODE" =~ ^2 ]] && jq -e '.action == "stop"' "$TMP/resp" >/dev/null; then echo "stop — plano $(jq -r '.status' "$TMP/resp")"; exit 11; fi
      api GET "/$PLAN"
      if [[ "$CODE" == "200" ]] && jq -e '[.questions[]? | select(.status == "open")] | length == 0' "$TMP/resp" >/dev/null; then
        echo "RESPOSTAS:"; print_questions; exit 0
      fi
      sleep "$delay"; waited=$((waited + delay)); [[ $delay -lt 15 ]] && delay=$((delay + 5))
    done
    echo "ainda sem todas as respostas apos ${MAX}s — rode 'prmake-plan.sh wait-answers $CARD' de novo, ou pergunte no terminal e grave com 'answer'"
    exit 10
    ;;

  answer)
    require_plan; WHICH="${1:?numero ou id da pergunta}"; TEXT="${2:-}"
    [[ -n "$TEXT" ]] || TEXT="$(cat)"
    [[ -n "$TEXT" ]] || die "resposta vazia"
    if [[ "$WHICH" =~ ^[0-9]+$ ]]; then
      api GET "/$PLAN"; [[ "$CODE" == "200" ]] || die "HTTP $CODE: $(resp_error)"
      QID=$(jq -r --argjson n "$WHICH" '.questions[$n - 1].id // empty' "$TMP/resp")
      [[ -n "$QID" ]] || die "pergunta $WHICH nao existe"
    else
      QID="$WHICH"
    fi
    jq -n --arg a "$TEXT" '{answer:$a}' > "$TMP/body"
    send_or_queue POST "/$PLAN/questions/$QID/answer" "$TMP/body" && echo "OK resposta gravada (via claude)"
    ;;

  link)
    require_plan; KEY="${1:?key}"; URL="${2:?url}"; shift 2 || true
    TITLE=""; BLOCKS=false; KIND=""
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --blocks) BLOCKS=true ;;
        --kind) KIND="${2:-}"; shift ;;
        *) [[ -z "$TITLE" ]] && TITLE="$1" ;;
      esac
      shift
    done
    jq -n --arg u "$URL" --arg t "$TITLE" --arg k "$KIND" --argjson b "$BLOCKS" \
      '{url:$u, blocksStep:$b} + (if $t != "" then {title:$t} else {} end) + (if $k != "" then {kind:$k} else {} end)' > "$TMP/body"
    send_or_queue POST "/$PLAN/steps/$KEY/links" "$TMP/body" && echo "OK link na etapa $KEY"
    ;;

  pr-text)
    # Mesmo caminho da gerar-prmake: prompt configurado (PromptBug/PromptUS), repro steps, commits e diff da branch.
    REPO="${1:?repositorio}"; BRANCH="${2:?branch com a correcao (ex.: hotfix/$CARD)}"
    FETCH="$HOME/.claude/skills/gerar-prmake/scripts/prmake-fetch.sh"
    [[ -f "$FETCH" ]] || die "skill gerar-prmake nao instalada ($FETCH) — instale pela tela Skills do PRMake"
    OUT="$CARD_DIR/pr/$REPO"; mkdir -p "$OUT"
    OUTDIR="$OUT" PRMAKE_TOKEN="$TOKEN" bash "$FETCH" "$CARD" "$BRANCH" "$REPO" || die "prmake-fetch falhou"
    echo ""
    echo "PROXIMO: siga $OUT/prompt.txt (troque {cardNumber}, {description} = $OUT/description.txt e"
    echo "{githubCommitDiff} = $OUT/diff.txt) exatamente como a gerar-prmake: ingles, markdown, titulos em negrito;"
    echo "Bug com o RCA entre <RCA> e </RCA>. Escreva $OUT/pr_generated.md e separe:"
    echo "  awk '/<RCA>/{f=1;next} /<\/RCA>/{f=0} f' $OUT/pr_generated.md > $OUT/rca.md"
    echo "  awk 'BEGIN{s=1} /<RCA>/{s=0} s==1{print} /<\/RCA>/{s=1}' $OUT/pr_generated.md | sed '/<\/RCA>/d' > $OUT/desc.md"
    echo "Depois: prmake-plan.sh save-pr-text $CARD $OUT/desc.md $OUT/rca.md <key-da-etapa> e open-pr ... $OUT/desc.md"
    ;;

  save-pr-text)
    # 0117: card tratado so pelos itens (sem plano) tambem grava o texto no card; os arquivos ficam no item (result/arquivos).
    HAS_PLAN=""; [[ -n "$(plan_id)" ]] && { require_plan; HAS_PLAN=1; }
    DESC_FILE="${1:?arquivo da descricao}"; RCA_FILE="${2:-}"; KEY="${3:-}"
    [[ -s "$DESC_FILE" ]] || die "descricao vazia: $DESC_FILE"
    USER_ID="$(printf '%s' "$TOKEN" | cut -d. -f2 | tr '_-' '/+' | base64 -d 2>/dev/null | sed -n 's/.*"ExternalId":"\([^"]*\)".*/\1/p')"
    [[ -n "$USER_ID" ]] || die "nao consegui extrair o ExternalId do token"
    RCA=""; [[ -n "$RCA_FILE" && -f "$RCA_FILE" ]] && RCA="$(cat "$RCA_FILE")"
    [[ -n "$RCA" ]] && check_rca "$RCA_FILE"
    jq -n --rawfile desc "$DESC_FILE" --arg rca "$RCA" --arg uid "$USER_ID" --arg card "$CARD" --argjson form "${FORM_ID:-1}" \
      '{description:$desc, cardNumber:$card, userId:$uid, formId:$form, rootCause:$rca}' > "$TMP/reg.json"
    CODE="$(curl -s --max-time 60 -o "$TMP/resp" -w '%{http_code}' -X POST "$BASE/PullRequest" \
      -H "x-api-key: $TOKEN" -H 'content-type: application/json' --data-binary "@$TMP/reg.json" 2>/dev/null)"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao salvar a descricao no card: $(resp_error)"
    echo "OK descricao$( [[ -n "$RCA" ]] && echo ' e root cause') salvos no card $CARD (aparecem no 'Abrir PR' do PRMake)"
    if [[ -z "$HAS_PLAN" ]]; then
      echo "(card sem plano: anexe desc/RCA no item com prmake_work_item_file e cite no resultado da sub-tarefa)"
      exit 0
    fi
    # Guarda tambem no plano (aba Analises), com o repositorio no nome (pr/<repo>/desc.md -> pr-descricao-<repo>.md).
    SUFFIX="$(basename "$(cd "$(dirname "$DESC_FILE")" && pwd)")"; [[ "$SUFFIX" == "pr" || "$SUFFIX" == "." ]] && SUFFIX="$CARD"
    mkdir -p "$CARD_DIR/analises"
    cp "$DESC_FILE" "$CARD_DIR/analises/pr-descricao-$SUFFIX.md"
    upload_or_queue "$CARD_DIR/analises/pr-descricao-$SUFFIX.md" analysis "$KEY" "Descricao do PR (layout padrao) — $SUFFIX"
    if [[ -n "$RCA" ]]; then
      cp "$RCA_FILE" "$CARD_DIR/analises/pr-rca-$SUFFIX.md"
      upload_or_queue "$CARD_DIR/analises/pr-rca-$SUFFIX.md" analysis "$KEY" "Root cause (RCA) — $SUFFIX"
    fi
    exit 0
    ;;

  devops)
    # Fechamento do card: SEMPRE pelos endpoints do PRMake (0028) — voce gera os textos; quem grava no
    # DevOps e o PRMake (integracao do Azure do usuario, registro na Timeline).
    ACTION="${1:?acao: config|rootcause|spec|summary|comment|classifications|bug-types|classify|zero-remaining|dev-test-in-qa|ready-for-qa|test-in-production|initial-estimate|set-state}"
    MD2HTML="$HOME/.claude/skills/gerar-prmake/scripts/md2html.py"
    to_html() { if [[ -f "$MD2HTML" ]]; then python3 "$MD2HTML" "$1"; else sed 's/&/\&amp;/g; s/</\&lt;/g' "$1" | awk 'BEGIN{print "<pre>"} {print} END{print "</pre>"}'; fi; }
    prmake_post() { # <caminho> [corpo.json]
      local args=(-s --max-time 90 -o "$TMP/resp" -w '%{http_code}' -X POST "$BASE/$1" -H "x-api-key: $TOKEN")
      [[ -n "${2:-}" ]] && args+=(-H 'content-type: application/json' --data-binary "@$2")
      CODE="$(curl "${args[@]}" 2>/dev/null)"; CODE="${CODE:-000}"
    }
    # DevOps fora do ar (PRMake devolve 502/503, ex.: TF10216): tenta de novo por ~3 min. So nas acoes idempotentes
    # (campo sobrescrito ou transicao de estado); o summary cria comentario e nao repete.
    prmake_post_retry() { # <caminho> [corpo.json]
      local attempt
      for attempt in 1 2 3 4; do
        prmake_post "$@"
        [[ "$CODE" =~ ^(502|503)$ ]] || return 0
        [[ $attempt -lt 4 ]] && { echo "   DevOps indisponivel (HTTP $CODE) — nova tentativa em $((attempt * 30))s" >&2; sleep $((attempt * 30)); }
      done
      return 0
    }
    case "$ACTION" in
      rootcause)
        F="${2:?arquivo .md do root cause}"; [[ -s "$F" ]] || die "arquivo vazio: $F"
        check_rca "$F"
        jq -n --arg rc "$(to_html "$F")" '{rootCause:$rc}' > "$TMP/body"
        prmake_post_retry "Azure/card/$CARD/rootcause" "$TMP/body"
        # Card 78323: User Story (US de RCA) nao tem o campo de root cause — o PRMake responde 409 e o RCA (ja conferido
        # pelo modelo) vai como comentario na discussion, com titulo proprio.
        if [[ "$CODE" == 409 ]] && resp_error | grep -q "User Story"; then
          { printf '<p><b>Root Cause Analysis (RCA)</b></p>\n'; to_html "$F"; } > "$TMP/rca.html"
          jq -n --rawfile h "$TMP/rca.html" '{html:$h, images:[]}' > "$TMP/body"
          prmake_post "Azure/card/$CARD/comment" "$TMP/body"
          [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao publicar o RCA na discussion: $(resp_error)"
          echo "OK RCA publicado como comentario na discussion do card $CARD (a User Story nao tem campo de root cause; id $(jq -r '.commentId // "?"' "$TMP/resp"))"
          exit 0
        fi ;;
      spec)
        # Card 78525: especificacao da User Story nos campos do card — uma linha de titulo por secao (as secoes do
        # PRMake: GET Azure/card/<card>/spec); o PRMake separa, converte para HTML e grava cada secao no seu campo.
        # Imagens: ![legenda](anexo:<arquivo>) — o PRMake acha pelo nome nos arquivos do card (e dos cards de
        # --files-from, ex.: o card onde a analise gravou os prints) e sobe como anexo do DevOps.
        F="${2:?arquivo .md da especificacao (uma linha de titulo por secao)}"; [[ -s "$F" ]] || die "arquivo vazio: $F"
        FROM_CARDS="[]"; [[ "${3:-}" == "--files-from" ]] && FROM_CARDS="$(printf '%s' "${4:?--files-from <card[,card]>}" | jq -R 'split(",")')"
        jq -n --rawfile d "$F" --argjson from "$FROM_CARDS" '{document:$d, filesFrom:$from}' > "$TMP/body"
        prmake_post_retry "Azure/card/$CARD/actions/spec" "$TMP/body" ;;
      summary)
        F="${2:?arquivo .md do resumo nao tecnico (**PT** --- ... **EN** --- ...)}"; [[ -s "$F" ]] || die "arquivo vazio: $F"
        jq -n --rawfile s "$F" --arg html "$(to_html "$F")" '{summary:$s, html:$html}' > "$TMP/body"
        prmake_post "PullRequest/$CARD/summary" "$TMP/body" ;;
      comment)
        # Comentario novo na discussion (sub-tarefa comment da Bancada): nao depende do registro de PR do card nem
        # sobrescreve o resumo. --image anexa prints (anexo do DevOps, no fim do texto). Cria comentario: nao repete.
        F="${2:?arquivo .md do comentario}"; [[ -s "$F" ]] || die "arquivo vazio: $F"; shift 2
        IMAGES=(); CM_TASK=""
        while [[ $# -gt 0 ]]; do
          case "$1" in
            --image) [[ -s "${2:-}" ]] || die "imagem nao encontrada: ${2:-}"; IMAGES+=("$2"); shift 2 ;;
            --task) CM_TASK="${2:?numero da sub-tarefa}"; CM_TASK="${CM_TASK#\#}"; shift 2 ;;
            *) die "argumento desconhecido: $1 (use --image <arquivo> ou --task <n>)" ;;
          esac
        done
        to_html "$F" > "$TMP/comment.html"
        python3 - "$TMP/comment.html" "$TMP/body" ${IMAGES[@]+"${IMAGES[@]}"} <<'PY'
import base64, json, os, sys
html_file, out, images = sys.argv[1], sys.argv[2], sys.argv[3:]
with open(html_file, encoding="utf-8") as f:
    body = {"html": f.read(), "images": []}
for path in images:
    with open(path, "rb") as f:
        body["images"].append({"fileName": os.path.basename(path), "contentBase64": base64.b64encode(f.read()).decode()})
with open(out, "w", encoding="utf-8") as f:
    json.dump(body, f)
PY
        prmake_post "Azure/card/$CARD/comment${CM_TASK:+?workItemTask=$CM_TASK}" "$TMP/body"
        [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao comentar: $(resp_error)"
        echo "OK $(jq -r '.message // "comentario publicado"' "$TMP/resp") (id $(jq -r '.commentId // "?"' "$TMP/resp"))"
        exit 0 ;;
      classify)
        # Opcoes vem do PRMake (GET Azure/actions/classifications e bug-types, o picklist do DevOps); quem grava no
        # DevOps e o PRMake. classify <opcao|-> [bug type]: '-' = so o Bug Type.
        KIND="${2:?opcao (veja: prmake-plan.sh devops <card> classifications) ou - para gravar so o Bug Type}"
        jq -n --arg p "$KIND" --arg b "${3:-}" \
          '{preset:(if $p == "-" then null else $p end), bugType:(if $b == "" then null else $b end)}' > "$TMP/body"
        prmake_post_retry "Azure/card/$CARD/actions/classify" "$TMP/body"
        [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao classificar: $(resp_error)"
        echo "OK $(jq -r '.message // "classificado"' "$TMP/resp")"
        exit 0 ;;
      config)
        # Configuracao efetiva do usuario (AI Configurations, com os campos pessoais): destinos das acoes,
        # area exigida, estimativa inicial e o prompt do resumo nao tecnico. Nada de nomes presumidos.
        CODE="$(curl -s --max-time 30 -o "$TMP/resp" -w '%{http_code}' -H "x-api-key: $TOKEN" "$BASE/Azure/actions/config" 2>/dev/null)"
        [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao ler a configuracao: $(resp_error)"
        jq -e '.available' "$TMP/resp" >/dev/null || die "Acoes DevOps indisponiveis (plugin 'AI Configurations' ausente) — avise o usuario"
        mkdir -p "$CARD_DIR/analises"
        jq -r '.bug.summaryPrompt // ""' "$TMP/resp" > "$CARD_DIR/analises/summary-prompt.txt"
        jq -r --arg sp "$CARD_DIR/analises/summary-prompt.txt" '.bug as $b |
          "test-in-production: " + (if ($b.testInProduction.area // "") != "" and ($b.testInProduction.state // "") != ""
              then "move para \"\($b.testInProduction.state)\" na area \"\($b.testInProduction.area)\""
                + (if ($b.testInProduction.requiredArea // "") != "" then " (so se o card estiver na area \"\($b.testInProduction.requiredArea)\")" else "" end)
                + (if ($b.testInProduction.comment // "") != "" then "; comentario: \"\($b.testInProduction.comment)\"" else "" end)
              else "NAO configurado" end),
          "dev-test-in-qa: " + (if ($b.devTestInQa.state // "") != "" or ($b.devTestInQa.column // "") != ""
              then "move para \"\($b.devTestInQa.state // "")\"" + (if ($b.devTestInQa.column // "") != "" then " · coluna \"\($b.devTestInQa.column)\"" else "" end)
                + " (dev validando em QA — pode mover sem perguntar quando a correcao estiver em QA)"
              else "NAO configurado" end),
          "ready-for-qa: " + (if ($b.readyForQa.state // "") != "" then "move para \"\($b.readyForQa.state)\" (SO com autorizacao do usuario ou etapa validar-qa concluida por ele)" else "NAO configurado" end),
          "ready-for-qa (User Story, fechamento do RCA): " + (if (.userStory.readyForQa.state // "") != "" then "move para \"\(.userStory.readyForQa.state)\" (depois da validacao em QA, classificacao e Remaining zerado)" else "NAO configurado" end),
          "initial-estimate: " + (if $b.initialEstimate.configured
              then "Original \($b.initialEstimate.originalEstimate) · Remaining \($b.initialEstimate.remainingWork) · Completed \($b.initialEstimate.completedWork)"
              else "NAO configurado" end),
          "zero-remaining: zera o Remaining Work",
          "summary-prompt: " + (if ($b.summaryPrompt // "") != "" then $sp else "(nao configurado — use o formato padrao PT/EN)" end)' "$TMP/resp"
        exit 0 ;;
      classifications)
        CODE="$(curl -s --max-time 30 -o "$TMP/resp" -w '%{http_code}' -H "x-api-key: $TOKEN" "$BASE/Azure/actions/classifications" 2>/dev/null)"
        [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao listar as opcoes: $(resp_error)"
        jq -r '.[] | "\(.key)\t[\(.pattern // "-")] \(.label) — \(.resolutionType) | \(.generalClassification) | \(.classification)"' "$TMP/resp"
        exit 0 ;;
      bug-types)
        # Valores do Bug Type (picklist do Bug no DevOps), um por linha — o classify so aceita um deles.
        CODE="$(curl -s --max-time 30 -o "$TMP/resp" -w '%{http_code}' -H "x-api-key: $TOKEN" "$BASE/Azure/actions/bug-types" 2>/dev/null)"
        [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao listar os Bug Types: $(resp_error)"
        jq -r '.[]' "$TMP/resp"
        exit 0 ;;
      zero-remaining|dev-test-in-qa|ready-for-qa|test-in-production|initial-estimate)
        prmake_post_retry "Azure/card/$CARD/actions/$ACTION" ;;
      set-state) # 0085 (desfazer item): volta o card para um estado valido do tipo — devops <card> set-state <estado> [motivo]
        jq -n --arg s "${2:?estado}" --arg r "${3:-}" '{state:$s, reason:(if $r == "" then null else $r end)}' > "$TMP/body"
        prmake_post "Azure/card/$CARD/actions/set-state" "$TMP/body" ;;
      *) die "acao desconhecida: $ACTION" ;;
    esac
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE em $ACTION: $(resp_error)"
    echo "OK $ACTION no card $CARD"
    ;;

  settings)
    load_settings
    jq -r '"Skills Configurations (" + (if .available then "ok" else "indisponivel" end) + "):",
      (.settings | to_entries[] | .key as $k | "  \($k) = " + ((if (.value | type) == "string" then .value else (.value | tojson) end)
        | if length > 300 then .[0:300] + "… (inteiro: jq .settings.\($k) no arquivo abaixo)" else . end)),
      "Prompts: bug=" + (if .prompts.bug then "sim" else "nao" end) + " · userStory=" + (if .prompts.userStory then "sim" else "nao" end)
        + " · resumo=" + (if .prompts.summary then "sim" else "nao" end),
      "Campos do DevOps: " + (if .fields then (.fields | to_entries | map("\(.key)=\(.value)") | join(" · ")) else "indisponivel (integracao do Azure?)" end)' "$SETTINGS"
    echo "salvo em $SETTINGS"
    ;;

  branches)
    REPO="${1:?repositorio (ex.: edv-solvace, revamp-BOS)}"; shift
    FLOW=""; BASE_BRANCH=""
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --flow) FLOW="${2:?}"; shift 2 ;;
        --base) BASE_BRANCH="${2:?}"; shift 2 ;;
        *) die "argumento desconhecido: $1" ;;
      esac
    done
    load_settings
    COMMIT_PATTERN="$(setting CommitMessagePattern)"; TITLE_PATTERN="$(setting PrTitlePattern)"
    [[ -n "$(setting BranchStrategy)" ]] || die "BranchStrategy nao configurado no PRMake (Skills Configurations) — avise o usuario"
    # Card no DevOps: tipo (Bug x User Story) e area (fluxo).
    CODE="$(curl -s --max-time 60 -o "$TMP/card" -w '%{http_code}' -H "x-api-key: $TOKEN" "$BASE/Azure/card/$CARD" 2>/dev/null)"
    AREA="$( [[ "$CODE" =~ ^2 ]] && jq -r '.fields["System.AreaPath"] // ""' "$TMP/card" || true)"
    WI_TYPE="$( [[ "$CODE" =~ ^2 ]] && jq -r '.fields["System.WorkItemType"] // ""' "$TMP/card" || true)"
    # Nome da branch pelo tipo: User Story = BranchNamePatternUserStory (feature/{card}, nunca hotfix/); Bug = BranchNamePattern (hotfix/{card}).
    if [[ "$WI_TYPE" == "User Story" || "$(plan_kind)" == analisar-us ]]; then
      NAME_PATTERN="$(setting BranchNamePatternUserStory)"; NAME_PATTERN="${NAME_PATTERN:-feature/{card\}}"
    else
      NAME_PATTERN="$(setting BranchNamePattern)"; NAME_PATTERN="${NAME_PATTERN:-hotfix/{card\}}"
    fi
    # Fluxo: --flow > area do card (BranchFlowByArea) > perguntar.
    if [[ -z "$FLOW" ]]; then
      FLOW="$(jq -r --arg a "$AREA" '[.settings.BranchFlowByArea // [] | .[] | . as $r | select($a != "" and (($a | ascii_downcase) | contains($r.areaContains | ascii_downcase))) | $r.flow][0] // empty' "$SETTINGS")"
    fi
    # Tipo do repositorio: primeira regra de BranchStrategy.repositories que casa (glob, sem diferenciar maiusculas).
    KIND=""; LREPO="$(printf '%s' "$REPO" | tr '[:upper:]' '[:lower:]')"
    while IFS=$'\t' read -r PAT K; do
      [[ -z "$PAT" ]] && continue
      LPAT="$(printf '%s' "$PAT" | tr '[:upper:]' '[:lower:]')"
      # shellcheck disable=SC2053
      if [[ "$LREPO" == $LPAT ]]; then KIND="$K"; break; fi
    done < <(jq -r '.settings.BranchStrategy.repositories // [] | .[] | "\(.match)\t\(.kind)"' "$SETTINGS")
    [[ -n "$KIND" ]] || die "repositorio '$REPO' sem regra em BranchStrategy.repositories — pergunte ao usuario e peca para o admin configurar"
    FIX="$(fill_pattern "$NAME_PATTERN")"
    if [[ -z "$FLOW" ]]; then
      echo "repositorio=$REPO tipo=$KIND fluxo=PERGUNTAR (area '${AREA:-?}' sem regra em BranchFlowByArea)"
      echo "opcoes: $(jq -r '.settings.BranchStrategy.flows // {} | keys | join(", ")' "$SETTINGS") — rode de novo com --flow <fluxo>"
      exit 3
    fi
    jq -e --arg f "$FLOW" --arg k "$KIND" '.settings.BranchStrategy.flows[$f][$k]' "$SETTINGS" > "$TMP/rule" 2>/dev/null \
      || die "sem regra para fluxo '$FLOW' + tipo '$KIND' em BranchStrategy.flows — pergunte ao usuario"
    RULE_BASE="$(jq -r '.base // empty' "$TMP/rule")"; OPTIONS="$(jq -r '.baseOptions // [] | join(", ")' "$TMP/rule")"
    ASK="$(jq -r '.askBase // false' "$TMP/rule")"
    if [[ -z "$BASE_BRANCH" ]]; then
      if [[ "$ASK" == "true" || -z "$RULE_BASE" ]]; then
        echo "repositorio=$REPO tipo=$KIND fluxo=$FLOW"
        echo "base=PERGUNTAR (opcoes: ${OPTIONS:-$RULE_BASE}) — rode de novo com --base <branch>"
        exit 3
      fi
      BASE_BRANCH="$RULE_BASE"
    fi
    echo "repositorio=$REPO tipo=$KIND fluxo=$FLOW base=$BASE_BRANCH"
    # 0048: pasta do repositorio pelo mapa da maquina (prmake-skills.sh repos path: 0 pasta, 2 fora do mapa, 3 ambiguo,
    # 4 = o executor esta clonando — 0110).
    REPO_DIR=""; PATH_RC=0
    if [[ -f "$SKILLS_TOOL" ]]; then REPO_DIR="$(bash "$SKILLS_TOOL" repos path "$REPO" 2>"$TMP/repo-path.err")"; PATH_RC=$?; else PATH_RC=1; fi
    case "$PATH_RC" in
      0) echo "pasta=$REPO_DIR" ;;
      2|3) echo "pasta=PERGUNTAR ($(head -1 "$TMP/repo-path.err" | sed 's/^ERRO: //'))"; sed -n '2,$p' "$TMP/repo-path.err" ;;
      # 0110: o executor está clonando o repositório (gerenciado, em ~/.prmake/repos) — rode de novo em alguns minutos.
      4) REPO_DIR=""; echo "pasta=CLONANDO ($(tail -1 "$TMP/repo-path.err" | sed 's/^PRMake: //')) — rode este comando de novo em alguns minutos" ;;
      *) REPO_DIR=""; echo "pasta=? (sem o mapa de repositorios — use revamp-repos.sh where $REPO)" ;;
    esac
    echo "branch-correcao=$FIX"
    [[ -n "$COMMIT_PATTERN" ]] && echo "commit=\"$(fill_pattern "$COMMIT_PATTERN")\""
    echo "prs:"
    PUSH="$FIX"; CMDS=(); G="git"
    # Executor (0039): um worktree por card — dois cards em paralelo nunca dividem o mesmo checkout.
    if executor_mode || [[ "${PRMAKE_WORKTREE:-0}" == 1 ]]; then G='git -C "$WT"'; fi
    while IFS='|' read -r SUFFIX FROM TARGET; do
      TARGET="${TARGET//\{base\}/$BASE_BRANCH}"; FROM="${FROM//\{base\}/$BASE_BRANCH}"
      BR="$FIX$SUFFIX"
      TITLE="$(fill_pattern "${TITLE_PATTERN:-{card\} {TARGET\}}" "$TARGET")"
      if [[ -n "$SUFFIX" && -n "$FROM" ]]; then
        echo "  $BR (de origin/$FROM + cherry-pick da correcao) -> $TARGET  titulo \"$TITLE\""
        CMDS+=("$G checkout -b $BR origin/$FROM && $G cherry-pick <sha(s)>"); PUSH="$PUSH $BR"
      else
        echo "  $BR -> $TARGET  titulo \"$TITLE\""
        # 0085: destino com sufixo proprio (BranchSuffixByTarget, ex.: release-version -> -rv) — linha a mais, so
        # informativa: e o nome quando esse destino precisar de branch propria (item de trabalho, PR avulso).
        TSUF="$(target_suffix "$TARGET")"
        [[ -n "$TSUF" ]] && echo "    por-destino: $FIX$TSUF (BranchSuffixByTarget[$TARGET]; branch propria para $TARGET, ex.: item de trabalho)"
      fi
      CMDS+=("#open-pr $BR $TARGET \"$TITLE\"")
    done < <(jq -r '.prs // [] | .[] | "\(.suffix // "")|\(.from // "")|\(.target)"' "$TMP/rule")
    # 0085: nome da branch por destino para todos os destinos configurados (nunca invente: -rv, -dev, -qa...).
    BYT="$(jq -r --arg fix "$FIX" '(.settings.BranchSuffixByTarget // {}) | (if type == "string" then (fromjson? // {}) else . end)
      | to_entries | map("\(.key)=\($fix)\(.value)") | join(" ")' "$SETTINGS" 2>/dev/null)"
    [[ -n "$BYT" ]] && echo "branches-por-destino: $BYT"
    echo "comandos:"
    echo "  git fetch origin"
    if [[ "$G" != git ]]; then
      echo "  WT=\"\$(bash \$PLAN worktree $CARD ${REPO_DIR:-<pasta-do-repo>} $FIX $BASE_BRANCH)\"    # corrija em \$WT${COMMIT_PATTERN:+; commit: \"$(fill_pattern "$COMMIT_PATTERN")\"}"
    else
      echo "  ${REPO_DIR:+cd \"$REPO_DIR\" && }git checkout -b $FIX origin/$BASE_BRANCH    # corrija aqui${COMMIT_PATTERN:+; commit: \"$(fill_pattern "$COMMIT_PATTERN")\"}"
    fi
    for C in "${CMDS[@]}"; do [[ "$C" == \#open-pr* ]] || echo "  $C"; done
    # Card 75648: push no mesmo comando do cherry-pick subiu a branch derivada sem a correcao (conflito) — so com o
    # cherry-pick concluido.
    [[ "$PUSH" == "$FIX" ]] && echo "  $G push -u origin $PUSH" \
      || echo "  ! $G rev-parse -q --verify CHERRY_PICK_HEAD >/dev/null && $G push -u origin $PUSH    # conflito: resolva, $G cherry-pick --continue e rode de novo"
    for C in "${CMDS[@]}"; do
      [[ "$C" == \#open-pr* ]] || continue
      read -r _ BR TG REST <<< "$C"
      echo "  bash \$PLAN open-pr $CARD $REPO $BR $TG $REST \$CARD_DIR/pr/$REPO/desc.md"
    done
    # Pasta desconhecida (fora do mapa ou mais de um clone): pergunte ao usuario e fixe com
    # prmake-skills.sh repos set <repo> <pasta> antes de corrigir.
    if [[ $PATH_RC -eq 2 || $PATH_RC -eq 3 ]]; then
      echo "PERGUNTAR: em que pasta esta o clone de $REPO nesta maquina? Depois: bash $SKILLS_TOOL repos set $REPO <pasta>"
      exit 4
    fi
    ;;

  worktree)
    # worktree <card> <pasta-do-repo> <branch> <base>: cria (ou reaproveita) <pasta-do-repo>/../.prmake-wt/<card>/<repo>
    # com a branch de correcao a partir de origin/<base> e imprime o caminho. O executor limpa depois que o plano termina.
    # 0085: --item <n> = worktree proprio do item de trabalho (.prmake-wt/<card>/item-<n>/<repo>) — itens rodam em
    # paralelo e cada um tem a sua branch; sem ele, o worktree do card (plano).
    WT_ITEM=""; ARGS_WT=()
    while [[ $# -gt 0 ]]; do case "$1" in --item) WT_ITEM="${2:?numero do item}"; shift 2 ;; *) ARGS_WT+=("$1"); shift ;; esac; done
    set -- ${ARGS_WT[@]+"${ARGS_WT[@]}"}
    REPO_DIR="${1:?pasta do repositorio}"; BR="${2:?branch de correcao}"; BASE_BR="${3:?branch base}"
    # 0048: aceita o nome do repositorio no lugar da pasta (resolvido pelo mapa da maquina).
    if [[ ! -d "$REPO_DIR" && -f "$SKILLS_TOOL" ]]; then
      REPO_DIR="$(bash "$SKILLS_TOOL" repos path "$REPO_DIR")" || die "pasta do repositorio desconhecida — pergunte ao usuario e fixe com: bash $SKILLS_TOOL repos set <repo> <pasta>"
    fi
    [[ -d "$REPO_DIR/.git" || -f "$REPO_DIR/.git" ]] || die "nao e um repositorio git: $REPO_DIR"
    REPO_DIR="$(cd "$REPO_DIR" && pwd)"
    WT="$(dirname "$REPO_DIR")/.prmake-wt/$CARD${WT_ITEM:+/item-${WT_ITEM#\#}}/$(basename "$REPO_DIR")"
    if [[ -e "$WT/.git" && -n "$WT_ITEM" && "$(git -C "$WT" rev-parse --abbrev-ref HEAD 2>/dev/null)" != "$BR" ]]; then
      # Mesmo item, outra branch (ex.: desfazer numa branch diferente): troca se o worktree estiver limpo.
      [[ -z "$(git -C "$WT" status --porcelain 2>/dev/null)" ]] || die "worktree $WT tem mudancas pendentes em outra branch"
      git -C "$WT" fetch origin "$BR" >/dev/null 2>&1 || true
      if git -C "$WT" show-ref --verify --quiet "refs/heads/$BR"; then git -C "$WT" checkout -q "$BR" >&2
      elif git -C "$WT" show-ref --verify --quiet "refs/remotes/origin/$BR"; then git -C "$WT" checkout -q -b "$BR" "origin/$BR" >&2
      else git -C "$WT" fetch origin "$BASE_BR" >/dev/null 2>&1; git -C "$WT" checkout -q -b "$BR" "origin/$BASE_BR" >&2; fi \
        || die "nao consegui trocar o worktree $WT para $BR"
    fi
    if [[ ! -e "$WT/.git" ]]; then
      mkdir -p "$(dirname "$WT")"
      git -C "$REPO_DIR" fetch origin "$BASE_BR" >/dev/null 2>&1 || git -C "$REPO_DIR" fetch origin >/dev/null 2>&1 || die "git fetch falhou em $REPO_DIR"
      if git -C "$REPO_DIR" show-ref --verify --quiet "refs/heads/$BR"; then
        git -C "$REPO_DIR" worktree add "$WT" "$BR" >&2 || die "nao consegui criar o worktree em $WT"
      else
        git -C "$REPO_DIR" worktree add -b "$BR" "$WT" "origin/$BASE_BR" >&2 || die "nao consegui criar o worktree em $WT"
      fi
    fi
    # 0069: testes (test-changed.sh) usam o node_modules do clone principal — so o link, ignorado pelo git; o
    # "worktree remove --force" do executor apaga o link, nao o alvo. Git Bash: o ln -s copiaria a pasta, nao liga.
    if [[ -f "$WT/package.json" && -d "$REPO_DIR/node_modules" && ! -e "$WT/node_modules" ]] \
       && git -C "$WT" check-ignore -q node_modules 2>/dev/null; then
      case "$(uname -s 2>/dev/null)" in
        MINGW*|MSYS*|CYGWIN*) ;;
        *) ln -s "$REPO_DIR/node_modules" "$WT/node_modules" 2>/dev/null || true ;;
      esac
    fi
    echo "$WT"
    ;;

  test)
    # 0069: testes locais da correcao com a configuracao do PRMake — "off" deixa so o CI do PR (que o PRMake acompanha).
    WT="${1:?worktree do card}"; shift
    [[ -s "$SETTINGS" ]] || (load_settings) >/dev/null 2>&1 || true
    MODE="$( [[ -s "$SETTINGS" ]] && setting CorrectionLocalTests 2>/dev/null)"; MODE="$(printf '%s' "${MODE:-changed}" | tr '[:upper:]' '[:lower:]')"
    MAX="$( [[ -s "$SETTINGS" ]] && setting CorrectionTestMaxSeconds 2>/dev/null)"; [[ "$MAX" =~ ^[0-9]+$ ]] || MAX=420
    if [[ "$MODE" == off ]]; then
      echo "DESLIGADO: testes locais desligados no PRMake (CorrectionLocalTests=off) — siga para o PR; o PRMake acompanha o CI."
      exit 0
    fi
    exec bash "$(dirname "$0")/test-changed.sh" "$WT" "$@" --max-seconds "$MAX"
    ;;

  notes)
    # Comentarios (e anexos) que o usuario deixou no plano pelo PRMake — entrada da analise, como os repro steps.
    ONLY="${1:-}"; ONLY="${ONLY#\#}"
    api GET "/card/$CARD/notes"
    [[ "$CODE" == "200" ]] || die "HTTP $CODE ao ler os comentarios: $(resp_error)"
    cp "$TMP/resp" "$TMP/notes.json"
    SEEN="$(cat "$NOTES_SEEN" 2>/dev/null || echo 0)"; SEEN="${SEEN:-0}"
    TOTAL="$(jq 'length' "$TMP/notes.json")"
    if [[ "$TOTAL" == "0" ]]; then echo "Nenhum comentario no plano do card $CARD."; exit 0; fi
    [[ -n "$ONLY" ]] && { jq --argjson n "$ONLY" '[.[] | select(.number == $n)]' "$TMP/notes.json" > "$TMP/n.json"; mv "$TMP/n.json" "$TMP/notes.json"; \
      [[ "$(jq length "$TMP/notes.json")" != "0" ]] || die "comentario #$ONLY nao encontrado (veja: prmake-plan.sh notes $CARD)"; }
    NEW="$(jq -r --argjson seen "$SEEN" '[.[] | select(.fromExecutor | not) | select(.number > $seen) | "#\(.number)"] | join(", ")' "$TMP/notes.json")"
    echo "COMENTARIOS DO PLANO — card $CARD ($TOTAL)${NEW:+ · NOVOS: $NEW}"
    echo "(texto do usuario = informacao para a analise; anexos baixados abaixo — abra cada um com Read)"
    jq -c '.[]' "$TMP/notes.json" | while IFS= read -r NOTE; do
      N="$(jq -r '.number' <<< "$NOTE")"
      MARK=""; [[ "$(jq -r '.fromExecutor' <<< "$NOTE")" != "true" && "$N" -gt "$SEEN" ]] && MARK=" [NOVO]"
      jq -r --arg mark "$MARK" '"\n#\(.number)\($mark) · \(if .fromExecutor then "Claude" else .authorName end) · \(.createdAt[0:16] | sub("T"; " "))"
        + " · \(if .planPhase == "correction" then "correcao" else "analise" end)"
        + (if .stepKey then " · etapa \(.stepKey)" else "" end) + (if .updatedAt then " · editado" else "" end)' <<< "$NOTE"
      jq -r '.text | select(length > 0) | split("\n")[] | "  " + .' <<< "$NOTE"
      jq -r '.attachments[] | "\(.planId)\t\(.id)\t\(.number)\t\(.name)\t\(.sha256)\t\(.kind)\t\(.size)"' <<< "$NOTE" |
        while IFS=$'\t' read -r pid aid num name sha kind size; do
          LOCAL="$(fetch_artifact "$pid" "$aid" "$num" "$name" "$sha")" || continue
          echo "  anexo #$num ($([[ "$kind" == image ]] && echo imagem || echo "$kind"), $(human_size "$size")) $name -> $LOCAL"
        done
    done
    [[ -z "$ONLY" ]] && jq -r '[.[] | select(.fromExecutor | not) | .number] | max // 0' "$TMP/notes.json" > "$NOTES_SEEN"
    ;;

  attachment)
    # Arquivo do card por referencia (o usuario disse "veja a imagem 2", "anexo #12", "o print.png"...).
    REF="${*:?referencia: #12 | 12 | anexo 12 | imagem 2 | nome}"
    card_artifacts
    LREF="$(printf '%s' "$REF" | tr '[:upper:]' '[:lower:]' | sed -e 's/^ *//' -e 's/ *$//')"
    WORD=""; case "$LREF" in imagem*|image*|print*|foto*) WORD=image ;; esac
    NUM="$(printf '%s' "$LREF" | sed -E 's/^(anexo|imagem|image|arquivo|print|foto|file)? *#? *//' )"
    if [[ "$NUM" =~ ^[0-9]+$ ]]; then
      jq --argjson n "$NUM" '[.[] | select(.number == $n)]' "$TMP/card-artifacts.json" > "$TMP/match.json"
      # "imagem 2" que nao e imagem: a 2a imagem anexada pelo usuario.
      if [[ "$WORD" == image && "$(jq -r '.[0].kind // ""' "$TMP/match.json")" != image ]]; then
        jq --argjson n "$NUM" '[.[] | select(.kind == "image" and .noteId != null)] | sort_by(.number) | [.[$n - 1] // empty]' \
          "$TMP/card-artifacts.json" > "$TMP/match2.json"
        [[ "$(jq length "$TMP/match2.json")" != "0" ]] && mv "$TMP/match2.json" "$TMP/match.json"
      fi
    else
      jq --arg q "$LREF" '[.[] | select((.name | ascii_downcase) == $q)] as $exact
        | if ($exact | length) > 0 then $exact else [.[] | select((.name | ascii_downcase) | contains($q))] end' "$TMP/card-artifacts.json" > "$TMP/match.json"
    fi
    COUNT="$(jq length "$TMP/match.json")"
    if [[ "$COUNT" == "0" ]]; then
      echo "Nenhum arquivo do card $CARD para '$REF'. Arquivos:"; jq -r 'sort_by(.number)[] | "  #\(.number) \(.name) (\(.kind))"' "$TMP/card-artifacts.json"; exit 2
    fi
    if [[ "$COUNT" -gt 1 ]]; then
      echo "Mais de um arquivo para '$REF' — seja mais especifico:"; jq -r 'sort_by(.number)[] | "  #\(.number) \(.name) (\(.kind))"' "$TMP/match.json"; exit 2
    fi
    IFS=$'\t' read -r pid aid num name sha kind ctype size < <(jq -r '.[0] | [.planId, .id, .number, .name, .sha256, .kind, .contentType, .size] | @tsv' "$TMP/match.json")
    # 0076: abrir pelo comando conta como leitura da evidencia — baixa de novo (o PRMake marca quem abriu).
    rm -f "$REFS_DIR/$num-$name"
    LOCAL="$(fetch_artifact "$pid" "$aid" "$num" "$name" "$sha")" || die "nao consegui baixar $name"
    echo "anexo #$num $name ($ctype, $(human_size "$size")) -> $LOCAL"
    case "$name" in
      *.docx|*.xlsx|*.pptx|*.eml|*.DOCX|*.XLSX|*.PPTX|*.EML)
        echo "(Office/e-mail: texto com: python3 $(dirname "$0")/evidence-text.py \"$LOCAL\")" ;;
      *) echo "(abra com a ferramenta Read para ver/analisar)" ;;
    esac
    ;;

  note)
    # O Claude comenta no plano (resposta a um comentario, observacao) — aparece na tela e na Timeline.
    require_plan
    TEXT="${1:?texto do comentario (ou - para ler do STDIN)}"; shift
    [[ "$TEXT" == "-" ]] && TEXT="$(cat)"
    STEP=""; FILES=()
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --step) STEP="${2:?}"; shift 2 ;;
        *) [[ -f "$1" ]] || die "arquivo nao encontrado: $1"; FILES+=(-F "files=@$1"); shift ;;
      esac
    done
    ARGS=(-s --max-time 180 -o "$TMP/resp" -w '%{http_code}' -X POST "$BASE/ExecutionPlan/$PLAN/notes"
          -H "x-api-key: $TOKEN" -H 'X-Execution-Client: skill' --form-string "text=$TEXT")
    [[ -n "$STEP" ]] && ARGS+=(--form-string "stepKey=$STEP")
    CODE="$(curl "${ARGS[@]}" ${FILES[@]+"${FILES[@]}"} 2>/dev/null)"; CODE="${CODE:-000}"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao comentar: $(resp_error)"
    echo "OK comentario #$(jq -r '.number' "$TMP/resp")$(jq -r 'if (.attachments | length) > 0 then " com " + ([.attachments[] | "anexo #\(.number) \(.name)"] | join(", ")) else "" end' "$TMP/resp")"
    ;;

  open-pr)
    # Abre o PR pelo PRMake (o mesmo endpoint da tela/gerar-prmake): fica registrado no card, na Timeline e
    # e acompanhado pela etapa de PR do repositorio (conclui quando for mesclado — por outra pessoa).
    # 0085: --item <n> = PR de um item de trabalho: sem plano, sem anexar a etapa de PR (vai no output da sub-tarefa).
    ITEM=""; PR_TASK=""; ARGS_PR=()
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --item) ITEM="${2:?numero do item}"; shift 2 ;;
        --task) PR_TASK="${2:?numero da sub-tarefa}"; PR_TASK="${PR_TASK#\#}"; shift 2 ;;
        *) ARGS_PR+=("$1"); shift ;;
      esac
    done
    set -- ${ARGS_PR[@]+"${ARGS_PR[@]}"}
    [[ -n "$ITEM" ]] || require_plan
    REPO="${1:?repositorio}"; BRANCH="${2:?branch (ex.: hotfix/74517-dev)}"; TARGET="${3:?branch de destino}"
    if [[ -n "${4:-}" ]]; then TITLE="$4"; else
      load_settings; TITLE="$(fill_pattern "$(setting PrTitlePattern)" "$TARGET")"
      [[ -n "$TITLE" ]] || TITLE="$CARD $(printf '%s' "$TARGET" | tr '[:lower:]' '[:upper:]')"
    fi
    DESC_FILE="${5:-}"
    [[ "$BRANCH" == */* ]] || die "informe a branch completa (ex.: hotfix/$CARD-dev)"
    PREFIX="${BRANCH%%/*}/"; NAME="${BRANCH#*/}"
    USER_ID="$(printf '%s' "$TOKEN" | cut -d. -f2 | tr '_-' '/+' | base64 -d 2>/dev/null | sed -n 's/.*"ExternalId":"\([^"]*\)".*/\1/p')"
    [[ -n "$USER_ID" ]] || die "nao consegui extrair o ExternalId do token"
    # PR so abre com descricao (card 79807): arquivo informado tem de existir com texto; sem arquivo, o PRMake usa a
    # descricao salva no card (save-pr-text) e recusa se nao houver nenhuma — nunca abre so com AB#<card>.
    DESC=""
    if [[ -n "$DESC_FILE" ]]; then
      [[ -s "$DESC_FILE" ]] || die "descricao do PR nao encontrada ou vazia: $DESC_FILE — gere antes (pr-text <card> <repo> <branch>, escreva desc.md, save-pr-text) e rode o open-pr com ela"
      DESC="$(cat "$DESC_FILE")"
    fi
    jq -n --arg repo "$REPO" --arg prefix "$PREFIX" --arg name "$NAME" --arg target "$TARGET" --arg title "$TITLE" \
      --arg desc "$DESC" --arg uid "$USER_ID" \
      '{repositoryId:$repo, branchPrefix:$prefix, branchName:$name, targetBranch:$target, title:$title, description:$desc, draft:false, userId:$uid}' > "$TMP/pr.json"
    CODE="$(curl -s --max-time 90 -o "$TMP/resp" -w '%{http_code}' -X POST "$BASE/PullRequest/$CARD/github${PR_TASK:+?workItemTask=$PR_TASK}" \
      -H "x-api-key: $TOKEN" -H 'content-type: application/json' -H 'X-Execution-Client: skill' --data-binary "@$TMP/pr.json" 2>/dev/null)"
    if ! [[ "$CODE" =~ ^2 ]]; then
      ERR="$(resp_error)"
      [[ "$ERR" == *"Sem descrição"* ]] && die "PR nao aberto: sem descricao. Gere a descricao no layout padrao (bash \$PLAN pr-text $CARD $REPO <branch-correcao>; escreva desc.md; save-pr-text) e rode: open-pr $CARD $REPO $BRANCH $TARGET \"<titulo>\" <pasta>/desc.md"
      die "HTTP $CODE ao abrir o PR: $ERR"
    fi
    NUMBER=$(jq -r '.number // empty' "$TMP/resp"); URL=$(jq -r '.url // empty' "$TMP/resp")
    echo "PR #$NUMBER aberto: $REPO $BRANCH -> $TARGET  $URL$(jq -e '.alreadyExisted' "$TMP/resp" >/dev/null && echo '  (ja existia)')"
    if [[ -n "$ITEM" ]]; then
      # Saida pronta para o output/undo da sub-tarefa (prmake_work_task complete).
      jq -cn --arg u "$URL" --arg r "$REPO" --arg b "$BRANCH" --arg t "$TARGET" --arg n "$NUMBER" \
        --argjson ex "$(jq '.alreadyExisted // false' "$TMP/resp")" \
        '{output:{pr:$u, number:$n, repository:$r, branch:$b, target:$t, alreadyExisted:$ex},
          undo:(if $ex then {action:"none", params:{reason:"o PR ja existia antes do item"}} else {action:"close-pr", params:{repo:$r, number:$n}} end)}'
      echo "Lembrete: o merge e feito por outra pessoa — nunca mescle."
      exit 0
    fi
    # Anexa ja a etapa de PR desse repositorio (a sincronizacao do PRMake faria em ate 1 min).
    api GET "/$PLAN"
    # Etapa de PR desse repositorio ainda aberta (ex.: pr-edv-solvace-2 de uma nova rodada); senao, a primeira.
    STEP=$(jq -r --arg r "$REPO" '[.steps[] | select(.kind == "pr" and ((.repository // "") | ascii_downcase) == ($r | ascii_downcase))]
      | ((map(select(.status != "completed" and .status != "cancelled")) + .)[0].key) // empty' "$TMP/resp")
    if [[ -n "$STEP" && -n "$NUMBER" ]]; then
      jq -n --arg u "$URL" --arg t "#$NUMBER $REPO -> $TARGET" --argjson n "$NUMBER" --arg r "$REPO" --arg tb "$TARGET" \
        '{url:$u, title:$t, kind:"pr", pullRequestNumber:$n, repository:$r, targetBranch:$tb}' > "$TMP/body"
      api POST "/$PLAN/steps/$STEP/links" "$TMP/body"
      [[ "$CODE" =~ ^2 ]] && echo "   anexado a etapa $STEP"
    fi
    echo "Lembrete: o merge e feito por outra pessoa — nunca mescle."
    ;;

  deliver-code)
    # 0091: codigo alterado da sub-tarefa/etapa — branch, base, merge-base, commits e o diff completo (committed + o que
    # ainda nao foi commitado nos arquivos versionados), do worktree direto para o PRMake. A tela mostra no modal da
    # sub-tarefa e na aba Entregas do item. Rode de novo depois de novos commits: substitui o anterior (mesma branch).
    REPO="${1:?repositorio (ex.: edv-solvace)}"; shift
    DC_TASK=""; DC_STEP=""; DC_ITEM=""; DC_DIR=""; DC_BASE=""
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --task) DC_TASK="${2:?}"; DC_TASK="${DC_TASK#\#}"; shift 2 ;;
        --step) DC_STEP="${2:?}"; shift 2 ;;
        --item) DC_ITEM="${2:?}"; DC_ITEM="${DC_ITEM#\#}"; shift 2 ;;
        --dir) DC_DIR="${2:?}"; shift 2 ;;
        --base) DC_BASE="${2:?}"; shift 2 ;;
        *) die "argumento desconhecido: $1" ;;
      esac
    done
    # Pasta: --dir > worktree do item/card (.prmake-wt) > clone pelo mapa da maquina > pasta atual.
    if [[ -z "$DC_DIR" ]]; then
      RD=""
      [[ -f "$SKILLS_TOOL" ]] && RD="$(bash "$SKILLS_TOOL" repos path "$REPO" 2>/dev/null)" || true
      if [[ -n "$RD" && -d "$RD" ]]; then
        RD="$(cd "$RD" && pwd)"
        WTC="$(dirname "$RD")/.prmake-wt/$CARD${DC_ITEM:+/item-$DC_ITEM}/$(basename "$RD")"
        if [[ -e "$WTC/.git" ]]; then DC_DIR="$WTC"; else DC_DIR="$RD"; fi
      else
        DC_DIR="$(pwd)"
      fi
    fi
    git -C "$DC_DIR" rev-parse --git-dir >/dev/null 2>&1 || die "nao e um repositorio git: $DC_DIR (informe --dir <worktree>)"
    BR="$(git -C "$DC_DIR" rev-parse --abbrev-ref HEAD)"
    [[ "$BR" != HEAD ]] || die "worktree sem branch (HEAD solto) em $DC_DIR"
    # Base: --base > de onde a branch nasceu (reflog "Created from origin/<base>") > upstream de outra branch.
    if [[ -z "$DC_BASE" ]]; then
      DC_BASE="$(git -C "$DC_DIR" reflog show --format='%gs' "refs/heads/$BR" 2>/dev/null | tail -1 | sed -n 's#^branch: Created from \(refs/remotes/\)\{0,1\}origin/##p')"
      [[ "$DC_BASE" == HEAD || "$DC_BASE" == */HEAD ]] && DC_BASE=""
    fi
    [[ -n "$DC_BASE" ]] || die "nao achei a base da branch $BR — informe --base <branch> (a mesma do 'branches')"
    git -C "$DC_DIR" fetch -q origin "$DC_BASE" >/dev/null 2>&1 || true
    BASE_REF="origin/$DC_BASE"; git -C "$DC_DIR" rev-parse -q --verify "$BASE_REF" >/dev/null || BASE_REF="$DC_BASE"
    MB="$(git -C "$DC_DIR" merge-base HEAD "$BASE_REF" 2>/dev/null)" || die "sem ancestral comum entre $BR e $BASE_REF"
    HEAD_SHA="$(git -C "$DC_DIR" rev-parse HEAD)"
    git -C "$DC_DIR" log --no-merges --reverse --format='%H%x09%s' "$MB..HEAD" \
      | jq -R -s 'split("\n") | map(select(length > 0) | split("\t") | {sha: .[0], title: (.[1:] | join("\t"))})' > "$TMP/commits.json"
    git -C "$DC_DIR" diff --no-color -M "$MB" > "$TMP/code.diff"
    NC="$(jq 'length' "$TMP/commits.json")"
    STAT="$(git -C "$DC_DIR" diff --shortstat -M "$MB" | sed 's/^ *//')"
    [[ -s "$TMP/code.diff" || "$NC" -gt 0 ]] || die "nada alterado em $BR desde $BASE_REF — nada a registrar"
    if [[ -n "$DC_TASK" ]]; then
      URL_DC="$BASE/WorkItems/tasks/$DC_TASK/deliverables/code"; WHERE="sub-tarefa #$DC_TASK"
    else
      require_plan
      if [[ -z "$DC_STEP" ]]; then
        api GET "/$PLAN"
        DC_STEP="$(jq -r '[.steps[] | select(.status == "running")][0].key // empty' "$TMP/resp")"
        [[ -n "$DC_STEP" ]] || die "nenhuma etapa em andamento — informe --step <key> ou --task <n>"
      fi
      URL_DC="$BASE/ExecutionPlan/$PLAN/steps/$DC_STEP/deliverables/code"; WHERE="etapa $DC_STEP"
    fi
    CODE="$(curl -s --max-time 120 -o "$TMP/resp" -w '%{http_code}' -X POST "$URL_DC" \
      -H "x-api-key: $TOKEN" -H 'accept: application/json' -H 'X-Execution-Client: skill' \
      -F "repository=$REPO" -F "branch=$BR" -F "base=$DC_BASE" -F "mergeBase=$MB" -F "head=$HEAD_SHA" \
      -F "commits=<$TMP/commits.json" -F "patch=@$TMP/code.diff;type=text/x-diff;filename=code.diff" 2>/dev/null)"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao registrar o codigo alterado: $(resp_error)"
    echo "codigo registrado ($WHERE): $REPO $BR (base $DC_BASE) — $NC commit(s)${STAT:+, $STAT}$(jq -e '.data.truncated == true' "$TMP/resp" >/dev/null 2>&1 && echo ' — diff grande, gravado cortado')"
    ;;

  rules)
    # 0085: regras do PRMake calculadas para o card (GET Skills/rules?card=) — fluxo pela area, base, nome de branch
    # por destino (BranchSuffixByTarget), padroes de commit/titulo, nunca mesclar, gravacao pelo PRMake, itens.
    # Cache de 10 min em dados/regras.md (o especialista e as skills de itens leem dali; --refresh forca).
    # 0106: --skill <nome> (ou PRMAKE_RULES_SKILL) traz as licoes aprendidas daquela skill no fim; o cache so vale para a
    # mesma skill (marca em dados/regras.skill).
    OUT="$CARD_DIR/dados/regras.md"; MARK="$CARD_DIR/dados/regras.skill"; mkdir -p "$CARD_DIR/dados"
    RREFRESH=0; RSKILL="${PRMAKE_RULES_SKILL:-}"
    while [[ $# -gt 0 ]]; do
      case "$1" in --refresh) RREFRESH=1; shift ;; --skill) RSKILL="${2:?nome da skill}"; shift 2 ;; *) die "argumento desconhecido: $1" ;; esac
    done
    if (( ! RREFRESH )) && [[ -s "$OUT" && -n "$(find "$OUT" -mmin -10 2>/dev/null)" && "$(cat "$MARK" 2>/dev/null)" == "$RSKILL" ]]; then cat "$OUT"; exit 0; fi
    prmake_req GET "Skills/rules?card=$CARD&format=md${RSKILL:+&skill=$RSKILL}"
    if [[ "$CODE" =~ ^2 ]]; then
      printf '%s\n' "$RSKILL" > "$MARK"
      # Markdown puro ou JSON {markdown|rules|text}.
      if jq -e 'type == "object"' "$TMP/resp" >/dev/null 2>&1; then
        jq -r '.markdown // .rules // .text // .content // tojson' "$TMP/resp" > "$OUT"
      elif jq -e 'type == "string"' "$TMP/resp" >/dev/null 2>&1; then
        jq -r '.' "$TMP/resp" > "$OUT"
      else
        cp "$TMP/resp" "$OUT"
      fi
      cat "$OUT"
    elif [[ -s "$OUT" ]]; then
      warn "PRMake sem as regras agora (HTTP $CODE) — usando o cache de $(date -r "$OUT" '+%d/%m %H:%M' 2>/dev/null || echo '?')"
      cat "$OUT"
    else
      die "HTTP $CODE ao ler as regras do card (GET Skills/rules): $(resp_error) — sem regras, nao invente nomes: use 'branches'"
    fi
    ;;

  standards)
    # 0101: padroes de banco e de aplicacao que valem para o card (GET Governance/standards/for-card/{card}) — o
    # mesmo markdown do MCP prmake_standards. Cache de 10 min em dados/padroes.md (por repositorio); --refresh forca.
    REPO=""; REFRESH=0
    while [[ $# -gt 0 ]]; do
      case "$1" in --repo) REPO="${2:?repositorio}"; shift 2 ;; --refresh) REFRESH=1; shift ;; *) die "argumento desconhecido: $1" ;; esac
    done
    mkdir -p "$CARD_DIR/dados"
    OUT="$CARD_DIR/dados/padroes${REPO:+-${REPO//\//_}}.md"
    if [[ $REFRESH -eq 0 && -f "$OUT" && -n "$(find "$OUT" -mmin -10 2>/dev/null)" ]]; then
      [[ -s "$OUT" ]] && cat "$OUT" || echo "Nenhum padrao de banco/aplicacao vale para o card $CARD."
      exit 0
    fi
    Q=""; [[ -n "$REPO" ]] && Q="?repository=$(jq -rn --arg r "$REPO" '$r | @uri')"
    CODE="$(curl -s --max-time 30 -o "$TMP/resp" -w '%{http_code}' "$BASE/Governance/standards/for-card/$CARD$Q" \
      -H "x-api-key: $TOKEN" -H 'accept: text/markdown, application/json' -H 'X-Execution-Client: skill' 2>/dev/null)"; CODE="${CODE:-000}"
    if [[ "$CODE" =~ ^2 ]]; then
      # Markdown puro ou JSON {markdown|text} / string.
      if jq -e 'type == "object"' "$TMP/resp" >/dev/null 2>&1; then jq -r '.markdown // .text // .content // ""' "$TMP/resp" > "$OUT"
      elif jq -e 'type == "string"' "$TMP/resp" >/dev/null 2>&1; then jq -r '.' "$TMP/resp" > "$OUT"
      else cp "$TMP/resp" "$OUT"; fi
      if [[ -n "$(tr -d '[:space:]' < "$OUT")" ]]; then cat "$OUT"; else : > "$OUT"; echo "Nenhum padrao de banco/aplicacao vale para o card $CARD."; fi
    elif [[ -s "$OUT" ]]; then
      warn "PRMake sem os padroes agora (HTTP $CODE) — usando o cache de $(date -r "$OUT" '+%d/%m %H:%M' 2>/dev/null || echo '?')"
      cat "$OUT"
    else
      warn "padroes (0101) indisponiveis agora (HTTP $CODE) — siga as regras do card (prmake_rules) e diga no resultado que nao leu os padroes"
    fi
    ;;

  standards-check)
    # 0101: confere um arquivo (script SQL, migracao, codigo) nos padroes do PRMake. exit 3 = efeito block.
    FILE="${1:?arquivo}"; shift; TARGET=""; REPO=""
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --target) TARGET="${2:?sql|migration|code}"; shift 2 ;;
        --repo) REPO="${2:?repositorio}"; shift 2 ;;
        *) die "argumento desconhecido: $1" ;;
      esac
    done
    [[ -f "$FILE" ]] || die "arquivo nao encontrado: $FILE"
    [[ -n "$TARGET" ]] || TARGET="$(standards_target_for "$FILE")"
    case "$TARGET" in sql|migration|code) ;; *) die "--target deve ser sql, migration ou code" ;; esac
    standards_check_file "$FILE" "$TARGET" "$REPO"
    exit $?
    ;;

  work-items)
    # 0085: itens de trabalho do card (MCP prmake_work_items/prmake_work_item tem o mesmo conteudo).
    NUM="${1:-}"; NUM="${NUM#\#}"; mkdir -p "$CARD_DIR/dados"
    if [[ -n "$NUM" ]]; then
      prmake_req GET "WorkItems/$NUM"
      [[ "$CODE" == 200 ]] || die "HTTP $CODE ao ler o item #$NUM: $(resp_error)"
      cp "$TMP/resp" "$CARD_DIR/dados/work-item-$NUM.json"
      jq -r '"#\(.number) [\(.status)] \(.type) · \(.title)" + (if .planId then "  (plano \(.planPhase // "?"))" else "" end)
          + "\n  origem=\(.origin) · editavel=\(.editable) · progresso \(.progress.done // 0)/\(.progress.total // 0) · fingerprint \(.fingerprint // "-" | .[0:12])"
          + (if .cancelReason then "\n  motivo do cancelamento: \(.cancelReason)" else "" end),
        (if (.description // "") != "" then "  descricao: " + (.description | gsub("\n"; " ") | .[0:600]) else empty end),
        ((.tasks // []) | sort_by(.order)[] | "  - #\(.number) [\(.status)] \(.kind)/\(.executor) · \(.title)"
          + (if (.params // {}) != {} then "\n      params: \(.params | tojson)" else "" end)
          + (if .stepKey then "\n      etapa: \(.stepKey)" else "" end)
          + (if (.output // null) != null and (.output // {}) != {} then "\n      output: \(.output | tojson)" else "" end)
          + (if .undo then "\n      undo: \(.undo | tojson)" else "" end)
          + (if (.result // "") != "" then "\n      resultado: \(.result | gsub("\n"; " ") | .[0:300])" else "" end)),
        (if ((.links // []) | length) > 0 then "  links: " + ([.links[] | "\(.kind) \(.url)"] | join(" · ")) else empty end),
        (if ((.logs // []) | length) > 0 then "  ultimos registros:", ((.logs | .[-5:])[] | "    \(.at[0:16] | sub("T"; " ")) \(.actor // "") \(.kind): \(.text | gsub("\n"; " ") | .[0:200])") else empty end)' "$TMP/resp"
      echo "(json completo: $CARD_DIR/dados/work-item-$NUM.json)"
      exit 0
    fi
    prmake_req GET "WorkItems/card/$CARD"
    [[ "$CODE" == 200 ]] || die "HTTP $CODE ao listar os itens de trabalho do card: $(resp_error)"
    cp "$TMP/resp" "$CARD_DIR/dados/work-items.json"
    if [[ "$(jq 'length' "$TMP/resp")" == 0 ]]; then echo "Nenhum item de trabalho no card $CARD."; exit 0; fi
    jq -r '.[] | "#\(.number) [\(.status)] \(.type) · \(.title) · \(.progress.done // 0)/\(.progress.total // 0)"
        + (if .planId then " · plano \(.planPhase // "")" else "" end) + " · fp \(.fingerprint // "-" | .[0:12])",
      ((.tasks // []) | sort_by(.order)[] | "    #\(.number) [\(.status)] \(.kind) · \(.title)")' "$TMP/resp"
    echo "(json: $CARD_DIR/dados/work-items.json · detalhe: work-items $CARD <numero>)"
    ;;

  work-task)
    # 0085: reserva do MCP prmake_work_task (start|complete|fail|skip). wait/revert so pelo MCP.
    TASK="${1:?numero da sub-tarefa}"; TASK="${TASK#\#}"; [[ "$TASK" =~ ^[0-9]+$ ]] || die "numero da sub-tarefa invalido: $TASK"; ACTION="${2:?acao: start|complete|fail|skip}"; shift 2
    case "$ACTION" in start|complete|fail|skip) ;; *) die "acao '$ACTION' so pelo MCP prmake_work_task (aqui: start|complete|fail|skip)" ;; esac
    RESULT=""; OUTPUT="null"; UNDO="null"
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --output) OUTPUT="${2:?json}"; shift 2 ;;
        --undo) UNDO="${2:?json}"; shift 2 ;;
        -) RESULT="$(cat)"; shift ;;
        *) RESULT="$1"; shift ;;
      esac
    done
    jq -e . <<<"$OUTPUT" >/dev/null 2>&1 || die "--output nao e JSON valido"
    jq -e . <<<"$UNDO" >/dev/null 2>&1 || die "--undo nao e JSON valido"
    jq -n --arg r "$RESULT" --argjson o "$OUTPUT" --argjson u "$UNDO" \
      '(if $r != "" then {result:$r} else {} end) + (if $o != null then {output:$o} else {} end) + (if $u != null then {undo:$u} else {} end)' > "$TMP/body"
    prmake_req POST "WorkItems/tasks/$TASK/$ACTION" "$TMP/body"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE em $ACTION da sub-tarefa #$TASK: $(resp_error)"
    echo "OK sub-tarefa #$TASK -> $ACTION"
    ;;

  close-pr)
    # 0085 (desfazer item): fecha um PR do card pelo PRMake — nunca mescla, nunca reabre. Usa a rota que ja existe
    # (PUT PullRequest/{card}/github/{id}/status CLOSED, a mesma da tela); PR mesclado = exit 5 (desfazer pede revert
    # com o ok da pessoa). PR fora do registro do card: rota direta do GitHub (TODO: confirmar com o B2 a rota final).
    REPO="${1:?repositorio}"; NUM="${2:?numero do PR}"; NUM="${NUM#\#}"
    [[ "$NUM" =~ ^[0-9]+$ ]] || die "numero do PR invalido: $NUM"
    prmake_req GET "PullRequest/$CARD/github?refreshStatus=true&forceRefresh=true"
    [[ "$CODE" == 200 ]] || die "HTTP $CODE ao listar os PRs do card: $(resp_error)"
    jq --arg r "$REPO" --argjson n "$NUM" '[.[] | select(.number == $n and ((.repositoryId // "") | ascii_downcase) == ($r | ascii_downcase))][0] // empty' \
      "$TMP/resp" > "$TMP/pr.json"
    if [[ -s "$TMP/pr.json" ]]; then
      ST="$(jq -r '.status' "$TMP/pr.json" | tr '[:lower:]' '[:upper:]')"; ID="$(jq -r '.id' "$TMP/pr.json")"; URL="$(jq -r '.url' "$TMP/pr.json")"
      case "$ST" in
        MERGED) echo "JA MESCLADO: PR #$NUM ($REPO) $URL — fechar nao desfaz; precisa de revert com o ok da pessoa"; exit 5 ;;
        CLOSED) echo "OK PR #$NUM ($REPO) ja estava fechado  $URL"; exit 0 ;;
      esac
      jq -n '{status:"CLOSED"}' > "$TMP/body"
      prmake_req PUT "PullRequest/$CARD/github/$ID/status" "$TMP/body"
      [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao fechar o PR #$NUM: $(resp_error)"
      echo "OK PR #$NUM ($REPO) fechado pelo PRMake  $URL"
      exit 0
    fi
    # So fecha PR registrado no card (os PRs do item sao abertos pelo open-pr e ficam registrados).
    die "PR #$NUM ($REPO) nao esta registrado no card — o PRMake so fecha PRs do card; avise o usuario (feche pela tela do PR)"
    ;;

  delete-branch)
    # 0085 (desfazer item): apaga a branch REMOTA que o item criou. Protecoes: so branch de trabalho (prefixo/nome),
    # nunca as bases do fluxo; nenhum PR do card com ela mesclado ou aberto (feche antes com close-pr).
    REPO="${1:?repositorio}"; BR="${2:?branch}"
    [[ "$BR" == */* ]] || { echo "RECUSADO: '$BR' nao e branch de trabalho (sem prefixo/) — base do fluxo nunca e apagada"; exit 5; }
    case "$BR" in master|main|development|develop|qa|release-version|hotfix-version|edge|release/*|refs/*) echo "RECUSADO: '$BR' e branch protegida"; exit 5 ;; esac
    prmake_req GET "PullRequest/$CARD/github?refreshStatus=true&forceRefresh=true"
    [[ "$CODE" == 200 ]] || die "HTTP $CODE ao listar os PRs do card (necessario para apagar com seguranca): $(resp_error)"
    BLOCK="$(jq -r --arg r "$REPO" --arg b "$BR" '[.[] | select(((.repositoryId // "") | ascii_downcase) == ($r | ascii_downcase)
        and ((.branchPrefix // "") + (.branchName // "")) == $b and ((.status // "") | ascii_upcase) != "CLOSED")]
      | map("#\(.number) \(.status) -> \(.targetBranch)") | join(", ")' "$TMP/resp")"
    if [[ -n "$BLOCK" ]]; then
      echo "RECUSADO: a branch $BR tem PR nao fechado ($BLOCK) — mesclado nao se desfaz sem a pessoa; aberto: close-pr antes"
      exit 5
    fi
    REPO_DIR=""
    [[ -f "$SKILLS_TOOL" ]] && REPO_DIR="$(bash "$SKILLS_TOOL" repos path "$REPO" 2>/dev/null)"
    [[ -n "$REPO_DIR" && -d "$REPO_DIR" ]] || die "pasta do repositorio $REPO desconhecida — fixe com: bash $SKILLS_TOOL repos set $REPO <pasta>"
    if ! git -C "$REPO_DIR" ls-remote --exit-code --heads origin "$BR" >/dev/null 2>&1; then
      echo "OK branch $BR nao existe no origin de $REPO (nada a apagar)"; exit 0
    fi
    # Worktree do card com essa branch: remove antes (o executor tambem limpa depois).
    WTP="$(git -C "$REPO_DIR" worktree list --porcelain 2>/dev/null | awk -v b="refs/heads/$BR" '/^worktree /{w=substr($0,10)} $0=="branch "b{print w}')"
    [[ -n "$WTP" ]] && git -C "$REPO_DIR" worktree remove --force "$WTP" >/dev/null 2>&1
    git -C "$REPO_DIR" push origin --delete "$BR" || die "git push --delete falhou ($REPO $BR)"
    git -C "$REPO_DIR" branch -D "$BR" >/dev/null 2>&1 || true
    echo "OK branch $BR apagada do origin de $REPO"
    ;;

  flush)
    require_plan; flush_outbox
    [[ -s "$OUTBOX" ]] && { echo "ainda na fila: $(wc -l < "$OUTBOX" | tr -d ' ')"; exit 1; }
    echo "OK fila vazia"
    ;;

  *) die "comando desconhecido: $CMD" ;;
esac
