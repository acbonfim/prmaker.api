# 0118 — plano

Branches `feature/0118` em `prform.api-0118` (back + skills) e `prform-app-0118` (front), a partir da origin/master.

## Decisões
- **A API fala direto com o Sentry** (sentry.io é público; diferente da AWS, não precisa da máquina): `SentryService` no
  host (`solvace.prform.api/Sentry/`), HttpClient nomeado com timeout curto (15 s), `Authorization: Bearer <token>` do
  usuário efetivo. Só GET — o cliente recusa qualquer outro verbo.
- **Plugin novo "Sentry Configurations"** (pessoal + opcional), semeado por migração idempotente:
  - fixos (admin, tela de plugins/Configurações → Integrações → Sentry): `ApiBaseUrl` (padrão `https://us.sentry.io/api/0/`),
    `Organization` (slug), `Projects` (tabela módulo/repositório → projetos), `Environments` (tabela ambiente do PRMake →
    environments do Sentry, back e front), `MaxDays` (7), `MaxIssues` (10), `MaxEvents` (20);
  - pessoal: `AuthToken` (sensível pelo nome → cifrado pelo `SensitiveFieldPolicy`), com Label/Help (escopos
    `org:read project:read event:read`, onde criar).
  - Sem token: `PersonalIntegrationRequiredException` → a ferramenta responde "Sentry não configurado para você: Minhas
    integrações → Sentry" (sem quebrar a análise).
- **Ferramentas MCP (`Execution/SentryMcpTools.cs`, `ReadOnly = true`, em `ActingTools` como o GitHub da 0115 → rodam
  com o token de quem pediu; fora do `GovernanceMcpFilter.ReadOnly` — a consulta ao Sentry fica na trilha)**:
  - `prmake_sentry_issues(card?, module?, project?, environment?, query?, from?, to?, sort?)` — com card, o padrão é o
    módulo (campo Module + repositórios do card), o ambiente (Environment/Site do card) e o dia do relato ±1; volta
    tabela curta (short id, título, culprit, eventos, usuários, 1ª/última vez, link).
  - `prmake_sentry_issue(issue)` — id, short id (`BOS-API-1A`) ou link; resumo + evento recomendado: exceção/mensagem,
    frames `in_app` (arquivo:linha:função), request (método + URL sem querystring sensível), tags principais, breadcrumbs
    (últimos 15, linha curta), contagem por ambiente e top valores das tags de cliente/host.
  - `prmake_sentry_events(issue, query?, environment?, limit?)` — eventos (data, ambiente, URL/host, usuário, release).
  - Texto em markdown com teto de tamanho; nada de token/cookie/headers sensíveis (lista de bloqueio).
- **REST para os scripts** (`SentryController`, `[Authorize]`, só GET): `Sentry/status` (integração ok? org e projetos
  visíveis), `Sentry/issues`, `Sentry/issues/{id}`, `Sentry/issues/{id}/events` — o mesmo serviço do MCP.
- **Registro no card**: a issue usada vira link do card/etapa (`prmake_link`, kind `other`, título `Sentry <shortId>`)
  — sem tabela nova.
- **Análise de bug**: etapa `consultar-ambiente` ganha "Sentry (módulos revamp)" no texto padrão (`AnalysisDefaultSteps`
  semeado + reserva do `prmake-plan.sh`); SKILL.md com a regra "Sentry: busca curta e com teto" ao lado da dos logs da
  AWS; `references/consultas.md` §3d (quando, como, o que citar); tabela MCP da skill. Mesma orientação no
  especialista-do-caso, especialista-de-gestão (prompt da Mesa) e executar-item-de-trabalho (`research`).
- **Front**: nada de aba. "Sentry" em Primeiros passos → "quando precisar" (LaterKey `sentry`) e guia da integração
  (`integration-guides.ts`). O cartão em Minhas integrações já é genérico (vem do plugin).

## Fases
| Fase | Onda | Depende | O quê |
|---|---|---|---|
| B1 | 1 | — | `SentrySettings` (parse/padrões), chaves + catálogo 0086 (seção Integrações → Sentry), migração `SeedSentry0118` (plugin pessoal opcional + FieldSettings + texto da etapa `consultar-ambiente`) |
| B2 | 2 | B1 | `SentryClient`/`SentryService` (issues, issue + evento, eventos, tags, short id/link, status), resumo em markdown com teto, erros → mensagens claras, cache curto por token |
| B3 | 2 | B2 | MCP `prmake_sentry_*` + ActingTools + GovernanceMcpFilter; `SentryController`; prompt do especialista/Mesa |
| S1 | 3 | B3 | Skills: analisar-bug (texto, regra, §3d, tabela MCP, reserva do `prmake-plan.sh`), especialista-do-caso, especialista-de-gestao, executar-item-de-trabalho |
| F1 | 1 | — | Primeiros passos (`sentry` em "quando precisar") + guia da integração |
| Q1 | 4 | tudo | Unidade: settings × semente, catálogo, guarda (ActingTools/ReadOnly), resumo do evento com JSON real anonimizado, erros HTTP (handler falso) |
| Q2 | 4 | tudo | e2e local: API local + Sentry real com o token de teste (só leitura) — busca por card, detalhe, eventos, sem token |

## Parte 2 — sub-tarefa própria e fluxos (pedido de 2026-12-03)

> inclui elas nos fluxos pertinentes, principalmente bugs de producao. Podemos usar os logs do sentry para ver onde acontece
> o erro e ter mais informacoes, ja que ele guarda as coisas la. Ter um subtask so pra isso seria o ideal

- **Sub-tarefa `sentry`** (`WorkTaskKind.Sentry`, semeada em `WorkItemTaskKinds`) com `mode`:
  - `investigate`: onde acontece (frames do nosso código), desde quando, quais clientes/ambientes e os logs antes do erro;
  - `verify`: depois do deploy, se a issue parou de receber eventos na release nova.

  Chaves `consultar-sentry`/`investigar-sentry`/`conferir-sentry` e títulos com "Sentry" viram esse tipo.
- **Análise**: etapa própria `consultar-sentry` logo depois de `consultar-base`, antes de `investigar-codigo` (o stacktrace
  aponta onde olhar). Cancelada com motivo quando não cabe. A `consultar-ambiente` volta ao texto de antes.
- **Logs do Sentry** = breadcrumbs: o SDK guarda os logs do `ILogger` e as chamadas HTTP antes do erro.
  - `prmake_sentry_issue` ganha `eventId` e `breadcrumbs` (até 60) e mostra o trace.
  - A tabela de eventos traz o id de cada evento.
- **Fluxos** (`KnownFlows`):
  - `conferir-sentry` opcional depois de `mapear-deploy-aws` nos fluxos de código (com e sem QA) e no tratado pelos itens;
  - desvio "O erro continua no Sentry depois do deploy";
  - `investigar-sentry` opcional no "não reproduz" e no tratado pelos itens, com o desvio "o Sentry mostra o erro do cliente";
  - desvio de Sentry no RCA do bug;
  - acesso, configuração, orientação, duplicado e mudança ficam sem Sentry.
- **Ferramentas** `investigar-no-sentry` e `conferir-no-sentry` (tipo de item `observability`) e a ação inteligente "Sentry".
