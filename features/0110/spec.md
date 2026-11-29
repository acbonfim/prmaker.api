# 0110 — Instalação em um comando + repositórios gerenciados pelo executor

Pedido do usuário (2026-11-29): menos comandos na configuração inicial. Decisões da conversa:

- A instalação continua sendo **um** comando copiado da tela (instalador assinado .pkg/.msi fica fora). Depois dele,
  tudo pela tela.
- **A pessoa não precisa clonar repositório**: o executor clona sozinho o que faltar. Ler tudo pela API do GitHub foi
  descartado (sem build/teste/worktree, busca limitada).
- Quem já tem tudo configurado não pode ser prejudicado.

## O que muda

### Instalação
1. O comando da tela instala **o executor por padrão** (hoje exige `PRMAKE_AGENT=1`); `PRMAKE_AGENT=0` pula.
2. Se faltar, o instalador instala o **Claude Code** (instalador oficial) e o **GitHub CLI** (`gh`), e orienta o login
   do Claude Code quando não houver.
3. **GitHub no instalador** (caminho B da 0108): sem integração do GitHub no PRMake e com terminal, oferece "conectar o
   GitHub agora" — reaproveita o `gh` já logado (com confirmação) ou roda `gh auth login --web`; o token vai para o
   PRMake pelo executor, como na 0108.
4. O instalador termina com o executor ligado e o doctor reportado; a tela de Primeiros passos / Meus executores mostra
   o estado sem a pessoa voltar ao terminal.
5. O comando antigo (com `PRMAKE_AGENT=1`) e as reinstalações continuam funcionando igual; nada já configurado é
   refeito sem pedir (login do `gh`, hook, MCP, mapa de repositórios).

### Repositórios gerenciados
6. Quando um trabalho precisa de um repositório que **não está no mapa** da máquina, o executor clona sozinho em
   `~/.prmake/repos/<repo>` com clone parcial (`--filter=blob:none`) e entra no mapa como **gerenciado**; antes de cada
   trabalho faz `fetch`. Worktrees por card como hoje.
7. Credencial do clone: o `gh`/git já configurado da pessoa; senão, o token do GitHub da integração do PRMake só para
   aquele comando (askpass/variável) — **sem mexer na configuração global do git**.
8. **O mapa da pessoa manda**: clone próprio (scan ou `repos set`) sempre vence o gerenciado; nada muda para quem já clonou.
9. **Clones adiantados**: depois da instalação, em segundo plano, o executor clona os repositórios listados numa
   configuração do PRMake (semeada por migração, vazia = nenhum), para a primeira análise não esperar.
10. Tela **Repositórios** em Meus executores (pelo canal local da 0108 ou pelo que o executor já reporta): lista com
    origem (meu clone / gerenciado), pasta, último fetch; **clonar agora**; e a escolha quando há dois clones do mesmo
    repositório (sai do terminal).
11. `prmake-skills.sh repos` e o doctor mostram os gerenciados; as skills (`repos path`) os enxergam sem mudança.

## Fora desta feature
Windows sem Git Bash/jq/Python; instalador assinado.
