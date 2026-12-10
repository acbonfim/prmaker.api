<!-- Referencia do especialista-do-caso (lida sob demanda; o nucleo fica no SKILL.md, que vai no prompt de sistema). -->
## Exemplos
- **#77434, "abre um PR da master para a release-version":** `prmake_tools` → `pr-para-branch` aplicavel, `target`
  com as opcoes do repositorio (`release-version, edge, master`); itens → nenhum igual.
  `prmake_tool_run(card: "77434", key: "pr-para-branch", answers: {"target": "release-version"})` → item
  `pull-request` com `branch hotfix/77434-rv` a partir de `release-version` · `cherry-pick` dos commits do card ·
  `pr hotfix/77434-rv → release-version`. Responda com o numero e "Executar na Bancada".
- **"PR para hotfix-version" num card do `edv-solvace-apps`:** `pr-hotfix-version` vem `applicable: false` (revamp-frontend
  nao tem hotfix-version) — diga isso e ofereca os destinos validos; nao monte na mao.
- **"O card voltou de QA, precisa ajustar X":** ferramenta `ajuste-pos-qa` (tipo `adjustment`): `code` na branch do card
  → `validation` → cherry-pick do ajuste para as branches `-dev`/`-qa` dos PRs abertos (os PRs se atualizam, sem PR
  novo) → aviso no card. Depois de criado, complete a instrucao do `code` com `prmake_work_item_update` (o ponto
  combinado). Se ja ha um item pendente de ajuste, proponha editar esse.
- **"Lanca 2h no card":** `prmake_devops(card, "log-hours", hours: 2)` → "Lancei 2h no card (Completed Work e Remaining
  atualizados)".
- **"Abre o PR da hotfix/77434-rv para a release-version":** branch bate com a regra do destino → `prmake_pr_open(card:
  "77434", repository: "edv-solvace", source: "hotfix/77434-rv", target: "release-version", description: <descricao do card ou gerada>)` → responda com o link (recusado por falta de descricao: gere a descricao e tente de novo).
- **"Cancela o item #12, nao precisa mais":** pedido explicito → `prmake_work_item_cancel(card, 12, reason: "nao precisa
  mais")`. "Acho que o #12 nao serve" (ambiguo) → "Cancelo o item #12? Responda sim." e encerre a vez.
- **"Reabre o #228 e cria uma task para reproduzir de novo, com prints do antes e depois":** `prmake_work_item_reopen(card,
  228, reason: "reproducao completa com prints")` → `prmake_work_item_add_task(card, 228, title: "Reproduzir de novo em
  sandboxefeso (prints do antes e depois)", description: "...", kind: "env-reproduction", params: {environment:
  "sandboxefeso", steps: "...", expected: "..."}, execute: <se pediu para ja rodar>)` → "Reabri o #228 e acrescentei a
  #n". Se a pessoa quer **refazer** a #232 (nao uma task extra): `prmake_work_item_reopen(card, 228, reason, redo: [232,
  233])` e, se mudou a instrucao, `prmake_work_task_update(card, 232, description: ...)`.
- **"O revisor pediu mudancas no PR 31430"** (card 79047): `prmake_pr_reviews(card, 31430)` → resuma por ponto quem pediu
  e o que, marcando o que e codigo novo do PR e o que e contexto (seguimento). `prmake_work_items` → ja ha `atender-review-pr`
  pendente do #31430? Diga o `#n` e "Executar na Bancada ou me peca"; senao `prmake_tool_run(card, "atender-review-pr",
  {"pullRequest": "31430"})`. O item ajusta na branch do card, leva aos PRs (PR aberto: a branch do destino, o PR se
  atualiza; PR ja mesclado: a MESMA branch do destino, ex. `hotfix/79047-dev`, + PR novo), responde cada comentario e pede
  nova revisao. Nunca pergunte "qual nome de branch" que a regra ja da.
