# Status 0109

- Branch: `feature/0109` (prform.api-0109 e prform-app-0109), a partir de origin/master (depois da 0108).
- Executor: **1.11.0** (propósito `credentials` no canal local).
- Migração: `SeedAccesses0109` (DefaultContext, só dados; snapshot sem mudança).
- Merge: autorizado previamente pelo usuário (back e front juntos).

| Fase | Estado | Notas |
|---|---|---|
| E1 — executor | ✅ | `CredentialsLocal` (`/local/credentials/*`): lista sem senha (só `hasPassword`), salvar/editar (senha vazia mantém; renomear mantém a senha), remover, testar; arquivos do terminal com `SQLSERVER_CREDENTIALS`/`PRMAKE_ENV_CREDENTIALS`, temporário na mesma pasta já com 600 + rename, JSON inválido → 409 sem tocar, campos desconhecidos preservados; detalhe dos testes sem a senha; log só com alias/ambiente; 1.10.0 → 1.11.0 |
| E2 — guard | ✅ | `Read/Edit(~/.claude/sqlserver-credentials.json)` negados nos três perfis + regex no `prmake-agent guard` (lista sem senha: `db-credentials list`); `PRMAKE_ENV_CREDENTIALS` no serviço; doctor cita Meus acessos |
| S1 — skills | ✅ | `env.sh login-check` + `env_browser.py check` (perfil limpo apagado no fim; 0 ok · 3 recusado · 4 sem senha · 6 sem rede · 7 fora do ar); chave exata do ambiente vence o host; mensagens de falta/recusa de senha (sql-query, env.sh, env_browser, prmake-skills, prmake-plan contexto, ER, SKILL.md) e a espera da sub-tarefa apontam **PRMake → Meus acessos** + comando do terminal; `db_host` com `SQLSERVER_CREDENTIALS` |
| B1 — API | ✅ | `DatabaseServers` (Table: alias, label, hosts) + catálogo 0086; `GET Skills/accesses` (ambientes + aliases da configuração, dos ambientes, corporativo e referência da ER) |
| F1 — front | ✅ | `app-accesses-dialog` (menu do perfil → Meus acessos), `AccessesService`, `accesses.logic` (+ spec); sem executor / permissão negada / executor antigo / executor de outra pessoa; Primeiros passos (bancos) e Skills do Claude apontam para Meus acessos |
| Q1 — unidade | ✅ | executor 102 (26 novos: arquivos do terminal, 600, atômico, senha só de escrita, resposta/log sem senha, testes pelos scripts com códigos, servidor HTTP real com CORS/preflight/token, guard) · prform 762 (5 novos) · executionplans 481 · governance 86 · knowledge 244 · SkillTests 123 (4 novos) · specs do front 7 (3 novas) · `ng build --configuration development` ok |
| Q2 — e2e | ✅ | `.t0109/`: Postgres 18 isolado (55409), auth falso, API; migração 2x (preserva valor do admin, acrescenta onde falta) e down; harness com LiveView+LocalChannel+CredentialsLocal+PrmakeClient reais e os scripts reais das skills em HOME temporário: 22/22 (token de outra pessoa/propósito recusado na API, terminal × tela nos mesmos arquivos, login real num ambiente falso: ok/recusado/fora do ar/sem rede, `db-credentials` sem TTY cita Meus acessos, log sem senha); SQL Server 2022 em docker: SELECT 1 ok e senha errada = auth; tela no Chrome headless (listar, cadastrar com host da configuração, salvar e testar, testar ambiente, editar com senha vazia, sem executor) |

## Decisões

- Propósito do token local: `credentials` (rotas `/local/credentials/*`); tudo POST/GET (o servidor local só aceita esses dois).
- Cadastrar um alias/ambiente que já existe pela tela → 409 (a tela edita o existente); o terminal continua sobrescrevendo como antes.
- Teste de ambiente num perfil novo do navegador (não reaproveita a sessão logada, senão "ja logado" esconderia senha errada) e apagado no fim.
- `DatabaseServers` só com nomes/hosts — senha nunca no PRMake. Bancos dos ambientes e o corporativo entram sozinhos na lista.
- Caminho dos arquivos = o dos scripts (`$HOME/.claude`, ou as variáveis), não o `CLAUDE_CONFIG_DIR`.

## Pendências (fora do código)

- Primeiro uso real numa máquina com o executor 1.11.0 (autoatualização) e com a VPN (bancos reais) — não testável aqui sem as credenciais reais.

## Log

- 2026-11-29 — feature implementada e testada (unidade + e2e local + SQL Server em docker + tela). PRs abertos e mesclados (back e front juntos).
