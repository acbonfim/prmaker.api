using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// 0118 (parte 2) — o Sentry ganha sub-tarefa própria. Idempotente, só acrescenta no "Skills Configurations":
    /// <list type="bullet">
    /// <item>etapa <c>consultar-sentry</c> no plano de análise, logo depois de <c>consultar-base</c> (o stacktrace aponta onde
    /// olhar no código), se faltar; a <c>consultar-ambiente</c> volta ao texto de antes da 0118 se ainda estiver no texto dela;</item>
    /// <item>tipo de sub-tarefa <c>sentry</c> (investigate | verify), tipo de item <c>observability</c> e as ferramentas
    /// <c>investigar-no-sentry</c> e <c>conferir-no-sentry</c>, se faltarem.</item>
    /// </list>
    /// JSON inválido do admin: a linha fica como está. Down tira só o que ainda está exatamente como esta migração pôs.
    /// </summary>
    public partial class SeedSentryFlows0118 : Migration
    {
        private const string SkillsPlugin = "Skills Configurations";

        public const string NewStep = """
{ "key": "consultar-sentry", "title": "Consultar o Sentry", "description": "Módulo revamp com erro relatado: a issue do Sentry no ambiente e no dia do relato ±1 — onde acontece (frames do nosso código), desde quando, quais clientes/ambientes e os logs antes do erro; o stacktrace aponta onde olhar no código. Legado, só dados ou pedido de melhoria: cancelar com o motivo." }
""";

        public const string AmbienteText0118 = SeedSentry0118.NewStepDescription;
        public const string AmbienteTextOriginal = SeedSentry0118.OldStepDescription;

        public const string NewKind = """
{ "kind": "sentry", "label": "Sentry", "icon": "monitor_heart", "executor": "claude",
  "description": "Erros dos módulos revamp no Sentry — somente leitura, com o token pessoal de quem executa (prmake_sentry_*). mode=investigate: onde acontece (frames do nosso código, conferidos no código), desde quando (1ª vez/1ª release), quais clientes e ambientes (eventos e tags) e os logs antes do erro (breadcrumbs); o link da issue vai para o card. mode=verify: depois do deploy, se a issue parou de receber eventos na release nova.",
  "params": [
    { "key": "mode", "label": "Modo (investigate = investigar; verify = conferir depois do deploy)", "required": true },
    { "key": "module", "label": "Módulo (repositório ou chave da Base; vazio = o do card)" },
    { "key": "environment", "label": "Ambiente (dev, qa, sandboxefeso, sandboxrt, edge, demo, prod; vazio = o do card)" },
    { "key": "issue", "label": "Issue do Sentry (link ou short id; vazio = procurar)" },
    { "key": "query", "label": "O que procurar (texto do erro, rota, tela)", "input": "textarea" },
    { "key": "from", "label": "Desde (ISO; vazio = dia do relato -1, ou o deploy no verify)" },
    { "key": "to", "label": "Até (ISO; vazio = agora)" }
  ] }
""";

        public const string NewItemType = """
{ "key": "observability", "label": "Sentry/observabilidade", "icon": "monitor_heart", "color": "#7c4dff", "description": "Erros e eventos dos módulos revamp no Sentry: investigar onde e desde quando acontece, e conferir depois do deploy." }
""";

        public const string InvestigateTemplate = """
{
  "key": "investigar-no-sentry", "type": "observability", "group": "Investigação", "icon": "monitor_heart",
  "title": "Investigar o erro no Sentry",
  "description": "O Claude procura no Sentry (somente leitura, com o seu token) o erro do card no módulo revamp: onde acontece no código, desde quando, quais clientes e ambientes e os logs antes do erro. O resultado fica na sub-tarefa e o link da issue no card.",
  "when": { "type": ["bug"] },
  "ask": [
    { "key": "environment", "label": "Ambiente (opcional — padrão: o relatado no card)", "input": "text", "required": false },
    { "key": "issue", "label": "Issue do Sentry (opcional — link ou short id)", "input": "text", "required": false },
    { "key": "query", "label": "O que procurar (opcional — padrão: o erro do card)", "input": "textarea", "required": false }
  ],
  "tasks": [
    { "title": "Investigar o erro no Sentry", "kind": "sentry",
      "params": { "mode": "investigate", "module": "", "environment": "{ask:environment}", "issue": "{ask:issue}", "query": "{ask:query}", "from": "", "to": "" } }
  ]
}
""";

        public const string VerifyTemplate = """
{
  "key": "conferir-no-sentry", "type": "observability", "group": "QA", "icon": "monitor_heart",
  "title": "Conferir o erro no Sentry depois do deploy",
  "description": "Depois do deploy da correção, o Claude confere no Sentry (somente leitura, com o seu token) se a issue parou de receber eventos na release nova — a prova de que a correção funcionou no ambiente, principalmente em produção.",
  "when": { "type": ["bug"] },
  "ask": [
    { "key": "issue", "label": "Issue do Sentry (opcional — padrão: a citada na análise)", "input": "text", "required": false },
    { "key": "environment", "label": "Ambiente (opcional — padrão: onde o deploy chegou)", "input": "text", "required": false },
    { "key": "from", "label": "Desde quando olhar (opcional — padrão: o deploy)", "input": "text", "required": false }
  ],
  "tasks": [
    { "title": "Conferir o erro no Sentry depois do deploy", "kind": "sentry",
      "params": { "mode": "verify", "module": "", "environment": "{ask:environment}", "issue": "{ask:issue}", "query": "", "from": "{ask:from}", "to": "" } }
  ]
}
""";

        private static string Q(string text) => text.Replace("'", "''");

        private static string Swap(bool up) => $$"""
            DO $mig$
            DECLARE
                r record; opts jsonb; steps jsonb; kinds jsonb; types jsonb; tpls jsonb; i int; pos int; changed boolean;
                ns jsonb := $ns${{NewStep}}$ns$::jsonb;
                nk jsonb := $nk${{NewKind}}$nk$::jsonb;
                ni jsonb := $ni${{NewItemType}}$ni$::jsonb;
                t1 jsonb := $t1${{InvestigateTemplate}}$t1$::jsonb;
                t2 jsonb := $t2${{VerifyTemplate}}$t2$::jsonb;
                amb_from text := '{{Q(up ? AmbienteText0118 : AmbienteTextOriginal)}}';
                amb_to text := '{{Q(up ? AmbienteTextOriginal : AmbienteText0118)}}';
            BEGIN
                FOR r IN
                    SELECT c."Id", c."Options" FROM prform."PluginConfigurations" c
                    JOIN prform."Plugins" p ON p."Id" = c."PluginId"
                    WHERE p."Description" = '{{SkillsPlugin}}' AND NOT p."IsDeleted" AND NULLIF(c."Options", '') IS NOT NULL
                LOOP
                    BEGIN
                        opts := r."Options"::jsonb;
                        IF jsonb_typeof(opts) <> 'array' OR jsonb_typeof(opts -> 0) <> 'object' THEN CONTINUE; END IF;
                        steps := NULLIF(btrim(COALESCE(opts -> 0 ->> 'AnalysisDefaultSteps', '')), '')::jsonb;
                        kinds := NULLIF(btrim(COALESCE(opts -> 0 ->> 'WorkItemTaskKinds', '')), '')::jsonb;
                        types := NULLIF(btrim(COALESCE(opts -> 0 ->> 'WorkItemTypes', '')), '')::jsonb;
                        tpls := NULLIF(btrim(COALESCE(opts -> 0 ->> 'WorkItemTemplates', '')), '')::jsonb;
                    EXCEPTION WHEN others THEN
                        CONTINUE;
                    END;
                    changed := false;

                    -- Etapas da análise: consultar-sentry depois de consultar-base; texto da consultar-ambiente.
                    IF steps IS NOT NULL AND jsonb_typeof(steps) = 'array' THEN
                        IF {{(up ? "true" : "false")}} AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(steps) x WHERE x ->> 'key' = ns ->> 'key') THEN
                            pos := NULL;
                            FOR i IN 0 .. jsonb_array_length(steps) - 1 LOOP
                                IF steps -> i ->> 'key' = 'consultar-base' THEN pos := i; END IF;
                            END LOOP;
                            IF pos IS NULL THEN
                                FOR i IN 0 .. jsonb_array_length(steps) - 1 LOOP
                                    IF pos IS NULL AND steps -> i ->> 'key' = 'investigar-codigo' THEN pos := i - 1; END IF;
                                END LOOP;
                            END IF;
                            IF pos IS NOT NULL THEN
                                SELECT jsonb_agg(e ORDER BY o) INTO steps FROM (
                                    SELECT e, o::numeric AS o FROM jsonb_array_elements(steps) WITH ORDINALITY AS t(e, o)
                                    UNION ALL SELECT ns, pos + 1.5) z;
                                changed := true;
                            END IF;
                        ELSIF {{(up ? "false" : "true")}} AND EXISTS (SELECT 1 FROM jsonb_array_elements(steps) x WHERE x = ns) THEN
                            SELECT COALESCE(jsonb_agg(e ORDER BY o), '[]'::jsonb) INTO steps
                            FROM jsonb_array_elements(steps) WITH ORDINALITY AS t(e, o) WHERE t.e <> ns;
                            changed := true;
                        END IF;
                        FOR i IN 0 .. jsonb_array_length(steps) - 1 LOOP
                            IF steps -> i ->> 'key' = 'consultar-ambiente' AND steps -> i ->> 'description' = amb_from THEN
                                steps := jsonb_set(steps, ARRAY[i::text, 'description'], to_jsonb(amb_to));
                                changed := true;
                            END IF;
                        END LOOP;
                        IF changed THEN
                            opts := jsonb_set(opts, '{0,AnalysisDefaultSteps}', to_jsonb(steps::text), true);
                        END IF;
                    END IF;

                    IF kinds IS NOT NULL AND jsonb_typeof(kinds) = 'array' THEN
                        IF {{(up ? "true" : "false")}} AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(kinds) x WHERE x ->> 'kind' = nk ->> 'kind') THEN
                            kinds := kinds || jsonb_build_array(nk);
                            opts := jsonb_set(opts, '{0,WorkItemTaskKinds}', to_jsonb(jsonb_pretty(kinds)), true); changed := true;
                        ELSIF {{(up ? "false" : "true")}} AND EXISTS (SELECT 1 FROM jsonb_array_elements(kinds) x WHERE x = nk) THEN
                            SELECT COALESCE(jsonb_agg(e ORDER BY o), '[]'::jsonb) INTO kinds
                            FROM jsonb_array_elements(kinds) WITH ORDINALITY AS t(e, o) WHERE t.e <> nk;
                            opts := jsonb_set(opts, '{0,WorkItemTaskKinds}', to_jsonb(jsonb_pretty(kinds)), true); changed := true;
                        END IF;
                    END IF;

                    IF types IS NOT NULL AND jsonb_typeof(types) = 'array' THEN
                        IF {{(up ? "true" : "false")}} AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(types) x WHERE x ->> 'key' = ni ->> 'key') THEN
                            types := types || jsonb_build_array(ni);
                            opts := jsonb_set(opts, '{0,WorkItemTypes}', to_jsonb(jsonb_pretty(types)), true); changed := true;
                        ELSIF {{(up ? "false" : "true")}} AND EXISTS (SELECT 1 FROM jsonb_array_elements(types) x WHERE x = ni) THEN
                            SELECT COALESCE(jsonb_agg(e ORDER BY o), '[]'::jsonb) INTO types
                            FROM jsonb_array_elements(types) WITH ORDINALITY AS t(e, o) WHERE t.e <> ni;
                            opts := jsonb_set(opts, '{0,WorkItemTypes}', to_jsonb(jsonb_pretty(types)), true); changed := true;
                        END IF;
                    END IF;

                    IF tpls IS NOT NULL AND jsonb_typeof(tpls) = 'array' THEN
                        IF {{(up ? "true" : "false")}} THEN
                            IF NOT EXISTS (SELECT 1 FROM jsonb_array_elements(tpls) x WHERE x ->> 'key' = t1 ->> 'key') THEN
                                tpls := tpls || jsonb_build_array(t1); changed := true;
                            END IF;
                            IF NOT EXISTS (SELECT 1 FROM jsonb_array_elements(tpls) x WHERE x ->> 'key' = t2 ->> 'key') THEN
                                tpls := tpls || jsonb_build_array(t2); changed := true;
                            END IF;
                        ELSIF EXISTS (SELECT 1 FROM jsonb_array_elements(tpls) x WHERE x = t1 OR x = t2) THEN
                            SELECT COALESCE(jsonb_agg(e ORDER BY o), '[]'::jsonb) INTO tpls
                            FROM jsonb_array_elements(tpls) WITH ORDINALITY AS t(e, o) WHERE t.e <> t1 AND t.e <> t2;
                            changed := true;
                        END IF;
                        IF changed THEN
                            opts := jsonb_set(opts, '{0,WorkItemTemplates}', to_jsonb(jsonb_pretty(tpls)), true);
                        END IF;
                    END IF;

                    IF changed THEN
                        UPDATE prform."PluginConfigurations" SET "Options" = opts::text WHERE "Id" = r."Id";
                    END IF;
                END LOOP;
            END
            $mig$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Swap(true));

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Swap(false));
    }
}
