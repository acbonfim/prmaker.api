# 0125 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ⏳ | |
| B2 | ✅ | `ded45b8`: plugin "Session Configurations" (migração `SessionSettings0125`, idempotente — só acrescenta chave que falta; Down limpo; conferida em banco isolado `cime0125`), seção **sessao** "Sessão e acesso" no catálogo (`IdleTimeoutMinutes` 0–480, `IdleWarningSeconds` 15–300, `PasskeyOfferEnabled`), `GET api/v1/Session/settings` (qualquer logado; lê pelo cache de plugins em memória; plugin ausente = padrões 10/60/true; aviso nunca passa da metade do tempo). Testes prform 1004/1004 |
| F1 | ⏳ | |
| F2 | ✅ | Front `44adb1a`: `IdleService` (`services/session/`) — ouvintes desde o início do app (`provideAppInitializer`; entrar no login é uso), contagem só na área logada (`PageContainer`); mousemove parado ignorado; `prmake_last_activity`/`prmake_session_end`/`prmake_session_settings`; aviso "Sua sessão vai encerrar em m:ss" (Continuar conectado / Sair agora; gesto dentro do aviso não conta); encerrar = `usage.endSession` + `ws.endConnection` + limpa access/api-key + `/login?reason=idle&returnUrl=...`; abrir/acordar depois do limite encerra na hora. `markActive()` para o login por biometria (sem clique). Specs 13/13 (`tsconfig.spec.local.json` só da pasta), `ng build` ok |
| Q1 | ⏳ | |

## Log
- 2026-12-10: pedido (entrar com biometria/passkeys oferecido depois do 1º login com senha; sessão encerrada por inatividade,
  10 min por padrão, configurável); spec e plano. Branches `feature/0125` no back (`../prform.api-0125`) e no front
  (`../solvace.prform.web/prform-app-0125`), a partir da `master`.
- 2026-12-10: B2 e F2 (configurações da sessão + encerramento por inatividade). A tela de login (F1) lê `reason=idle` e `returnUrl` e chama `IdleService.markActive()` depois do login por biometria.
