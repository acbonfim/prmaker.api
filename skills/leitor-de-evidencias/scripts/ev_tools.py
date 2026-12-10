#!/usr/bin/env python3
"""0128: ferramentas do leitor de evidencias (so a biblioteca padrao — funciona no Windows/Git Bash).

  ev_tools.py tempos <ffprobe.json> <cenas.txt> [--max 60] [--min-gap 1.0]
      quadros a extrair de um video: inicio, fim, mudancas de cena (metadata do ffmpeg) e um a cada N segundos para os
      trechos parados; corta para o orcamento mantendo inicio/fim e as cenas mais fortes. Saida TSV: tempo  motivo  score
  ev_tools.py fala <silencedetect.txt> <duracao>
      trechos COM som (o inverso dos silencios), em TSV: inicio  fim  duracao
  ev_tools.py texto <arquivo> [--contexto 2] [--max-linhas 400]
      log/csv/json/xml/txt de qualquer tamanho, em streaming: linhas, cabeca/cauda, linhas de erro agrupadas por
      mensagem (com a 1a/ultima ocorrencia e o contexto), datas encontradas (primeira/ultima), colunas do CSV
  ev_tools.py har <arquivo.har>
      requisicoes (metodo, URL, status, tempo, tamanho), as que falharam (>=400 ou sem resposta) com o corpo da
      resposta, as lentas (>2 s), dominios, primeiro/ultimo horario
  ev_tools.py compactado <arquivo> <destino> [--limite-mb 2048]
      lista e extrai zip/tar/tgz com protecao (caminho fora do destino, bomba de compactacao); 7z/rar: exit 3
  ev_tools.py pdf <arquivo>
      paginas, titulo, autor, programa e datas do PDF (sem bibliotecas)
"""
import argparse
import json
import os
import re
import sys
import tarfile
import zipfile
from collections import Counter, OrderedDict

ERR = re.compile(
    r"(error|erro|exception|exce[cç][aã]o|fail|falh|fatal|traceback|stack ?trace|panic|critical|denied|negad|refused|"
    r"recusad|timeout|timed out|tempo esgotado|unauthori[sz]ed|forbidden|not found|invalid|inv[aá]lid|null ?reference|"
    r"nullpointer|deadlock|(?:http(?:/[\d.]+)?|status|code)\D{0,12}[45]\d\d\b|warn)", re.I)
DATE = re.compile(r"(\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:[.,]\d+)?|\d{2}/\d{2}/\d{4} \d{2}:\d{2}(?::\d{2})?)")
NOISE = re.compile(r"(\d{4}-\d{2}-\d{2}[T ][\d:.,]+Z?|\d{2}/\d{2}/\d{4} [\d:]+|0x[0-9a-f]+|[0-9a-f]{8}-[0-9a-f-]{27,}|\d+)", re.I)


def out(*a):
    print(*a, flush=False)


# ----------------------------------------------------------------------------------------------------------- video

def tempos(args):
    with open(args.probe, encoding="utf-8") as f:
        probe = json.load(f)
    dur = float(probe.get("format", {}).get("duration") or 0)
    if dur <= 0:
        for s in probe.get("streams", []):
            if s.get("codec_type") == "video" and s.get("duration"):
                dur = float(s["duration"])
    scenes = []
    if os.path.exists(args.cenas):
        t = None
        with open(args.cenas, encoding="utf-8", errors="replace") as f:
            for line in f:
                m = re.search(r"pts_time:([\d.]+)", line)
                if m:
                    t = float(m.group(1))
                m = re.search(r"lavfi\.scene_score=([\d.]+)", line)
                if m and t is not None:
                    scenes.append((t, float(m.group(1))))
                    t = None
    budget = max(4, args.max)
    picks = OrderedDict()

    def add(t, why, score=0.0):
        t = round(max(0.0, min(t, max(0.0, dur - 0.05))), 2)
        for k in list(picks):
            if abs(k - t) < args.min_gap:
                # cena forte substitui o intervalo vizinho
                if why == "cena" and picks[k][0] == "intervalo":
                    del picks[k]
                    break
                return
        picks[t] = (why, score)

    add(0.0, "inicio")
    if dur > 1:
        add(dur - 0.3, "fim")
    # cenas mais fortes primeiro (se faltar orcamento, ficam as mudancas maiores de tela)
    room = int(budget * 0.7)
    for t, sc in sorted(scenes, key=lambda x: -x[1])[:room]:
        add(t, "cena", sc)
    # um quadro a cada passo para cobrir trechos parados (digitando, esperando, rolando devagar)
    step = max(2.0, dur / max(1, budget - len(picks))) if dur > 0 else 0
    if step:
        t = step
        while t < dur - 0.5 and len(picks) < budget:
            add(t, "intervalo")
            t += step
    rows = sorted(picks.items())[: budget + 2]
    out("tempo\tmotivo\tscore")
    for t, (why, sc) in rows:
        out(f"{t:.2f}\t{why}\t{sc:.3f}")
    print(f"# duracao={dur:.2f}s cenas_detectadas={len(scenes)} quadros={len(rows)} passo={step:.1f}s", file=sys.stderr)


