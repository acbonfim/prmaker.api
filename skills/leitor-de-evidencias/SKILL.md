---
name: leitor-de-evidencias
description: Leitor de evidencias do PRMake (0128) — abre evidencias de um card do DevOps de qualquer tamanho (videos e gravacoes de tela, audios, imagens gigantes, PDFs, compactados, logs/HAR enormes, Office/e-mail), extrai o maximo de detalhe (quadros com os tempos, texto da tela, erros literais, dados, ambiente, audio, arquivos de dentro) e grava tudo como texto no PRMake (a "leitura" da evidencia), sem guardar o arquivo. A analise de bug e de US levanta um subagente leitor-de-evidencias por evidencia que "PRECISA DE LEITURA". Use tambem quando pedirem "leia/assista o video do card", "abra o anexo grande", "o que tem no zip do card", "transcreva a evidencia #n".
---

# leitor-de-evidencias

O PRMake nao guarda evidencias grandes (acima do limite de arquivo) — elas ficam so no DevOps — e video, audio e
compactado nao se leem direto. Este leitor baixa o original em streaming, extrai tudo e grava a **leitura** (texto) na
evidencia: o arquivo `<evidencia>.leitura.md` do plano, que a analise cita e o PRMake cobra antes de concluir a analise.

**Instrucoes completas (o "cerebro" do leitor): `agents/leitor-de-evidencias.md`** — o mesmo texto do subagente
instalado em `~/.claude/agents/leitor-de-evidencias.md`. Rodando esta skill direto, siga esse arquivo para a evidencia
pedida (card + `#n`), uma por vez.

## Como a analise chama (analisar-bug, analisar-us)

1. `prmake_evidence(card)` → as linhas `PRECISA DE LEITURA (leitor-de-evidencias)` sao as que vao ao leitor.
2. Um subagente por evidencia, **em paralelo** (ate `EvidenceReaderParallel` de `prmake-plan.sh settings`, padrao 4),
   tudo na mesma resposta, com o modelo `EvidenceReaderModel` (padrao `sonnet`):
   ```
   Agent(subagent_type: "leitor-de-evidencias", model: "<EvidenceReaderModel>", description: "Ler evidencia #7 do card 80500",
         prompt: "Card 80500 (Bug: <titulo>). Evidencia #7 <nome> (<tamanho>, <origem>). Relato: <resumo dos repro steps>.
                  Modulo/ambiente: <...>. O que procurar: <hipotese/pergunta da analise>.")
   ```
   Subagente nao instalado nesta maquina (`Agent type not found`)? Use `subagent_type: "general-purpose"` e comece o
   prompt com: "Voce e o leitor de evidencias do PRMake: leia ~/.claude/skills/leitor-de-evidencias/agents/leitor-de-evidencias.md
   e siga como suas instrucoes." + o mesmo conteudo.
3. Cada leitor devolve um resumo e grava a leitura completa (`prmake_evidence_reading`). A analise traz, na secao
   *Evidencias do card*, o que cada leitura achou (com os tempos) e cita a leitura (`#m`). Leitura incompleta = diga
   isso na analise e, se a evidencia decide a causa, peca a pessoa o que falta (ex.: instalar o ffmpeg na maquina).

Evidencia pequena e legivel (print, PDF curto, texto) continua sendo aberta pela propria analise com
`prmake_attachment(card, "#n")`; mande ao leitor tambem quando for densa (PDF longo, log enorme, print de tela cheia de
texto miudo, varios prints num zip).

## Maquina

`bash ~/.claude/skills/leitor-de-evidencias/scripts/ev.sh doctor` mostra o que falta. Video/audio/recortes precisam do
**ffmpeg**, que o **executor instala sozinho** (sem senha e sem a pessoa: ao iniciar e, se o video chegar antes, na hora,
pelo `ev.sh` → `prmake-agent setup ffmpeg`). Nunca passe comando de instalacao para a pessoa; se a instalacao falhar, diga
"falta o leitor de videos nesta maquina; o PRMake instala sozinho — peca de novo em alguns minutos".
Opcionais: whisper (transcricao do audio: `brew install whisper-cpp` + modelo ggml em `~/.prmake/whisper/`), poppler
(PDF digitalizado: `brew install poppler`), 7z (`.7z`/`.rar`).
