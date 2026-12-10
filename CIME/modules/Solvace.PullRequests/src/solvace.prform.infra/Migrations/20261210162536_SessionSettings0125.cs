using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// 0125 — plugin "Session Configurations" (Configurações → Sessão e acesso), idempotente: cria o plugin se faltar e só
    /// acrescenta as chaves que faltam (valor do admin fica). Os padrões são os mesmos de <c>SessionSettingsResponse</c>
    /// (o teste do catálogo confere). Não é pessoal nem só de admin: o front de qualquer pessoa lê pelo GET Session/settings.
    /// </summary>
    public partial class SessionSettings0125 : Migration
    {
        private const string Plugin = "Session Configurations";
        private const string Options = """{"IdleTimeoutMinutes":"10","IdleWarningSeconds":"60","PasskeyOfferEnabled":"true"}""";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($$"""
                INSERT INTO prform."Plugins" ("Description", "CreatedAt", "CreatedBy", "AdminOnly", "IsPersonal", "IsOptional", "IsDeleted")
                SELECT '{{Plugin}}', now(), 'migration:0125', false, false, true, false
                WHERE NOT EXISTS (SELECT 1 FROM prform."Plugins" WHERE "Description" = '{{Plugin}}' AND NOT "IsDeleted");

                INSERT INTO prform."PluginConfigurations" ("PluginId", "Options")
                SELECT p."Id", '[{}]'
                FROM prform."Plugins" p
                WHERE p."Description" = '{{Plugin}}' AND NOT p."IsDeleted"
                  AND NOT EXISTS (SELECT 1 FROM prform."PluginConfigurations" c WHERE c."PluginId" = p."Id");

                UPDATE prform."PluginConfigurations" c
                SET "Options" = jsonb_set(
                        COALESCE(NULLIF(c."Options", '')::jsonb, '[{}]'::jsonb), '{0}',
                        '{{Options}}'::jsonb || COALESCE(COALESCE(NULLIF(c."Options", '')::jsonb, '[{}]'::jsonb) -> 0, '{}'::jsonb),
                        true)::text
                FROM prform."Plugins" p
                WHERE p."Id" = c."PluginId" AND p."Description" = '{{Plugin}}' AND NOT p."IsDeleted";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($$"""
                DELETE FROM prform."PluginSettingChanges" h USING prform."Plugins" p
                WHERE h."PluginId" = p."Id" AND p."Description" = '{{Plugin}}';
                DELETE FROM prform."PluginConfigurations" c USING prform."Plugins" p
                WHERE c."PluginId" = p."Id" AND p."Description" = '{{Plugin}}';
                DELETE FROM prform."Plugins" WHERE "Description" = '{{Plugin}}';
                """);
        }
    }
}