def fala(args):
    dur = float(args.duracao)
    silences = []
    start = None
    with open(args.arquivo, encoding="utf-8", errors="replace") as f:
        for line in f:
            m = re.search(r"silence_start: ([\d.]+)", line)
            if m:
                start = float(m.group(1))
            m = re.search(r"silence_end: ([\d.]+)", line)
            if m and start is not None:
                silences.append((start, float(m.group(1))))
                start = None
    if start is not None:
        silences.append((start, dur))
    cur = 0.0
    out("inicio\tfim\tduracao")
    total = 0.0
    for s, e in silences:
        if s - cur >= 0.4:
            out(f"{cur:.1f}\t{s:.1f}\t{s - cur:.1f}")
            total += s - cur
        cur = e
    if dur - cur >= 0.4:
        out(f"{cur:.1f}\t{dur:.1f}\t{dur - cur:.1f}")
        total += dur - cur
    print(f"# som em {total:.1f}s de {dur:.1f}s", file=sys.stderr)


# ----------------------------------------------------------------------------------------------------------- texto

def texto(args):
    path = args.arquivo
    size = os.path.getsize(path)
    head, tail = [], []
    groups = OrderedDict()
    dates = []
    total = 0
    ctx_before = []
    pending_after = []  # (grupo, linhas restantes)
    csv_header = None
    ext = os.path.splitext(path)[1].lower()
    with open(path, encoding="utf-8", errors="replace") as f:
        for n, line in enumerate(f, 1):
            total = n
            line = line.rstrip("\n\r")
            if n <= 40:
                head.append(line)
            tail.append(line)
            if len(tail) > 40:
                tail.pop(0)
            if n == 1 and ext in (".csv", ".tsv"):
                csv_header = line
            for g, left in pending_after:
                groups[g]["ctx"].append(f"{n}: {line[:400]}")
            pending_after = [(g, left - 1) for g, left in pending_after if left > 1]
            for d in DATE.findall(line[:200]):
                if not dates:
                    dates.append((n, d))
                elif len(dates) == 1:
                    dates.append((n, d))
                else:
                    dates[1] = (n, d)
            if ERR.search(line):
                key = NOISE.sub("#", line.strip())[:180]
                g = groups.get(key)
                if g is None:
                    if len(groups) >= 400:
                        key = "(outros)"
                        g = groups.setdefault(key, {"count": 0, "first": n, "last": n, "sample": line[:400], "ctx": []})
                    else:
                        g = groups[key] = {"count": 0, "first": n, "last": n, "sample": line[:600],
                                           "ctx": [f"{n - len(ctx_before) + i}: {c[:400]}" for i, c in enumerate(ctx_before)]}
                        pending_after.append((key, args.contexto))
                g["count"] += 1
                g["last"] = n
            ctx_before.append(line)
            if len(ctx_before) > args.contexto:
                ctx_before.pop(0)
    out(f"# {os.path.basename(path)} — {size} bytes, {total} linhas")
    if dates:
        out(f"datas: primeira {dates[0][1]} (linha {dates[0][0]})" + (f", ultima {dates[-1][1]} (linha {dates[-1][0]})" if len(dates) > 1 else ""))
    if csv_header:
        out(f"colunas: {csv_header[:1000]}")
    out("\n## Inicio (40 linhas)")
    out("\n".join(h[:400] for h in head))
    out("\n## Fim (40 linhas)")
    out("\n".join(t[:400] for t in tail))
    out(f"\n## Linhas com erro/aviso — {sum(g['count'] for g in groups.values())} ocorrencias em {len(groups)} mensagens distintas")
    shown = 0
    for key, g in sorted(groups.items(), key=lambda kv: (-kv[1]["count"], kv[1]["first"])):
        if shown >= args.max_linhas:
            out(f"... e mais {len(groups) - shown} mensagens (rode com --max-linhas maior)")
            break
        out(f"\n- {g['count']}x · linhas {g['first']}–{g['last']}: {g['sample']}")
        for c in g["ctx"][: 2 * args.contexto + 1]:
            out(f"    {c}")
        shown += 1


