using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// Card 80291: tipo de sub-tarefa <c>pr-merge</c> ("Aguardar o merge") no "Skills Configurations" se faltar — a espera do merge
    /// depois do PR e do pedido de aprovação no Teams, acompanhada pelo servidor. Idempotente; JSON inválido do admin fica como está.
    /// Down tira só o que ainda está exatamente como esta migração pôs.
    /// </summary>
    public partial class SeedMergeWait80291 : Migration
    {
        private const string SkillsPlugin = "Skills Configurations";

        public const string NewKind = """
{ "kind": "pr-merge", "label": "Aguardar o merge", "icon": "merge", "executor": "claude",
  "description": "Espera o merge dos PRs da etapa de PR do plano de correção (entra sozinha depois do pedido de aprovação no Teams). O PRMake acompanha os PRs e conclui quando todos são mesclados — ninguém executa esta sub-tarefa; o que vem depois dela começa com o código mesclado.",
  "params": [],
  "undo": "none" }
""";

        private static string Swap(bool up) => $$"""
            DO $mig$
            DECLARE
                r record; opts jsonb; kinds jsonb;
                nk jsonb := $nk${{NewKind}}$nk$::jsonb;
            BEGIN
                FOR r IN
                    SELECT c."Id", c."Options" FROM prform."PluginConfigurations" c
                    JOIN prform."Plugins" p ON p."Id" = c."PluginId"
                    WHERE p."Description" = '{{SkillsPlugin}}' AND NOT p."IsDeleted" AND NULLIF(c."Options", '') IS NOT NULL
                LOOP
                    BEGIN
                        opts := r."Options"::jsonb;
                        IF jsonb_typeof(opts) <> 'array' OR jsonb_typeof(opts -> 0) <> 'object' THEN CONTINUE; END IF;
                        kinds := NULLIF(btrim(COALESCE(opts -> 0 ->> 'WorkItemTaskKinds', '')), '')::jsonb;
                    EXCEPTION WHEN others THEN
                        CONTINUE;
                    END;
                    IF kinds IS NULL OR jsonb_typeof(kinds) <> 'array' THEN CONTINUE; END IF;

                    IF {{(up ? "true" : "false")}} AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(kinds) x WHERE x ->> 'kind' = nk ->> 'kind') THEN
                        kinds := kinds || jsonb_build_array(nk);
                    ELSIF {{(up ? "false" : "true")}} AND EXISTS (SELECT 1 FROM jsonb_array_elements(kinds) x WHERE x = nk) THEN
                        SELECT COALESCE(jsonb_agg(e ORDER BY o), '[]'::jsonb) INTO kinds
                        FROM jsonb_array_elements(kinds) WITH ORDINALITY AS z(e, o) WHERE z.e <> nk;
                    ELSE
                        CONTINUE;
                    END IF;
                    opts := jsonb_set(opts, '{0,WorkItemTaskKinds}', to_jsonb(jsonb_pretty(kinds)), true);
                    UPDATE prform."PluginConfigurations" SET "Options" = opts::text WHERE "Id" = r."Id";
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
