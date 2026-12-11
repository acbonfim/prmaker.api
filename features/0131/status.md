# 0131 — Status

| Fase | Status | Responsável | Commits | Notas |
|---|---|---|---|---|
| B1 | ✅ | Claude | 3c8ad59 + ajustes | servidor OAuth do MCP, consentimento só pela sessão do navegador, Bearer no handler, `RequireInternalKey=true`; recusa do handler escrita no desafio (o 401 chegava cortado) |
| B2 | ✅ | Claude (agente) | 77f85a5 | executor 1.21.0: canal local `claude` (status/connect), registro OAuth + `claude mcp login`, volta para a chave da máquina se não autorizar, doctor |
| F1 | ✅ | Claude (agente) | front 1ecd9e3 | tela `/oauth/consent`, aviso "Autorizar o Claude Code desta máquina", comandos sem executor, Claude Code em Minhas chaves |
| Q1 | ✅ | Claude | | ver log |

## Log
- 2026-12-11: plano e contratos (fluxo do Permitir).
- 2026-12-11: testes — auth 32, prform 1059, executionplans 746, governance 120, executor 221, front 20 specs + build de produção.
- 2026-12-11: e2e local (`.t0131`): `oauth_e2e.py` 30/30 (descoberta, authorize, consentimento, PKCE, código reusado, Bearer no
  `/mcp`, renovação rotativa com carência e reuso que revoga, Negar, registro dinâmico, revoke, rota interna fechada).
  **Claude Code 2.1.289 real** (config isolada): `mcp add --client-id prmake-claude-code --callback-port 47631` → "Needs
  authentication" → `mcp login` → tela do PRMake (navegador automatizado, login + Permitir) → "Authenticated with prmake" /
  `✔ Connected`, autorização gravada com `skills`.
  Achados corrigidos: o Claude Code pede todas as permissões anunciadas → a tela sugere só "Skills e executor"; o 401 do
  handler saía com o corpo cortado (escrito durante a autenticação) → agora no desafio.