def har(args):
    with open(args.arquivo, encoding="utf-8", errors="replace") as f:
        data = json.load(f)
    entries = data.get("log", {}).get("entries", [])
    out(f"# HAR — {len(entries)} requisicoes")
    if entries:
        out(f"primeira: {entries[0].get('startedDateTime')} · ultima: {entries[-1].get('startedDateTime')}")
    hosts = Counter()
    failed, slow = [], []
    out("\n## Todas (ordem do navegador)")
    out("n\tinicio\tmetodo\tstatus\tms\tbytes\turl")
    for i, e in enumerate(entries, 1):
        req, res = e.get("request", {}), e.get("response", {})
        url = req.get("url", "")
        host = re.sub(r"^https?://([^/]+).*$", r"\1", url)
        hosts[host] += 1
        status = res.get("status", 0)
        ms = round(e.get("time") or 0)
        size = res.get("content", {}).get("size") or res.get("bodySize") or 0
        out(f"{i}\t{e.get('startedDateTime', '')[11:23]}\t{req.get('method')}\t{status}\t{ms}\t{size}\t{url[:300]}")
        if status == 0 or status >= 400:
            failed.append((i, e))
        if ms >= 2000:
            slow.append((i, ms, url))
    out("\n## Dominios")
    for h, c in hosts.most_common(30):
        out(f"- {h}: {c}")
    out(f"\n## Falharam ({len(failed)})")
    for i, e in failed[:80]:
        req, res = e.get("request", {}), e.get("response", {})
        out(f"\n### #{i} {req.get('method')} {req.get('url', '')[:500]} → {res.get('status')} {res.get('statusText', '')}")
        body = (req.get("postData") or {}).get("text")
        if body:
            out(f"corpo enviado: {body[:1500]}")
        text = (res.get("content") or {}).get("text")
        if text:
            out(f"resposta: {text[:3000]}")
        for h in res.get("headers", []):
            if h.get("name", "").lower() in ("x-request-id", "x-correlation-id", "x-amzn-requestid", "x-amz-cf-id", "traceparent"):
                out(f"{h['name']}: {h.get('value')}")
    out(f"\n## Lentas >= 2 s ({len(slow)})")
    for i, ms, url in sorted(slow, key=lambda x: -x[1])[:40]:
        out(f"- #{i} {ms} ms {url[:300]}")


# ----------------------------------------------------------------------------------------------------------- compactado

