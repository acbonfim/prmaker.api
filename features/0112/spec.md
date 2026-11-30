# 0112 — Skills e ações inteligentes na Governança + Especialista do PRMake

Pedido do usuário (2026-11-30):

> eu quero que na tela de governanca seja possivel ver cada skill na sua versao atual. Deve ser possivel ler as principais
> regras e orientacoes de cada skill e inclusive configurar elas, fazendo pedidos a um especialista do prmake. Pode
> reaproveitar a estrutura do especialista do caso, mas nesse caso vai ser um especialista do prmake, ele sabe tudo do
> prmake e todas as regras, conhece seu funcionamento como ninguem. Ele consegue lancar atualizacoes nas regras e
> orientacoes das skills sem deploy, pois elas leem dessa configuracao. Isso garante que todos estarao na mesma versao
> buscando da mesma regra.
>
> todas as acoes inteligentes tambem devem ser possivel configurar na governanca, como por ex os resumos nao tecnicos,
> orientacao para montagem de texto de RCA, textos da discussion, Situacao atual, Configurar cada ferramenta do
> especialista do caso

## O que muda

### Skills na Governança
1. Nova aba **Skills** na Governança: cada skill publicada com a **versão vigente** (a que todo mundo instala), a versão
   do deploy, quantos ajustes da governança ela tem e quando mudou.
2. Ao abrir uma skill: as seções da `SKILL.md` (e dos outros `.md` dela) para ler, com as **principais regras** em
   destaque, o texto **vigente** (deploy + ajustes) e o que cada ajuste mudou.
3. **Ajustes sem deploy**: uma seção pode ter o texto **substituído** ou **complementado** (orientação a mais no fim da
   seção), ou ganhar uma orientação nova no fim do arquivo. O ajuste fica no banco do PRMake, com histórico (quem, quando,
   por quê, pela tela ou pelo especialista) e volta a qualquer revisão anterior ou é desligado.
4. **Todos na mesma versão**: o pacote da skill servido pelo PRMake já sai com os ajustes e a versão muda junto — o
   SessionStart (`prmake-skills.sh update`) e o executor (que atualiza a skill antes de cada pedido) instalam a nova. As
   sessões já abertas recebem as orientações da governança em `prmake_rules` / `Skills/rules?skill=`.
5. Deploy novo que muda a seção ajustada não apaga o ajuste; seção que sumiu vira orientação no fim do arquivo, com aviso
   na tela.

### Ações inteligentes na Governança
6. Nova aba **Ações inteligentes**: catálogo de tudo que o PRMake gera com IA ou pelas skills — descrição do PR e RCA,
   orientação do texto de RCA, resumos não técnicos, resumo do pedido, textos da discussion, Situação atual, comentário de
   evidências, passagem de conhecimento, "gerar de novo" dos Textos gerados, leitura da mensagem de promoção, aprovação no
   Teams, Pergunte da Base, especialistas (caso, gestão, PRMake), análise de bug e de US.
7. Cada ação mostra **onde roda** (servidor, executor, skill) e os **pontos de configuração** dela, cada um editável no
   mesmo lugar: prompt das configurações (com variáveis), seção de skill (ajuste do item 3) ou ferramenta do especialista.
   Mostra se está no padrão ou personalizado e permite voltar ao padrão.
8. Prompts que hoje estão fixos no código passam a ter configuração (com o texto de hoje como padrão): orientações extras
   de cada especialista e do Pergunte, o "gerar de novo" dos Textos gerados e o pedido da passagem de conhecimento.
9. **Ferramentas do especialista do caso**: cada ferramenta (modelo de item) com título, descrição, quando aparece,
   perguntas e sub-tarefas — editável uma a uma (não mais só o JSON inteiro), pode ser desligada, e o especialista pode
   criar uma nova. Os tipos de sub-tarefa (a instrução de cada um) também.

### Especialista do PRMake
10. Conversa própria na Governança (mesma estrutura do especialista do caso: mensagens, arquivos, voz, escolhas
    clicáveis), com o **Especialista do PRMake**: conhece o PRMake, todas as skills, regras, ações e ferramentas.
11. Ele lê qualquer skill/ação/ferramenta e, quando a pessoa pede, **lança o ajuste** (skill, prompt ou ferramenta) pelo
    PRMake — mostrando antes o que muda e pedindo a confirmação por escolha clicável. Desfaz quando pedirem.
12. Só administradores falam com ele e só administradores gravam ajustes (a tela e as ferramentas do MCP conferem).
13. Roda no executor de quem pediu (regra do 78723), como o especialista do caso.

## Fora desta feature
- Editar os scripts das skills (`.sh`/`.py`) pela tela: só texto de orientação (`.md`).
- O template determinístico da Situação atual (C#) continua no código; o que se configura são as orientações das skills
  que escrevem a situação e a discussion.
