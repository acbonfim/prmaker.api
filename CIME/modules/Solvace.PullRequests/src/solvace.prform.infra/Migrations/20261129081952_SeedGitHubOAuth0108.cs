using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// 0108: "Conectar com GitHub" (app OAuth) — no "Github Configurations", campos fixos e ocultos <c>OAuthClientId</c>
    /// (Client ID do app PRMake) e <c>OAuthScopes</c> (<c>repo read:org</c>). Idempotente: só acrescenta as chaves que faltam
    /// (valor editado pelo admin fica). O client secret NÃO vem para cá: só por configuração de ambiente
    /// (<c>GitHub:OAuth:ClientSecret</c>).
    /// <para>
    /// Compatibilidade: com <c>PersonalFields</c> nulo todas as chaves do plugin são da pessoa — as novas virariam campos
    /// obrigatórios de cada um e o GitHub de todo mundo ficaria "pendente". Antes de acrescentar, PersonalFields nulo passa a
    /// listar exatamente as chaves de hoje (mesmo comportamento) e as novas ficam fixas. O Down não volta o PersonalFields
    /// (a lista explícita equivale ao nulo de antes).
    /// </para>
    /// </summary>
    public partial class SeedGitHubOAuth0108 : Migration
    {
        private const string Plugin = "Github Configurations";

        private const string Options = """
{"OAuthClientId": "Ov23licNOQeVrVu0uITc", "OAuthScopes": "repo read:org"}
""";

        private const string FieldSettings = """
{"OAuthClientId": {"Label": "Client ID do app OAuth (Conectar com GitHub)", "Hidden": true}, "OAuthScopes": {"Label": "Escopos pedidos ao conectar com GitHub", "Hidden": true}}
""";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($$"""
                UPDATE prform."Plugins" p
                SET "PersonalFields" = (
                        SELECT COALESCE(jsonb_agg(k ORDER BY k), '[]'::jsonb)
                        FROM jsonb_object_keys(
                            CASE WHEN jsonb_typeof(COALESCE(NULLIF(c."Options", '')::jsonb, '[{}]'::jsonb) -> 0) = 'object'
                                 THEN COALESCE(NULLIF(c."Options", '')::jsonb, '[{}]'::jsonb) -> 0 ELSE '{}'::jsonb END) AS k
                        WHERE k NOT IN ('OAuthClientId', 'OAuthScopes'))::text,
                    "UpdatedAt" = now()
                FROM prform."PluginConfigurations" c
                WHERE c."PluginId" = p."Id" AND p."Description" = '{{Plugin}}' AND NOT p."IsDeleted"
                  AND NULLIF(p."PersonalFields", '') IS NULL;
                """);
            migrationBuilder.Sql(MergeKeys(Plugin, Options, FieldSettings));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(RemoveKeys(Plugin, Options));
        }

        private static string MergeKeys(string plugin, string options, string fieldSettings) => $$"""
            UPDATE prform."PluginConfigurations" c
            SET "Options" = jsonb_set(
                    COALESCE(NULLIF(c."Options", '')::jsonb, '[{}]'::jsonb), '{0}',
                    '{{options}}'::jsonb || COALESCE(COALESCE(NULLIF(c."Options", '')::jsonb, '[{}]'::jsonb) -> 0, '{}'::jsonb),
                    true)::text
            FROM prform."Plugins" p
            WHERE p."Id" = c."PluginId" AND p."Description" = '{{plugin}}' AND NOT p."IsDeleted";

            UPDATE prform."Plugins"
            SET "FieldSettings" = ('{{fieldSettings}}'::jsonb || COALESCE(NULLIF("FieldSettings", '')::jsonb, '{}'::jsonb))::text,
                "UpdatedAt" = now()
            WHERE "Description" = '{{plugin}}' AND NOT "IsDeleted";
            """;

        private static string RemoveKeys(string plugin, string options) => $$"""
            UPDATE prform."PluginConfigurations" c
            SET "Options" = jsonb_set(c."Options"::jsonb, '{0}', (c."Options"::jsonb -> 0) - ARRAY(SELECT jsonb_object_keys('{{options}}'::jsonb)))::text
            FROM prform."Plugins" p
            WHERE p."Id" = c."PluginId" AND p."Description" = '{{plugin}}' AND NULLIF(c."Options", '') IS NOT NULL;

            UPDATE prform."Plugins"
            SET "FieldSettings" = (COALESCE(NULLIF("FieldSettings", '')::jsonb, '{}'::jsonb) - ARRAY(SELECT jsonb_object_keys('{{options}}'::jsonb)))::text
            WHERE "Description" = '{{plugin}}';
            """;
    }
}
