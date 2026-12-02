# 0117 — plano

## Decisões
- **Tratamento do card** = plano **ou** itens de trabalho que fazem a solução. Item de tratamento: não é espelho de plano,
  não foi descartado (falhou/cancelado/desfeito) e o tipo é `fix`, `implementation`, `adjustment`, `data`, `ticket`,
  `pull-request` ou `closing` (investigação, texto, revisão, validação e reprodução não contam). A mesma regra no back
  (`CardHandlingRules`) e no front.
- **Começo do tratamento sem plano** fica registrado em `CardHandlings` (um por card): quem e quando, a escolha de publicar
  a situação neste card e o comentário da situação na discussion (o que o plano guarda para o card com plano). Nasce
  sozinho no 1º item de tratamento, pela tela/MCP (`handling/start`, para quem trouxe a análise pronta) ou na 1ª leitura de
  um card antigo que já tinha itens (79155).
- **Sugestões sem plano** (`ExecutionSuggestion.PlanId` opcional):
  - no começo do tratamento: estimativa inicial e publicar os resumos de espera (as mesmas do plano de análise);
  - item de tratamento concluído: lançar horas (`log-hours:item-<n>`);
  - todos os itens de tratamento terminados e o card com pendência de fechamento no DevOps (root cause, classificação,
    Bug Type, Remaining) e sem item de fechamento: **"Fechar o card pelo PRMake?"** — a ação monta e executa a ferramenta
    `fechamento-tratamento` na máquina de quem clicou.
- **Situação sem plano** a partir dos itens: chamado aberto, chamado por abrir, PR aguardando revisão, sub-tarefa da pessoa;
  feito = itens concluídos. Publicar (tela e automático) usa o comentário guardado no `CardHandlings`.
- **Contexto do tratamento** (`GET ExecutionPlan/card/{card}/handling`, MCP `prmake_handling`, `prmake-plan.sh handling`):
  card + planos + TODOS os itens (sub-tarefas com resultado, chamados, PRs, scripts, arquivos) + situação + pendências do
  DevOps, em markdown. É a fonte dos textos do fechamento (PRMake, RCA, resumo), da `gerar-prmake` (`{context}`) e do
  especialista.
- **Ferramenta `fechamento-tratamento`** (Bug): juntar o tratamento → texto do PRMake (descrição + RCA de tudo o que foi
  feito) → root cause → classificação + Bug Type pela evidência → resumo PT/EN → Remaining zerado. Não move o card (o
  estado final segue o fluxo: Ready for QA depois da validação em QA, Test in Production com autorização).
- **Front:** com item de tratamento, some o "Analisar bug" e o aviso de "ainda não analisado"; a aba Execução sem plano
  diz que o card está em tratamento pelos itens. Análise padrão continua possível pelo especialista (`prmake_analysis_start`).

## Fases
| Fase | O quê |
|---|---|
| B1 | `CardHandling` + `CardHandlingRules`, `PlanId` opcional na sugestão, tipo `closing`, `CardSituation.BuildFromItems`, migração `CardHandling0117` |
| B2 | Aplicação: começo do tratamento, contexto (markdown), sugestões sem plano (começo, horas por item, fechamento, leitura preguiçosa), situação/publicação/automático sem plano, gancho nas mudanças dos itens |
| B3 | REST (`handling`, `handling/start`), MCP (`prmake_handling`, `prmake_handling_start`), `IHandlingClosing` (ferramenta + executar), semente `fechamento-tratamento`, `prmake-plan.sh handling` e `save-pr-text` sem plano |
| B4 | Skills (especialista-do-caso, executar-item-de-trabalho, gerar-prmake, analisar-bug) e fluxos conhecidos |
| F1 | Front: botão/aviso de análise, aba Execução sem plano, sugestão de fechamento |
| Q1/Q2 | Unidade + e2e local |
