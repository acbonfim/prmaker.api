# 0116 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `ChatKey` (`E123~2`, `PRMAKE~3`; `CaseChat.NormalizeCard` aceita só épico/PRMAKE), `CaseThread` + `CaseThreadTitleSource`, migração `CaseThreads0116` (`CaseThreads` + `ExecutionCodeRefs.ConversationKey`), repositório (listar, últimas mensagens, apagar a conversa numa transação) |
| B2 | ✅ | `ListThreadsAsync`/`CreateThreadAsync`/`RenameThreadAsync`/`DeleteThreadAsync`; título da 1ª mensagem e do especialista; `/clear` só leva as fotografias da conversa; contexto da conversa (cabeçalho + chaves); prompt (`ThreadNote`); excluir épico leva todas as conversas e para as respostas |
| B3 | ✅ | token com `caseChat` (`caseCard` segue a chave do caso); guarda só deixa escrever na conversa do token; `prmake_case_*` com a chave do caso vai para a conversa do token; `prmake_case_reply(title)`; fotografia com `ConversationKey`; `PrmakeChatAccessFilter` vale para `PRMAKE~n`; REST `GET/POST CaseChat/{caso}/threads`, `PATCH {conversa}/title`, `DELETE {conversa}`; realtime `threads` (grupo do caso) e `threadDeleted` |
| B4 | ✅ | executor 1.13.1 (`Paths.IsEpicKey` reconhece `E123~2` → pasta da Mesa); skills especialista-de-gestao (regra 16) e especialista-do-prmake (regra 14) |
| F1 | ✅ | front `c95073f` + `fix`: "+" (nova conversa e entra nela), título editável, voltar só com mais de uma conversa, lista (principal fixa "Especialista de gestão/do PRMake", depois pela última interação, prévia, "respondendo…", excluir com confirmação), lembra a conversa aberta, tempo real `threads`/`threadDeleted`; Bancada igual |
| Q1 | ✅ | executionplans 548 · prform 851 · agent 131 · front case-chat 42/42 · `ng build` ok |
| Q2 | ✅ | `.t0116/` (banco `cime0116` no `cime-pg-0112`, API 5116, auth falso 55916). `e2e.py` 31/31: criar (Bancada 400, de outra conversa 400, inexistente 404, PRMAKE só admin), título da mensagem → especialista, pedido/prompt/contexto da conversa, resposta pela chave do caso cai na conversa, token não escreve na principal, fotografia e arquivo com a conversa, ordem pela última interação, título da pessoa, `/clear` da principal não leva fotografia das outras, excluir conversa (principal 400) apaga tudo dela, excluir épico leva as conversas; + fotografias pela chave da conversa (Expandir) e `/cancelar-item` pela conversa (33/33). `e2e/ui.mjs` 10/10 (Chrome headless): +, Novo chat → resumo em tempo real, editar título, voltar/lista/abrir a principal, excluir com confirmação, Bancada sem + |

## Log
- 2026-12-01: spec, plano, B1–B4, F1, Q1, Q2. Achados do front: `/cancelar-item` e Expandir numa conversa a mais (backend mapeia a conversa para o caso).
