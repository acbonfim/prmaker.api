# 0132 — Plano

Pedido (2026-12-11): configuração inicial por cliques — a tela instala o executor e o executor faz o resto. Na linha da
0131 (e do que o usuário esperava): **a máquina se conecta à conta por uma tela "Permitir"**, não por chave colada.
Merge automático de back+front no fim. Depois desta, o admin pode marcar o corte das chaves antigas.

## Fluxo
1. Primeiros passos (ou Meus executores → Adicionar máquina): **uma linha igual para todo mundo, sem chave nem código**:
   - macOS/Linux: `curl -fsSL https://api.softhouse.app.br/install.sh | bash`
   - Windows (PowerShell): `irm https://api.softhouse.app.br/install.ps1 | iex`
   (binário não assinado é barrado se vier do navegador — a linha é o único passo fora da tela.)
2. O instalador baixa o executor (rota anônima, confere o sha256 publicado), limpa a quarentena/assina ad-hoc no macOS e
   roda `prmake-agent pair`: pede um pareamento (`POST /pair/start`), mostra no terminal o código **ABCD-2345** e abre o
   navegador em `{front}/maquina/conectar?code=ABCD-2345`.
3. Tela **"Conectar esta máquina ao seu PRMake?"** (exige login): nome da máquina, sistema, o código para conferir com o
   terminal, aviso "só permita se você acabou de instalar nesta máquina" → **Permitir** / Negar.
4. O executor (que consulta `POST /pair/poll`) recebe a credencial (`executor`, 0130), instala o serviço (com o PATH
   completo) e começa a **preparação**; o terminal diz "Continue na tela do PRMake".
5. Primeiros passos mostra a lista ao vivo pelo canal local (`/local/setup`): dependências, Claude Code, **Entrar no
   Claude** (botão → `claude auth login` abre o navegador), skills/hooks/permissões, **Autorizar o Claude Code** (0131),
   repositórios, GitHub ("quando precisar", como hoje). Cada item: pronto / fazendo / precisa de você (botão) / erro
   (Tentar de novo + detalhe).

## Contratos
### API
- Anônimas: `GET /install.sh`, `GET /install.ps1` (bootstrap com a base da API); `GET /agent` → `{version, rids, sha256:{rid:hex}}`;
  `GET /agent/{rid}` (binário).
- `POST /pair/start` (anônima, limite por IP) `{host, name, os, arch, agentVersion}` → `{pairingId, deviceSecret, userCode,
  verificationUrl, expiresIn: 900, interval: 3}`.
- `POST /pair/poll` (anônima) `{pairingId, deviceSecret}` → 202 `{status:"pending"}` | 200 `{status:"approved", worker, token,
  apiBase, liveViewOrigins}` (uma vez só) | 410 `{status:"denied"|"expired"|"used"}`.
- Tela (sessão do navegador): `GET api/v1/ExecutionWorker/pairing/{userCode}` → `{userCode, host, name, os, arch, agentVersion,
  createdAt, expiresAt, status}`; `POST api/v1/ExecutionWorker/pairing/{userCode} {approve}` → `{status, workerId?}`.
- Tabela `execution.ExecutionPairings` (Id, UserCode, DeviceSecretHash, Host, Name, Os, Arch, AgentVersion, Ip, CreatedAt,
  ExpiresAt, Status, ApprovedBy, ClaimsJson, WorkerId).
### Executor 1.22.0
- `prmake-agent pair [--api URL] [--no-browser]` (já pareado = diz e sai 0; negado/expirado = sai 3).
- `install`: PATH do serviço completo (Homebrew, /usr/local/bin, ~/.local/bin, ~/bin, Git Bash no Windows + o atual).
- Canal local, propósito `setup`: `GET /local/setup/status` → `{running, steps:[{id, label, status: ok|pending|running|needs-user|error,
  message, action?}]}`; `POST /local/setup/run {step?}` (sem step = tudo o que dá sem a pessoa). Passos: `deps`, `claude`,
  `claude-login` (ação: `claude auth login --claudeai`), `skills` (ferramenta + `prmake-skills.sh install` sem perguntas, com
  a chave curta), `mcp` (0131: ação Autorizar), `repos`.
- Origens do canal local vêm do pareamento (`liveViewOrigins`), somadas às de sempre.
### Front
- Página `/maquina/conectar?code=` (Permitir/Negar), fora do layout, como o `/oauth/consent`.
- Primeiros passos → executor: a linha por sistema (abas macOS/Linux/Windows, Copiar) e, com o executor desta máquina
  respondendo, a lista ao vivo do `/local/setup` com os botões; Meus executores → "Adicionar máquina" leva ao mesmo.
- Aviso da chave antiga (`install`) e Skills apontam para Primeiros passos (não mais chave + comando).

## Fases
| Fase | O quê |
|---|---|
| B1 | API: bootstrap/agente anônimos com sha256, pareamento (start/poll/ver/aprovar), migração, limite por IP |
| B2 | Executor 1.22.0 + `skills/_tooling/bootstrap.sh`/`.ps1`: pair, PATH do serviço, `/local/setup` |
| F1 | Front: Permitir da máquina, Primeiros passos com a linha e a lista ao vivo, atalhos |
| Q1 | Testes + e2e (bootstrap real com HOME isolado contra a API local, Permitir no navegador, preparação com passos falsos) |
