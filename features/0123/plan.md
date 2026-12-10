# 0123 — plano

| Fase | O quê | Depende |
|---|---|---|
| B1 | Domínio no `ExecutionPlanContext` (schema `execution`): `MakoKey` (`MAKO-<id>`), `MakoProfile`, `MakoMemory`, `MakoFeedItem`, `MakoTask` + `MakoTaskRun`, `MakoConnector`, `MakoPermission`; catálogos no código (`MakoCatalog`: tarefas prontas, conectores, permissões). `OwnerKey.IsCard` falso para `MAKO-*`. Migração `Mako0123` | — |
| B2 | Conversa: `CaseChat/MAKO-*` só do dono (filtro), toda mensagem chama o Mako, **sempre sessão nova** (sem `--resume`), contexto enxuto (`MakoContextBuilder`) em `prmake_case_context`, apresentação nº 1 sem IA, prompt próprio (skill `mako`), roteador de modelo/effort (`MakoRouter`) gravado no pedido (`ExecutionRequest.RouteModel/RouteEffort`) e aplicado no claim | B1 |
| B3 | `MakoController` (`api/v1/Mako`, contrato abaixo): estado do botão, feed (+ cards que a pessoa trata), tarefas (CRUD, executar agora, pular, histórico), sugestões (prontas + do Mako), conectores, memória, permissões, rastreamento (uso agregado de `prform.UsageEvents` + execuções). Tique (0103) dispara as tarefas devidas: radar no servidor (sem IA) ou pedido ao executor | B1 |
| B4 | MCP `prmake_mako_*` (só com o token da conversa do Mako): `memory` (listar/gravar/apagar), `feed_post`, `tasks` (listar/criar/alterar/pausar), `suggest`, `permissions` (ler/gravar as do executor), `history` (mensagens antigas sob demanda), `task_result`. Skill `skills/mako/SKILL.md` | B2, B3 |
| B5 | Executor 1.16.0: chave `MAKO-*` roda na pasta neutra `~/.prmake/mako` (sem repositórios) | B2 |
| F1 | `app-mako-avatar` (SVG 3D, olhos/piscar/virar, estados), `app-mako-launcher` fixo no canto inferior direito em todas as telas (`page-container`), popover que cresce do botão (clip-path) com novidades, conversa rápida e "Abrir na tela" | B3 (contrato) |
| F2 | Tela `auth/mako` (menu lateral, todos): abas Conversa (`app-case-compact` com `cardType='mako'` — áudio, arquivos, colar, `#`, `/`, escolhas), Feed (estilo Muse), Sugestões, Rastreamento, Conectores, Memória, Permissões (Permissions API + registro no servidor) | B3 (contrato) |
| Q1 | Testes de unidade (chave, roteador, catálogo, agenda/recorrência, radar, contexto; front: lógica + launcher) e e2e local (banco isolado, API, front, prints) | todas |

## Estratégia de custo (item 8)

1. **Uma sessão por pedido.** A conversa do Mako nunca retoma a sessão do Claude (`EnqueueSpecialistAsync` não passa
   `SessionId` para `MAKO-*`). A tela mostra a conversa contínua; o executor recebe só o pacote do contexto.
2. **Pacote de contexto** (`prmake_case_context` com `MAKO-*`, ~1–2 mil tokens): perfil (nome, papéis, perfil dev/gestão),
   memórias fixadas (até 12) + as que batem com as palavras do pedido (até 8), tarefas ativas (títulos e próxima
   execução), conectores e permissões disponíveis, as últimas 6 mensagens (cortadas em 400 caracteres) e as mensagens novas
   inteiras. Mais antigo só por `prmake_mako_history`.
3. **Roteador no servidor, sem IA** (`MakoRouter.Route(texto, deep, anexos)`):
   - `light` → `haiku` / `low`: saudação, obrigado, lembrete simples, pergunta curta (≤ 140 caracteres, sem verbo de ação).
   - `standard` → `sonnet` / `low`: ação no PRMake (criar item, agendar, mover, comentar, abrir PR), consulta à Base/ER,
     anexos/áudio, perguntas médias.
   - `heavy` → `sonnet` / `medium`: relatório, análise, "investigue", planejamento, texto longo (> 1.200 caracteres).
   - `deep` (botão "a fundo") → `opus` / `high`.
   Tarefa agendada grava o próprio nível (padrão `standard`; monitores do radar não chamam IA).
   Modelos por nível configuráveis em "Skills Configurations" (`MakoModelLight|Standard|Heavy|Deep`, `MakoEffort*`).
