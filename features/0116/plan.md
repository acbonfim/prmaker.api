# 0116 — plano

## Decisões
- **Chave da conversa** (`ChatKey`): a principal continua `E123` / `PRMAKE`; as extras são `E123~2`, `PRMAKE~3`. Ela vai
  como `CardNumber` nas tabelas da conversa (mensagens, arquivos, pontos, propostas, ações, leitores, estado/sessão do
  Claude) e no pedido do especialista — cada conversa tem a sua sessão do Claude. Só épico e PRMAKE aceitam sufixo (a
  Bancada não). `OwnerKey.IsCard` e os pontos que decidem épico/PRMAKE usam a chave do caso (`ChatKey.CaseOf`).
- **Registro** `CaseThreads` (caso, número, título, origem do título, quem criou, última interação). A principal não tem
  linha: fica fixa no topo da lista.
- **Título**: "Novo chat" → na 1ª mensagem da pessoa, um resumo curto do texto (sem IA); o especialista pode melhorar na
  1ª resposta (`prmake_case_reply(title)`); a pessoa edita quando quiser (aí ninguém mais muda).
- **Token do caso**: claim `caseCard` = chave do caso (épico/PRMAKE — os escopos de hoje seguem iguais) + claim `caseChat` =
  conversa. O guarda só deixa o especialista escrever na própria conversa; `prmake_case_*` com a chave do caso vai para a
  conversa do token.
- **Fotografias**: ficam no caso (como na 0115) com `ConversationKey` = a conversa que as gravou. Limpar/excluir a conversa
  apaga as dela (as promovidas por item ficam).
- **Excluir conversa** extra: para a resposta em andamento e apaga mensagens, arquivos, pontos, propostas, ações, leitores,
  estado e as fotografias da conversa. Itens de trabalho são do caso e ficam. A principal não se exclui (só `/clear`).
  Excluir o épico leva todas as conversas.
- **Executor**: `Paths.IsEpicKey` reconhece `E123~2` (pasta neutra da Mesa) — versão 1.13.1.

## Fases
| Fase | O quê |
|---|---|
| B1 | `ChatKey`, `CaseThread` + migração (`CaseThreads`, `ExecutionCodeRefs.ConversationKey`), repositório |
| B2 | Aplicação: listar/criar/renomear/excluir, título automático, última interação, `/clear` e exclusão do épico por conversa, contexto/prompt da conversa |
| B3 | Token (`caseChat`), guarda, MCP (`prmake_case_*` na conversa do token, `title` no reply), fotografia com a conversa, filtro do PRMAKE, REST `CaseChat/{caso}/threads` |
| B4 | Executor 1.13.1, skills (especialista-de-gestao, especialista-do-prmake) |
| F1 | Front: "+", título editável, voltar (só com mais de uma conversa), lista (principal fixa, mais recente primeiro), excluir |
| Q1/Q2 | Unidade + e2e local |
