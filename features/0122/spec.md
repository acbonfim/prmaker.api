# 0122 — Grupos do Teams e mensagens automáticas

Pedido do usuário (2026-12-07), na íntegra:

> Quero que qualquer usuário consiga criar registros de grupos do Teams e, com isso, colocar a URL do webhook desse Teams
> para conseguir enviar mensagens automáticas no Teams.
>
> 1. O usuário pode criar uma tarefa e subtasks que envia determinada mensagem em um grupo escolhido no Teams.
> 2. O usuário pode gerenciar (criar/editar/remover/ler) os grupos criados.
> 3. Os especialistas da gestão e da Bancada devem ter acesso a esses grupos.
> 4. Em fluxos conhecidos, deve criar subtasks automaticamente de enviar mensagens para um grupo específico. Ex.: um grupo
>    "Somente Dev - Sustain Team", e todos os PRs vão criar uma subtask para enviar uma mensagem assim que esse PR for criado
>    em cada ambiente (a mesma ação do botão "Pedir aprovação no Teams").
> 5. Inicialmente, automaticamente, só o "pedir aprovação no Teams"; o grupo que recebe a mensagem desse fluxo deve ser
>    configurável pela tela de Configurações, escolhendo o grupo por combobox com autocomplete.
> 6. Grupos só aparecem se estiverem corretamente configurados e ativos.
> 7. Quando pedido ao especialista, ele pergunta para qual grupo mandar e sugere o grupo certo por um picklist.
> 8. Não pode apagar grupo que tem tarefa agendada e não executada.
> 9. Deve ser possível criar uma tarefa recorrente que manda uma mensagem específica para um grupo.
> 10. Mensagens prontas (modelos/layout) para determinados grupos, mas também sem padrão nenhum. O pedido de aprovação tem
>     layout fixo e personalizável pelas Configurações.
> 11. Revisar todos os fluxos para entender quais precisam de subtask de mensagem no Teams.
> 12. Criar layouts e grupos conhecidos (sugestão), para a feature já iniciar com dados utilizáveis.
>
> Ao finalizar: commit, abrir os PRs e mesclar automaticamente.

## Decisões

- **Grupo** = nome + descrição + URL do Workflow do Teams ("Enviar alertas de webhook para um chat"/Power Automate, mesmos
  hosts permitidos da 0007) + ativo + modelo padrão. Qualquer pessoa cria e lê; editar/remover = quem criou ou admin
  (a URL do webhook é segredo: só aparece inteira para quem pode editar). **Disponível** = ativo + URL válida — só os
  disponíveis entram nas escolhas (sub-tarefa, Configurações, especialista, botão de aprovação).
- **Modelo de mensagem** = título (cor), corpo com variáveis (`{card}`, `{message}`, `{author}`...), botão opcional, ligado
  (ou não) a grupos. Mensagem **sem modelo** = título + texto livres. O modelo do sistema **Pedido de aprovação de PR**
  (`pr-approval`) continua nas chaves do "Teams Configurations" (título, corpo, botão, cor, descrição do PR) — fixo e
  personalizável em Configurações → Teams.
- **Sub-tarefa `teams-message`**: executada **pelo servidor** (não precisa de executor/Claude). Roda quando chega a vez
  dela (a anterior terminou), no "Executar" do item, no agendamento e na recorrência. Item só com mensagens não abre
  sessão no executor. Falhou (URL vencida, grupo inativo) → "Tentar de novo" ou trocar o grupo pela combobox.
- **Automático (só o pedido de aprovação)**: Configurações → Teams → "Envios automáticos nos fluxos" liga/desliga e escolhe
  o grupo (combobox com autocomplete). Ligado e com grupo: cada sub-tarefa/etapa de PR ganha logo depois a sub-tarefa
  "Pedir aprovação no Teams" (etapa `aprovacao-teams-*` no plano), que envia o pedido do(s) PR(s) aberto(s) por ela — o
  mesmo envio do botão. O grupo de cada sub-tarefa pode ser trocado antes do envio.
- **Botão "Pedir aprovação no Teams"**: envia ao grupo escolhido (padrão = o das Configurações); sem grupo configurado,
  continua o Workflow pessoal de Minhas integrações (0007).
- **Apagar grupo** recusa (409, com a lista) quando há sub-tarefa de mensagem aberta (pendente, agendada, pausada,
  aguardando, com falha) ou item recorrente que use o grupo, ou quando ele é o grupo do envio automático.
- **Especialistas**: `prmake_teams_groups` (grupos disponíveis + modelos) e `prmake_teams_send` (envio na hora, com
  confirmação); para agendar/recorrer, item com sub-tarefa `teams-message`. Pedem o grupo por escolha clicável
  (`select`/`single`, recomendando o mais provável).
- **Histórico de envios** (`prform."TeamsMessageLogs"`): cada envio (ok ou falha), por grupo, card, item e sub-tarefa.

## Revisão dos fluxos (item 11)

| Fluxo | Ponto | Mensagem | Agora |
|---|---|---|---|
| bug-codigo-qa, bug-codigo-sem-qa, us-desenvolvimento, rca-bug, rca-us | depois de cada `pr-*` | pedido de aprovação do PR ao grupo dos devs | **automático** (`aprovacao-teams-*`) |
| bug-codigo-qa, us-desenvolvimento, rca-us | `validar-qa` (card em Dev Test in QA) | "Card pronto para QA" ao grupo do QA | modelo semeado; sub-tarefa a pedido |
| bug-script-chamado, bug-acesso | `chamado-*` aberto | "Chamado aberto" ao grupo de DBA/infra | modelo semeado; sub-tarefa a pedido |
| bug-codigo-*, us-desenvolvimento | PR mesclado / deploy no ambiente | "PR mesclado" / "Deploy no ambiente" | modelos semeados; sub-tarefa a pedido |
| bug-nao-reproduz | `pedir-informacoes` | "Precisa de ajuda / informação" | modelo semeado; sub-tarefa a pedido |
| rca-documento | `publicar-rca` | "RCA publicado" à gestão | modelo semeado; sub-tarefa a pedido |
| Mesa de gestão | resumo semanal / lembretes | recorrente ao grupo da gestão | recorrência (0114) com `teams-message` |
| bug-configuracao, bug-orientacao, bug-mudanca, bug-duplicado, bug-dynamodb-pontual, bug-tratamento-pelos-itens | — | sem ganho (a comunicação é a discussion do card) | — |

## Sugestões semeadas (item 12)

Grupos (sem URL → aparecem só no cadastro até alguém colar a URL do Workflow): **Somente Dev - Sustain Team** (aprovação
de PR, grupo padrão do envio automático), **Sustain Team**, **QA - Sustain**, **DBA / Chamados**, **Gestão - Sustain**.

Modelos: Aviso livre, PR mesclado, Card pronto para QA, Chamado aberto, Deploy no ambiente, Precisa de ajuda, RCA
publicado, Lembrete (recorrente), Resumo da semana — cada um ligado ao grupo sugerido.
