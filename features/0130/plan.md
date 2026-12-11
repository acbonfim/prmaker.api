# 0130 — Plano

Decisões (2026-12-11, com o usuário): ordem 0130 → 0131 → 0132; validades e permissões da spec como padrão; corrigir os
achados de segurança aqui; merge automático de back+front no fim de cada feature. Corte das chaves antigas só depois da 0132.

## Decisões técnicas
- **Registro no schema `auth`** (migração da Cime.Auth). A API principal mapeia as mesmas tabelas no
  `AuthenticationContext` (sem migração) e grava nelas — mesmo banco e mesmo usuário (`db70152`).
- **Deploy em paralelo** (matriz do `deploy.yml`, sem ordem): a API tolera as tabelas ainda inexistentes (registro
  indisponível → chave nova recusada com 503; uso de chave antiga e renovação do executor só logam e tentam de novo).
- **Chaveiro**: `Auth:SigningKeys` (`[{Kid, Secret}]`) + `Auth:ActiveKid`; sem configuração, `k1` = HMAC-SHA512(Auth:Secret,
  "prmake:signing:k1") — nenhum segredo novo no deploy. Algoritmo HS512. Chave **sem `kid`** = antiga (assinada com o
  `Auth:Secret` cru). Código duplicado na auth (`Security/SigningKeys.cs`) porque ela não referencia o BuildingBlocks
  (o `watch` do deploy assume isso) — teste com vetor fixo nos dois lados.
- **Claims novas**: header `kid`; `jti` (= `AccessKeys.Id`), `kk` (tipo), `ks` (permissões, separadas por espaço — `scp` seria remapeado pelo JwtSecurityTokenHandler), `exp`,
  `iat`; continuam `nameid`, `unique_name`, `ExternalId`, `Services`, `role`, `tokenType=x-api-key`.
- **Tipos**: `session`, `personal`, `executor`, `job`, `claude` (0131) — conferidos no registro; `case`, `base` — sem
  registro (os guardas conferem o pedido ativo), mas com `exp` respeitado.
- **Validação (handler)**: `kid` → assinatura pelo chaveiro + validade (folga 60 s) + registro (cache 30 s; revogada/
  vencida → 401). Sem `kid` → antiga: depois de `LegacyKeysUntil` → 401 `legacy_disabled`; antes, aceita e registra o
  uso (upsert por hash+origem, no máx. 1 por 10 min por instância). Falhas viram **401** JSON
  `{error, message}` + `WWW-Authenticate: Bearer error="invalid_token"` (antes: 403 em assinatura inválida).
- **Permissões** (`AccessKeyScopeMiddleware`, API): sem `scp` ou `full` → livre. `skills` → nega escrita em
  PluginConfiguration/PluginSettings/UserIntegration/Governance (menos `Governance/hooks`). `read` → só GET/HEAD e, no
  MCP, `tools/list` + ferramentas `ReadOnly = true`. `base` → GET de ReverseEngineering/Knowledge + MCP das
  `BaseAskClaims.Tools`.
- **Canal local e `state` do GitHub** continuam derivados do `Auth:Secret` (runbook da troca cobre).

## Contratos
### Auth (Bearer; base `urlApiAuth`)
- Login (`v2/oauth/login`, `User/Login`, passkey): `object` ganha `apiKey` (`session`) e `apiKeyExpiresAt`.
- `POST user/RefreshToken` → `object` = `{accessToken, refreshToken, apiKey, apiKeyExpiresAt}`.
- `GET v2/integration/key/generate` e `GET User/generate-api-key` → mesmo formato de antes, `apiKey` agora `session`.
- `GET v2/keys` → `{items: AccessKeyDto[]}` (minhas; sem `job`; revogadas/vencidas dos últimos 30 dias).
  `AccessKeyDto = {id, kind, name, scopes[], createdAt, expiresAt, lastUsedAt, lastUsedIp, lastUsedOrigin, revokedAt,
  revokedBy, revokeReason, status: active|expired|revoked, machine, workerId}`.
- `GET v2/keys/options` → `{scopes:[{id,label,description}], dayOptions:[7,30,90], defaultDays, maxDays}`.
- `POST v2/keys {name, scopes[], days}` → `{key: AccessKeyDto, token}` (token só aqui).
- `POST v2/keys/{id}/revoke {reason?}` (dono ou admin) → `AccessKeyDto`; `POST v2/keys/revoke-others {keepId?}` → `{revoked}`.
- `POST v2/keys/session/revoke {apiKey}` (anônimo; a própria chave é a prova) → 204. Usado no "Sair".
- `GET v2/keys/legacy/mine` → `{items:[{kind, origin, lastSeenAt, count, userAgent}]}` (2 dias — o aviso some quando a máquina migra).
- Admin: `GET v2/keys/all?search&kind&status&page&pageSize` → `{items: (AccessKeyDto+userName+fullName)[], total}`;
  `GET v2/keys/legacy?days=14` → `{items:[{userName, fullName, kind, origin, firstSeenAt, lastSeenAt, count, lastIp, userAgent}]}`;
  `GET|PUT v2/keys/settings` → `{legacyKeysUntil, sessionKeyHours, personalKeyDefaultDays, personalKeyMaxDays,
  executorKeyDays, jobKeyMaxHours}`.
### API principal (x-api-key)
- 401 → `{error: missing|invalid|expired|revoked|legacy_disabled|unavailable, message}`.
- `POST ExecutionWorker/register` → `{worker, token}` (token agora `executor`).
- `POST ExecutionWorker/credential/renew` (credencial do executor, antiga ou nova) → `{token, expiresAt}`; a anterior
  vale mais 10 min (`ExecutionWorker.PreviousCredentialId/Until`).
- `POST ExecutionWorker/user-token {requestId?}` → `{token, expiresAt}` (`job`, permissão `skills`; com `requestId`
  vale até `jobKeyMaxHours` e é revogado no `finish`; sem, 1 h — `prmake-agent token`).
- `POST ExecutionWorker/claude-key {previousId?}` → `{id, token, expiresAt}` (`personal` "Claude Code em <máquina>",
  `skills`, `executorKeyDays`; revoga a anterior) — cabeçalho do MCP até a 0131.
- Revogar o executor revoga também as chaves dele (`AccessKeys.WorkerId`).

## Fases
| Fase | O quê | Depende |
|---|---|---|
| B1 | BuildingBlocks: chaveiro, claims/tipos/permissões, fábrica de token, `IAccessKeyRegistry`, handler novo | — |
| B2 | Auth: tabelas + migração, chaveiro, chave `session` no login/refresh, `v2/keys`, JwtBearer pelo chaveiro, achados (código de senha, limite, rotas internas) | B1 (contrato) |
| B3 | API: registro EF + política, executor (emissão/renovação/carência), `user-token`, `claude-key`, caso/Base com `kid`, middleware de permissões, revogação em cascata | B1 |
| B4 | Executor 1.20.0: troca/renovação da credencial, `prmake-agent token`, token por pedido, MCP com `claude-key`, fim do `prmake-token.txt` | B3 (contrato) |
| B5 | Skills: token na ordem env → `prmake-agent token` → arquivo; comando da tela com chave `personal` | B4 (contrato) |
| F1 | Front: chave da sessão, 401 com motivo, Sair revoga/limpa, **Minhas chaves** (+ admin), aviso de chave antiga, Skills com chave `personal`, "Lembrar login" só o usuário | B2/B3 (contrato) |
| Q1 | Testes (auth, API, executor, front) + e2e local (auth + API + front + executor) | tudo |
