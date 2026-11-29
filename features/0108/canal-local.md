# Canal seguro tela ↔ executor local (0108; base da 0109)

O executor (`prmake-agent`) já tinha um servidor HTTP só em `127.0.0.1:47615` (tela ao vivo, 0095). A 0108 acrescenta
as rotas `/local/*`, genéricas, para a tela pedir ações à máquina de quem está usando o PRMake **sem** que segredo passe
pelo navegador.

## Fluxo

```
tela (app.softhouse.app.br)          API (api.softhouse.app.br)                 executor (127.0.0.1:47615)
  │ POST ExecutionWorker/local-token {purpose:"github"}  (api-key da pessoa)
  │ ◄── {token, expiresAt (5 min)}
  │ GET/POST /local/github/status ─────────── X-PRMake-Local-Token: <token> ───────────►│
  │                                       ◄── POST ExecutionWorker/local-token/verify ──│ (credencial DO EXECUTOR)
  │                                       ──► 200 só se token.usuário == dono do executor e o propósito confere
  │ ◄──────────────────────────────────────────────── resposta da ação (sem segredo) ───│
```

- **Token local** (`LocalChannelTokens`): `SignedTicket` (HMAC-SHA256 com chave derivada do `Auth:Secret`, rótulo
  `local-channel`) com usuário, propósito, validade (5 min) e nonce. Sem estado no servidor (vale em qualquer instância).
  Só a api-key da pessoa emite (a credencial de um executor recebe 403).
- **Conferência** (`POST ExecutionWorker/local-token/verify {token, purpose}`): só com a credencial do executor; o token
  precisa ser do **dono** do executor (regra 78723) e do mesmo propósito. O executor guarda o "aceito" até o token vencer e
  o "recusado" por 30 s.
- **Origem**: só `liveViewOrigins` (config do executor; padrão `https://app.softhouse.app.br` e `http://localhost:4200`),
  Host `127.0.0.1`/`localhost` (contra DNS rebinding), preflight com `Access-Control-Allow-Private-Network: true`
  (Chrome 142+: permissão "Local Network Access", pedida uma vez).
- **Nada sensível** em resposta ou log do executor.

## Rotas

| Rota | Token | Resposta |
|---|---|---|
| `GET /local/hello` | não | `{worker, version, protocol: 1, features: ["github", …]}` — 404 = executor anterior à 0108 |
| `GET\|POST /local/{propósito}/{ação}` | `X-PRMake-Local-Token` do propósito | JSON da ação; `401` sem token, `403` recusado, `404` desconhecido, `{error}` nos erros |

### Propósito `github` (0108)

| Ação | O que faz |
|---|---|
| `GET status` | `{installed, version, loggedIn, login, loginFlow?}` do `gh` desta máquina (token nunca sai) |
| `POST use` | lê `gh auth token` e entrega **direto à API** (`POST ExecutionWorker/github-token {token, localToken}`); a tela recebe só o resultado (login, acesso à organização) |
| `POST login` | só com o gh **não** logado: `gh auth login --web` não interativo (não configura o git) → `{state, code, url}` |
| `GET login` | acompanha o login (`waiting` → `done`/`failed`) |

## Como acrescentar um propósito (ex.: 0109 "Meus acessos")

1. Executor: classe que implementa `ILocalFeature` (`Purpose` = nome do propósito; `HandleAsync(LocalRequest)` devolve
   `LocalResponse.Json(...)`), registrada no `Runner` (`new LocalChannel([new GitHubLocal(client), new …], client, …)`).
   Suba a `<Version>` do executor.
2. API: nada a mudar no canal — o propósito é só um nome (`^[a-z][a-z0-9-]{1,31}$`). Se a ação precisar gravar algo no
   PRMake, crie um endpoint do executor (rota `ExecutionWorker/...`, liberada para a credencial dele) que receba também o
   `localToken` e confira com `RequireLocalTicket` (como o `github-token`).
3. Front: `LocalExecutorService.call(purpose, method, action, body)` — pede/renova o token sozinho; `hello()` diz se o
   executor está aqui e se já conhece o propósito (`features`).

### Propósito `credentials` (0109 — Meus acessos)

Senhas de banco e de ambiente **só nesta máquina**, nos mesmos arquivos do terminal (`~/.claude/sqlserver-credentials.json`
ou `SQLSERVER_CREDENTIALS`; `~/.claude/solvace-env-credentials.json` ou `PRMAKE_ENV_CREDENTIALS`), gravação atômica com 600.
A senha só entra (da tela para o executor); nunca volta, nunca vai à API nem ao log.

| Ação | O que faz |
|---|---|
| `GET list` | `{machine, databases: {file, exists, valid, mode, restricted, items: [{alias, hosts, user, hasPassword}]}, environments: {…, items: [{env, url, user, hasPassword, savedAt}]}, tools}` |
| `POST databases/save` | `{alias, originalAlias?, hosts, user, password?}` — senha vazia/ausente mantém a atual; alias novo repetido → 409 |
| `POST databases/remove` | `{alias}` |
| `POST databases/test` | `sql-query.sh --host <alias> -d master --ping` → `{result: ok\|network\|auth\|missing\|unavailable\|error, message, detail?}` (detalhe sem a senha) |
| `POST environments/save` | `{env?, url, user, originalEnv?, originalUser?, password?}` — usuário em minúsculas, `savedAt` quando a senha muda |
| `POST environments/remove` | `{env, user}` |
| `POST environments/test` | `env.sh login-check <env> <user> --url <url>` (perfil limpo) → `ok\|auth\|network\|down\|missing\|unavailable\|error` |

### Propósito `repos` (0110 — Repositórios gerenciados)

Tela **Meus executores → Repositórios** da máquina em que o PRMake está aberto. O executor clona sozinho (clone parcial em
`~/.prmake/repos`, `source: "managed"`) o que falta no mapa; o clone da pessoa sempre vence.

| Ação | O que faz |
|---|---|
| `GET list` | `{machine, root, owner, canClone, items: [{name, path, kind, source, managed, exists, branch, fetchedAt, error}], ambiguous, missing, cloning, failed, suggestions, patterns}` |
| `POST clone` | `{repo}` — clona agora em segundo plano → `{state: mapped\|done\|cloning\|ambiguous\|refused\|failed, repo, path, message}`; já mapeado (clone da pessoa) = nada a fazer |
| `POST fetch` | `{repo}` — só gerenciado (`409` para o clone da pessoa) → `{ok, message, fetchedAt}` |
| `POST choose` | `{repo, path}` — escolhe o clone de trabalho quando há dois; só entre as pastas que a busca achou (`repos set` das skills) |
