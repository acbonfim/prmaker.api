# 0134 — Correção sugerida pelo PRMake

Pedido (2026-12-11, na primeira instalação real da 0132): a aba AWS mostrou "A coleta falhou: ERRO: CLI da AWS (aws) não
encontrada nesta máquina — instale e configure (aws configure)". O usuário: **"não quero que corrija por aqui, quero que o
próprio PRMake sugira a correção, isso apareça nos botões"**.

Diagnóstico do caso: a CLI existe (`/usr/local/bin/aws`, perfis ok) e o serviço enxerga; o `aws_deploy.py` dava a mesma
mensagem para "não encontrada" e para "não respondeu em 30 s" (máquina ocupada com a preparação) — mensagem errada e
nenhum caminho de correção na tela.

## O que muda
1. **Problema conhecido = código de correção.** O executor reconhece os problemas que sabe resolver e manda a mensagem com
   o prefixo `[fix:<código>]` (convenção em qualquer texto que vem do executor: erro da aba AWS, último erro, doctor,
   passos da preparação). A tela tira o prefixo, mostra o texto simples e os botões daquele código.
2. **Catálogo** (executor resolve; a tela só mostra e acompanha):
   | código | quando | botão (ação no executor) |
   |---|---|---|
   | `aws-cli-missing` | CLI da AWS ausente | **Instalar a CLI da AWS** (brew `awscli`; sem brew, o instalador oficial com a janela de senha do macOS; Windows `winget Amazon.AWSCLI`) |
   | `aws-cli-slow` | a CLI não respondeu a tempo | **Tentar de novo** (refaz a coleta) |
   | `aws-sso-expired` | login da AWS (SSO) vencido | **Entrar na AWS** (`aws sso login` no terminal virtual → navegador) |
   | `aws-no-profile` | nenhum perfil com acesso à conta | texto do que pedir (acesso à conta) + **Configurar com SSO** quando há SSO configurado |
   | `claude-missing` / `claude-login` / `mcp-auth` | Claude Code ausente / sem login / sem Permitir | **Instalar o Claude Code** / **Entrar no Claude** / **Autorizar o Claude Code** |
   | `gh-missing`, `skills-missing`, `repos-missing` | ferramenta, skills ou mapa ausentes | **Instalar** / **Reinstalar as skills** / **Mapear repositórios** |
3. **Canal local**: `POST /local/setup/fix {code}` aplica a correção (uma por vez) e `GET /local/setup/fix/{code}` diz o
   andamento (`running`, `ok`, `message` com novo `[fix:…]` se surgir outro problema).
4. **Tela**: componente único "Correção sugerida" (texto + botões + andamento) na aba AWS (falha da coleta), em Meus
   executores (último erro e doctor) e em Primeiros passos (preparação). Depois de corrigir, oferece repetir o que falhou
   (ex.: "Atualizar a aba AWS"). Erro de outra máquina (canal local não responde ou é outro executor): "Abra o PRMake na
   máquina <nome> para corrigir".
5. **aws_deploy.py**: mensagens distintas com o código (`ERRO[aws-cli-missing]`, `ERRO[aws-cli-slow]`,
   `ERRO[aws-sso-expired]`, `ERRO[aws-no-profile]`); tempo da CLI maior (60 s) e uma nova tentativa antes de desistir.
6. **Preparação**: passo opcional "CLI da AWS (aba AWS)" na lista (não bloqueia a máquina pronta).

Sem mudança na API: os textos já passam como estão.