4. **Radar determinístico**: as tarefas prontas de monitoramento rodam no servidor (WIQL no DevOps com a integração da
   pessoa) e só geram aviso no feed quando há achado novo (assinatura do achado guardada na tarefa → não repete).
5. **Aprendizado diário** = tarefa pronta "Aprender com o meu dia" (`light`): o servidor manda o uso agregado do dia
   (telas, ações, cards) e o Mako grava no máximo 5 memórias de uma frase.

## Contrato da API (B3 → F1/F2)

Base `api/v1/Mako` (autenticado, a própria pessoa — nada de outra pessoa):

- `GET Mako/state` → `{ key, unread, feedUnread, suggestionsOpen, working, executorOnline, lastMessageAt, profile: { name, roles, perfil } }`
- `GET Mako/feed?take=40&before=` → `MakoFeedItem[]` `{ id, kind (notice|reminder|suggestion|task-run|card|insight), icon, title, body, card, link, widget, liked, readAt, createdAt, taskId, runId }` — `widget`: `{ type: countdown|card|run|list, ... }`
- `GET Mako/feed/cards` → cards que a pessoa trata (itens de trabalho/planos ativos dela): `[{ card, title, type, state, situation, sla, updatedAt, nextStep }]`
- `POST Mako/feed/{id}/like` `{ liked }`, `POST Mako/feed/read` `{ ids? }` (sem ids = tudo), `DELETE Mako/feed/{id}`
- `GET Mako/tasks` → `MakoTask[]` `{ id, title, instruction, kind (once|recurring|monitor), schedule: { at, every (daily|weekdays|weekly|hours), time, weekdays, hours }, level, enabled, nextRunAt, lastRunAt, lastStatus, templateKey, runs }`
- `POST Mako/tasks` / `PUT Mako/tasks/{id}` `{ title, instruction, kind, schedule, level, enabled }`; `DELETE Mako/tasks/{id}`
- `POST Mako/tasks/{id}/run` (agora), `POST Mako/tasks/{id}/skip` (pula a próxima)
- `GET Mako/runs?taskId=&take=50` → `[{ id, taskId, taskTitle, startedAt, finishedAt, status, summary, model, costUsd, requestId, findings }]`
- `GET Mako/suggestions` → `{ templates: [{ key, icon, title, description, kind, schedule, level, roles, active, taskId }], suggestions: MakoFeedItem[] (kind=suggestion, abertas) }`
- `POST Mako/suggestions/templates/{key}` (ativar) → `MakoTask`; `POST Mako/suggestions/{id}/accept` / `dismiss`
- `GET Mako/connectors` → `[{ key, name, icon, description, enabled, status (off|on|needs-permission|unavailable), needs: [permission], lastUsedAt }]`; `PUT Mako/connectors/{key}` `{ enabled }`
- `GET Mako/memory` → `[{ id, text, kind (preference|routine|responsibility|fact), pinned, source (person|mako|daily), createdAt, updatedAt }]`; `POST`/`PUT Mako/memory/{id}` `{ text, kind, pinned }`; `DELETE Mako/memory/{id}`
- `GET Mako/permissions` → `{ catalog: [{ key, name, icon, scope (browser|machine), description }], devices: [{ device, scope, label, permissions: [{ key, state (granted|denied|prompt|unavailable), changedAt }], seenAt }] }`; `PUT Mako/permissions` `{ device, scope, label, permissions: [{ key, state }] }`
- `GET Mako/tracking?days=7` → `{ days: [{ day, screens: [{ screen, minutes }], actions: [{ name, count }], cards: [card] }], runs: [...últimas], tasks: [...ativas] }`
- Conversa: `CaseChat/MAKO-<id>` (mesmos endpoints do especialista). A chave vem em `GET Mako/state`.

Realtime: grupo `execplan:MAKO-<id>` (eventos da conversa, como hoje) + evento `makoUpdated` `{ key, what: feed|tasks|memory|state }` no mesmo grupo.
