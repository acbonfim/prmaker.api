# 0130 — Chaves com validade, revogação e permissões

Pedido (2026-12-11): parar de guardar api-key que nunca expira na máquina. Chaves novas com data de expiração, revogáveis
uma a uma e com permissões escolhidas antes de criar; tela para criar/ver/revogar; desligar as chaves antigas **sem
travar ninguém** (quem perder a chave volta em um passo simples). Faz parte de um conjunto:

- **0130** (esta) — chaves com validade + tela + desligamento das antigas.
- **0131** — login do PRMake no Claude Code pelo navegador (OAuth do MCP), sem chave em arquivo.
- **0132** — instalação por cliques: a tela instala o executor e o executor faz o resto.

O PRMake é piloto: nada aqui depende de aprovação de admin (Claude Team "Solvace SAS", owners da `electradv`, Apple/Windows
para assinar binário).

## Como é hoje (levantamento de 2026-12-11)

- Um segredo só (`Auth:Secret`) assina tudo: sessão da web, api-key, credencial do executor, token do caso e da Base;
  o token do canal local e o `state` do GitHub usam chaves derivadas dele.
- A api-key (`GET v2/integration/key/generate`) já nasce com `exp` no passado; a API aceita porque valida com
  `ValidateLifetime=false`. Cada login na web gera mais uma chave permanente; nenhuma fica registrada; a única forma de
  derrubar é desativar a pessoa. Remover serviço ou trocar papel não muda chave já emitida.
- Na máquina: `~/.claude/prmake-token.txt`, cabeçalho do MCP em `~/.claude.json`, `PRMAKE_TOKEN` no histórico do shell.
- Credencial do executor: sem `exp`, mas revogável (jti = `ExecutionWorker.CredentialId`).
- Trocar `Auth:Secret` hoje = tudo cai de uma vez (os dois serviços têm uma chave só, sem `kid`) e a assinatura inválida
  volta **403**, que o front não trata como sessão encerrada.

## O que muda

### 1. Registro de chaves (servidor)
- Tabela `auth."AccessKeys"`: id (= `jti`), dono, tipo, nome, permissões, criada em, expira em, último uso (data, IP,
  origem), revogada em/por/motivo, máquina (executor), substituída por.
- Tipos: `session` (a web), `personal` (criada pela pessoa), `executor`, `claude` (0131), `job` (token curto de uma
  execução do executor). Token do caso e da Base continuam como hoje, mas com `exp` respeitado.
- Toda chave nova é JWT com `kid` + `jti` + `exp`. A API confere assinatura, **validade** e o registro (cache curto,
  revogação vale em até 30 s). Chave sem `kid` = **antiga** (ver item 4).
- **Chaveiro de assinatura**: `Auth:SigningKeys` (lista `kid` → segredo, uma ativa) nos dois serviços, em vez de um
  segredo único. Trocar de segredo vira rotina: entra uma chave nova, a antiga só valida até sair da lista.
- Assinatura inválida, chave vencida ou revogada → **401** com motivo (`expired`, `revoked`, `legacy_disabled`) e
  cabeçalho `WWW-Authenticate` (prepara a 0131).

### 2. Validade padrão (editável em Configurações → Segurança)
| Tipo | Validade | Renovação |
|---|---|---|
| `session` (web) | 12 h | renovada junto com o login da web (o refresh troca a chave); sair revoga |
| `personal` | escolhida ao criar: 7, 30, 90, 180 ou 365 dias (padrão 30), máx. configurável (365) | não renova; avisa 7 dias antes |
| `executor` | 30 dias | o executor renova sozinho quando faltar menos da metade; máquina desligada além da validade = parear de novo (0132) |
| `job` | duração do pedido + margem (máx. 6 h) | não renova |
| `claude` (0131) | acesso 1 h + renovação 30 dias | o Claude Code renova sozinho |

