# 0118 — Sentry no PRMake (ferramentas do especialista e análise de bug)

Origem: pedido do usuário (2026-12-03):

> usamos o sentry para os modulos revamp, para ler os logs e toda parte de observabilidade. Vc consegue implantar dentro
> do prmake uma integracao com o sentry e criar tools do especialista e integrar nas analises de bugs (quando fizer
> sentido)?

Decisões do usuário (2026-12-03):
- **Credencial só pessoal**: cada pessoa cola o próprio token de usuário do Sentry em Minhas integrações (integração
  opcional). Quem não tem conta no Sentry fica sem a consulta — a análise segue sem ela.
- **Só leitura**: nada é gravado no Sentry. A issue usada fica registrada no card do PRMake (link/evidência).
- **Sem aba nova** na Bancada: o que a análise/especialista usa aparece como link/evidência do card; o Sentry entra em
  Minhas integrações e em Primeiros passos.

## O que existe hoje (levantado em 2026-12-03)
- Sentry SaaS, região US, uma organização (`o4507857881726976`, ingest `*.ingest.us.sentry.io`), ~20 projetos.
- Back revamp: `UseSentry` no `Program.cs` de cada API (BOS, ActionPlan, CIL, Complaint, Users, Authentication,
  Checklist, KnowledgeCenter, Multilingual, Post, Scorecard, Administration, CustomField, Hashtag) e em lambdas
  (BOS/LPP/UNC/Users). DSN na chave `SentryDsnApi`, o mesmo DSN em todos os appsettings; environment = ambiente do host
  (Development/Edge/HotfixVersion/ReleaseVersion/produção).
- Front revamp (`edv-solvace-apps/projects/lib-shared-core/src/lib/sentry/sentry-init.ts`): `@sentry/angular` com
  environment `local|production|demo|rc|dev|qa`, release `solvace-revamp-angular-<app>@<env>-<data>` e replay de sessão.
- Legado: Sentry em parte do `solvace-core` (work_permit, masterdata_global).

## Requisitos
1. **Integração pessoal "Sentry"** em Minhas integrações: token de usuário (escopos `org:read`, `project:read`,
   `event:read`), guardado cifrado como os outros tokens; opcional (não bloqueia o 1º acesso); guia de como criar o token.
2. **Configuração no PRMake** (nada fixo no código além do padrão de reserva): endereço da API, organização, mapa
   módulo/repositório → projeto(s) do Sentry, mapa ambiente do PRMake → environment(s) do Sentry, limites (janela máxima,
   quantidade de issues/eventos).
3. **Ferramentas do especialista (MCP, somente leitura, com a integração de quem pediu)**:
   - buscar issues por módulo/projeto, ambiente, período e texto (padrão do card: módulo, ambiente e data do relato);
   - detalhar uma issue (id, short id ou link): exceção, mensagem, frames do nosso código, tags (url, transaction,
     release, cliente/host), breadcrumbs resumidos, contagens, primeira/última vez, ambientes afetados;
   - listar eventos de uma issue (quem/qual cliente/qual URL, quando), com filtro.
   Respostas curtas e com teto (nunca o JSON inteiro do Sentry).
4. **Análise de bug (quando fizer sentido)**: na etapa de consultar o ambiente, se o módulo do card é revamp (API, lambda
   ou app Angular) e o relato é de erro (exceção, 500, tela que falha), buscar no Sentry no ambiente e na janela do relato
   (dia ±1, no máximo 7 dias), com teto; a issue que explica o erro vira evidência citada na análise (link no card), com
   "desde quando" e "quantos/quais clientes". Nada encontrado = "Sentry sem ocorrências no período" (não amplia a busca).
   Sem integração = registra que não consultou e segue.
5. **Especialista do caso / Mesa**: sabe quando usar (perguntas "tem erro no Sentry?", "desde quando acontece?",
   "afeta outros clientes?").
6. Texto ao usuário sem jargão; erros do Sentry (401/403/429/timeout) viram mensagem clara do que fazer.
