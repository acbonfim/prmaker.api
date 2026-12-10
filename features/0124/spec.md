# 0124 — Mako e especialistas "digitando" + ajustes do Mako

Pedido do usuário (2026-12-10):

> A conversa com o Mako e especialista hoje ainda espera a resposta final e manda a mensagem completa. Faz sentido incluir o
> stream da mensagem pra ver ele "digitando"? Gostaria de uma animação bem intuitiva pro usuário se sentir conectado com o Mako
> e com o especialista também, pra não sentir que está travado ou que está demorando.
>
> Siga com essa feature, mas além disso eu quero uns ajustes no que acabamos de fazer do Mako:
> 1. Ao clicar em qualquer item com #xxx (card, item de trabalho etc.) ele me leva para a tela de login. Clicar em um card deveria
>    abrir o modal do card; item de trabalho, também abrir modal.
> 2. Um card foi pro meu feed como se eu estivesse aguardando, mas o card está closed — erro.
> 3. O botão "Abrir na tela" poderia abrir em tamanho maior com as abas, e ter um botão para ir para a tela (esse sim move a rota).
> 4. Ele não está se conectando corretamente com meu calendário — tenho eventos e ele não considera.
> 5. Monitore o uso: ver quanto já foi gasto com o Mako na Governança, e cada pessoa no seu perfil, por uma aba da visão expandida.
> 6. O header com as abas ficou estranho: quadrado, itens encostando nas bordas, separados — não passa continuidade.
> 7. Revise as permissões: habilitei tudo e ainda não recebi nada no feed.
> 8. Está mandando revisão de PRs antigos e já fechados.
> 9. No modo compacto não mostra o nome de quem abriu o PR.
> 10. Na configuração do usuário no Mako deve ser possível escolher de quais usuários receber os avisos de revisão de PRs.

## Decisões
- **"Digitando" em duas camadas.** (a) Presença durante toda a espera, sem custo novo: balão com o avatar animado, o passo
  atual (atividade do executor que já chega em tempo real), a trilha dos passos feitos (✓) e há quanto tempo; na fila sem
  máquina o texto diz isso. (b) Streaming do texto: executor 1.18.0 roda o especialista com `--include-partial-messages`, lê o
  `text` do `prmake_case_reply` no JSON parcial e manda o rascunho a cada ~0,7 s (`POST ExecutionQueue/{id}/draft`); o servidor só
  repassa (`caseChatUpdated` `draft`), nada gravado; a mensagem final substitui o rascunho. Vale para Mako e especialistas.
- **#n** na conversa e no feed: card → modal do card do DevOps; item de trabalho → popover do item (o mesmo da conversa).
  "card #78123" vira link de card; botões dos cartões abrem o modal.
- **Esperas**: item encerrado (concluído/cancelado/desfeito) ou card fechado no DevOps não aparece como travado.
- **PRs para revisar**: só PR confirmado aberto pelo GitHub agora (sem resposta → a execução falha e o feed fica como está);
  filtro de autores na tarefa (`Options`); o cartão mostra quem abriu.
- **Calendário**: script da skill (`agenda.sh`) que expande os recorrentes (o AppleScript não expandia — a daily sumia).
- **Conector ligado** já age: o Calendário roda "Preparar minhas reuniões" na hora; o feed conta o que vai acontecer.
  **Notificações** permitidas → aviso do sistema para item alto/urgente com a aba em segundo plano.
- **Consumo do Mako**: `GET Mako/usage` (a pessoa, aba Consumo) e `GET Mako/usage/all` (Governança, por pessoa).
- **Visão expandida**: "Abrir na tela" abre um painel grande com as abas (sem mudar a rota) e o botão "Ir para a tela".
