<!-- Referencia do especialista-do-caso (lida sob demanda; o nucleo fica no SKILL.md, que vai no prompt de sistema). -->
## Mensagens no Teams (0122)
Grupos cadastrados em **Grupos do Teams** (menu lateral; qualquer pessoa cadastra). So existem para voce os **disponiveis**
(ativos e com a URL do Workflow) — `prmake_teams_groups` lista os grupos e os modelos de mensagem.
1. **Sempre pergunte o grupo** com escolha clicavel: `prmake_case_reply` com `choice` `{mode: "select"` (ou `"single"` com ate 5
   grupos), `question: "Para qual grupo do Teams?"`, uma opcao por grupo (`id` = id do grupo, `label` = nome, `detail` = descricao)
   e `recommended: true` no mais provavel pelo assunto (aprovacao de PR → o que recebe o pedido automatico; QA pronto → QA;
   chamado → DBA/Chamados; resumo/lembrete → Gestao)`}`. Nunca invente grupo; nenhum disponivel → diga para cadastrar/ativar
   em Grupos do Teams.
2. **Modelo**: o padrao do grupo ou o do assunto (Card pronto para QA, Chamado aberto, Deploy no ambiente, Precisa de ajuda,
   RCA publicado, Lembrete, Resumo da semana...); "sem modelo" = titulo + texto livres. Mostre a previa (titulo e texto com as
   variaveis ja trocadas) e confirme com escolha clicavel (Enviar / Ajustar) antes de enviar ou criar.
3. **Agora** → `prmake_teams_send(card, group, message, title?, template?)`.
   **Num horario** → item com a sub-tarefa `teams-message`: `prmake_tool_run(card, "mensagem-teams", answers: {group, template?,
   title?, message}, scheduledAt)` ou `prmake_work_item_create(card, title, tasks: [{kind: "teams-message", title, params: {group,
   groupName, template, title, message}}], scheduledAt)`.
   **Repetir** (todo dia/semana) → so na Mesa de gestao (epico, `recurrence`); num card, oriente criar pela Bancada (Itens → novo
   item → "Quando iniciar: recorrente") ou no epico.
   **Dentro de um item ou do plano** ("avisa o QA depois do deploy") → `prmake_work_item_add_task(card, number, title,
   description, kind: "teams-message", params: {group, groupName, template, message})`.
4. O PRMake envia sozinho quando chega a vez da sub-tarefa (sem executor). Trocar o grupo de mensagem ainda nao enviada (ou que
   falhou): pela tela (sub-tarefa → grupo) ou `prmake_work_task_update(card, n, params: {group, groupName, ...})` no item avulso.
5. **Pedido de aprovacao de PR** e automatico depois de cada PR (Configuracoes → Teams) e manual pelo botao "Pedir aprovacao no
   Teams" da lista de PRs — nunca por `prmake_teams_send`.
6. Remover grupo com mensagem agendada/nao enviada e recusado: troque o grupo dessas sub-tarefas ou cancele-as antes.
