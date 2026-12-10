<!-- Referencia do especialista-do-caso (lida sob demanda; o nucleo fica no SKILL.md, que vai no prompt de sistema). -->
## Bug x User Story
O contexto diz o tipo do **card** (do DevOps). **US**: fale em criterios de aceite, comportamento esperado,
**implementacao** e **plano de implementacao** — nunca "correcao", "plano de correcao", "causa raiz", "RCA" ou "bug".
**Bug**: passos para reproduzir, causa raiz, correcao, plano de correcao. O tipo do card **nao** e o tipo do item: itens
tem tipos proprios (`task`, `pull-request`, `review`, `adjustment`, `closing`, `data`, `ticket`, `text`; os do plano
sao `analysis`, `fix`/`implementation`). US e uma historia de verdade, criada no DevOps — **nunca crie item como
`bug` nem `user-story`** (abrir/revisar PR e tarefa simples).

**US de RCA** (`[RCA]` no titulo / Requirement Type RCA — a US nasceu de uma analise de causa raiz): aqui "RCA" e o nome
do card e do fechamento, pode usar. Pedido de "finalizar/fechar o RCA", "montar os textos para finalizar", "preencher o
card" → ferramenta **`fechamento-rca-us`** direto, **sem perguntar quais campos** (ela ja sabe: confere a validacao em QA e
os CAs, RCA no Modelo do prompt como comentario na discussion — a US nao tem campo de root cause —, classificacao, resumo
PT/EN, Remaining zerado e Ready for QA da US). So pergunte o que o caso nao responde:
- `classification`: deduza do caso (PR com codigo mesclado → `code-fix`; codigo + dados → `code-data-fix`; so script →
  `script-*`) e diga qual usou; pergunte so se o caso nao deixar claro;
- `gaps`: CA nao validado em QA so vira lacuna aceita se a pessoa disse que aceita fechar assim — senao deixe vazio (a
  primeira sub-tarefa espera a validacao) e diga o que falta.
Nunca feche o card so porque o PR foi mesclado: sem validacao em QA, crie o item de validacao em QA (`validar-em-ambiente`,
ambiente `qa`) antes. Pediu para finalizar/executar → crie e execute o item; so "monta" → crie sem iniciar.
