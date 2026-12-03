using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// 0118 — Sentry no PRMake, idempotente:
    /// <list type="bullet">
    /// <item>plugin "Sentry Configurations" pessoal e opcional: cada pessoa preenche só o <c>AuthToken</c> em Minhas
    /// integrações; o resto é do admin (organização, endereço da API, projetos por módulo, ambientes, limites). Só
    /// acrescenta chaves que faltam — valor do admin fica;</item>
    /// <item>texto da etapa <c>consultar-ambiente</c> do plano de análise passa a citar o Sentry — só se ainda estiver no
    /// texto semeado (o admin pode ter mudado).</item>
    /// </list>
    /// Os padrões são os mesmos de <c>SentrySettings</c> (o teste confere).
    /// </summary>
    public partial class SeedSentry0118 : Migration
    {
        private const string Plugin = "Sentry Configurations";
        private const string SkillsPlugin = "Skills Configurations";

        public const string ApiBaseUrl = "https://us.sentry.io/api/0/";
        public const string Organization = "4507857881726976";
        public const string Projects = "[]";
        public const string Environments =
            "[{\"key\":\"dev\",\"label\":\"DEV\",\"environments\":\"dev, Development\"}," +
            "{\"key\":\"qa\",\"label\":\"QA\",\"environments\":\"qa, QA\"}," +
            "{\"key\":\"sandboxefeso\",\"label\":\"Sandboxefeso\",\"environments\":\"rc, ReleaseVersion\"}," +
            "{\"key\":\"sandboxrt\",\"label\":\"SandboxRT\",\"environments\":\"rt, HotfixVersion\"}," +
            "{\"key\":\"edge\",\"label\":\"Sandbox de cliente (edge)\",\"environments\":\"edge, Edge\"}," +
            "{\"key\":\"demo\",\"label\":\"DEMO\",\"environments\":\"demo\"}," +
            "{\"key\":\"prod\",\"label\":\"Produção\",\"environments\":\"production, Production\"}]";
        public const string MaxDays = "7";
        public const string MaxIssues = "10";
        public const string MaxEvents = "20";

        public const string OldStepDescription = "Quando necessário: Cognito (usuário/ambiente) e SQL Server somente leitura.";
        public const string NewStepDescription =
            "Quando necessário: Cognito (usuário/ambiente), SQL Server somente leitura e, se o módulo é revamp e o relato é de erro, o Sentry (ambiente e dia do relato).";

        private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private static string Literal(string value) => "'" + value.Replace("'", "''") + "'";

        private static string OptionsJson => JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["AuthToken"] = "",
            ["ApiBaseUrl"] = ApiBaseUrl,
            ["Organization"] = Organization,
            ["Projects"] = Projects,
            ["Environments"] = Environments,
            ["MaxDays"] = MaxDays,
            ["MaxIssues"] = MaxIssues,
            ["MaxEvents"] = MaxEvents
        }, Json);

        private static string FieldSettingsJson => JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["AuthToken"] = new
            {
                Label = "Token do Sentry",
                Help = "No Sentry: User Settings → Personal Tokens → Create New Token, com os escopos org:read, project:read e event:read. " +
                       "O PRMake só lê (erros dos módulos revamp para a análise e o especialista)."
            },
            ["ApiBaseUrl"] = new { Label = "Endereço da API do Sentry", Hidden = true },
            ["Organization"] = new { Label = "Organização no Sentry" },
            ["Projects"] = new { Label = "Projetos por módulo", Hidden = true },
            ["Environments"] = new { Label = "Ambientes", Hidden = true },
            ["MaxDays"] = new { Label = "Janela máxima da busca (dias)", Hidden = true },
            ["MaxIssues"] = new { Label = "Issues por busca", Hidden = true },
            ["MaxEvents"] = new { Label = "Eventos por consulta", Hidden = true }
        }, Json);

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($$"""
                INSERT INTO prform."Plugins" ("Description", "CreatedAt", "CreatedBy", "AdminOnly", "IsPersonal", "IsOptional", "IsDeleted", "PersonalFields")
                SELECT '{{Plugin}}', now(), 'migration:0118', false, true, true, false, '["AuthToken"]'
                WHERE NOT EXISTS (SELECT 1 FROM prform."Plugins" WHERE "Description" = '{{Plugin}}' AND NOT "IsDeleted");

                INSERT INTO prform."PluginConfigurations" ("PluginId", "Options")
                SELECT p."Id", '[{}]'
                FROM prform."Plugins" p
                WHERE p."Description" = '{{Plugin}}' AND NOT p."IsDeleted"
                  AND NOT EXISTS (SELECT 1 FROM prform."PluginConfigurations" c WHERE c."PluginId" = p."Id");

                UPDATE prform."PluginConfigurations" c
                SET "Options" = jsonb_set(
                        COALESCE(NULLIF(c."Options", '')::jsonb, '[{}]'::jsonb), '{0}',
                        {{Literal(OptionsJson)}}::jsonb || COALESCE(COALESCE(NULLIF(c."Options", '')::jsonb, '[{}]'::jsonb) -> 0, '{}'::jsonb),
                        true)::text
                FROM prform."Plugins" p
                WHERE p."Id" = c."PluginId" AND p."Description" = '{{Plugin}}' AND NOT p."IsDeleted";

                UPDATE prform."Plugins"
                SET "FieldSettings" = ({{Literal(FieldSettingsJson)}}::jsonb || COALESCE(NULLIF("FieldSettings", '')::jsonb, '{}'::jsonb))::text,
                    "UpdatedAt" = now()
                WHERE "Description" = '{{Plugin}}' AND NOT "IsDeleted";
                """);
            migrationBuilder.Sql(StepText(OldStepDescription, NewStepDescription));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(StepText(NewStepDescription, OldStepDescription));
            migrationBuilder.Sql($$"""
                DELETE FROM prform."UserPluginConfigurations" u USING prform."Plugins" p
                WHERE u."PluginId" = p."Id" AND p."Description" = '{{Plugin}}';
                DELETE FROM prform."PluginConfigurations" c USING prform."Plugins" p
                WHERE c."PluginId" = p."Id" AND p."Description" = '{{Plugin}}';
                DELETE FROM prform."Plugins" WHERE "Description" = '{{Plugin}}';
                """);
        }

        /// <summary>Troca a descrição da etapa consultar-ambiente em AnalysisDefaultSteps só se ainda for <paramref name="from"/>.</summary>
        private static string StepText(string from, string to) => $$"""
            DO $mig$
            DECLARE
                r record; opts jsonb; steps jsonb; i int; changed boolean;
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
                    EXCEPTION WHEN others THEN
                        CONTINUE;
                    END;
                    IF steps IS NULL OR jsonb_typeof(steps) <> 'array' THEN CONTINUE; END IF;
                    changed := false;
                    FOR i IN 0 .. jsonb_array_length(steps) - 1 LOOP
                        IF steps -> i ->> 'key' = 'consultar-ambiente' AND steps -> i ->> 'description' = {{Literal(from)}} THEN
                            steps := jsonb_set(steps, ARRAY[i::text, 'description'], to_jsonb({{Literal(to)}}::text));
                            changed := true;
                        END IF;
                    END LOOP;
                    IF changed THEN
                        opts := jsonb_set(opts, '{0,AnalysisDefaultSteps}', to_jsonb(steps::text), true);
                        UPDATE prform."PluginConfigurations" SET "Options" = opts::text WHERE "Id" = r."Id";
                    END IF;
                END LOOP;
            END
            $mig$;
            """;
    }
}
