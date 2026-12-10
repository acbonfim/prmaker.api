# 0123 — Mako, o assistente pessoal do PRMake

Pedido do usuário (2026-12-10), na íntegra:

> Eu quero criar uma nova funcionalidade no PRMake, e seria uma aposta bem agressiva:
>
> Objetivo: criar um assistente agêntico que conhece o usuário. Basicamente ele vai aprendendo diariamente tudo que o usuário
> faz dentro do PRMake e vai mandar sugestões de ações para o próprio PRMake fazer (ou o usuário). Vai acontecer pelo executor
> da máquina do cliente e vai ter uma tela especificamente da conversa com esse agente e as tarefas que ele faz diariamente,
> sugestões ou coisas do tipo.
>
> 1. Ter um ícone fixo com a imagem do mascote do Mako, com cores e animações bem parecidas com o de sugestões do PRMake, mas
>    ele vai aparecer no canto inferior direito em todas as telas, sempre aparecer e quando tiver alguma novidade ele vai ficar
>    animado igual o de sugestões do PRMake.
> 2. Ter uma nova tela pra gerenciar tudo que está sendo feito por ele.
> 3. Permitir agendar tarefas agendadas e recorrentes e visualizar todas execuções. Permitir por ex.: colar a mensagem do
>    release manager com os pedidos de abertura de PR, e agendar para abrir amanhã às 8h.
> 4. Analisar o tempo todo o que o usuário faz e, de acordo com o perfil/role dele, sugerir ações. Por ex., usuário
>    desenvolvedor sempre tem cards assinados pra ele, então periodicamente poderia verificar nos cards assinados para o
>    usuário se tem alguma pendência, perda de SLA, risco, menção nos comentários, ou qualquer outro ponto de atenção.
>    Sugerir tarefas de produtividade, pendências encontradas, cards.
> 5. Permitir conectores, como o e-mail Outlook, calendário do computador do usuário, contatos, navegador para buscar coisas.
> 6. Ter sugestões de tarefas fixas para o usuário saber o poder que essa nova funcionalidade tem, como por ex.: monitorar
>    novos cards que chegaram e estão sem dono, monitorar respostas dos cards que estão parados em Waiting for more
>    information, monitorar meus cards que estão parados num status igual há muitos dias e ainda não estão closed, e sugira
>    outras coisas pertinentes.
> 7. Pense nessa funcionalidade como um parceiro que vai ficar lado a lado com o usuário, ele vai usar muito mais isso que o
>    próprio Claude. Ele vai tirar dúvidas, vai solicitar ações, vai fazer todas ações que o usuário conseguiria fazer no
>    PRMake.
> 8. Precisamos também reduzir custos de IA, então não é pra ficar um chat com uma janela de contexto imensa. Cada pedido vai
>    abrir uma sessão quando for necessário, passando o contexto necessário e o modelo correto com effort necessário para
>    aquela ação. Você vai escrever uma estratégia para gerenciar isso da melhor maneira possível. O usuário vai ver um chat
>    contínuo, mas o agente e a sessão não precisam carregar todo aquele contexto. Ele vai usar as ferramentas conforme
>    necessário.
> 9. O nome desse agente vai ser Mako. Então ele vai se apresentar como Mako, e atender por esse nome sempre.
> 10. Clicou no botão do Mako, ele vai abrir um popover com a animação de sair de dentro do botão, e recolher quando fechar.
>     Deve ter opção de abrir na tela (clicou, ele vai pra rota da tela completa do Mako).
> 11. A tela do Mako vai ter abas lá dentro: da conversa, Rastreamento, Sugestões, Conectores, Memória gravada (conhecimento
>     do usuário), Feed (coisas que estão sendo feitas, avisos, lembretes, tarefas agendadas).
> 12. No feed, vai mostrar os cards que estão sendo tratados também pelo usuário, como um item de maneira bem resumida.
> 13. O Mako conhece completamente o PRMake e a Solvace, então ele sabe consultar as ferramentas MCP, Base Solvace e
>     engenharia reversa. Ele não vai tratar um card em si, mas ele consegue criar um item de trabalho com as informações
>     básicas lá no PRMake, num épico (caso seja gestor).
> 14. O Mako precisa respeitar as permissões dos usuários.
> 15. Anexei a imagem da tela do feed do Muse, quero algo parecido com isso.
> 16. Vamos criar um mascote parecido com o Muse também, que se move em 3D mexendo os olhos, piscando os olhos, mexe o rosto
>     pra um lado e pro outro como um avatar animado do mascote.
>
> (adendo) Deve ser possível mandar tudo que dá pra mandar no especialista: áudio, arquivos, colar da área de transferência etc.
>
> (adendo 2) Lembra também de ter uma aba de permissões, onde o Mako vai solicitar permissões do dispositivo do usuário, e ele
> vai registrar se tem aquela permissão (arquivos, câmera, microfone e afins).
>
> (adendo 3) Sugestão de ações para o Mako: grupo de desenvolvedores (support) e admins, receber sugestões em tempo real para
> PRs abertos no PRMake para revisar e aprovar. Ações rápidas dentro do PRMake para ver o diff, analisar e revisar com IA,
> aprovar e mergear (se for possível por dentro do PRMake e não ter que ir pra fora).
>
> (adendo 4) Sugestões de analisar, revisar e aprovar PRs vêm no feed; muita coisa vem no feed e ele precisa ser vivo, mostrar
> na frente o que for importante. Coisas que já foram pro feed mas ainda são relevantes têm que voltar para frente conforme
> necessário.
>
> Ao final pode abrir PR e fazer merge da versão fina.

