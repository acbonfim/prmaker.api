# 0121 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `execution."WorkerVpns"` (migração `WorkerVpn0121`): estado informado pelo executor + pedido pendente (código só até o executor pegar, máx. 2 min). `VpnService` + `GET Vpn`, `POST Vpn/{worker}/connect|disconnect` (só máquina própria, online, executor ≥ 1.14.0 → 409 `NO_EXECUTOR`/`OUTDATED_EXECUTOR`), `POST VpnExecutor/next|status` (credencial do executor; liberado no `ExecutorCredentialMiddleware`, fora da trilha da governança). Relay só acorda; tela recebe `vpnChanged` `{userId}` no `execplan-pending`. Testes: `WorkerVpn0121Tests` (16), `Vpn0121Tests` (8) |
| B2 | ✅ | Executor 1.14.0: `Vpn/VpnEngine` (gerenciamento do OpenVPN 2.6 por conexões curtas — o motor repete o `>HOLD`/`>PASSWORD` pendente; `SCRV1`, formato concatenado, `CRV1`, `CR_TEXT`; recusa/sessão vencida → "pede o código"; desligar = `hold on` + `SIGTERM`, o serviço sobe de novo no hold), `VpnDetector` (macOS `scutil --nc list` + `service_state.json` do OpenVPN Connect; Windows/Linux interfaces ativas: OpenVPN Connect/TAP/Wintun/WireGuard/PPP, `tun/tap/wg/ppp`), `VpnRunner` (laço próprio no `Runner`: pedido ao acordar, conferência a cada 15 s, avisa só se muda ou a cada 5 min; motor reiniciando não alarma por 45 s; recusa fica na tela), `prmake-agent vpn setup|status|connect|disconnect|remove` (perfil do OpenVPN Connect, senha só em `~/.prmake-agent/vpn.json` 600, serviço do sistema: LaunchDaemon `br.app.softhouse.prmake-vpn` / systemd `prmake-vpn` / tarefa do SYSTEM "PRMake VPN"; DNS no macOS por script `scutil`, Linux pelo script da distribuição). Testes `Vpn0121Tests` (20, OpenVPN falso) — executor 151/151; publicação trimmed sem aviso novo. Real nesta máquina: `vpn status` reconheceu o OpenVPN Connect conectado |
| F1 | ⏳ | |
| Q1 | ⏳ | |

## Log
- 2026-12-04: pedido (VPN pela barra, remoto, código do 2FA pela tela); pesquisa: o OpenVPN Connect não aceita o código por comando → motor OpenVPN 2.6 com o mesmo perfil, preparado uma vez com administrador. Spec e plano.
