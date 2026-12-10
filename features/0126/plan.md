# 0126 — plano

| Fase | O quê |
|---|---|
| B1 | `MakoAgenda` (normalizar, diferença, 1 h antes, textos), estado em `MakoConnectors.State` (jsonb, migração `Mako0126`) |
| B2 | `MakoApplication.SyncAgendaAsync`/`MachineConfigAsync`/`ReleaseAgendaRemindersAsync` (no tique dos executores) |
| B3 | `ExecutionWorker/mako` e `ExecutionWorker/mako/agenda` (credencial do executor) |
| E1 | executor 1.19.0: `AgendaWatch` a cada 5 min (`AGENDA_NOWAIT=1 agenda.sh 7`, hash, reenvio 30 min) |
| S1 | scripts com `id` por ocorrência + modo sem aviso; skill/conectores |
| F1 | cartão do Calendário com a linha da agenda ao vivo |
| Q1 | testes (domínio 7, executor 5, skill 7) + e2e da API 17/17 |
