# 0133 — Feed do Mako ao vivo, vigia no relay e PRs na barra do topo

Pedido (2026-12-11): hora exata no feed (minutos + data/hora completa no ⓘ da idade), feed atualizado por rotina no servidor com
aviso em tempo real, PRs do time (inclusive os abertos direto no GitHub) chegando no Mako em ~1 min, item visto = lido (desce
na próxima abertura), lembretes com hora dinâmica ("Em 60 min" vencido), lidos numa seção separada e um ícone de PRs na barra do
topo (aprovar, mesclar, auto-merge, diff completo), seguindo os filtros do Mako. Vigia na máquina do relay (Cloud Run não fica
acordado 24 h).

## Desenho

```
relay (MonsterASP, sempre ligado)                      cime-pullrequest (Cloud Run, acorda só quando precisa)
 MakoWatcher a cada 60 s                                 GET  MakoWatch/config (X-Relay-Key) — a cada 30 min
  ├─ GitHub: GET pulls?state=open por repo (ETag → 304)   POST MakoWatch/wake {repos, cards, heartbeat}
  ├─ DevOps: WIQL ChangedDate > último (1 chamada)          └─ por pessoa com monitor ligado (escopo com a identidade dela):
  └─ mudou? → wake (PR na hora; cards no máx. 5/5 min;         monitores devidos + PRs (repos mudaram) + cards (mudaram),
     sem nada, um "heartbeat" a cada 30 min)                   lembretes vencidos resolvidos → feed + tempo real
```

- Tokens do vigia: o `config` devolve o token global (`GitHub:Token`/PAT do DevOps) ou, sem ele, o da pessoa com o monitor
  ligado mais recente (o relay já é confiável: tem a RelayKey). Só leitura (lista de PRs abertos, ids alterados).
- PRs do time: lista ao vivo do GitHub nos repositórios do time (os com PR pelo PRMake em 90 dias + os escolhidos), filtro do
  monitor (autores = pessoas do PRMake → login do GitHub aprendido, repositórios). PR do PRMake mantém a assinatura `pr:{id}`;
  direto no GitHub = `gh:{repo}#{n}`.
- Auto-merge: GraphQL `enablePullRequestAutoMerge`/`disablePullRequestAutoMerge` com a integração de quem clica.

## Fases

| Fase | O quê |
|---|---|
| B1 | GitHubService: PRs abertos (ETag), login do token, revisões do PR, auto-merge |
| B2 | Mako: opções `Repos`, perfil guarda papéis/login/SweptAt (migração), `PrInbox` (lista + filtros), radar de PRs pelo GitHub |
| B3 | `MakoWatch` (config/wake, X-Relay-Key) + varredura por pessoa (escopo com a identidade) + lembretes vencidos resolvidos |
| B4 | Endpoints `PrInbox` (listar, aprovar, mesclar, auto-merge) |
| B5 | Relay: `MakoWatcher` (BackgroundService) |
| F1 | Feed: idade com minutos ao vivo + dica com data/hora; lembrete com hora dinâmica; visto = lido; seção "Já lidos" |
| F2 | Barra do topo: ícone de PRs com painel (diff, revisar com IA, aprovar, mesclar, auto-merge) |
| Q1 | Testes (unit + harness) e PRs |

## Status (2026-12-11)

Tudo feito numa sessão. Harness `.t0133` (banco `cime0133` no `cime-pg-0112`, API 5133, GitHub falso 55933 com ETag/GraphQL,
front 4233): `e2e_0133.py` 41/41, `e2e_relay.py` 11/11 (PR novo no feed em ~60 s sem tela aberta), `e2e/ui_0133.mjs` 24/24.
Achado no caminho: `GitHub/compare` devolvia 400 sempre (`Error` começa como `""`) — o "Ver diff" do feed nunca abria.
O monitor "PRs para revisar" passou a valer também para `user` (a barra mostra os PRs aos devs); ligado por padrão só para
support/admin, como antes.
