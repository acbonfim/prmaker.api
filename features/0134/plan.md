# 0134 — Plano

| Fase | O quê | Quem |
|---|---|---|
| B1 | Executor 1.23.0: catálogo `Fixes` (diagnóstico + correção por código), `POST/GET /local/setup/fix`, prefixo `[fix:…]` nas falhas (AWS, doctor, preparação, último erro), passo opcional `aws`; `aws_deploy.py`/`aws.sh` com `ERRO[código]`, timeout 60 s + nova tentativa | agente |
| F1 | Front: `parseFix`, componente "Correção sugerida" (texto, botões pelo catálogo, andamento pelo canal local, "Tentar de novo" do que falhou, outra máquina), na aba AWS, Meus executores e Primeiros passos | agente |
| Q1 | Testes + e2e (executor isolado com aws falso: ausente → instalar; lento → tentar de novo; SSO vencido → entrar) | Claude |

Contrato do canal local (`setup`): `POST /local/setup/fix {code}` → `{started}` (409 se outra correção roda; 404 código
desconhecido); `GET /local/setup/fix/{code}` → `{code, running, status: ok|running|error|needs-user, message}`.
Prefixo: `^\[fix:([a-z0-9-]+)\]\s*` no começo da mensagem; o resto é o texto para a pessoa (pt-BR, sem jargão).
