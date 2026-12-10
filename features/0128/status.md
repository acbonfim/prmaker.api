# 0128 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `2edddd6` + ajustes (lista de arquivos com `remoteSize`/`readingOfId`; falha do DevOps na origem vira 400 com mensagem). Testes executionplans 698/698, prform 1006/1006 |
| S1 | ✅ | skill `leitor-de-evidencias` publicada pelo catálogo (pacote com `agents/`), instalador copia o subagente para `~/.claude/agents/` (marca própria; arquivo criado à mão fica). `prmake-plan.sh evidencias`: a listagem em jq nunca compilava (aspas de `"#n"` dentro do programa) — corrigida |
| F1 | ✅ | Front `6a2d031`, `914a37e`: arquivos do card/item e anexos do plano; build de produção ok, specs 24/24 |
| Q1 | ✅ | ver log |

## Log
- 2026-12-10: pedido (anexos > 10 MB não são lidos; agente especialista que transforma vídeo/imagem/evidência de qualquer
  tamanho em texto detalhado, levantado pela análise de bug e US). Branches `feature/0128` (`../prform.api-0128`,
  `../solvace.prform.web/prform-app-0128`).
