# 0123 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `MakoKey` (`MAKO-<id>`, `OwnerKey.IsCard` falso), `MakoProfile/Memory/FeedItem/Task/TaskRun/Connector/DevicePermission`, `MakoCatalog` (tarefas prontas, conectores, permissões, WIQL dos monitores, padrões por perfil), `MakoRouter`; migração `Mako0123` (7 tabelas + `ExecutionRequests.Route`) |
| B2 | ✅ | Conversa: filtro só da dona, toda mensagem chama o Mako, sessão sempre nova, nível do roteador no pedido (`Route`) → modelo/effort no claim (`MakoModel*`/`MakoEffort*`), prompt próprio, contexto enxuto (`MakoApplication.ContextMarkdownAsync`), apresentação nº 1 sem IA, autor "Mako" |
| B3 | ✅ | `MakoController` (estado, tique, feed vivo + cards, tarefas, execuções, sugestões, conectores, memória, permissões, rastreamento, aprovar/mesclar PR só por pessoa support/admin); radar sem IA (`MakoRadar`: WIQL com a integração da pessoa, SLA, esperas, PRs do PRMake com status ao vivo); tique dos executores libera as tarefas do executor |
| B4 | ✅ | MCP `prmake_mako_memory/feed/tasks/task_result/history/permissions/connectors`; escopo do token do Mako = a pessoa (sem trava de card/épico); skill `skills/mako` (+ `references/conectores.md`) |
| B5 | ✅ | Executor 1.16.0: `MAKO-*` na pasta neutra `~/.prmake/mako`, sem repositórios |
| F1 | ⏳ | |
| F2 | ⏳ | |
| Q1 | ⏳ | Unidade back: executionplans 666 (Mako0123 33), prform 991, governança 120, executor 172 |

## Log
- 2026-12-10: pedido (Mako) + adendos (áudio/arquivos/colar; aba Permissões; PRs para revisar com diff/IA/aprovar/mesclar; feed vivo; exemplos do Muse — reuniões pelo calendário, travado aguardando chamado, retorno do cliente; adaptativo por perfil e com ideias próprias). Spec e plano.
- 2026-12-10: B1–B5.
