using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// 0109: "Meus acessos" — idempotente e só acrescenta no "Skills Configurations" a chave <c>DatabaseServers</c>
    /// (servidores de banco que a tela oferece para escolher; o alias é o mesmo das credenciais da máquina) se ela faltar.
    /// Nada de senha: cada pessoa grava a sua só na própria máquina, pelo executor. JSON inválido do admin: a linha fica como
    /// está. Down tira só o que ainda está exatamente como esta migração pôs.
    /// </summary>
    public partial class SeedAccesses0109 : Migration
    {
        private const string SkillsPlugin = "Skills Configurations";

        /// <summary>O mesmo de <c>solvace.prform.Skills.AccessCatalog.DefaultDatabaseServersJson</c> (API).</summary>
        public const string DatabaseServers = """
[
  { "alias": "prod", "label": "Produção (DEMO, Intralox, Mondelez)", "hosts": "" },
  { "alias": "prod1", "label": "Produção Gerdau", "hosts": "" },
  { "alias": "prod3", "label": "Produção (Tabuk, Teva)", "hosts": "" },
  { "alias": "prod4", "label": "Produção (AstraZeneca, Lynxeo, NovaWater)", "hosts": "" },
  { "alias": "corporate", "label": "Banco corporativo (lista de todos os ambientes)", "hosts": "" }
]
""";

        private static string Swap(bool up) => $$"""
            DO $mig$
            DECLARE
                r record; opts jsonb; current text;
                ds jsonb := $ds${{DatabaseServers}}$ds$::jsonb;
            BEGIN
                FOR r IN
                    SELECT c."Id", c."Options" FROM prform."PluginConfigurations" c
                    JOIN prform."Plugins" p ON p."Id" = c."PluginId"
                    WHERE p."Description" = '{{SkillsPlugin}}' AND NOT p."IsDeleted" AND NULLIF(c."Options", '') IS NOT NULL
                LOOP
                    BEGIN
                        opts := r."Options"::jsonb;
                        IF jsonb_typeof(opts) <> 'array' OR jsonb_typeof(opts -> 0) <> 'object' THEN CONTINUE; END IF;
                        current := opts -> 0 ->> 'DatabaseServers';
                    EXCEPTION WHEN others THEN
                        CONTINUE;
                    END;

                    IF {{(up ? "true" : "false")}} THEN
                        IF current IS NULL OR btrim(current) = '' THEN
                            opts := jsonb_set(opts, '{0,DatabaseServers}', to_jsonb(ds::text), true);
                            UPDATE prform."PluginConfigurations" SET "Options" = opts::text WHERE "Id" = r."Id";
                        END IF;
                    ELSIF current IS NOT NULL THEN
                        BEGIN
                            IF current::jsonb = ds THEN
                                opts := jsonb_set(opts, '{0}', (opts -> 0) - 'DatabaseServers');
                                UPDATE prform."PluginConfigurations" SET "Options" = opts::text WHERE "Id" = r."Id";
                            END IF;
                        EXCEPTION WHEN others THEN
                            NULL;
                        END;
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
