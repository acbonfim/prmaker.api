#!/usr/bin/env bash
# prmake-case.sh — arquivos da conversa do caso para o Especialista do caso (0080).
#
#   prmake-case.sh file   <card> <n>          baixa o arquivo #n da conversa (imagem, áudio, documento) e imprime o caminho
#   prmake-case.sh upload <card> <arquivo>    sobe um arquivo gerado (imagem do mock, script, CSV) e imprime "arquivo #n"
#                                             (.sql: confere antes nos padroes do PRMake, 0101 — block nao envia)
#   prmake-case.sh context <card>             contexto compacto do caso (o mesmo de prmake_case_context)
#   prmake-case.sh rules   <card> [--refresh] regras do PRMake para o card (o mesmo de prmake_rules), cache 10 min;
#                                             0106: com as licoes aprendidas do especialista (PRMAKE_RULES_SKILL troca)
#   prmake-case.sh items   <card> [--refresh] itens de trabalho do card (resumo + fingerprint), cache 10 min
#   prmake-case.sh catalog <card>             tipos de sub-tarefa, tipos de item e ferramentas (modelos) para o card
#   prmake-case.sh tools <card>               so as ferramentas: applicable/motivo, perguntas (ask) e sub-tarefas
#
# Token: PRMAKE_TOKEN (no executor é o token do caso — só lê e conversa) ou ~/.claude/prmake-token.txt.
# Arquivos baixados ficam em ~/.prmake/cards/<card>/case/; regras/itens/catalogo em ~/.prmake/cards/<card>/dados/
# (regras.md, itens.json, catalogo.json). Cache: PRMAKE_CASE_TTL_MIN (padrao 10); --refresh ignora o cache; se o PRMake
# falhar, usa o cache antigo (com AVISO). Saida: 0 ok, 1 erro (sem dados), 2 uso incorreto.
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

die() { echo "ERRO: $*" >&2; exit 1; }
usage() { echo "uso: $*" >&2; exit 2; }
warn() { echo "AVISO: $*" >&2; }

CMD="${1:-}"; CARD="${2:-}"
[[ -n "$CMD" && -n "$CARD" ]] || usage "prmake-case.sh file|upload|context|rules|items|catalog|tools <card> [...]"
command -v jq >/dev/null || die "jq nao encontrado"
BASE="${PRMAKE_API_BASE:-https://api.softhouse.app.br/api/v1}"
CARD="${CARD#\#}"

token() {
  if [[ -n "${PRMAKE_TOKEN:-}" ]]; then printf '%s' "$PRMAKE_TOKEN"; return; fi
  # 0130: chave curta do executor desta máquina (prmake-agent token, com validade); o arquivo abaixo é o antigo, sem validade.
  local _pa="${PRMAKE_AGENT_HOME:-$HOME/.prmake-agent}/bin/prmake-agent" _pt; [[ -x "$_pa" ]] || _pa="$_pa.exe"
  if [[ -x "$_pa" ]]; then _pt="$("$_pa" token 2>/dev/null)" || _pt=""; _pt="${_pt//[$'\r\n']/}"; [[ -n "$_pt" ]] && { printf '%s' "$_pt"; return; }; fi
  [[ -f "$HOME/.claude/prmake-token.txt" ]] && { tr -d '\r\n' < "$HOME/.claude/prmake-token.txt"; return; }
  die "token nao encontrado (PRMAKE_TOKEN ou ~/.claude/prmake-token.txt)"
}
TOKEN="$(token)"
DIR="${CARDS_DIR:-$HOME/.prmake/cards}/$CARD/case"
DADOS="${CARDS_DIR:-$HOME/.prmake/cards}/$CARD/dados"
mkdir -p "$DIR" "$DADOS"
TMP="$(mktemp -d "${TMPDIR:-/tmp}/prmake-case.XXXXXX")"
trap 'rm -rf "$TMP"' EXIT
TTL="${PRMAKE_CASE_TTL_MIN:-10}"; [[ "$TTL" =~ ^[0-9]+$ ]] || TTL=10
REFRESH=0; [[ "${3:-}" == "--refresh" ]] && REFRESH=1