## Decisões

- **Mako = uma conversa por pessoa**, com a mesma estrutura das conversas do especialista (mensagens, anexos, áudio, colar,
  `#item`, `/comandos`, escolhas clicáveis, envio ⏱/✓/✓✓, consumo). Chave da conversa `MAKO-<id da pessoa sem hífens>`
  (`MakoKey`), como `E123` e `PRMAKE`: vai como `CardNumber` na conversa e na fila, não é card do DevOps (`OwnerKey.IsCard`
  falso). Só a própria pessoa lê e escreve na sua conversa (nem admin lê a do outro: é pessoal).
- **Roda no executor da própria pessoa** (pista do especialista), nunca em outra máquina (regra de segurança 78723). Sem
  executor ligado, a mensagem fica guardada e o Mako responde quando a máquina voltar — a tela diz isso.
- **Mascote**: tubarãozinho mako de pelúcia com capuz (dentinhos, barbatana, bochechas), em SVG com volume. Olhos seguem o
  cursor, pisca sozinho, vira o rosto de um lado para o outro; estados parado / com novidade (pula e acena) / pensando
  (olha para cima com reticências) / feliz (olhos ^^). Respeita "reduzir movimento" do sistema.
- **Botão fixo** no canto inferior direito de todas as telas autenticadas, no estilo do botão de sugestões (roxo, brilho,
  ping, balanço quando há novidade). O clique abre um popover que **sai de dentro do botão** (clip-path, mesma curva da
  timeline) e recolhe ao fechar; no popover: novidades do feed, conversa rápida e "Abrir na tela" (`auth/mako`).
- **Tela `auth/mako`** com abas: **Conversa**, **Feed**, **Sugestões**, **Rastreamento**, **Conectores**, **Memória**,
  **Permissões**.
  - Feed no estilo do Muse: ícone grande à esquerda, título em negrito, texto curto com links, um "cartão" (contagem
    regressiva, card, execução), curtir, Discutir (leva o item para a conversa) e a idade ("1h"). Entram avisos, lembretes,
    resultados das tarefas agendadas e os **cards que a pessoa está tratando** (um item resumido por card).
  - Sugestões: as **tarefas prontas** (catálogo fixo no código) para mostrar o que o Mako faz — um clique ativa como tarefa
    recorrente — e as sugestões que o Mako mandou (aceitar → vira tarefa ou pedido; dispensar).
  - Rastreamento: tudo que o Mako faz — tarefas ativas (agendadas, recorrentes, monitores), histórico de execuções (com
    resultado e consumo) e o que ele percebeu do uso da pessoa no PRMake.
  - Conectores: Outlook (e-mail), Calendário, Contatos, Navegador — cada um ligado com consentimento da pessoa; usados pelo
    executor na máquina dela (nada sai do computador sem pedido).
  - Memória: o que o Mako sabe da pessoa (preferências, rotina, responsabilidades), com origem; a pessoa edita, fixa e apaga.
  - **Permissões**: o Mako pede e registra as permissões do dispositivo, por dispositivo (navegador/celular e a máquina do
    executor). No navegador: microfone, câmera, notificações, área de transferência (ler), arquivos (escolher/arrastar) e
    localização — pela Permissions API, com o botão "Permitir" que chama o pedido real do navegador. Na máquina do executor:
    Calendário, Contatos, Outlook/Mail (automação) e pastas de arquivos — o executor confere e informa. Cada registro tem
    estado (concedida, negada, não pedida, indisponível), quando mudou e em qual dispositivo; o Mako sabe o que pode usar
    antes de tentar e, quando falta permissão, pede pela aba em vez de falhar. Conector que depende de permissão negada
    mostra o aviso.
