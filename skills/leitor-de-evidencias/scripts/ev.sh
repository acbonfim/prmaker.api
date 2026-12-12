#!/usr/bin/env bash
# 0128: harness do LEITOR DE EVIDENCIAS — abre video, audio, imagem gigante, PDF, compactado, log/HAR enorme e Office de
# qualquer tamanho e deixa tudo pronto para o Claude ler (quadros com o tempo no nome, folhas de contato, recortes em
# alta, audio separado/transcrito, resumos). O original passa direto do DevOps (via PRMake, em streaming) para uma pasta
# temporaria do card e e apagado no fim: o PRMake nunca guarda o arquivo grande — guarda so a LEITURA (texto).
#
#   ev.sh doctor                               ferramentas desta maquina (ffmpeg, whisper, pdftoppm...) e como instalar
#   ev.sh lista <card>                         evidencias do card (#n, tamanho, so no DevOps?, leitura?)
#   ev.sh baixar <card> <n>                    baixa o original da evidencia #n → imprime o caminho (sem limite de tamanho)
#   ev.sh devops <card> <#n|nome>              baixa um anexo direto do card no DevOps (card sem plano: Mesa, Mako)
#   ev.sh sonda <arquivo>                      tipo real, tamanho, metadados (ffprobe), paginas — e o comando certo p/ ele
#   ev.sh video <arquivo> [--max N] [--cena L] quadros (cenas + intervalo, tempo no nome), folhas 3x3, audio, indice
#   ev.sh quadro <arquivo> <seg> [--recorte LxA+X+Y] [--inteiro]   um quadro em alta (zoom p/ ler texto pequeno)
#   ev.sh trecho <arquivo> <ini> <fim> [--passo S]                  quadros densos de um trecho (o que aconteceu ali)
#   ev.sh audio <arquivo>                      trechos com som + transcricao (se houver whisper)
#   ev.sh imagem <arquivo>                     visao geral + mosaico de recortes em alta (imagem grande)
#   ev.sh pdf <arquivo>                        metadados + paginas como imagem (pdftoppm, se houver)
#   ev.sh compactado <arquivo>                 extrai com protecao e lista; cada arquivo de dentro vira evidencia a ler
#   ev.sh texto <arquivo>                      log/csv/json/xml/txt enorme → cabeca, cauda, erros agrupados com contexto
#   ev.sh har <arquivo>                        requisicoes, falhas (com resposta), lentas, dominios
#   ev.sh office <arquivo>                     Word/Excel/PowerPoint/e-mail → texto (evidence-text.py)
#   ev.sh enviar <card> <n> <leitura.md>       grava a leitura no PRMake (substitui a anterior)
#   ev.sh limpar <card> [<n>]                  apaga a pasta de trabalho (originais, quadros)
#
# Pasta de trabalho: ~/.prmake/cards/<card>/evidencias/ev<n>/ (CARDS_DIR muda a raiz) — dentro da pasta do card, que o
# executor ja libera. Token: PRMAKE_TOKEN ou ~/.claude/prmake-token.txt; API: PRMAKE_API_BASE.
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

# ffmpeg/ffprobe que o executor baixou ficam em ~/.local/bin.
export PATH="$HOME/.local/bin:$PATH"

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TOOLS="$HERE/ev_tools.py"
BASE="${PRMAKE_API_BASE:-https://api.softhouse.app.br/api/v1}"
CARDS_ROOT="${CARDS_DIR:-$HOME/.prmake/cards}"
OFFICE="$HOME/.claude/skills/analisar-bug/scripts/evidence-text.py"

die() { echo "ERRO: $*" >&2; exit 1; }
have() { command -v "$1" >/dev/null 2>&1; }
hms() { awk -v t="$1" 'BEGIN { m = int(t / 60); s = t - m * 60; printf "%02dm%04.1fs", m, s }'; }

