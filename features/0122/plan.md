# 0122 — plano

| Fase | O quê | Depende |
|---|---|---|
| B1 | `prform."TeamsGroups"`, `prform."TeamsMessageTemplates"`, `prform."TeamsMessageLogs"` + migração com as sugestões (grupos e modelos). `TeamsGroupService` (CRUD com dono/admin, URL só para quem edita, disponível = ativo + URL válida, envio por grupo com Adaptive Card, modelo/sem modelo, variáveis, teste, histórico). `TeamsGroupsController` (contrato abaixo). Chaves `ApprovalAutoEnabled`/`ApprovalGroupId` no "Teams Configurations" (tipo novo `teams-group` no catálogo, seção **teams**). `POST Teams/approval` com `groupId` (padrão = grupo das Configurações; sem grupo = Workflow pessoal) | — |
| B2 | Sub-tarefa `teams-message` executada pelo servidor (`ITeamsTaskSender` no host): roda quando chega a vez (depois de concluir/pular a anterior, no Executar, agendamento, recorrência, Tentar de novo); item só com mensagens não vai ao executor; espelho do plano conclui a etapa. Regra `WorkItemTeamsApprovalRule` (depois de cada `pr`/`pr-*` → "Pedir aprovação no Teams", etapa `aprovacao-teams-*`), ligada pela configuração. `PATCH WorkItems/tasks/{n}/teams`. Apagar grupo recusa com sub-tarefa aberta/recorrente/grupo do automático. Kind + Ferramenta "Enviar mensagem no Teams" semeados; inputs `teams-group`/`teams-template` | B1 |
| B3 | MCP `prmake_teams_groups` (leitura) e `prmake_teams_send` (ação, confirmação); `KnownFlows` com `aprovacao-teams-*` depois de `pr-*`; skills: executar-item-de-trabalho (kind do servidor), especialista-do-caso / de-gestao (picklist de grupo, envio, agendar, recorrente), analisar-bug/us (etapa automática) | B2 |
| F1 | Tela **Grupos do Teams** (`auth/teams-groups`, menu lateral, todos): abas Grupos (lista, status, criar/editar/remover com motivo do 409, testar), Modelos (CRUD, prévia, variáveis, grupos ligados, modelo do sistema → Configurações), Envios (histórico) | B1 (contrato) |
| F2 | Configurações → seção Teams: editor `teams-group` (combobox com autocomplete só dos disponíveis) + bloco do envio automático; Bancada: kind `teams-message` (pickers de grupo/modelo, prévia), troca de grupo na sub-tarefa (aberta/falha) e Tentar de novo; botão "Pedir aprovação no Teams" com escolha do grupo | B1, B2 (contrato) |
| Q1 | Testes de unidade (domínio, regra, serviço, catálogo, front) + e2e local (banco isolado, webhook falso no lugar do Teams) | todas |

## Contrato da API (B1/B2 → F1/F2)

Base `api/v1/TeamsGroups` (autenticado, qualquer papel):

- `GET TeamsGroups?all=true|false` → `TeamsGroup[]` (sem `all`: só os disponíveis, para as escolhas)
  - `TeamsGroup { id, name, description, active, configured, available, suggested, webhookMasked, webhookUrl (só canEdit), defaultTemplateId, defaultTemplateName, canEdit, createdByName, createdAt, updatedByName, updatedAt, lastSentAt, lastError, openTasks, approvalDefault }`
- `POST TeamsGroups` / `PUT TeamsGroups/{id}` com `{ name, description, webhookUrl (null/"" no PUT = mantém), active, defaultTemplateId }` → `TeamsGroup` (400 `{error}`)
- `DELETE TeamsGroups/{id}` → 204; 409 `{ error, blockers: [{ card, itemNumber, taskNumber, title, status, scheduledAt, recurring }] }`; 403 sem permissão
- `POST TeamsGroups/{id}/test` → `{ sent, groupName }`
- `GET TeamsGroups/templates?all=true|false&groupId=` → `TeamsTemplate[]` (o `pr-approval` do sistema vem com `system: true`, `id: null`)
  - `TeamsTemplate { id, key, name, description, title, body, buttonText, buttonUrl, titleColor, active, suggested, system, groupIds, canEdit, createdByName, updatedAt }`
- `POST/PUT/DELETE TeamsGroups/templates[/{id}]` com `{ name, description, title, body, buttonText, buttonUrl, titleColor, active, groupIds }`
- `GET TeamsGroups/variables` → `[{ key, description }]`
- `POST TeamsGroups/preview { templateId?, title?, body?, buttonText?, buttonUrl?, titleColor?, message?, card? }` → `{ title, body, buttonText, buttonUrl, titleColor }`
- `POST TeamsGroups/send { groupId, templateId?, title?, message?, card? }` → `{ sent, groupName }`
- `GET TeamsGroups/log?groupId=&card=&take=50` → `[{ id, groupId, groupName, templateName, title, card, itemNumber, taskNumber, sentByName, sentAt, success, error }]`

Aprovação (0007): `GET Teams/status` ganha `{ approvalGroupId, approvalGroupName, groupsAvailable }`; `POST Teams/approval { cardNumber, pullRequestGithubId, groupId? }`.

Itens de trabalho: kind `teams-message`, params `group` (id), `groupName`, `template` (id, `pr-approval` ou vazio), `title`, `message`, `pr` (`#n` da sub-tarefa do PR, no automático). Inputs do catálogo: `teams-group`, `teams-template`. `PATCH WorkItems/tasks/{n}/teams { group, template?, title?, message? }` → `WorkItem` (sub-tarefa pendente, pausada, agendada, aguardando ou com falha). Saída da sub-tarefa enviada: `output.teams = { groupId, groupName, sentAt, prs: [{ number, url }] }`.

Configurações: seção `teams`; chaves `ApprovalAutoEnabled` (bool, padrão true) e `ApprovalGroupId` (tipo `teams-group`) no plugin "Teams Configurations", com as chaves do layout do pedido de aprovação (`MessageTitle`, `MessageBody`, `ButtonText`, `TitleColor`, `IncludeDescription`, `DescriptionMaxLength`, `GroupName`).
