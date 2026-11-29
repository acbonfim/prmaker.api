# 0108 — Conectar GitHub em três caminhos + canal seguro tela ↔ executor local

Pedido do usuário (2026-11-29): simplificar a configuração inicial do PRMake — hoje as pessoas resistem a usar porque
precisam gerar e colar tokens e digitar comandos. Primeira parte: o GitHub.

> vamos desenvolver essa estrutura agora [OAuth App], mas também vamos dar opção pra o seu plano B [gh via executor],
> e ainda permitir o plano C que hoje é inserir manualmente um access token gerado lá no GitHub.
> O ideal é que quem já tem tudo configurado hoje não seja prejudicado.

## Contexto

- OAuth App **PRMake** já criado pelo usuário (conta `acbonfim`): Client ID `Ov23licNOQeVrVu0uITc`, callback
  `https://api.softhouse.app.br/api/v1/GitHub/oauth/callback` (+ `http://localhost:5083/api/v1/GitHub/oauth/callback`
  opcional), **Device Flow ligado**, **tokens que expiram** (access 8 h + refresh token 6 meses).
- Teste em 2026-11-29: autorização ok (o `code` chegou ao callback), mas a organização **electradv** (repositórios da
  Solvace) mostra ✕ — restringe OAuth Apps e **um owner precisa aprovar uma vez**. Até lá o caminho A não alcança os
  repositórios da organização.
- O **client secret ainda não existe** — será gerado pelo usuário e gravado direto no Secret Manager. Sem ele o caminho A
  fica **desligado** (o botão não aparece) e nada quebra.
- O app do GitHub CLI já é aceito na electradv (token `gho_` do `gh` do usuário lista os repositórios privados).

## O que muda

### Caminho A — "Conectar com GitHub" (OAuth App, web)
1. Em **Minhas integrações → GitHub**, botão **Conectar com GitHub**, visível só quando o servidor tem Client ID e client
   secret (`GET GitHub/oauth/status` → `enabled`).
2. Clique → `GET GitHub/oauth/start` devolve a URL de autorização com `state` assinado (usuário, validade de 10 min, nonce,
   tela de volta) → GitHub → `GET GitHub/oauth/callback?code&state` (anônimo, valida o `state`) → troca o código pelo
   token (client secret só no servidor) → grava na integração pessoal do GitHub → redireciona para a tela com o resultado.
3. **Renovação automática**: o token expira em 8 h; quando faltar pouco (ou o GitHub responder 401), o servidor renova
   com o refresh token, uma renovação por vez por usuário. Refresh vencido/revogado → a integração fica "reconecte".
4. **Acesso à organização**: depois de conectar, o PRMake confere se o token alcança a organização configurada (`Owner`).
   Sem acesso: "a organização X ainda não aprovou o app PRMake — peça a um owner (link para pedir) ou use outro caminho".
5. **Desconectar** revoga a autorização no GitHub (API de grant com o client secret) e limpa a integração.
6. Client ID em configuração do PRMake (semeada por migração, editável); client secret só por configuração de ambiente
   (`GitHub:OAuth:ClientSecret`, Secret Manager em produção). **Nada de secret no banco, no git ou no chat.** O deploy não
   pode passar a exigir um segredo que ainda não existe: o runbook de como ligar fica no `deploy/README.md`.

### Caminho B — "Usar o GitHub desta máquina" (gh, via executor)
7. Na mesma tela, quando o executor desta máquina responde: **Usar o GitHub desta máquina**.
   - `gh` já logado → mostra "@login (desta máquina) — usar no PRMake?"; confirmando, o **executor** lê `gh auth token`
     e manda direto para a API (o token **não passa pelo navegador**); a API valida (`GET /user`) e grava na integração.
   - `gh` não logado → o executor roda `gh auth login --web` na máquina; a tela mostra o código de uso único e o link
     `github.com/login/device`; ao autorizar, segue como acima.
   - `gh` não instalado → orientação de instalação (o instalador da 0110 passa a instalar).
8. O executor **nunca** muda o login do `gh` de quem já está logado nem a configuração global do git.

### Caminho C — token colado (como hoje)
9. Continua igual (campo do token + o passo a passo atual), como "Colar um token".

### Comum aos três
10. A integração guarda como foi conectada (`oauth` | `gh` | `token`), o login do GitHub e, no A, validade/refresh — campos
    internos, fora do formulário. Tudo que já usa o token do GitHub continua funcionando sem mudança.
11. Quem já tem token colado: nada muda (método `token`); pode trocar de caminho quando quiser.
12. A tela mostra "Conectado como @login · via GitHub (web) | GitHub desta máquina | token", alerta de organização sem
    acesso e de token vencido.

### Canal seguro tela ↔ executor local (base desta e da 0109)
13. O servidor local do executor (o mesmo da tela ao vivo, `127.0.0.1:47615`) ganha rotas `/local/*` com:
    - só as origens do PRMake (`liveViewOrigins`), preflight com `Access-Control-Allow-Private-Network`;
    - **token curto** pedido pela tela à API (`POST ExecutionWorker/local-token`, 5 min, uso por propósito) e conferido
      pelo executor na API com a credencial dele — a API só confirma se o token é do **dono do executor**;
    - nada sensível em log; respostas sem segredo.
14. A tela descobre se há executor nesta máquina (`GET /local/hello`), trata a permissão de rede local do Chrome como a
    tela ao vivo e mostra "executor desta máquina não encontrado" quando não responde.

## Fora desta feature
Meus acessos (0109), instalador e repositórios gerenciados (0110), Primeiros passos e IA pelo executor (0111).
