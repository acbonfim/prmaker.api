# 0135 — Status

| Fase | Status | Commits |
|---|---|---|
| B1 | ✅ | back feature/0135 |
| B2 | ✅ | back feature/0135 |
| F1 | ✅ | front feature/0135 |
| F2 | ✅ | front feature/0135 |
| Q1 | ✅ | — |

## Log
- 2026-12-11: testes — backend 56 (0130/0131/0135), front 7 specs + build. e2e local (`.t0135/e2e.py`, Postgres isolado
  `cime-pg-0130`): chamadas da tela não entram no por fora; script com chave pessoal = api (com erro contado), executor com
  chave antiga = executor, MCP = `mcp:tools/list`; upsert soma na mesma linha da hora; `last-seen` devolve a última
  interação real (há 3 h, com lote agora) e o por fora à parte. Telas: Análise de uso → Por fora, cartão com
  "Por fora: …", diálogo com Em tela × Por fora.

## Notas
- Sessões anteriores à 0135 não têm `LastInputAt`: valem pelo último lote até a aba recarregar.
- A gravação do por fora sai junto de uma chamada (sem CPU sempre ligada); o que faltar vai ao desligar a instância.
