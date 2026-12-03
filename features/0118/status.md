# 0118 — status

| Fase | Status | Notas |
|---|---|---|
| B1 | ✅ | `Sentry/SentrySettings.cs` (`SentryConfigurationKeys`, padrões = semente), catálogo 0086 (Integrações → Sentry: token, organização, endereço, projetos por módulo, ambientes, limites), migração `SeedSentry0118` (plugin pessoal + opcional, `PersonalFields=["AuthToken"]`, FieldSettings; texto da `consultar-ambiente` só se ainda for o semeado). http só no loopback (Sentry falso) |
| B2 | ✅ | `SentryService` (só GET, Bearer do token de quem pediu, projetos em cache 10 min por token, short id/link → id, evento recomendado → latest, tags, eventos, erros 401/403/404/429/400 → orientação; environments conferidos contra os da organização — nome que não existe não filtra, busca em todos e avisa, para nunca dar um falso "sem ocorrências"), `SentryText` (markdown com teto; sem headers/cookies/corpo, URL sem querystring, JWT/Bearer/segredos/e-mail mascarados). Projetos: `project` > mapa da config > descoberta pelo nome (pedaço do slug) |
| B3 | ✅ | MCP `prmake_sentry_issues|issue|events` (`ReadOnly`, em `ActingTools` como o GitHub da 0115), `SentryController` (`status`, `issues`, `issues/{id}`, `issues/{id}/events`, markdown), instruções do MCP, prompt da Mesa (`DeskProfile`, `SpecialistPrompt`). Fora do `GovernanceMcpFilter.ReadOnly` de propósito: consultar o Sentry fica na trilha |
| S1 | ✅ | analisar-bug (regra "Sentry: busca curta e com teto", `consultas.md` §3d, linha na tabela MCP, formato do resultado da `consultar-ambiente`, reserva do `prmake-plan.sh`), especialista-do-caso (passo 1 + tabela), especialista-de-gestao, executar-item-de-trabalho (`research`) |
| F1 | ✅ | front: `SENTRY_PLUGIN` opcional, item "Sentry" em "quando precisar" (dev e Gestão), guia `sentryGuide` (Personal Tokens, escopos de leitura), motivo no "Configurar agora" |
| Q1 | ✅ | prform 886 (+25 `Sentry0118Tests`, catálogo com as chaves do Sentry) · executionplans 574 · governance 118 · front setup-guide 15/15 + `ng build` ok (9 specs antigas já quebradas na master — rodado com o `tsconfig.spec` restrito à pasta, revertido) |
| Q2 | ✅ | `.t0118/` (banco `cime0118` clonado do `cime0117` no `cime-pg-0112`, API 5118, Sentry falso 55918). `e2e.py` 17/17: sem token (MCP orienta, REST 403, não fica pendente), Minhas integrações (aparece, salva cifrado), busca por módulo+ambiente (project id e só os environments que existem; ambiente sem environment no Sentry busca em todos e avisa), detalhe por short id sem dado sensível, eventos pelo link, só GET e sempre o token de quem pediu, token revogado → orientação sem vazar o token, outra pessoa sem token. Migração Down/Up ok |
| Q3 | ⏳ | Dados reais: conferir no Sentry de verdade os nomes dos environments (back/front) e se a descoberta pelo nome acha os projetos de cada módulo; ajustar o mapa da configuração se preciso |

## Log
- 2026-12-03: spec e plano (credencial só pessoal, só leitura, sem aba nova); B1–B3, S1, F1, Q1, Q2.