def compactado(args):
    src, dest = args.arquivo, args.destino
    limit = args.limite_mb * 1024 * 1024
    os.makedirs(dest, exist_ok=True)
    root = os.path.realpath(dest)
    total = 0
    listed = []

    def safe(name):
        target = os.path.realpath(os.path.join(root, name))
        return target if target == root or target.startswith(root + os.sep) else None

    if zipfile.is_zipfile(src):
        with zipfile.ZipFile(src) as z:
            for info in z.infolist():
                listed.append((info.filename, info.file_size, info.compress_size))
                if info.is_dir():
                    continue
                total += info.file_size
                if total > limit:
                    out(f"PAROU: passaria de {args.limite_mb} MB extraidos (bomba?) — leia so o que importa com o nome")
                    break
                target = safe(info.filename)
                if not target:
                    out(f"IGNORADO (caminho fora da pasta): {info.filename}")
                    continue
                os.makedirs(os.path.dirname(target), exist_ok=True)
                try:
                    with z.open(info) as s, open(target, "wb") as d:
                        while True:
                            chunk = s.read(1 << 20)
                            if not chunk:
                                break
                            d.write(chunk)
                except RuntimeError as e:  # senha
                    out(f"NAO EXTRAIDO ({e}): {info.filename}")
    elif tarfile.is_tarfile(src):
        with tarfile.open(src) as t:
            for m in t.getmembers():
                listed.append((m.name, m.size, None))
                if not m.isfile():
                    continue
                total += m.size
                if total > limit:
                    out(f"PAROU: passaria de {args.limite_mb} MB extraidos")
                    break
                target = safe(m.name)
                if not target:
                    out(f"IGNORADO (caminho fora da pasta): {m.name}")
                    continue
                os.makedirs(os.path.dirname(target), exist_ok=True)
                with t.extractfile(m) as s, open(target, "wb") as d:
                    while True:
                        chunk = s.read(1 << 20)
                        if not chunk:
                            break
                        d.write(chunk)
    else:
        sys.exit(3)
    out(f"# {os.path.basename(src)} — {len(listed)} entradas, {total} bytes descompactados em {dest}")
    out("tamanho\tcompactado\tnome")
    for name, size, comp in listed[:2000]:
        out(f"{size}\t{comp if comp is not None else ''}\t{name}")
    if len(listed) > 2000:
        out(f"... e mais {len(listed) - 2000}")


# ----------------------------------------------------------------------------------------------------------- pdf

def pdf(args):
    with open(args.arquivo, "rb") as f:
        raw = f.read()
    pages = len(re.findall(rb"/Type\s*/Page(?!s)", raw))
    out(f"# PDF — {len(raw)} bytes, ~{pages} pagina(s)")
    for key in (b"Title", b"Author", b"Subject", b"Creator", b"Producer", b"CreationDate", b"ModDate"):
        m = re.search(rb"/" + key + rb"\s*\(([^)]{0,300})\)", raw)
        if m:
            out(f"{key.decode()}: {m.group(1).decode('latin-1', 'replace')}")
    if b"/Encrypt" in raw:
        out("ATENCAO: PDF protegido (/Encrypt) — pode nao abrir")
    images = len(re.findall(rb"/Subtype\s*/Image", raw))
    out(f"imagens embutidas: ~{images}" + (" (provavelmente digitalizado: leia as paginas como imagem)" if images and images >= pages else ""))


def main():
    p = argparse.ArgumentParser()
    sub = p.add_subparsers(dest="cmd", required=True)
    a = sub.add_parser("tempos"); a.add_argument("probe"); a.add_argument("cenas")
    a.add_argument("--max", type=int, default=60); a.add_argument("--min-gap", type=float, default=1.0); a.set_defaults(fn=tempos)
    a = sub.add_parser("fala"); a.add_argument("arquivo"); a.add_argument("duracao"); a.set_defaults(fn=fala)
    a = sub.add_parser("texto"); a.add_argument("arquivo"); a.add_argument("--contexto", type=int, default=2)
    a.add_argument("--max-linhas", type=int, default=400); a.set_defaults(fn=texto)
    a = sub.add_parser("har"); a.add_argument("arquivo"); a.set_defaults(fn=har)
    a = sub.add_parser("compactado"); a.add_argument("arquivo"); a.add_argument("destino")
    a.add_argument("--limite-mb", type=int, default=2048); a.set_defaults(fn=compactado)
    a = sub.add_parser("pdf"); a.add_argument("arquivo"); a.set_defaults(fn=pdf)
    args = p.parse_args()
    args.fn(args)


if __name__ == "__main__":
    main()