- **Tarefas** (`MakoTasks` + `MakoTaskRuns`): uma vez (data/hora) ou recorrentes (diária, dias úteis, semanal, a cada N
  horas), com a instrução em texto livre. Ex.: colar a mensagem do release manager e "abrir esses PRs amanhã às 8h". O
  disparo usa o mesmo tique da 0103 (sinais de vida do executor), sem timer novo e sem CPU sempre ligada.
- **Monitores sem IA primeiro**: as tarefas prontas que só olham dados (cards sem dono, Waiting for more information com
  resposta, cards parados, SLA em risco, menções) rodam como **radar no servidor**, com a integração do DevOps da pessoa, e
  só viram aviso no feed quando acham algo. A IA (executor) entra quando é preciso redigir, decidir ou agir.
- **PRs para revisar** (adendo 3, support e admin): tarefa pronta em tempo real (a cada tique da tela, uma consulta só em
  `prform.PullRequestsGithub`, sem IA) — cada PR aberto pelo PRMake por outra pessoa, não draft, vira um item do feed com
  **Ver diff** (comparação base…head no visualizador de diff do PRMake), **Revisar com IA** (pedido ao Mako, nível heavy:
  lê o diff, a Base Solvace/ER e aponta riscos), **Aprovar** e **Mesclar** — pela integração do GitHub de quem clica, com
  confirmação; o GitHub aplica a proteção da branch. Só o clique de uma pessoa aprova ou mescla: o token do Mako/executor é
  recusado e o Mako nunca aprova nem mescla sozinho. PR parado há mais de 24 h sobe para urgente; mesclado/fechado sai.
- **Feed vivo** (adendo 4): um item por achado (assinatura), com prioridade (baixa, normal, alta, urgente). No topo, **Em
  destaque**: alta/urgente sem resolver que entrou ou voltou há pouco (ou ainda não lido). O que continua relevante **volta
  para a frente** (urgente a cada 2 h, alta 6 h, normal 24 h; resolvido que reaparece volta na hora) e fica não lido de novo
  (o botão anima). O que deixou de valer (card com dono, card que andou, SLA fora de risco, PR revisado/mesclado) é
  resolvido e desce. O Mako também traz itens de volta (`prmake_mako_feed bump`) e publica com assinatura (a mesma
  assinatura atualiza o item existente em vez de duplicar).
- **Estratégia de custo** (item 8), detalhada no plano:
  1. **Sessão nova por pedido**, nunca retomar a conversa inteira: o executor recebe um **pacote de contexto** pequeno,
     montado no servidor (`GET Mako/context`): quem é a pessoa (papel, times), memórias fixadas + as mais relevantes ao
     pedido, as últimas 6 mensagens resumidas, o pedido e o que mudou desde a última vez. Histórico mais antigo só sob
     demanda (`prmake_mako_history`).
  2. **Roteador de modelo no servidor** (sem IA, regras sobre o pedido): conversa simples/lembrete/consulta curta →
     Haiku com effort baixo; ação no PRMake, item de trabalho, consulta à Base/ER, rascunho → Sonnet médio; análise longa,
     relatório, "investigue", planejamento → Sonnet alto (Opus só quando a pessoa pede "a fundo"). Tarefas agendadas levam o
     modelo/effort gravados nelas.
  3. **Radar determinístico** para monitores (zero token) e IA só quando há achado que precisa de texto ou decisão.
  4. Respostas curtas por padrão; o Mako grava memórias pequenas (uma frase cada) em vez de reler conversas.
  5. Aprendizado diário barato: uma vez por dia, com o resumo do uso já agregado pelo servidor (contagens por tela/ação),
     Haiku gera no máximo 5 memórias novas.
- **Identidade**: sempre "Mako". Apresenta-se como Mako na primeira mensagem (sem IA) e nunca fala como "Claude" ou
  "especialista".
- **Permissões**: o Mako age **com a integração e o papel de quem é dono da conversa** — as mesmas ferramentas do PRMake
  já checam papel/acesso. Não trata card (não roda análise/correção nem altera plano de tratamento); cria item de trabalho
  com o básico num card que a pessoa pode ver e, para gestor/admin, num épico da Mesa. Ações destrutivas ou em lote pedem
  confirmação por escolha clicável.
- **Rastreamento do uso**: o servidor registra, sem IA e em lote, as ações de gravação da pessoa (rota/controller + card)
  e as telas abertas pelo front (debounce), guarda 30 dias, e mostra agregado por dia. Nada de conteúdo de mensagens.

## Fora da versão fina (próximas rodadas)

- Leitura do Outlook pelo Microsoft Graph (a versão fina usa o app local: Outlook/Calendário/Contatos pelo AppleScript no
  macOS e PowerShell/COM no Windows, via executor).
- Notificação push no celular; voz do Mako.