token() {
  if [[ -n "${PRMAKE_TOKEN:-}" ]]; then printf '%s' "$PRMAKE_TOKEN"; return; fi
  # 0130: chave curta do executor desta máquina (prmake-agent token, com validade); o arquivo abaixo é o antigo, sem validade.
  local _pa="${PRMAKE_AGENT_HOME:-$HOME/.prmake-agent}/bin/prmake-agent" _pt; [[ -x "$_pa" ]] || _pa="$_pa.exe"
  if [[ -x "$_pa" ]]; then _pt="$("$_pa" token 2>/dev/null)" || _pt=""; _pt="${_pt//[$'\r\n']/}"; [[ -n "$_pt" ]] && { printf '%s' "$_pt"; return; }; fi
  local f
  for f in "$HOME/.claude/prmake-token.txt" "${CLAUDE_PROJECT_DIR:-}/.claude/prmake-token.txt"; do
    [[ -f "$f" ]] && { tr -d '\r\n' < "$f"; return; }
  done
  die "token do PRMake nao encontrado (PRMAKE_TOKEN ou ~/.claude/prmake-token.txt)"
}

workdir() { # <card> <n>
  local d="$CARDS_ROOT/$1/evidencias/ev$2"
  mkdir -p "$d"; printf '%s' "$d"
}

# Baixa em streaming <url> para <pasta> (nome do Content-Disposition, senao <nome>) e imprime o caminho.
fetch() { # <url> <pasta> <nome> <rotulo>
  local DIR="$2" HDR="$2/.headers" CODE MSG NAME SIZE EXPECT
  mkdir -p "$DIR"
  CODE="$(curl -sS -L --max-time "${EV_DOWNLOAD_TIMEOUT:-1800}" -D "$HDR" -o "$DIR/.download" -w '%{http_code}' \
    "$1" -H "x-api-key: $(token)")" || die "download falhou (rede) — tente de novo"
  if [[ ! "$CODE" =~ ^2 ]]; then
    MSG="$(jq -r '.error // .message // empty' "$DIR/.download" 2>/dev/null)"; rm -f "$DIR/.download"
    die "HTTP $CODE ao baixar $4${MSG:+: $MSG}"
  fi
  NAME="$(sed -n 's/^[Cc]ontent-[Dd]isposition:.*filename\*=UTF-8'"''"'\([^;[:space:]]*\).*/\1/p' "$HDR" | tail -1)"
  [[ -n "$NAME" ]] && NAME="$(python3 -c 'import sys, urllib.parse; print(urllib.parse.unquote(sys.argv[1]))' "$NAME")"
  [[ -n "$NAME" ]] || NAME="$(sed -n 's/^[Cc]ontent-[Dd]isposition:.*filename="\{0,1\}\([^";]*\)"\{0,1\}.*/\1/p' "$HDR" | tail -1 | tr -d '\r')"
  [[ -n "$NAME" ]] || NAME="$3"
  NAME="$(printf '%s' "$NAME" | tr '/\\:*?"<>|' '_________')"
  mv -f "$DIR/.download" "$DIR/$NAME"
  SIZE="$(wc -c < "$DIR/$NAME" | tr -d ' ')"
  EXPECT="$(sed -n 's/^[Xx]-[Ss]ource-[Ss]ize: *\([0-9]*\).*/\1/p' "$HDR" | tail -1)"
  [[ -n "$EXPECT" && "$EXPECT" != "$SIZE" ]] && echo "ATENCAO: baixou $SIZE bytes, o DevOps informou $EXPECT — pode estar incompleto (baixe de novo)"
  echo "$DIR/$NAME"
  echo "tamanho: $SIZE bytes · tipo: $(kind_of "$DIR/$NAME")" >&2
}

# Pasta de saida ao lado do arquivo (cada comando grava numa subpasta propria).
outdir() { # <arquivo> <nome>
  local d; d="$(cd "$(dirname "$1")" && pwd)/$2"
  rm -rf "$d"; mkdir -p "$d"; printf '%s' "$d"
}

ffmpeg_hint() {
  case "$(uname -s 2>/dev/null)" in
    Darwin) echo "brew install ffmpeg" ;;
    MINGW*|MSYS*|CYGWIN*) echo "winget install --id Gyan.FFmpeg -e (depois abra um terminal novo)" ;;
    *) echo "sudo apt-get install -y ffmpeg  (ou dnf/yum/pacman install ffmpeg)" ;;
  esac
}

# Sem ffmpeg: o executor instala na hora (sem senha, sem a pessoa) — prmake-agent setup ffmpeg.
install_ffmpeg() {
  have ffmpeg && have ffprobe && return 0
  local pa="${PRMAKE_AGENT_HOME:-$HOME/.prmake-agent}/bin/prmake-agent"; [[ -x "$pa" ]] || pa="$pa.exe"
  [[ -x "$pa" ]] || return 1
  echo "instalando o leitor de videos nesta maquina (1 a 3 min, uma vez so)…" >&2
  "$pa" setup ffmpeg >&2 || true
  hash -r 2>/dev/null
  have ffmpeg && have ffprobe
}

