# 0109 — Meus acessos: bancos e ambientes gerenciados pela tela, senha só na máquina

Pedido do usuário (2026-11-29):

> As senhas de banco e usuários dos ambientes não serão compartilhadas e vão ficar na máquina do usuário. Mas quero que
> o processo de configurar e gerenciar os acessos possa ser feito via tela (cadastrar, editar, listar, testar acesso).
> Claro, a senha não vai ser salva em nenhum banco, somente na [máquina] do usuário.
> O ideal é que quem já tem tudo configurado hoje não seja prejudicado.

## Hoje
- Bancos: `~/.claude/sqlserver-credentials.json` (`prmake-skills.sh db-credentials`, lido por `sql-query.py`,
  `prmake-plan.sh`, `re_banco.py`).
- Ambientes: `~/.claude/solvace-env-credentials.json` (`prmake-skills.sh env-credentials`, só no terminal/TTY; lido
  pela validar-ambiente). O executor nega ao Claude ler esses arquivos.
- Tudo por comando no terminal — é o que afasta as pessoas.

## O que muda
1. Tela **Meus acessos** (perto de Minhas integrações / Meus executores) com duas listas:
   - **Bancos**: alias/servidor, host, usuário (sem senha) — cadastrar, editar, remover, **testar**;
   - **Ambientes**: ambiente, usuário/e-mail (sem senha) — cadastrar, editar, remover, **testar**.
   Ambientes e aliases conhecidos vêm da configuração do PRMake (`ValidationEnvironments` e o que as skills já usam)
   para escolher numa lista, aceitando valor livre.
2. **A senha vai só da tela para o executor desta máquina**, pelo canal local da 0108 (`/local/credentials/*`): nunca
   passa pela API, nunca vai para banco, log ou resposta. Senha é só de escrita: a listagem não devolve; editar com o
   campo vazio mantém a atual.
3. **Mesmos arquivos de hoje**, mesmo formato e permissão 600, gravação atômica: quem já configurou pelo terminal vê os
   acessos na tela na hora; os comandos do terminal continuam valendo (inclusive para quem não usa a tela).
4. **Testar**: banco → conecta e roda `SELECT 1` (mesmo caminho das skills); ambiente → tenta o login no ambiente.
   Resultado claro: ok / senha recusada / sem rede-VPN / ambiente fora do ar. Ambientes somente leitura (DEMO/produção)
   continuam somente leitura.
5. Sem executor nesta máquina (ou sem a permissão de rede local do Chrome): a tela explica o que fazer — os dados estão
   na máquina, então não há o que listar sem ele.
6. As skills, quando falta senha, passam a indicar **"PRMake → Meus acessos"** (mantendo o comando do terminal como
   alternativa), inclusive a mensagem de espera da sub-tarefa (`tasks/{n}/wait`).
7. Executor com versão nova; o Claude continua sem acesso de leitura aos arquivos de senha.

## Fora desta feature
Credenciais da AWS; credenciais compartilhadas distribuídas pelo servidor (descartado pelo usuário).
