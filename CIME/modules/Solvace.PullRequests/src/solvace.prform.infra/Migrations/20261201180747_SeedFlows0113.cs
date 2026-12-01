using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// 0113 — revisão dos fluxos (card 79229), idempotente, no "Skills Configurations":
    /// <list type="bullet">
    /// <item><c>UsAnalysisDefaultSteps</c>: acrescenta "Especificar a US no DevOps" (<c>especificar-us</c>) logo depois de
    /// <c>propor-solucoes</c> — a especificação não era etapa e era pulada;</item>
    /// <item><c>fechamento-rca-us</c>: <c>when.rca = true</c> (aparecia para toda US);</item>
    /// <item><c>rca-pdf</c>: também na US (<c>when.type</c> com <c>user-story</c>);</item>
    /// <item><c>abrir-chamado</c>: a sub-tarefa de chamado sem executor passa a ser da pessoa (era do Claude e ficava sem
    /// "Marcar como resolvido").</item>
    /// </list>
    /// JSON inválido do admin: a linha fica como está. Down desfaz só o que ainda está como esta migração deixou.
    /// </summary>
    public partial class SeedFlows0113 : Migration
    {
        private const string SkillsPlugin = "Skills Configurations";

        private const string SpecStep = """
{"key":"especificar-us","title":"Especificar a US no DevOps","description":"Com a solução escolhida, gravar as 5 seções da especificação nos campos da US (prmake_devops_spec: descrição, especificação de negócio, destaques, especificação técnica e critérios de aceite) e pedir a conferência da pessoa. Conclui citando os campos gravados."}
""";

        private static string Swap(bool up) => $$"""
            DO $mig$
            DECLARE
                r record; opts jsonb; tpls jsonb; steps jsonb; changed boolean; idx int;
                spec jsonb := $sp${{SpecStep}}$sp$::jsonb;
            BEGIN
                FOR r IN
                    SELECT c."Id", c."Options" FROM prform."PluginConfigurations" c
                    JOIN prform."Plugins" p ON p."Id" = c."PluginId"
                    WHERE p."Description" = '{{SkillsPlugin}}' AND NOT p."IsDeleted" AND NULLIF(c."Options", '') IS NOT NULL
                LOOP
                    BEGIN
                        opts := r."Options"::jsonb;
                        IF jsonb_typeof(opts) <> 'array' OR jsonb_typeof(opts -> 0) <> 'object' THEN CONTINUE; END IF;
                        tpls := NULLIF(btrim(COALESCE(opts -> 0 ->> 'WorkItemTemplates', '')), '')::jsonb;
                        steps := NULLIF(btrim(COALESCE(opts -> 0 ->> 'UsAnalysisDefaultSteps', '')), '')::jsonb;
                    EXCEPTION WHEN others THEN
                        CONTINUE;
                    END;
                    changed := false;

                    -- Etapa "Especificar a US" depois de propor-solucoes (ou no fim, se a chave não existir).
                    IF steps IS NOT NULL AND jsonb_typeof(steps) = 'array' THEN
                        IF {{(up ? "true" : "false")}} AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(steps) x WHERE x ->> 'key' = 'especificar-us') THEN
                            SELECT o INTO idx FROM jsonb_array_elements(steps) WITH ORDINALITY AS t(e, o) WHERE t.e ->> 'key' = 'propor-solucoes' LIMIT 1;
                            IF idx IS NULL THEN
                                steps := steps || jsonb_build_array(spec);
                            ELSE
                                SELECT jsonb_agg(e ORDER BY o) INTO steps FROM (
                                    SELECT e, o::numeric AS o FROM jsonb_array_elements(steps) WITH ORDINALITY AS t(e, o)
                                    UNION ALL SELECT spec, idx + 0.5) s;
                            END IF;
                            opts := jsonb_set(opts, '{0,UsAnalysisDefaultSteps}', to_jsonb(steps::text), true); changed := true;
                        ELSIF {{(up ? "false" : "true")}} AND EXISTS (SELECT 1 FROM jsonb_array_elements(steps) x WHERE x = spec) THEN
                            SELECT COALESCE(jsonb_agg(e ORDER BY o), '[]'::jsonb) INTO steps
                            FROM jsonb_array_elements(steps) WITH ORDINALITY AS t(e, o) WHERE t.e <> spec;
                            opts := jsonb_set(opts, '{0,UsAnalysisDefaultSteps}', to_jsonb(steps::text), true); changed := true;
                        END IF;
                    END IF;

                    IF tpls IS NOT NULL AND jsonb_typeof(tpls) = 'array' THEN
                        SELECT COALESCE(jsonb_agg(
                            CASE
                                -- Fechamento do RCA da US: só na US de RCA.
                                WHEN e ->> 'key' = 'fechamento-rca-us' AND jsonb_typeof(e -> 'when') = 'object' THEN
                                    CASE WHEN {{(up ? "true" : "false")}} AND NOT (e -> 'when' ? 'rca')
                                         THEN jsonb_set(e, '{when,rca}', 'true'::jsonb)
                                         WHEN {{(up ? "false" : "true")}} AND (e -> 'when' -> 'rca') = 'true'::jsonb
                                         THEN e #- '{when,rca}'
                                         ELSE e END
                                -- RCA em documento também na US.
                                WHEN e ->> 'key' = 'rca-pdf' AND jsonb_typeof(e -> 'when' -> 'type') = 'array' THEN
                                    CASE WHEN {{(up ? "true" : "false")}} AND NOT ((e -> 'when' -> 'type') ? 'user-story')
                                         THEN jsonb_set(e, '{when,type}', (e -> 'when' -> 'type') || '["user-story"]'::jsonb)
                                         WHEN {{(up ? "false" : "true")}} AND (e -> 'when' -> 'type') = '["epic", "bug", "user-story"]'::jsonb
                                         THEN jsonb_set(e, '{when,type}', '["epic", "bug"]'::jsonb)
                                         ELSE e END
                                -- Chamado do modelo abrir-chamado: da pessoa.
                                WHEN e ->> 'key' = 'abrir-chamado' AND jsonb_typeof(e -> 'tasks') = 'array' THEN
                                    jsonb_set(e, '{tasks}', COALESCE((
                                        SELECT jsonb_agg(
                                            CASE WHEN {{(up ? "true" : "false")}} AND tk ->> 'kind' = 'ticket' AND NOT (tk ? 'executor')
                                                 THEN tk || '{"executor": "user"}'::jsonb
                                                 WHEN {{(up ? "false" : "true")}} AND tk ->> 'kind' = 'ticket' AND tk ->> 'executor' = 'user'
                                                 THEN tk - 'executor'
                                                 ELSE tk END ORDER BY ko)
                                        FROM jsonb_array_elements(e -> 'tasks') WITH ORDINALITY AS k(tk, ko)), '[]'::jsonb))
                                ELSE e
                            END ORDER BY o), '[]'::jsonb) INTO steps
                        FROM jsonb_array_elements(tpls) WITH ORDINALITY AS t(e, o);
                        IF steps IS DISTINCT FROM tpls THEN
                            opts := jsonb_set(opts, '{0,WorkItemTemplates}', to_jsonb(jsonb_pretty(steps)), true); changed := true;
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
