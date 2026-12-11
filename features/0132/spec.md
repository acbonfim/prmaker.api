# 0132 — Instalação por cliques (o executor faz o resto)

Pedido (2026-12-11): em vez de pedir comandos, a configuração inicial é feita por cliques no PRMake: a tela baixa e
inicia o executor e o executor faz as demais instalações e integrações, mostrando o andamento. Depende da 0130 (chaves)
e da 0131 (login do Claude no PRMake).

## Limite honesto (sem aprovação para assinar binário)
Binário baixado pelo navegador e não assinado é barrado no macOS (Gatekeeper; desde o macOS 15 só em Ajustes →
"Abrir mesmo assim") e avisado no Windows (SmartScreen). Então o **primeiro passo** fica:
- **macOS/Linux**: uma linha curta, sem chave: `curl -fsSL https://api.softhouse.app.br/i/K7QX-29MD | bash`
  (código de uso único, vale 10 min, criado pelo botão; nada sensível no histórico).
- **Windows**: botão **Baixar instalador** (`PRMake-Setup.exe`, aviso "Executar assim mesmo") ou a linha do PowerShell.
Com assinatura aprovada no futuro (Apple Developer ID + Windows), vira só o download. Tudo depois disso é clique.

## Fluxo
1. **Primeiros passos → Instalar nesta máquina**: gera o código (`POST Setup/codes`) e mostra o passo único.
2. O passo único baixa o executor **com o código** (rota anônima que só aceita código válido), instala o serviço,
   e o executor **pareia** com o código: recebe a credencial `executor` (0130). Nenhuma chave da pessoa vai para a máquina.
3. A tela percebe o executor (`/local/hello` + servidor) e passa a mostrar a **lista de instalação** com o andamento
   ao vivo (mesmo modelo do "Preparar" da VPN, `POST/GET /local/setup`):
   - dependências: jq, python3, git/Git Bash, gh, ffmpeg (sem admin quando possível; com admin pela janela do sistema);
   - Claude Code (instalador oficial) e **Entrar no Claude** (botão → o executor abre o login do Claude no navegador;
     a tela confere com `claude auth status`);
   - skills, subagentes, hooks e permissões (o que o `prmake-skills.sh install` faz hoje, sem perguntas);
   - **Conectar o PRMake no Claude** (0131: cadastra o MCP e abre o login do PRMake no navegador);
   - GitHub (os caminhos da 0108), repositórios (0110), Meus acessos (0109) — "quando precisar", como hoje.
4. Cada passo: pendente / fazendo / feito / precisa de você (com o botão) / erro (com "Tentar de novo" e o detalhe).
5. **Reinstalar/atualizar** usa o mesmo fluxo (é o destino do aviso "Sua máquina ainda usa a chave antiga" da 0130).

## Ajustes no executor
- Modo **não pareado**: sobe o servidor local só com `/local/hello` e `/local/pair` (hoje sem credencial ele sai).
- Origens permitidas vêm do servidor no pareamento (hoje fixas no `config.json`).
- O serviço (LaunchAgent / tarefa agendada) monta o PATH completo (Homebrew, `~/.local/bin`, Git Bash), em vez de
  copiar o PATH de quem instalou.
- `prmake-agent token` (0130) para as skills; o `prmake-token.txt` deixa de existir.
- Atualização automática passa a conferir o hash publicado (`GET ExecutionWorker/agent` devolve sha256 por RID).

## Fora do escopo
Plugin do Claude Code (marketplace) — fica para depois; hoje o ganho é pequeno sem configuração da organização e as
permissões continuam no `settings.json` de qualquer forma.
