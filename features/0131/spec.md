# 0131 — Login do PRMake no Claude Code pelo navegador

Pedido (2026-12-11): o Claude Code conecta no PRMake (MCP) entrando com a conta do PRMake no navegador, sem api-key
em arquivo. Depende da 0130 (registro de chaves, tipo `claude`, permissões, 401 com `WWW-Authenticate`).

## Desenho
- O PRMake vira o servidor de autorização do próprio MCP (OAuth 2.1, código de autorização + PKCE, conforme a
  especificação de autorização do MCP):
  - `/.well-known/oauth-protected-resource` (recurso `/mcp`) e `/.well-known/oauth-authorization-server`;
  - `GET /oauth/authorize` → tela do PRMake (login com senha ou biometria) → **tela de consentimento** com as permissões
    (as mesmas da 0130, padrão `skills`) e o nome da máquina;
  - `POST /oauth/token` (código → acesso 1 h + renovação 30 dias, renovação **rotativa**: a usada morre; reuso de uma
    usada revoga a família inteira);
  - `POST /oauth/revoke`; registro dinâmico de cliente (RFC 7591) só para clientes de retorno em `localhost`.
- Cliente pré-registrado `prmake-claude-code` (público, sem segredo), retorno em `http://localhost:<porta fixa>/callback`.
  O executor (0132) cadastra com
  `claude mcp add --transport http --scope user prmake <api>/mcp --client-id prmake-claude-code --callback-port <porta>`
  e dispara `claude mcp login prmake` (abre o navegador). Sem executor: a tela mostra esses dois comandos.
- `/mcp` aceita `Authorization: Bearer` (token `claude`) além do `x-api-key` (executor, caso, Base); sem token → 401
  com `WWW-Authenticate: Bearer resource_metadata=...`.
- Cada autorização aparece em **Minhas chaves** como "Claude Code em <máquina>" (último uso, revogar).

## A confirmar na implementação
- Comportamento exato do Claude Code atual com `--client-id`/`--callback-port` e `claude mcp login` (testar com o
  binário real, como no e2e da 0128).
- Telas do MCP fora do Claude Code (claude.ai/Desktop) ficam para quando houver aprovação do admin (conector da org).