# GET no PRMake: grava o corpo em $TMP/resp e devolve o HTTP (000 = sem rede/timeout).
get() { curl -s --max-time 60 -o "$TMP/resp" -w '%{http_code}' -H "x-api-key: $TOKEN" "$BASE/$1" 2>/dev/null || true; }
# Cache valido = existe, nao vazio e mais novo que TTL minutos (find -mmin: igual no macOS, Linux e Git Bash).
fresh() { [[ -s "$1" ]] && [[ -n "$(find "$1" -mmin "-$TTL" 2>/dev/null)" ]]; }
# Busca <path> e grava em <arquivo>; se falhar e houver cache antigo, usa o cache com AVISO.
fetch_or_cache() { # <path> <arquivo> <nome> <filtro-jq-que-valida>
  local path="$1" file="$2" name="$3" check="$4" code
  code="$(get "$path")"
  if [[ "$code" =~ ^2 ]] && jq -e "$check" "$TMP/resp" >/dev/null 2>&1; then
    cp "$TMP/resp" "$file"; return 0
  fi
  if [[ -s "$file" ]]; then
    warn "$name: PRMake indisponivel (HTTP ${code:-000}) — usando o cache de $(date -r "$file" '+%d/%m %H:%M' 2>/dev/null || echo 'antes') ($file)"
    return 0
  fi
  die "$name: HTTP ${code:-000} $(head -c 300 "$TMP/resp" 2>/dev/null) — use a ferramenta MCP equivalente"
}