need_ffmpeg() {
  install_ffmpeg && return 0
  echo "SEM FFMPEG nesta maquina e a instalacao automatica nao deu certo agora (o executor tenta de novo sozinho)."
  echo "Na leitura, diga isso e descreva o que der (metadados, nome, tamanho, contexto do card)."
  echo "Para a pessoa, sem comando: \"falta o leitor de videos nesta maquina; o PRMake instala sozinho — peca de novo em alguns minutos\"."
  exit 4
}

whisper_cmd() { # imprime o comando de transcricao disponivel (vazio = nenhum)
  local model="${WHISPER_MODEL:-}"
  if have whisper-cli; then
    [[ -z "$model" ]] && for m in "$HOME/.prmake/whisper/ggml-small.bin" "$HOME/.prmake/whisper/ggml-base.bin" \
      /opt/homebrew/share/whisper-cpp/ggml-base.bin /usr/local/share/whisper-cpp/ggml-base.bin; do [[ -f "$m" ]] && { model="$m"; break; }; done
    [[ -n "$model" ]] && { echo "whisper-cli -m $model"; return; }
  fi
  have mlx_whisper && { echo "mlx_whisper"; return; }
  have whisper && { echo "whisper"; return; }
  echo ""
}

transcribe() { # <wav> <pasta>
  local w; w="$(whisper_cmd)"
  [[ -n "$w" ]] || { echo "transcricao: nenhum whisper nesta maquina (opcional: brew install whisper-cpp + modelo em ~/.prmake/whisper/ggml-base.bin; ou pip install openai-whisper)"; return 1; }
  case "$w" in
    whisper-cli*) $w -l auto -otxt -osrt -of "$2/transcricao" -f "$1" >/dev/null 2>&1 ;;
    mlx_whisper) mlx_whisper "$1" --output-dir "$2" --output-format srt >/dev/null 2>&1 && mv "$2"/*.srt "$2/transcricao.srt" 2>/dev/null ;;
    whisper) whisper "$1" --model "${WHISPER_SIZE:-base}" --output_dir "$2" --output_format srt >/dev/null 2>&1 && mv "$2"/*.srt "$2/transcricao.srt" 2>/dev/null ;;
  esac
  if [[ -s "$2/transcricao.srt" ]]; then echo "transcricao: $2/transcricao.srt ($w)"; else echo "transcricao: falhou ($w)"; return 1; fi
}

kind_of() { # <arquivo> → video|audio|imagem|pdf|compactado|har|office|texto|binario
  local f="$1" ext mime=""
  ext="$(printf '%s' "${f##*.}" | tr '[:upper:]' '[:lower:]')"
  have file && mime="$(file -b --mime-type "$f" 2>/dev/null)"
  case "$ext" in
    mp4|mov|m4v|webm|mkv|avi|wmv|flv|3gp|mpeg|mpg|ts) echo video; return ;;
    mp3|wav|m4a|aac|ogg|oga|opus|flac|wma|amr) echo audio; return ;;
    png|jpg|jpeg|gif|webp|bmp|tif|tiff|heic|heif) echo imagem; return ;;
    pdf) echo pdf; return ;;
    zip|7z|rar|tar|gz|tgz|bz2|xz) echo compactado; return ;;
    har) echo har; return ;;
    docx|xlsx|pptx|eml|msg) echo office; return ;;
    txt|log|csv|tsv|json|xml|html|htm|md|sql|yaml|yml|ini|config|out|err|trace) echo texto; return ;;
  esac
  case "$mime" in
    video/*) echo video ;; audio/*) echo audio ;; image/*) echo imagem ;; application/pdf) echo pdf ;;
    application/zip|application/x-7z*|application/x-rar*|application/x-tar|application/gzip) echo compactado ;;
    text/*|application/json|application/xml) echo texto ;;
    *) echo binario ;;
  esac
}

CMD="${1:-}"; shift || true

case "$CMD" in
  doctor)
    for c in ffmpeg ffprobe whisper-cli mlx_whisper whisper pdftoppm pdftotext tesseract 7z bsdtar unzip file jq python3 curl; do
      printf '  %-12s %s\n' "$c" "$(command -v "$c" 2>/dev/null || echo '—')"
    done
    have ffmpeg || echo "ffmpeg faltando (video/audio/recortes): $(ffmpeg_hint)"
    [[ -n "$(whisper_cmd)" ]] || echo "sem whisper (opcional, transcreve o audio): brew install whisper-cpp e baixe um modelo ggml para ~/.prmake/whisper/"
    have pdftoppm || echo "sem pdftoppm (opcional, PDF digitalizado em imagens): brew install poppler"
    ;;

  lista)
    CARD="${1:?card}"
    curl -sS --max-time 60 "$BASE/ExecutionPlan/card/$CARD/evidence" -H "x-api-key: $(token)" \
      | jq -r '.items[] | "#\(.number // "-") \(.name) · \((.size // 0) / 1048576 * 10 | floor / 10) MB\(if .remote then " · so no DevOps" else "" end) · \(if .readingNumber then "leitura #\(.readingNumber)" elif .needsReading then "PRECISA DE LEITURA" elif .readAt then "aberta" else "nao aberta" end)"'
    ;;

  baixar)
    CARD="${1:?card}"; N="${2:?numero da evidencia (#n)}"; N="${N#\#}"
    # Streaming direto para o disco (sem limite); o PRMake busca no DevOps com a integracao de quem pediu.
    fetch "$BASE/ExecutionPlan/card/$CARD/evidence/$N/source" "$(workdir "$CARD" "$N")/original" "evidencia-$N" "a evidencia #$N"
    ;;

  devops)
    # Anexo direto do card no DevOps, sem plano (Mesa de gestao, Mako, especialista): #n = numero de
    # prmake_devops_card_attachments (mesma ordem), ou o nome do arquivo.
    CARD="${1:?card}"; REF="${2:?anexo (#n ou nome)}"
    LIST="$(curl -sS --max-time 60 "$BASE/DevOps/workitems/$CARD/attachments" -H "x-api-key: $(token)")" || die "lista de anexos falhou (rede)"
    printf '%s' "$LIST" | jq -e 'type == "array"' >/dev/null 2>&1 \
      || die "lista de anexos do card $CARD: $(printf '%s' "$LIST" | jq -r '.error // .message // empty' 2>/dev/null || printf '%s' "$LIST" | head -c 200)"
    N="${REF#\#}"
    if [[ "$N" =~ ^[0-9]+$ ]]; then
      ROW="$(printf '%s' "$LIST" | jq -c --argjson i "$N" '.[$i - 1] // empty')"
    else
      ROW="$(printf '%s' "$LIST" | jq -c --arg r "$REF" '(map(select(.name | ascii_downcase == ($r | ascii_downcase))) + map(select(.name | ascii_downcase | contains($r | ascii_downcase))))[0] // empty')"
      N="$(printf '%s' "$LIST" | jq -r --arg id "$(printf '%s' "$ROW" | jq -r '.id // empty')" 'map(.id) | index($id) // 0 | . + 1')"
    fi
    [[ -n "$ROW" ]] || die "anexo '$REF' nao encontrado no card $CARD — anexos: $(printf '%s' "$LIST" | jq -r 'to_entries | map("#\(.key + 1) \(.value.name)") | join(", ")')"
    ID="$(printf '%s' "$ROW" | jq -r '.id')"
    fetch "$BASE/DevOps/workitems/$CARD/attachments/$ID/source" "$(workdir "$CARD" "-devops$N")/original" "$(printf '%s' "$ROW" | jq -r '.name')" "o anexo #$N"
    ;;

  sonda)
    F="${1:?arquivo}"; [[ -f "$F" ]] || die "arquivo nao existe: $F"
    K="$(kind_of "$F")"
    echo "arquivo: $F"
    echo "tamanho: $(wc -c < "$F" | tr -d ' ') bytes"
    have file && echo "tipo real: $(file -b "$F" 2>/dev/null | head -c 300)"
    echo "categoria: $K"
    case "$K" in
      video|audio|imagem)
        if have ffprobe; then
          ffprobe -v error -show_entries 'format=duration,size,bit_rate,format_name:format_tags=creation_time,com.apple.quicktime.make,com.apple.quicktime.model,com.apple.quicktime.software,encoder,title,comment,location:stream=index,codec_type,codec_name,width,height,r_frame_rate,sample_rate,channels:stream_tags=rotate,creation_time,language' \
            -of default=noprint_wrappers=1 "$F" 2>/dev/null | sed 's/^/  /'
        elif install_ffmpeg; then exec bash "$0" sonda "$F"
        else echo "  (sem ffprobe — o executor instala sozinho; tente de novo em alguns minutos)"; fi ;;
      pdf) python3 "$TOOLS" pdf "$F" | sed 's/^/  /' ;;
    esac
    case "$K" in
      video) echo "proximo: ev.sh video \"$F\"" ;;
      audio) echo "proximo: ev.sh audio \"$F\"" ;;
      imagem) echo "proximo: Read no arquivo (pequena) ou ev.sh imagem \"$F\" (grande/tela cheia de texto)" ;;
      pdf) echo "proximo: Read com pages (ate 20 paginas por vez) ou ev.sh pdf \"$F\" (digitalizado)" ;;
      compactado) echo "proximo: ev.sh compactado \"$F\"" ;;
      har) echo "proximo: ev.sh har \"$F\"" ;;
      office) echo "proximo: ev.sh office \"$F\"" ;;
      texto) echo "proximo: ev.sh texto \"$F\" (e Read/Grep nos trechos que importam)" ;;
      *) echo "proximo: strings/head -c para achar texto legivel; diga o que e (assinatura, programa que gera)" ;;
    esac
    ;;

  video)
    F="${1:?arquivo}"; shift; MAX=60; SCENE=0.012
    while [[ $# -gt 0 ]]; do case "$1" in --max) MAX="$2"; shift 2 ;; --cena) SCENE="$2"; shift 2 ;; *) shift ;; esac; done
    need_ffmpeg
    O="$(outdir "$F" video)"; Q="$O/quadros"; mkdir -p "$Q"
    ffprobe -v error -print_format json -show_format -show_streams "$F" > "$O/ffprobe.json" 2>/dev/null || die "ffprobe nao leu o video"
    DUR="$(jq -r '.format.duration // ([.streams[] | select(.codec_type == "video") | .duration][0]) // 0' "$O/ffprobe.json")"
    W="$(jq -r '[.streams[] | select(.codec_type == "video")][0].width // 0' "$O/ffprobe.json")"
    H="$(jq -r '[.streams[] | select(.codec_type == "video")][0].height // 0' "$O/ffprobe.json")"
    HAS_AUDIO="$(jq -r '[.streams[] | select(.codec_type == "audio")] | length' "$O/ffprobe.json")"
    echo "video: ${DUR}s, ${W}x${H}, audio: $([[ "$HAS_AUDIO" -gt 0 ]] && echo sim || echo nao)" >&2
    # 1) mudancas de tela (em baixa resolucao, rapido): gravacao de tela muda pouco — limiar baixo.
    ffmpeg -hide_banner -nostats -loglevel error -i "$F" -an -sn \
      -vf "scale=480:-2,select='gt(scene,$SCENE)',metadata=print:file=$O/cenas.txt" -f null - 2>/dev/null || true
    # 2) tempos: inicio, fim, cenas mais fortes e um a cada passo (trechos parados)
    python3 "$TOOLS" tempos "$O/ffprobe.json" "$O/cenas.txt" --max "$MAX" > "$O/tempos.tsv" 2> "$O/tempos.log"
    # 3) cada quadro em alta (ate 1920 px de largura), o tempo no nome
    i=0
    printf 'quadro\ttempo\tmotivo\tarquivo\n' > "$O/indice.tsv"
    while IFS=$'\t' read -r T WHY _; do
      [[ "$T" == tempo ]] && continue
      i=$((i + 1))
      NAME="$(printf 'q%03d_%s_%s.png' "$i" "$(hms "$T")" "$WHY")"
      ffmpeg -hide_banner -loglevel error -ss "$T" -i "$F" -frames:v 1 -vf "scale='min(1920,iw)':-2" "$Q/$NAME" -y 2>/dev/null \
        || ffmpeg -hide_banner -loglevel error -i "$F" -ss "$T" -frames:v 1 -vf "scale='min(1920,iw)':-2" "$Q/$NAME" -y 2>/dev/null
      [[ -s "$Q/$NAME" ]] && printf '%d\t%s\t%s\t%s\n' "$i" "$(hms "$T")" "$WHY" "quadros/$NAME" >> "$O/indice.tsv"
    done < "$O/tempos.tsv"
    # 4) folhas de contato 3x3 (visao geral barata; ordem: esquerda→direita, cima→baixo)
    mkdir -p "$O/seq"; j=0
    for q in "$Q"/q*.png; do [[ -f "$q" ]] || continue; j=$((j + 1)); cp "$q" "$O/seq/$(printf '%04d' "$j").png"; done
    ffmpeg -hide_banner -loglevel error -start_number 1 -i "$O/seq/%04d.png" \
      -vf "scale=640:-2:force_original_aspect_ratio=decrease,pad=640:ih:(ow-iw)/2:0:white,tile=3x3:padding=8:margin=8:color=white" \
      "$O/folha_%02d.png" -y 2>/dev/null || true
    rm -rf "$O/seq"
    # 5) audio
    if [[ "$HAS_AUDIO" -gt 0 ]]; then
      ffmpeg -hide_banner -loglevel error -i "$F" -vn -ac 1 -ar 16000 "$O/audio.wav" -y 2>/dev/null
      ffmpeg -hide_banner -nostats -i "$O/audio.wav" -af "silencedetect=noise=-35dB:d=0.6" -f null - 2> "$O/silencio.txt"
      python3 "$TOOLS" fala "$O/silencio.txt" "$DUR" > "$O/som.tsv" 2>> "$O/tempos.log"
      transcribe "$O/audio.wav" "$O" > "$O/transcricao.log" 2>&1 || true
    fi
    {
      echo "# Video: $(basename "$F")"
      echo "duracao: ${DUR}s · resolucao: ${W}x${H} · audio: $([[ "$HAS_AUDIO" -gt 0 ]] && echo sim || echo nao)"
      grep '^#' "$O/tempos.log" | sed 's/^# //'
      echo "metadados: $(jq -c '{formato: .format.format_name, criado: .format.tags.creation_time, aparelho: (.format.tags["com.apple.quicktime.model"] // null), programa: (.format.tags.encoder // .format.tags["com.apple.quicktime.software"] // null)}' "$O/ffprobe.json")"
      echo; echo "folhas de contato (9 quadros cada, na ordem do indice; leia primeiro):"
      ls "$O"/folha_*.png 2>/dev/null | sed 's/^/  /'
      echo; echo "quadros em alta (tempo no nome; leia os que importam com Read; zoom: ev.sh quadro \"$F\" <seg> --recorte LxA+X+Y):"
      column -t -s $'\t' "$O/indice.tsv" 2>/dev/null || cat "$O/indice.tsv"
      if [[ -s "$O/som.tsv" ]]; then echo; echo "trechos com som:"; cat "$O/som.tsv"; cat "$O/transcricao.log" 2>/dev/null; fi
    } > "$O/indice.md"
    cat "$O/indice.md"
    echo; echo "pasta: $O"
    ;;

  quadro)
    F="${1:?arquivo}"; T="${2:?segundos}"; shift 2; CROP=""; FULL=0
    while [[ $# -gt 0 ]]; do case "$1" in --recorte) CROP="$2"; shift 2 ;; --inteiro) FULL=1; shift ;; *) shift ;; esac; done
    need_ffmpeg
    O="$(cd "$(dirname "$F")" && pwd)/zoom"; mkdir -p "$O"
    VF="null"
    if [[ -n "$CROP" ]]; then
      [[ "$CROP" =~ ^([0-9]+)x([0-9]+)\+([0-9]+)\+([0-9]+)$ ]] || die "recorte = LARGURAxALTURA+X+Y (pixels do quadro original)"
      VF="crop=${BASH_REMATCH[1]}:${BASH_REMATCH[2]}:${BASH_REMATCH[3]}:${BASH_REMATCH[4]},scale='if(lt(iw,1200),iw*2,iw)':-2:flags=lanczos"
    elif [[ $FULL -eq 0 ]]; then VF="scale='min(2560,iw)':-2"; fi
    OUT="$O/z_$(hms "$T")${CROP:+_$CROP}.png"
    ffmpeg -hide_banner -loglevel error -ss "$T" -i "$F" -frames:v 1 -vf "$VF" "$OUT" -y 2>/dev/null || die "nao extraiu o quadro em ${T}s"
    echo "$OUT"
    ;;

  trecho)
    F="${1:?arquivo}"; A="${2:?inicio (s)}"; B="${3:?fim (s)}"; shift 3; STEP=0.5
    while [[ $# -gt 0 ]]; do case "$1" in --passo) STEP="$2"; shift 2 ;; *) shift ;; esac; done
    need_ffmpeg
    O="$(cd "$(dirname "$F")" && pwd)/trecho_$(hms "$A")-$(hms "$B")"; rm -rf "$O"; mkdir -p "$O"
    T="$A"; k=0
    while awk -v t="$T" -v b="$B" 'BEGIN { exit !(t <= b) }' && [[ $k -lt 40 ]]; do
      k=$((k + 1))
      ffmpeg -hide_banner -loglevel error -ss "$T" -i "$F" -frames:v 1 -vf "scale='min(1920,iw)':-2" "$O/t$(printf '%02d' "$k")_$(hms "$T").png" -y 2>/dev/null
      T="$(awk -v t="$T" -v s="$STEP" 'BEGIN { printf "%.2f", t + s }')"
    done
    ls "$O"
    echo "pasta: $O"
    ;;

  audio)
    F="${1:?arquivo}"; need_ffmpeg
    O="$(outdir "$F" audio)"
    ffprobe -v error -print_format json -show_format -show_streams "$F" > "$O/ffprobe.json" 2>/dev/null
    DUR="$(jq -r '.format.duration // 0' "$O/ffprobe.json")"
    ffmpeg -hide_banner -loglevel error -i "$F" -vn -ac 1 -ar 16000 "$O/audio.wav" -y 2>/dev/null || die "nao extraiu o audio"
    ffmpeg -hide_banner -nostats -i "$O/audio.wav" -af "silencedetect=noise=-35dB:d=0.6" -f null - 2> "$O/silencio.txt"
    ffmpeg -hide_banner -nostats -i "$O/audio.wav" -af volumedetect -f null - 2>&1 | grep -E 'mean_volume|max_volume' | sed 's/.*\] //'
    echo "duracao: ${DUR}s"
    echo "trechos com som:"; python3 "$TOOLS" fala "$O/silencio.txt" "$DUR"
    transcribe "$O/audio.wav" "$O" || true
    echo "pasta: $O"
    ;;

  imagem)
    F="${1:?arquivo}"; TILE="${2:-1400}"
    if ! install_ffmpeg; then echo "sem ffmpeg: abra direto com Read (o Read reduz imagens grandes — texto miudo pode nao aparecer). $(ffmpeg_hint)"; exit 4; fi
    O="$(outdir "$F" imagem)"
    WH="$(ffprobe -v error -select_streams v:0 -show_entries stream=width,height -of csv=p=0:s=x "$F" 2>/dev/null | head -1 | tr -d '\r')"
    W="${WH%%x*}"; H="${WH##*x}"
    [[ "$W" =~ ^[0-9]+$ && "$H" =~ ^[0-9]+$ ]] || die "ffprobe nao leu a imagem"
    echo "imagem: ${W}x${H}"
    ffmpeg -hide_banner -loglevel error -i "$F" -vf "scale='min(1600,iw)':-2" "$O/visao-geral.png" -y 2>/dev/null
    echo "visao geral: $O/visao-geral.png"
    if [[ "$W" -gt 1800 || "$H" -gt 1800 ]]; then
      STEP=$((TILE * 85 / 100)); r=0
      for ((y = 0; y < H; y += STEP)); do
        r=$((r + 1)); c=0
        for ((x = 0; x < W; x += STEP)); do
          c=$((c + 1))
          CW=$(( x + TILE > W ? W - x : TILE )); CH=$(( y + TILE > H ? H - y : TILE ))
          [[ $CW -lt 80 || $CH -lt 80 ]] && continue
          ffmpeg -hide_banner -loglevel error -i "$F" -vf "crop=$CW:$CH:$x:$y" "$O/recorte_l${r}_c${c}_${x}x${y}.png" -y 2>/dev/null
        done
      done
      echo "recortes em alta (linha/coluna, posicao em pixels; sobrepostos 15%):"; ls "$O"/recorte_*.png | sed 's/^/  /'
    else
      echo "imagem pequena: a visao geral ja esta em resolucao total"
    fi
    echo "pasta: $O"
    ;;

  pdf)
    F="${1:?arquivo}"
    python3 "$TOOLS" pdf "$F"
    if have pdftotext; then O="$(outdir "$F" pdf)"; pdftotext -layout "$F" "$O/texto.txt" && echo "texto: $O/texto.txt ($(wc -l < "$O/texto.txt" | tr -d ' ') linhas)"; fi
    if have pdftoppm; then
      O="${O:-$(outdir "$F" pdf)}"; pdftoppm -r 110 -png "$F" "$O/pagina" && echo "paginas como imagem: $(ls "$O"/pagina*.png | wc -l | tr -d ' ') em $O"
    else
      echo "sem pdftoppm: leia com Read (pages: \"1-20\", depois \"21-40\"...)"
    fi
    ;;

  compactado)
    F="${1:?arquivo}"
    O="$(outdir "$F" extraido)"
    python3 "$TOOLS" compactado "$F" "$O"; rc=$?
    if [[ $rc -eq 3 ]]; then
      if have 7z; then 7z x -y -o"$O" "$F" >/dev/null && echo "extraido com 7z"
      elif have bsdtar; then bsdtar -xf "$F" -C "$O" && echo "extraido com bsdtar"
      elif tar --version 2>/dev/null | grep -qi bsdtar; then tar -xf "$F" -C "$O" && echo "extraido com tar (bsdtar)"
      else die "formato nao suportado nesta maquina (instale 7z: brew install p7zip / winget install 7zip.7zip)"; fi
      find "$O" -type f | sed "s#^$O/##" | head -2000
    fi
    echo; echo "o que tem dentro (leia cada um pelo tipo):"
    find "$O" -type f | head -500 | while IFS= read -r x; do printf '  %-11s %10s  %s\n' "$(kind_of "$x")" "$(wc -c < "$x" | tr -d ' ')" "$x"; done
    ;;

  texto) F="${1:?arquivo}"; python3 "$TOOLS" texto "$F" "${@:2}" ;;

  har) F="${1:?arquivo}"; python3 "$TOOLS" har "$F" ;;

  office)
    F="${1:?arquivo}"
    [[ -f "$OFFICE" ]] || die "evidence-text.py nao encontrado ($OFFICE) — instale/atualize a skill analisar-bug"
    python3 "$OFFICE" "$F" --max 400000
    ;;

  enviar)
    CARD="${1:?card}"; N="${2:?numero da evidencia}"; N="${N#\#}"; FILE="${3:?arquivo da leitura (.md)}"
    [[ -s "$FILE" ]] || die "leitura vazia: $FILE"
    TOKEN="$(token)"
    PLAN="$(curl -sS --max-time 60 "$BASE/ExecutionPlan/card/$CARD/evidence" -H "x-api-key: $TOKEN" \
      | jq -r --argjson n "$N" '.items[] | select(.number == $n) | .planId // empty' | head -1)"
    [[ -n "$PLAN" ]] || die "evidencia #$N nao encontrada no card $CARD (rode prmake_evidence antes)"
    BODY="$(mktemp "${TMPDIR:-/tmp}/ev-leitura.XXXXXX")"; trap 'rm -f "$BODY"' EXIT
    jq -n --rawfile t "$FILE" '{text:$t}' > "$BODY"
    RESP="$(curl -sS --max-time 120 -X POST "$BASE/ExecutionPlan/$PLAN/evidence/$N/reading" -H "x-api-key: $TOKEN" \
      -H 'Content-Type: application/json' --data-binary @"$BODY" -w '\n%{http_code}')"
    CODE="${RESP##*$'\n'}"; JSON="${RESP%$'\n'*}"
    [[ "$CODE" =~ ^2 ]] || die "HTTP $CODE ao gravar a leitura: $(jq -r '.error // .message // .' <<<"$JSON" 2>/dev/null | head -c 400)"
    jq -r '"leitura da evidencia #\(.number) \(.name) gravada como #\(.readingNumber) (\(.readingSize) bytes)"' <<<"$JSON"
    ;;

  limpar)
    CARD="${1:?card}"; N="${2:-}"
    if [[ -n "$N" ]]; then rm -rf "$CARDS_ROOT/$CARD/evidencias/ev${N#\#}"; else rm -rf "$CARDS_ROOT/$CARD/evidencias"; fi
    echo "limpo"
    ;;

  *) sed -n '2,25p' "$0"; exit 1 ;;
esac
