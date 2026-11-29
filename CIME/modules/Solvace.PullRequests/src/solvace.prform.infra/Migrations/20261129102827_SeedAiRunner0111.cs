using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// 0111: quem roda as ações de IA da tela — <c>AiRunner</c> no "AI Configurations" (auto | provider | executor; campo pessoal
    /// opcional que cai no valor global "auto": com chave do provedor, o provedor; sem chave e com executor, o executor) e o
    /// modelo/esforço/espera máxima do executor nessas ações no "Skills Configurations" (sonnet, low, 180 s). Só acrescenta as
    /// chaves que faltam; valores já editados ficam.
    /// </summary>
    public partial class SeedAiRunner0111 : Migration
    {
        private const string AIPlugin = "AI Configurations";
        private const string SkillsPlugin = "Skills Configurations";

        private const string AIOptions = """
{"AiRunner": "auto"}
""";
        private const string AIFieldSettings = """
{"AiRunner": {"Label": "IA da tela", "Optional": true, "UseGlobalDefault": true, "Help": "Quem roda as ações de IA da tela (descrição do PR, Root Cause, resumos, assistente). Automático: com a chave do provedor, o provedor; sem chave e com o executor, o Claude Code da sua máquina (assinatura, sem custo de API)."}}
""";
        private const string SkillsOptions = """
{"AiExecutorModel": "sonnet", "AiExecutorEffort": "low", "AiExecutorTimeoutSeconds": "180"}
""";
        private const string SkillsFieldSettings = """
{"AiExecutorModel": {"Label": "IA da tela pelo executor: modelo"}, "AiExecutorEffort": {"Label": "IA da tela pelo executor: esforço (--effort)"}, "AiExecutorTimeoutSeconds": {"Label": "IA da tela pelo executor: espera máxima (s)"}}
""";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(MergeKeys(AIPlugin, AIOptions, AIFieldSettings));
            migrationBuilder.Sql(MergeKeys(SkillsPlugin, SkillsOptions, SkillsFieldSettings));
            // Campo de cada pessoa (Minhas integrações); PersonalFields nulo = todas as chaves já são da pessoa.
            migrationBuilder.Sql($$"""
                UPDATE prform."Plugins"
                SET "PersonalFields" = ("PersonalFields"::jsonb || '["AiRunner"]'::jsonb)::text
                WHERE "Description" = '{{AIPlugin}}' AND NOT "IsDeleted" AND NULLIF("PersonalFields", '') IS NOT NULL
                  AND NOT "PersonalFields"::jsonb ? 'AiRunner';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(RemoveKeys(AIPlugin, AIOptions));
            migrationBuilder.Sql(RemoveKeys(SkillsPlugin, SkillsOptions));
            migrationBuilder.Sql($$"""
                UPDATE prform."Plugins"
                SET "PersonalFields" = ("PersonalFields"::jsonb - 'AiRunner')::text
                WHERE "Description" = '{{AIPlugin}}' AND NULLIF("PersonalFields", '') IS NOT NULL;
                """);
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
