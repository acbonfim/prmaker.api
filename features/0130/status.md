# 0130 — Status

| Fase | Status | Responsável | Commits | Notas |
|---|---|---|---|---|
| B1 | ✅ | Claude | ed1ed4b | BuildingBlocks: chaveiro (k1 derivada do Auth:Secret), tipos/permissões (claim `ks`), handler 401 com motivo |
| B2 | ✅ | Claude | ed1ed4b + ajustes | auth: AccessKeys/LegacyKeyUsages/SecuritySettings, sessão no login/refresh (refresh encurta a anterior para 5 min), v2/keys, código de senha 8 dígitos/5 tentativas, limite por IP, X-Internal-Key |
| B3 | ✅ | Claude | f2895a4 | API: registro, executor/job/claude-key, renew com carência de 10 min, caso/Base com kid, permissões |
| B4 | ✅ | Claude (agente) | 1b2a961 | executor 1.20.0: troca/renovação da credencial, `prmake-agent token`, token por pedido, MCP com chave da máquina, apaga o prmake-token.txt |
| B5 | ✅ | Claude (agente) | b339ad2 | skills: env → `prmake-agent token` → arquivo |
| F1 | ✅ | Claude (agente) | front 0bdbf0b, 520c03e | sessão, 401, Sair, Minhas chaves (+admin), aviso de chave antiga, Skills com chave personal, Lembrar login sem senha |
| Q1 | ✅ | Claude | | ver log |

## Log
- 2026-12-11: specs 0130–0132, plano e contratos.
- 2026-12-11: testes — auth 31/31, prform 1035/1035, executionplans 731/731, executor 214/214, front 26/26 + build de produção.
- 2026-12-11: e2e local (.t0130: Postgres 55430, auth 2023, API 5083, front 4230): 38/38 passos (login/refresh com chave,
  permissões, revogar, antiga aceita e registrada, executor registra/renova/carência/user-token/claude-key/revogação em
  cascata, antiga do executor troca, Sair, corte → 401 legacy_disabled e web segue entrando, código de senha, 429, chave
  interna). Executor real (HOME isolado, claude falso): credencial antiga → nova, MCP regravado com a chave da máquina,
  prmake-token.txt apagado, `prmake-agent token` ok. Navegador: Minhas chaves, criar chave (3 passos), abas do admin.
  Achados corrigidos: aviso duplicado, abas cortadas com lista longa, uma sessão por hora na lista (refresh encurta a anterior),
  aviso de chave antiga só com uso nos últimos 2 dias.

## Pendências
- Corte das chaves antigas: só depois da 0132 (combinado). `Auth:RequireInternalKey=true` na auth depois do deploy (0131).
