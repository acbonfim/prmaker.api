# 0124 — plano

| Fase | O quê | Depende |
|---|---|---|
| B1 | `POST ExecutionQueue/{id}/draft` (credencial do executor, pedido de especialista ativo dele) → tempo real `caseChatUpdated` `draft` { requestId, text, done }, nada gravado | — |
| B2 | Mako: esperas sem item encerrado nem card fechado no DevOps; PRs só com status ao vivo do GitHub (sem resposta → a execução falha, o feed fica); filtro de autores (`MakoTasks.Options`, `PUT Mako/tasks/{id}/options`, `GET Mako/prs/authors`); consumo (`GET Mako/usage`, `GET Mako/usage/all` admin); conector ligado já age (Calendário roda "Preparar minhas reuniões"); migração `Mako0124` | — |
| B3 | Executor 1.18.0: especialista com `--include-partial-messages`, `ReplyDraft` lê o `text` do `prmake_case_reply` no JSON parcial e manda a cada ~0,7 s | B1 |
| B4 | Skill `mako`: "como você funciona" (máquina da pessoa, sem OAuth), `scripts/agenda.sh` (recorrentes expandidos, `agenda_expand.py` testado), `scripts/mail.sh` (app Mail no Mac, Outlook no Windows) | — |
| F1 | `app-case-live` (balão com passos/tempo/fila e o texto chegando com cursor) na conversa compacta e na grande; store guarda o rascunho e tira quando a resposta gravada chega | B1 |
| F2 | `card #N`/`AB#N` → link de card (modal do card); feed com a diretiva de refs (item → popover); botões dos cartões abrem modal; autor no cartão do PR | — |
| F3 | Mako: cabeçalho único (cartão arredondado com as abas segmentadas), visão expandida (painel com as abas, "Ir para a tela"), aba Consumo, de quem receber os PRs, notificações do sistema, Governança → Mako | B2 |
| Q1 | Unidade + e2e (banco `cime0124`, API 5124, GitHub falso 55919, front 4224) | todas |
