using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// 0128 — leitor de evidências: "Skills Configurations" ganha <c>EvidenceReaderModel</c> = sonnet e
    /// <c>EvidenceReaderParallel</c> = 4, só se as chaves faltarem (valor do admin fica).
    /// </summary>
    public partial class SeedEvidenceReader0128 : Migration
    {
        private const string SkillsPlugin = "Skills Configurations";
        public const string DefaultModel = "sonnet";
        public const string DefaultParallel = "4";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($$"""
                UPDATE prform."PluginConfigurations" c
                SET "Options" = jsonb_set(
                        COALESCE(NULLIF(c."Options", '')::jsonb, '[{}]'::jsonb), '{0}',
                        '{"EvidenceReaderModel":"{{DefaultModel}}","EvidenceReaderParallel":"{{DefaultParallel}}"}'::jsonb
                            || COALESCE(COALESCE(NULLIF(c."Options", '')::jsonb, '[{}]'::jsonb) -> 0, '{}'::jsonb),
                        true)::text
                FROM prform."Plugins" p
                WHERE p."Id" = c."PluginId" AND p."Description" = '{{SkillsPlugin}}' AND NOT p."IsDeleted";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($$"""
                UPDATE prform."PluginConfigurations" c
                SET "Options" = jsonb_set(c."Options"::jsonb, '{0}', (c."Options"::jsonb -> 0) - 'EvidenceReaderModel' - 'EvidenceReaderParallel')::text
                FROM prform."Plugins" p
                WHERE p."Id" = c."PluginId" AND p."Description" = '{{SkillsPlugin}}' AND NOT p."IsDeleted"
                  AND c."Options" IS NOT NULL AND c."Options" <> '';
                """);
        }
    }
}
