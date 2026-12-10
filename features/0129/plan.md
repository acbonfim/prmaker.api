# 0129 — plano

| Fase | O quê |
|---|---|
| B1 | `CaseIntent` (cartão do pedido) em `CaseMessages.Intent` (jsonb, migração `Mako0129`); a IA lê `[pedido pelo botão "…"] prompt — a pessoa disse: …` (histórico e `prmake_case_messages`) |
| B2 | `MakoMemoryImport` (comando, orientação, limpeza), `POST Mako/memory/import` (pedido + resposta sem IA), `prmake_mako_memory import`, contexto "Importação de memória em andamento", roteador: resposta colada = standard |
| S1 | skill mako: `references/importar-memoria.md` (resumir → escolha → gravar de uma vez) |
| F1 | `app-case-intent` nas duas conversas; `store.send(..., intent)`; Vamos lá!/Discutir/conferir permissões com cartão |
| F2 | bloco de código da conversa com "Código" + Copiar (`installCodeCopy`); botão Importar memória |
| Q1 | testes: domínio 6, front (markdown + copiar), e2e API 17/17, tela 9/9 |