### 3. Permissões (escolhidas antes de criar)
Nunca passam do que o papel da pessoa permite. Grupos, cada um com texto simples na tela:
- **Tudo o que você faz na tela** (`full`) — equivale à chave de hoje; só para quem marcar e com aviso.
- **Skills e executor** (`skills`) — plano de execução, cards, DevOps, Timeline, Base, governança, MCP; sem telas de
  administração, Configurações, usuários.
- **Somente leitura** (`read`) — só `GET` e ferramentas MCP de leitura.
- **Base Solvace** (`base`) — só busca/leitura da Base.
Implementação: escopo → lista de rotas + filtro de ferramentas MCP (mesmo modelo do `ExecutorCredentialMiddleware` e do
`BaseAskGuard`). `executor` e `job` recebem `skills`.

### 4. Desligar as chaves antigas sem travar ninguém
1. **Convivência**: no deploy as antigas continuam valendo. Cada uso de chave antiga é registrado (pessoa, origem:
   navegador, skills, MCP, executor, outro) — painel **Chaves antigas em uso** para admin, por pessoa e máquina.
2. **Migração automática**:
   - Navegador: o login/refresh já passam a emitir `session`; a chave antiga do `localStorage` é trocada sozinha.
   - Executor: a versão nova troca a própria credencial antiga por uma `executor` nova (`POST ExecutionWorker/credential/upgrade`)
     sem a pessoa fazer nada.
   - Skills na máquina: passam a pedir token ao executor (`prmake-agent token`, token `job` curto) em vez de ler
     `prmake-token.txt`; o arquivo é apagado quando o executor confirma que funciona.
   - MCP do Claude Code: 0131 (login pelo navegador); até lá, o executor regrava o cabeçalho com uma `personal` de
     permissão `skills`.
3. **Aviso para quem ainda usa**: faixa na tela "Sua máquina ainda usa a chave antiga — Atualizar" (leva ao passo único da 0132).
4. **Data de corte**: admin define em Configurações → Segurança (`LegacyKeysUntil`, vazio = sem corte). Depois dela a
   chave antiga recebe 401 `legacy_disabled` com a mensagem "Esta chave foi desativada. Entre no PRMake e use
   Instalar nesta máquina". A web nunca trava: basta entrar de novo (senha ou biometria).
5. **Troca dos segredos** (operação, depois do corte): `Auth:Secret` sai do chaveiro; `Auth:SecretRefresh` trocado
   (todo mundo entra de novo uma vez). Runbook em `deploy/README.md`. Segredos novos só ASCII, ≥ 64 caracteres.

### 5. Tela **Minhas chaves** (menu do perfil, no lugar de "Minha API Key")
- Lista: nome, tipo (com ícone: navegador, máquina/executor, Claude Code, criada por você), permissões, criada,
  expira (aviso perto de vencer), último uso (quando, de onde). Filtro "ativas / vencidas / revogadas".
- **Criar chave**: nome → permissões (passo obrigatório, com o que cada uma libera) → validade → mostra **uma vez** com
  Copiar e o aviso de que não aparece de novo.
- **Revogar** (com confirmação) e **Revogar todas as outras** (encerra sessões e máquinas, menos a atual).
- Admin: aba **Todas as chaves** (por pessoa, revogar) + painel de chaves antigas em uso + data de corte.

## Achados de segurança no levantamento (corrigir junto, baixo custo)
- Sair (menu do topo) não limpa a api-key nem o acesso no navegador → sair passa a revogar a `session` e limpar.
- 403 por assinatura inválida → 401 (o front já trata 401 como sessão encerrada).
- `user/is-user-active` e `Service/HasAccessToService(s)` são anônimos (permitem descobrir usuários) → exigir chave
  interna entre serviços.
- Código de redefinição de senha: 6 dígitos de `System.Random`, sem limite de tentativas → gerador criptográfico +
  limite por usuário/IP.
- "Lembrar login" guarda **usuário e senha** no navegador com chave fixa do bundle → guardar só o usuário (a biometria
  da 0125 cobre o login rápido).

## Fora do escopo
Login do Claude Code no PRMake (0131), instalação por cliques (0132), SSO Microsoft (adiado), assinatura de binários.
