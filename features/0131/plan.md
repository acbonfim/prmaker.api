# 0131 — Plano

Pedido (2026-12-11, depois da 0130): "o executor abre uma tela de OAuth no PRMake e a pessoa clica em **Permitir**".
O Claude Code conecta no MCP do PRMake pelo login no navegador (consentimento), sem chave em arquivo. Merge automático
de back+front no fim. Inclui ligar `Auth:RequireInternalKey=true` (pendência da 0130).

Confirmado no Claude Code 2.1.289: `claude mcp add --transport http … --client-id <id> --callback-port <porta>` e
`claude mcp login <nome>` (abre o navegador; `--no-browser` imprime a URL).

## Fluxo
1. Tela (aviso "Autorizar o Claude Code desta máquina" ou Minhas chaves/Skills) → canal local `POST /local/claude/connect`.
2. Executor: `claude mcp remove --scope user prmake` + `claude mcp add --transport http --scope user prmake <api>/mcp
   --client-id prmake-claude-code --callback-port 47631` + `claude mcp login prmake` (abre o navegador).
3. Claude Code descobre o servidor (401 do `/mcp` com `resource_metadata` → `/.well-known/oauth-protected-resource` →
   `/.well-known/oauth-authorization-server`) e abre `GET /oauth/authorize?...` (PKCE S256).
4. API valida cliente/retorno (só loopback) e redireciona para a tela `{FrontUrl}/oauth/consent?req=<ticket assinado, 10 min>`.
5. Tela de consentimento (exige login no PRMake): "O Claude Code desta máquina quer acessar o PRMake como você" +
   permissões (padrão Skills e executor) → **Permitir** / Negar → `POST api/v1/OAuth/consent` → redireciona para
   `http://localhost:47631/callback?code=…&state=…` → "Pronto, pode voltar ao Claude Code".
6. Claude Code troca o código em `POST /oauth/token` (PKCE) → acesso (JWT `kk=claude`, 1 h, `jti` = id da autorização)
   + renovação (aleatória, 30 dias, **rotativa**: reuso da anterior revoga a autorização inteira).
7. `/mcp` aceita `Authorization: Bearer` (sem `x-api-key`). Em Minhas chaves: "Claude Code" (tipo `claude`) com último
   uso e Revogar (derruba acesso e renovação).
8. Falhou/cancelou/5 min sem Permitir: o executor volta o MCP para a chave da máquina (0130) — nada fica quebrado.

## Decisões técnicas
- Autorização = uma linha em `auth.AccessKeys` (tipo `claude`, `ExpiresAt` = validade da renovação, deslizante) +
  colunas novas `ClientId`, `RefreshHash`, `PreviousRefreshHash`, `ClaimsJson` (claims da pessoa no consentimento;
  migração na auth, mapeadas no `AuthenticationContext`). O acesso é JWT do chaveiro conferido no registro como os outros.
- Código de autorização sem tabela: `SignedTicket` de 60 s com nonce; a troca cria a linha com `Id` = nonce → código
  reusado bate na chave primária → `invalid_grant`.
- Clientes: `prmake-claude-code` pré-registrado (público, PKCE obrigatório, retorno `http://localhost|127.0.0.1:<porta>/callback`);
  registro dinâmico (`POST /oauth/register`) devolve `client_id` assinado (sem tabela) só para retornos loopback.
- Base pública: `OAuth:Issuer` (padrão: host da requisição, https fora do localhost); tela: `OAuth:FrontUrl` (padrão
  `GitHub:OAuth:FrontUrl`).

## Contratos
### API (anônimas, fora de `/api`)
- `GET /.well-known/oauth-protected-resource[/mcp]` → `{resource, authorization_servers:[issuer], bearer_methods_supported:["header"], scopes_supported}`.
- `GET /.well-known/oauth-authorization-server` → `{issuer, authorization_endpoint, token_endpoint, registration_endpoint,
  revocation_endpoint, response_types_supported:["code"], grant_types_supported:["authorization_code","refresh_token"],
  code_challenge_methods_supported:["S256"], token_endpoint_auth_methods_supported:["none"], scopes_supported}`.
- `GET /oauth/authorize` → 302 tela (ou 400 texto se cliente/retorno inválidos; outros erros → retorno com `error`).
- `POST /oauth/token` (form) → `{access_token, token_type:"Bearer", expires_in, refresh_token, scope}` / `{error}` 400.
- `POST /oauth/register` (JSON) → `{client_id, client_name, redirect_uris, token_endpoint_auth_method:"none", grant_types, response_types}`.
- `POST /oauth/revoke` (form `token`) → 200 sempre.
### API (tela, x-api-key)
- `GET api/v1/OAuth/consent?req=` → `{clientName, redirectHost, scopes, expiresAt}` / 400 `{error, message}`.
- `POST api/v1/OAuth/consent {req, approve, scopes[]}` → `{redirectUrl}`.
### Executor 1.21.0 (canal local, propósito `claude`)
- `GET /local/claude/status` → `{claudeFound, mcp: "none"|"header"|"oauth", connected, running, step, error}`.
- `POST /local/claude/connect` → `{started}`; acompanha por `GET status` (`running`, `step`: registrando|aguardando-permitir|pronto|erro).
- Doctor "MCP do PRMake": ok com OAuth conectado; aviso "Falta autorizar o Claude Code desta máquina" com cabeçalho/sem MCP.

## Fases
| Fase | O quê |
|---|---|
| B1 | API: descoberta, authorize, consent, token (código/renovação rotativa), register, revoke; Bearer no handler + `resource_metadata`; migração das colunas; `RequireInternalKey=true` |
| B2 | Executor 1.21.0: canal local `claude` (status/connect), registro OAuth + `claude mcp login`, volta para a chave da máquina se não autorizar, doctor |
| F1 | Front: tela `/oauth/consent` (Permitir/Negar), aviso "Autorizar o Claude Code desta máquina" (canal local), Skills sem executor com os 2 comandos |
| Q1 | Testes + e2e (fluxo OAuth completo por script imitando o Claude Code; executor isolado; navegador no consentimento) |
