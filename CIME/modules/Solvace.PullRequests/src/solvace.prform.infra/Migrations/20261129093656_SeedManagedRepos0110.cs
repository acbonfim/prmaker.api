using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// 0110: repositórios gerenciados pelo executor — idempotente e só acrescenta no "Skills Configurations" a chave
    /// <c>ManagedRepositoriesPrefetch</c> (repositórios que o executor clona adiantado depois da instalação) quando ela
    /// ainda não existe, com o valor VAZIO (= nenhum clone adiantado; o executor clona só quando um trabalho precisar). Valor
    /// já posto pelo admin fica como está; JSON inválido também. Down tira a chave só se ainda estiver vazia.
    /// </summary>
    public partial class SeedManagedRepos0110 : Migration
    {
        private const string SkillsPlugin = "Skills Configurations";
        public const string Key = "ManagedRepositoriesPrefetch";

        private static string Swap(bool up) => $$"""
            DO $mig$
            DECLARE
                r record; opts jsonb;
            BEGIN
                FOR r IN
                    SELECT c."Id", c."Options" FROM prform."PluginConfigurations" c
                    JOIN prform."Plugins" p ON p."Id" = c."PluginId"
                    WHERE p."Description" = '{{SkillsPlugin}}' AND NOT p."IsDeleted" AND NULLIF(c."Options", '') IS NOT NULL
                LOOP
                    BEGIN
                        opts := r."Options"::jsonb;
                        IF jsonb_typeof(opts) <> 'array' OR jsonb_typeof(opts -> 0) <> 'object' THEN CONTINUE; END IF;
                    EXCEPTION WHEN others THEN
                        CONTINUE;
                    END;

                    IF {{(up ? "true" : "false")}} THEN
                        IF NOT (opts -> 0 ? '{{Key}}') THEN
                            opts := jsonb_set(opts, '{0,{{Key}}}', to_jsonb(''::text), true);
                            UPDATE prform."PluginConfigurations" SET "Options" = opts::text WHERE "Id" = r."Id";
                        END IF;
                    ELSIF (opts -> 0 ? '{{Key}}') AND btrim(coalesce(opts -> 0 ->> '{{Key}}', '')) = '' THEN
                        opts := jsonb_set(opts, '{0}', (opts -> 0) - '{{Key}}');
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
