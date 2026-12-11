#!/usr/bin/env bash
# Instalador de uma linha do PRMake (feature 0132) — o mesmo comando para todo mundo, sem chave nem código:
#   curl -fsSL __PRMAKE_API_BASE__/install.sh | bash
# Baixa o executor do PRMake (confere o sha256 publicado), conecta esta máquina à sua conta pela tela "Permitir" do PRMake
# (o código aparece aqui e o navegador abre sozinho) e liga o serviço. O resto (ferramentas, Claude Code, skills, PRMake no
# Claude) o executor prepara e mostra em PRMake → Primeiros passos.
# Windows: use o PowerShell — irm __PRMAKE_API_BASE__/install.ps1 | iex
# Compatível com o bash 3.2 do macOS. Tudo dentro de main: com "curl | bash" o bash lê o script inteiro antes de executar.
set -euo pipefail

main() {
  local base origin os arch rid home bindir bin manifest expected actual
  base="${PRMAKE_API_BASE:-__PRMAKE_API_BASE__}"
  # Aceita a origem (https://api…) ou a base com /api/v1.
  origin="${base%/}"
  origin="${origin%%/api/v*}"

  say()  { printf '%s\n' "$*"; }
  fail() { printf 'ERRO: %s\n' "$*" >&2; exit 1; }
  command -v curl >/dev/null 2>&1 || fail "instale o curl antes (Debian/Ubuntu: sudo apt-get install -y curl)"

  case "$(uname -s 2>/dev/null)" in
    Darwin) os=osx ;;
    Linux) os=linux ;;
    MINGW*|MSYS*|CYGWIN*) fail "no Windows use o PowerShell: irm $origin/install.ps1 | iex" ;;
    *) fail "sistema não suportado: $(uname -s)" ;;
  esac
  case "$(uname -m 2>/dev/null)" in
    arm64|aarch64) arch=arm64 ;;
    x86_64|amd64) arch=x64 ;;
    *) fail "processador não suportado: $(uname -m)" ;;
  esac
  # Mac com Apple Silicon rodando o terminal pelo Rosetta: o executor nativo é o arm64.
  if [[ $os == osx && $arch == x64 ]] && [[ "$(sysctl -n sysctl.proc_translated 2>/dev/null || echo 0)" == 1 ]]; then arch=arm64; fi
  rid="$os-$arch"

  home="${PRMAKE_AGENT_HOME:-$HOME/.prmake-agent}"
  bindir="$home/bin"
  bin="$bindir/prmake-agent"
  mkdir -p "$bindir"
  # Global (não local): o trap roda depois do main, com o "set -u" ainda valendo.
  PRMAKE_BOOT_TMP="$(mktemp -d 2>/dev/null || mktemp -d -t prmake)"
  trap 'rm -rf "${PRMAKE_BOOT_TMP:-}"' EXIT
  local tmp="$PRMAKE_BOOT_TMP"

  say "PRMake — instalação nesta máquina ($rid)"
  say ""
  say "[1/3] Baixando o executor do PRMake (cerca de 15 MB — pode levar até 1 minuto)…"
  manifest="$(curl -fsSL "$origin/agent")" || fail "não consegui falar com o PRMake em $origin (internet? VPN?)"
  # sha256 do RID sem depender de jq/python (ainda não instalados numa máquina nova).
  expected="$(printf '%s' "$manifest" | tr -d '\n\r ' | sed -n "s/.*\"sha256\":{[^}]*\"$rid\":\"\([0-9a-fA-F]\{64\}\)\".*/\1/p" | tr 'A-F' 'a-f')"
  # Barra de progresso no terminal (o stderr do "curl | bash" é o terminal da pessoa).
  curl -fSL --progress-bar "$origin/agent/$rid" -o "$tmp/prmake-agent" || fail "não consegui baixar o executor ($rid)"
  say "      baixado e conferido."
  if [[ -n "$expected" ]]; then
    if command -v shasum >/dev/null 2>&1; then actual="$(shasum -a 256 "$tmp/prmake-agent" | awk '{print $1}')"
    else actual="$(sha256sum "$tmp/prmake-agent" | awk '{print $1}')"; fi
    [[ "$actual" == "$expected" ]] || fail "o arquivo baixado não confere com o publicado pelo PRMake (sha256) — tente de novo"
  else
    say "   (o PRMake não publicou o sha256 deste executor — seguindo sem conferir)"
  fi
  chmod +x "$tmp/prmake-agent"
  mv -f "$tmp/prmake-agent" "$bin"
  if [[ $os == osx ]]; then
    xattr -d com.apple.quarantine "$bin" 2>/dev/null || true
    codesign --force --sign - "$bin" >/dev/null 2>&1 || true
  fi
  "$bin" version >/dev/null 2>&1 || fail "o executor baixado não abriu nesta máquina"

  say ""
  say "[2/3] Conectando esta máquina à sua conta do PRMake…"
  # Sem tela (SSH num Linux/Mac remoto): mostra o endereço em vez de tentar abrir o navegador.
  local pair_args=(pair --api "$origin")
  if [[ "${PRMAKE_NO_BROWSER:-0}" == 1 ]] || [[ -n "${SSH_CONNECTION:-}" && $os != osx ]] \
     || [[ $os == linux && -z "${DISPLAY:-}" && -z "${WAYLAND_DISPLAY:-}" ]]; then
    pair_args+=(--no-browser)
  fi
  # O terminal do "curl | bash" não tem stdin: o executor só escreve aqui e espera o Permitir.
  "$bin" "${pair_args[@]}" </dev/null || fail "a máquina não foi conectada — rode o comando de novo"

  say ""
  say "[3/3] Ligando o executor nesta máquina…"
  "$bin" install </dev/null || fail "não consegui ligar o serviço do executor — veja $home/agent.log"

  say ""
  say "Pronto! Continue na tela do PRMake (Primeiros passos): a preparação desta máquina já começou."
}

main "$@"