# Resumo legivel da lista de itens (WorkItemResponse[]).
items_summary() { # <itens.json>
  jq -r --arg card "$CARD" '
    def params: ((.params // {}) | to_entries | map("\(.key)=\(.value)") | join(", ")) as $p | if $p == "" then "" else "  {\($p)}" end;
    if (type != "array") or length == 0 then "Nenhum item de trabalho no card \($card)."
    else
      "Itens de trabalho do card \($card) (\(length)):",
      (sort_by(.number)[] |
        "#\(.number) [\(.type // "bug")] \(.status) \(.progress.done // 0)/\(.progress.total // (.tasks | length)) — \(.title)" +
        "  (origem: \(.origin // "?")" + (if .planId then ", plano \(.planPhase // "")" else "" end) +
        (if .editable then ", editavel" else "" end) + (if .cancelReason then ", cancelado: \(.cancelReason)" else "" end) +
        ", fp: \((.fingerprint // "")[0:12]))",
        ((.tasks // []) | sort_by(.order)[] |
          "   \(.order). #\(.number) \(.kind) \(.status) — \(.title)\(params)"))
    end' "$1"
}

case "$CMD" in
  file)
    N="${3:-}"; N="${N#\#}"
    [[ "$N" =~ ^[0-9]+$ ]] || die "uso: prmake-case.sh file <card> <n>"
    code="$(curl -s --max-time 120 -o "$TMP/body" -D "$TMP/headers" -w '%{http_code}' -H "x-api-key: $TOKEN" \
      "$BASE/CaseChat/$CARD/files/number/$N/content")"
    [[ "$code" == 200 ]] || die "arquivo #$N: HTTP $code $(head -c 300 "$TMP/body" 2>/dev/null)"
    name="$(grep -i '^x-case-file-name:' "$TMP/headers" | head -1 | cut -d: -f2- | tr -d '\r' | sed 's/^ *//')"
    name="$(printf '%b' "${name//%/\\x}")"
    [[ -n "$name" ]] || name="arquivo-$N"
    name="${name//\//_}"
    out="$DIR/$(printf '%03d' "$N")-$name"
    mv "$TMP/body" "$out"
    echo "$out"
    ;;
  upload)
    F="${3:-}"
    [[ -f "$F" ]] || die "uso: prmake-case.sh upload <card> <arquivo>"
    # 0101: script SQL passa pelos padroes do PRMake antes de subir (block = nao envia; PRMake fora = segue com aviso).
    if [[ "$(printf '%s' "$F" | tr 'A-Z' 'a-z')" == *.sql ]]; then
      SRC="$TMP/std-text"
      if [[ "$(head -c 2 "$F" | od -An -tx1 | tr -d ' \n')" =~ ^(fffe|feff)$ ]] && command -v iconv >/dev/null 2>&1; then
        iconv -f UTF-16 -t UTF-8 "$F" 2>/dev/null | head -c 204800 > "$SRC"
      else head -c 204800 "$F" > "$SRC"; fi
      jq -n --rawfile t "$SRC" --arg p "$(basename "$F")" --arg card "$CARD" \
        '{text:$t, target:"sql", path:$p, source:"specialist"} + (if ($card | test("^[0-9]+$")) then {card:($card | tonumber)} else {} end)' > "$TMP/std.json"
      code="$(curl -s --max-time 20 -o "$TMP/std-resp" -w '%{http_code}' -X POST "$BASE/Governance/standards/check" \
        -H "x-api-key: $TOKEN" -H 'content-type: application/json' --data-binary "@$TMP/std.json" 2>/dev/null)"
      if [[ "$code" =~ ^2 ]] && jq -e 'type == "object"' "$TMP/std-resp" >/dev/null 2>&1; then
        jq -r '"padroes (0101): decisao \(.decision // "allow") (modo \(.mode // "?")) — \((.findings // []) | length) achado(s)",
          ((.findings // [])[:20][] | "  - \(.code // .key) [\(.effect // "monitor")] linha \(.line // "-"): \(.title // "")"
            + (if (.hint // "") != "" then " — dica: \(.hint)" else "" end))' "$TMP/std-resp"
        [[ "$(jq -r '.decision // "allow"' "$TMP/std-resp")" == block ]] && die "padrao com efeito block em $(basename "$F") — corrija os achados e envie de novo"
      else
        warn "padroes (0101): nao conferi $(basename "$F") (HTTP ${code:-000}) — segue sem a conferencia"
      fi
    fi
    code="$(curl -s --max-time 120 -o "$TMP/resp" -w '%{http_code}' -H "x-api-key: $TOKEN" -F "file=@$F" "$BASE/CaseChat/$CARD/files")"
    [[ "$code" == 200 ]] || die "upload: HTTP $code $(head -c 300 "$TMP/resp" 2>/dev/null)"
    jq -r '"arquivo #\(.number) \(.name)"' "$TMP/resp"
    ;;
  context)
    code="$(curl -s --max-time 60 -o "$TMP/resp" -w '%{http_code}' -H "x-api-key: $TOKEN" "$BASE/CaseChat/$CARD/context")"
    [[ "$code" == 200 ]] || die "contexto: HTTP $code $(head -c 300 "$TMP/resp" 2>/dev/null)"
    cat "$TMP/resp"
    ;;
  rules)
    F="$DADOS/regras.md"
    # 0106: licoes aprendidas da skill que le (epico E<n> = especialista-de-gestao; senao especialista-do-caso) vem no fim;
    # o cache so vale para a mesma skill (marca em regras.skill, a mesma do prmake-plan.sh rules).
    RSKILL="${PRMAKE_RULES_SKILL:-}"
    if [[ -z "$RSKILL" ]]; then case "$CARD" in E*|e*) RSKILL=especialista-de-gestao ;; *) RSKILL=especialista-do-caso ;; esac; fi
    if (( REFRESH )) || ! fresh "$F" || [[ "$(cat "$DADOS/regras.skill" 2>/dev/null)" != "$RSKILL" ]]; then
      code="$(get "Skills/rules?card=$CARD&skill=$RSKILL")"
      if [[ "$code" =~ ^2 ]] && [[ -s "$TMP/resp" ]]; then
        # Aceita markdown puro, string JSON ou objeto {markdown|content|text|rules}.
        if jq -e 'type == "string"' "$TMP/resp" >/dev/null 2>&1; then jq -r '.' "$TMP/resp" > "$TMP/md"
        elif jq -e 'type == "object"' "$TMP/resp" >/dev/null 2>&1; then
          jq -r '.markdown // .content // .text // .rules // empty | if type == "string" then . else tojson end' "$TMP/resp" > "$TMP/md"
        else cp "$TMP/resp" "$TMP/md"; fi
        [[ -s "$TMP/md" ]] || die "regras: resposta vazia do PRMake — use prmake_rules"
        { echo "<!-- regras do PRMake para o card $CARD (skill $RSKILL), obtidas em $(date '+%Y-%m-%d %H:%M') -->"; cat "$TMP/md"; } > "$F"
        printf '%s\n' "$RSKILL" > "$DADOS/regras.skill"
      elif [[ -s "$F" ]]; then
        warn "regras: PRMake indisponivel (HTTP ${code:-000}) — usando o cache antigo ($F)"
      else
        die "regras: HTTP ${code:-000} $(head -c 300 "$TMP/resp" 2>/dev/null) — use prmake_rules"
      fi
    fi
    cat "$F"
    ;;
  items)
    F="$DADOS/itens.json"
    if (( REFRESH )) || ! fresh "$F"; then
      fetch_or_cache "WorkItems/card/$CARD" "$F" "itens" 'type == "array"'
    fi
    items_summary "$F"
    echo "(lista completa: $F)"
    ;;
  catalog|tools)
    # 0085 r4: modelos = ferramentas (applicable/reason pelo "when" do card; perguntas "ask" com options/default).
    # tools = so as ferramentas; catalog = tipos de sub-tarefa + tipos de item + ferramentas.
    F="$DADOS/catalogo.json"
    fetch_or_cache "WorkItems/catalog?card=$CARD" "$F" "catalogo" 'type == "object"'
    jq -r --arg cmd "$CMD" '
      def params: ((.params // {}) | to_entries | map("\(.key)=\(.value)") | join(", ")) as $p | if $p == "" then "" else "  {\($p)}" end;
      def opts: if (.options | type) == "array" and (.options | length) > 0 then " opcoes: \(.options | join(" | "))" else "" end;
      def ask: "     ? \(.key) (\(.label // .key); \(.input // "text"))" + (if .required then " obrigatoria" else "" end)
        + (if (.default // "") != "" then " padrao: \(.default)" else "" end) + opts;
      (if $cmd == "catalog" then
        "Tipos de sub-tarefa:",
        ((.taskKinds // [])[] | "  \(.kind) — \(.label // .kind)" +
          (if ((.params // []) | length) > 0 then "  (parametros: \(.params | map(if type == "string" then . else (.key // .name // tostring) end) | join(", ")))" else "" end)),
        "",
        "Tipos de item (type): \((.itemTypes // []) | map(.key) | join(", "))",
        ""
      else empty end),
      "Card \(.card // "?") · repositorio do PR: \(.repository // "?") (\(.repoKind // "?")) · fluxo: \(.flow // "?")",
      "Ferramentas (prmake_tool_run card key answers; o PRMake calcula branch/destino — nao invente nomes):",
      ((.templates // [])[] |
        "  \(if .applicable == false then "[nao se aplica] " else "" end)\(.key) — \(.title)" + (if .type then " [\(.type)]" else "" end)
          + (if .description then ": \(.description)" else "" end),
        (if .applicable == false and .reason then "     motivo: \(.reason)" else empty end),
        ((.ask // [])[] | ask),
        ((.tasks // []) | to_entries[] | "     \(.key + 1). \(.value.kind) — \(.value.title)\(.value | params)"))' "$F"
    echo "(catalogo completo: $F)"
    ;;
  *) usage "comando desconhecido: $CMD (file|upload|context|rules|items|catalog|tools)" ;;
esac
