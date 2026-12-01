# 0114 — plano

Base: agendamento da 0103 (o `ScheduledAt` do item + o tique nos sinais de vida do executor). A recorrência é do **item
avulso**; a próxima execução é o próprio `ScheduledAt`.

## Decisões
- **Status `recurring`** (laranja, ícone `repeat`): o item recorrente fica assim entre as execuções. Execução rodando =
  `queued/running/waiting` como qualquer item; com falha = `failed` (vermelho) e a recorrência **segue** (a próxima roda).
- **Regra** (`WorkRecurrence`): `minute|hour|day|week|month`, "a cada N", dias da semana (semana; dia útil = seg–sex), fim
  por data (`until`) ou por número de execuções (`maxRuns`). Ocorrências saem da âncora (1ª execução) sem acumular
  atraso; dia/semana/mês no calendário de Brasília mantendo a hora; mês curto → último dia. Mínimo 5 minutos.
- **Execução** = as sub-tarefas recomeçam pendentes e limpas; ao terminar vira uma linha em `execution.WorkItemRuns`
  (status, horário previsto, início/fim, quem, resumo e o resultado de cada sub-tarefa). A em andamento fica no item
  (`RunStartedAt`…). A tabela só recebe inserts — o item não carrega o histórico (listas leves, 0070).
- **Tique**: item recorrente vencido → começa a execução (a próxima já é marcada) ou, se a anterior ainda roda/espera
  alguém, a ocorrência fica **pulada** no histórico. Executor desligado por horas: não recupera as perdidas.
- **Executar agora** roda uma vez sem mexer na próxima; **cancelar a próxima** (`skip-next`) pula só ela; **encerrar**
  (`stop`) para de vez — parado, o item fecha como item comum (concluído; pendente se nunca rodou).
- O agendamento comum (0103) não mexe no recorrente (set/park/clear recusados com a explicação).
- **Onde se cria**: Bancada — novo item à mão ("Iniciar: Recorrente…") e Ferramentas (Iniciar: agendar/recorrente);
  MCP só na **Mesa de gestão** (card `E<n>`, especialista de gestão). Item do plano nunca repete.
- Timeline: na criação, ao cancelar a próxima e ao encerrar — nada a cada execução.

## Fases
| Fase | O quê |
|---|---|
| B1 | Domínio: `WorkRecurrence`, `WorkItem.Recurrence` (SetRecurrence, BeginRun, SkipOccurrence, SkipNext, StopRecurrence, AbortRun, SettleRun), `WorkItemRun`, status `recurring`, `ResetForRun` |
| B2 | Infra: colunas no `WorkItems`, tabela `WorkItemRuns`, migração `WorkItemRecurrence0114`, tique inclui recorrentes |
| B3 | Aplicação/REST: create/from-template com `recurrence`, `POST WorkItems/{n}/recurrence`, `GET WorkItems/{n}/runs`, execute/tique |
| B4 | MCP: `recurrence` no `prmake_work_item_create`/`prmake_tool_run` (só épico), `prmake_work_recurrence` (history/skip-next/stop/set); skills especialista-de-gestao, executar-item-de-trabalho, README |
| F1 | Modelo/serviço, `app-work-recurrence-field` (editor e Ferramentas), `app-work-runs-dialog`, botões na lista e no modal do item |
| Q1 | Unidade (back 22 novos, front 6 novos) + e2e `.t0114` (API, tique, MCP, tela, Ferramentas, migração down/up) |
