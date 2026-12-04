# 0121 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `execution."WorkerVpns"` (migração `WorkerVpn0121`): estado informado pelo executor + pedido pendente (código só até o executor pegar, máx. 2 min). `VpnService` + `GET Vpn`, `POST Vpn/{worker}/connect|disconnect` (só máquina própria, online, executor ≥ 1.14.0 → 409 `NO_EXECUTOR`/`OUTDATED_EXECUTOR`), `POST VpnExecutor/next|status` (credencial do executor; liberado no `ExecutorCredentialMiddleware`, fora da trilha da governança). Relay só acorda; tela recebe `vpnChanged` `{userId}` no `execplan-pending`. Testes: `WorkerVpn0121Tests` (16), `Vpn0121Tests` (8) |
| B2 | ⏳ | |
| F1 | ⏳ | |
| Q1 | ⏳ | |

## Log
- 2026-12-04: pedido (VPN pela barra, remoto, código do 2FA pela tela); pesquisa: o OpenVPN Connect não aceita o código por comando → motor OpenVPN 2.6 com o mesmo perfil, preparado uma vez com administrador. Spec e plano.
