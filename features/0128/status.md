# 0128 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `2edddd6` + ajustes (lista de arquivos com `remoteSize`/`readingOfId`; falha do DevOps na origem vira 400 com mensagem). Testes executionplans 703/703, prform 1006/1006 |
| S1 | ✅ | skill `leitor-de-evidencias` publicada pelo catálogo (pacote com `agents/`), instalador copia o subagente para `~/.claude/agents/` (marca própria; arquivo criado à mão fica). `prmake-plan.sh evidencias`: a listagem em jq nunca compilava (aspas de `"#n"` dentro do programa) — corrigida |
| F1 | ✅ | Front `6a2d031`, `914a37e`: arquivos do card/item e anexos do plano; build de produção ok, specs 24/24 |
| Q1 | ✅ | e2e local (`.t0128/`, fora do git): API 5083 + banco isolado + auth falso; plano do card 80500 com um vídeo guardado (gravação de tela montada no Chrome: lista → editar ordem 4411 → Salvar → erro 500) e um remoto de 700 MB. Portão como executor recusou citando as duas; **subagente real (Sonnet) com o prompt** leu o vídeo (12 quadros + 6 densos + 3 zooms) e achou ordem, URL de QA, usuária/site, versão, mensagem literal e o instante (00:10 Salvar → 00:11 erro), separando visto de inferido; a remota sem DevOps virou "Leitura incompleta" com o motivo; as duas leituras gravadas (`#3`, `#4`) e o portão liberou. Harness testado com vídeo com áudio (trechos com som), imagem 4000×2600 (12 recortes), log de 8 MB (erros agrupados), HAR (falha com resposta e x-request-id) e zip |

## Log
- 2026-12-10: pedido (anexos > 10 MB não são lidos; agente especialista que transforma vídeo/imagem/evidência de qualquer
  tamanho em texto detalhado, levantado pela análise de bug e US). Branches `feature/0128` (`../prform.api-0128`,
  `../solvace.prform.web/prform-app-0128`).
- 2026-12-10: B1, S1, F1 e Q1. Achados: `prmake-plan.sh evidencias` nunca listava (jq não compilava); o ffmpeg do Homebrew não tem
  `drawtext` (tempo no nome do quadro); ffmpeg passa a ser oferecido pelos instaladores (opcional).
