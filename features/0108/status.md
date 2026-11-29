# Status 0108

- Branch: `feature/0108` (prform.api-0108 e prform-app-0108), a partir de origin/master.
- Executor: **1.10.0** (canal local + gh).
- Migração: `SeedGitHubOAuth0108` (DefaultContext, só dados; snapshot sem mudança).
- Merge: autorizado previamente pelo usuário (back e front juntos).

| Fase | Estado | Notas |
|---|---|---|
| B1 — chaves internas | ✅ | `UserIntegrationInternalKeys` (`__method`, `__account`, `__status`, `__expiresAt`, `__refreshToken` (criptografado), `__access`…); formulário preserva, segredo novo descarta; `SetSystemValuesAsync`; `WithUserLockAsync` (pg_try_advisory_lock com prazo de 20 s); `connection` em `UserIntegrationResponse` |
| B2 — conexão | ✅ | `GitHubConnectionService`/`GitHubConnectionStore`: state assinado (10 min, nonce, caminho relativo), callback → front com o código, conclusão só pela mesma pessoa, troca do código, refresh (margem 10 min; rotação; recusa definitiva → "reconecte" + 403 PERSONAL_INTEGRATION_REQUIRED; erro de rede/5xx mantém o token), gh, conferir (inclusive token colado antigo), desconectar (revoga só OAuth), acesso à organização (ok/restricted/sso/none) |
| B3 — GitHubService | ✅ | `ResolveTokenAsync` no `EnsureClientAsync`; cliente com `OAuthRefreshHandler` (401 → renova e repete 1 vez) só para OAuth; token colado/gh: mesmo cliente de antes |
| B4 — endpoints | ✅ | `GitHub/oauth/status|start|callback(anônimo)|complete`, `GitHub/connection/check`, `DELETE GitHub/connection`; `ExecutionWorker/local-token` (só api-key da pessoa), `local-token/verify` e `github-token` (só credencial do executor, token local do dono) |
| B5 — config | ✅ | migração idempotente (testada 2x num banco com PersonalFields nulo: vira `["ApiBaseUrl","Owner","Repo","Token"]`, chaves novas fixas/ocultas); catálogo 0086 (`OAuthClientId`, `OAuthScopes`); `GitHub:OAuth` nos appsettings (secret vazio); runbook no `deploy/README.md` — **nada** no Terraform até o secret existir |
| E1 — executor | ✅ | `LocalChannel` (`/local/hello`, `/local/{propósito}/{ação}`, token conferido na API e guardado até vencer), `GitHubLocal` (status/use/login), LiveView com POST/corpo e preflight GET+POST; 1.9.2 → 1.10.0 |
| F1 — front | ✅ | `LocalExecutorService` (genérico, permissão de rede local), `GitHubConnectService`, `app-github-connect` (3 caminhos, alertas de organização/reconecte, conferir, desconectar), retorno do OAuth no topo (abre Minhas integrações com o aviso), guia do GitHub |
| Q1 — unidade | ✅ | prform 757 (33 novos) · executor 76 (12 novos, incl. servidor HTTP real) · executionplans 481 · governance 86 · knowledge 244 · specs do front 10 (4 novas) · `ng build --configuration development` ok |
| Q2 — e2e | ✅ | `.t0108/`: Postgres 18 isolado (55408), auth falso, GitHub falso (OAuth + refresh com rotação + revogação + /user + repo com restrição OAuth). `e2e_main/part2/part3.py` 0 falhas (C antigo intacto, A completo, 401 → renova, 5 pedidos → 1 renovação, refresh revogado → reconecte, B com recusas de outra pessoa/propósito, desconectar, C depois do A). `harness/` = classes reais do executor (LiveView+LocalChannel+GitHubLocal+PrmakeClient) contra a API: 7/7. Front no Chrome headless: retorno cancelado e fluxo OAuth completo pelo botão (`shots/`) |

## Decisões

- O código do OAuth volta para o **front**, que conclui com a api-key de quem está logado (`oauth/complete` confere que é a
  mesma pessoa do `state`): um link de autorização mandado por outra pessoa não grava o GitHub de ninguém na conta errada.
- Token e refresh no campo `Token` + chaves internas da mesma integração pessoal (criptografia e cache de sempre): tudo que
  já lê o token continua igual; nenhuma coluna nova.
- `PersonalFields` nulo vira a lista explícita das chaves de hoje antes de acrescentar as do OAuth (senão o GitHub de todo
  mundo ficaria "pendente").
- gh: o executor só lê `gh auth token`; login só com o gh deslogado, não interativo e sem `--git-protocol` (não mexe no
  git global). Desconectar nunca revoga o token do gh (é o da máquina da pessoa).
- Canal local genérico e documentado em [canal-local.md](canal-local.md) para a 0109.

## Pendências (fora do código)

- Gerar o client secret do app OAuth, gravar no Secret Manager, mapear no Cloud Run e pedir a aprovação de um owner da
  `electradv` — passo a passo no `deploy/README.md`. Até lá o botão "Conectar com GitHub" não aparece.
- Primeiro teste real do caminho B numa máquina com o executor 1.10.0 (autoatualização) e do A depois do secret.

## Log

- 2026-11-29 — feature implementada e testada (unidade + e2e local + telas). PRs abertos e mesclados (back e front juntos).
