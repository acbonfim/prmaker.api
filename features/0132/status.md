# 0132 — Status

| Fase | Status | Responsável | Commits | Notas |
|---|---|---|---|---|
| B1 | ✅ | Claude | bcb5b8d | instalador público, /agent com sha256, pareamento (start/poll/ver/permitir), ExecutionPairings |
| B2 | ✅ | Claude (agente) + Claude | 977c54a + ajustes | executor 1.22.0: `pair`, PATH do serviço, `/local/setup`; bootstrap.sh/.ps1; nome da máquina sem virar o IP; atalho quebrado do Claude Code ignorado |
| F1 | ✅ | Claude (agente) | front e235320 | tela `/maquina/conectar` (Permitir), Primeiros passos com a linha e a preparação ao vivo, atalhos |
| Q1 | ✅ | Claude | | ver log |

## Log
- 2026-12-11: plano e contratos (máquina conectada por Permitir).
- 2026-12-11: testes — auth 32, prform 1070, executionplans 748, governance 120, executor 249, front (specs da lógica) + build de produção.
- 2026-12-11: e2e local (`.t0132`, HOME isolado): `curl …/install.sh | bash` real → baixou e conferiu o sha256 → código no terminal →
  tela "Conectar esta máquina" (navegador automatizado: login + Permitir) → "Pronto! Esta máquina (MacBook Pro) está conectada" →
  serviço ligado pelo launchd → preparação sozinha (ferramentas, Claude Code, skills, repositórios prontos; Entrar no Claude e
  Autorizar o Claude Code como "precisa de você") vista em Primeiros passos.
  Achados corrigidos: nome da máquina virava "192" (macOS sem nome na rede); executor escolhia um `/usr/local/bin/claude`
  quebrado (atalho do app Claude para versão apagada) — atalho quebrado não conta mais; diagnóstico aponta o botão Entrar no Claude.
