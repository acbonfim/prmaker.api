# Plano 0108 — GitHub em três caminhos + canal seguro tela ↔ executor

| Fase | O que | Depende |
|---|---|---|
| B1 | Chaves internas da integração pessoal (`__method`, `__account`, `__expiresAt`, `__refreshToken`…): preservadas ao salvar pelo formulário (descartadas quando o segredo muda), `SetSystemValuesAsync`, `WithUserLockAsync` (advisory lock por usuário), `connection` na resposta de Minhas integrações | — |
| B2 | `GitHubConnectionService` + `GitHubConnectionStore` (Solvace.GitHub): OAuth (status/start/callback/complete com `state` assinado), renovação com refresh token (uma por vez por usuário; refresh recusado → "reconecte"), token do gh, conferir, desconectar (revoga só o OAuth), acesso à organização | B1 |
| B3 | `GitHubService`: token renovado antes de vencer e, só para OAuth, 401 → renova e repete (`OAuthRefreshHandler`); token colado/gh sem mudança | B2 |
| B4 | Endpoints: `GitHub/oauth/{status,start,callback,complete}`, `GitHub/connection/check`, `DELETE GitHub/connection`; `ExecutionWorker/local-token`, `local-token/verify`, `github-token` | B2 |
| B5 | Migração `SeedGitHubOAuth0108` (OAuthClientId/OAuthScopes fixos e ocultos; PersonalFields nulo vira a lista atual), catálogo 0086, appsettings (`GitHub:OAuth`), runbook no `deploy/README.md` | — |
| E1 | Executor 1.10.0: canal local `/local/*` (`LocalChannel`, `ILocalFeature`) no servidor da tela ao vivo; `GitHubLocal` (status/use/login do gh) | B4 |
| F1 | `LocalExecutorService` (canal genérico), `GitHubConnectService`, `app-github-connect` em Minhas integrações, retorno do OAuth no topo, guia do GitHub | B4, E1 |
| Q1 | Testes de unidade: prform (GitHubConnection0108Tests), executor (LocalChannel0108Tests), specs do front | B*, E1, F1 |
| Q2 | e2e local (`.t0108/`): Postgres isolado + GitHub falso + API + classes reais do executor + front no Chrome headless | Q1 |

Desenho do canal local (reaproveitado pela 0109): [canal-local.md](canal-local.md).
