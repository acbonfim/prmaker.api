using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// 0122: sugestões para a feature já começar usável — idempotente (só acrescenta o que falta; o que o admin mudou fica):
    /// <list type="bullet">
    /// <item>grupos do Teams sugeridos (sem URL: aparecem só no cadastro até alguém colar a URL do Workflow);</item>
    /// <item>modelos de mensagem ligados aos grupos sugeridos e o modelo padrão de cada grupo;</item>
    /// <item>"Teams Configurations": o plugin (se faltar), <c>ApprovalAutoEnabled</c> = true e <c>ApprovalGroupId</c> = "Somente Dev -
    /// Sustain Team" (se as chaves faltarem) — o envio automático começa assim que o grupo tiver a URL;</item>
    /// <item>"Skills Configurations": tipo de sub-tarefa <c>teams-message</c> e as Ferramentas "Enviar mensagem no Teams" (card e épico).</item>
    /// </list>
    /// </summary>
    public partial class TeamsGroups0122
    {
        private const string SkillsPlugin = "Skills Configurations";
        private const string TeamsPlugin = "Teams Configurations";
        private const string ApprovalGroup = "Somente Dev - Sustain Team";
        private const string Seeder = "PRMake (sugestão)";

        /// <summary>(nome, descrição).</summary>
        private static readonly (string Name, string Description)[] Groups =
        [
            (ApprovalGroup, "Devs do Sustain: recebe o pedido de aprovação de cada PR aberto pelo PRMake (envio automático)."),
            ("Sustain Team", "Time inteiro do Sustain: avisos gerais, deploys concluídos e pedidos de ajuda."),
            ("QA - Sustain", "QA: cards prontos para validação em QA."),
            ("DBA / Chamados", "Quem acompanha scripts e chamados (banco, acessos, infraestrutura)."),
            ("Gestão - Sustain", "Gestão: RCAs publicados, resumos da semana e lembretes recorrentes."),
        ];

        /// <summary>(nome, descrição, título, corpo, botão, link do botão, cor, grupos ligados, padrão de quais grupos).</summary>
        private static readonly (string Name, string Description, string Title, string Body, string Button, string Url, string Color, string[] Groups, string[] DefaultOf)[] Templates =
        [
            ("Aviso livre", "Título e texto escritos na hora, com o link do card.",
                "{title}", "{message}\n\n_{author} · {date} {time}_", "Abrir no PRMake", "{link}", "Accent", [], ["Sustain Team"]),
            ("PR mesclado", "Avisa que o PR do card foi mesclado.",
                "PR mesclado — AB#{card}", "**{author}** avisa: o PR do card **AB#{card}** foi mesclado.\n\n{message}", "Abrir o card", "{cardUrl}", "Good",
                [ApprovalGroup, "Sustain Team"], []),
            ("Card pronto para QA", "Card em Dev Test in QA, pronto para a validação.",
                "Pronto para QA — AB#{card}", "O card **AB#{card}** está em **Dev Test in QA** e pode ser validado.\n\n{message}", "Abrir o card", "{cardUrl}", "Accent",
                ["QA - Sustain"], ["QA - Sustain"]),
            ("Chamado aberto", "Chamado aberto para o card (script, acesso, infraestrutura).",
                "Chamado aberto — AB#{card}", "**{author}** abriu um chamado para o card **AB#{card}**.\n\n{message}", "Abrir o card", "{cardUrl}", "Warning",
                ["DBA / Chamados"], ["DBA / Chamados"]),
            ("Deploy no ambiente", "O código do card chegou num ambiente.",
                "Deploy concluído — AB#{card}", "O código do card **AB#{card}** já está no ambiente.\n\n{message}", "Abrir o card", "{cardUrl}", "Good",
                ["Sustain Team", "QA - Sustain"], []),
            ("Precisa de ajuda", "Pedido de ajuda ou de informação sobre o card.",
                "Precisa de ajuda — AB#{card}", "**{author}** precisa de ajuda no card **AB#{card}**:\n\n{message}", "Abrir o card", "{cardUrl}", "Attention",
                ["Sustain Team", ApprovalGroup], []),
            ("RCA publicado", "O RCA do card foi publicado.",
                "RCA publicado — AB#{card}", "O RCA do card **AB#{card}** foi publicado.\n\n{message}", "Abrir o card", "{cardUrl}", "Accent",
                ["Gestão - Sustain"], []),
            ("Lembrete", "Lembrete (bom para mensagens recorrentes).",
                "Lembrete: {title}", "{message}\n\n_Lembrete automático do PRMake · {date} {time}_", "", "", "Warning", [], []),
            ("Resumo da semana", "Resumo para a gestão (bom para recorrência semanal).",
                "Resumo da semana — {date}", "{message}", "Abrir no PRMake", "{link}", "Accent", ["Gestão - Sustain"], ["Gestão - Sustain"]),
        ];

        public const string NewKind = """
{ "kind": "teams-message", "label": "Mensagem no Teams", "icon": "forum", "executor": "claude",
  "description": "Envia uma mensagem num grupo do Teams (cadastrado em Grupos do Teams) — com um modelo pronto ou o texto livre. O PRMake envia sozinho quando chega a vez da sub-tarefa (não precisa do executor); se falhar, troque o grupo ou tente de novo.",
  "params": [
    { "key": "group", "label": "Grupo do Teams", "required": true, "input": "teams-group" },
    { "key": "template", "label": "Modelo da mensagem", "input": "teams-template" },
    { "key": "title", "label": "Título", "input": "text" },
    { "key": "message", "label": "Mensagem", "input": "textarea" }
  ],
  "undo": "none" }
""";

        private const string TemplateTasks = """
"ask": [
      { "key": "group", "label": "Grupo do Teams", "input": "teams-group", "required": true },
      { "key": "template", "label": "Modelo da mensagem (opcional)", "input": "teams-template" },
      { "key": "title", "label": "Título", "input": "text" },
      { "key": "message", "label": "Mensagem", "input": "textarea" }
    ],
    "tasks": [
      { "title": "Mensagem no Teams", "kind": "teams-message",
        "params": { "group": "{ask:group}", "template": "{ask:template}", "title": "{ask:title}", "message": "{ask:message}" } }
    ]
""";

        public const string NewTemplates = $$"""
[
  { "key": "mensagem-teams", "type": "task", "group": "Comunicação",
    "title": "Enviar mensagem no Teams",
    "description": "Mensagem num grupo do Teams, com um modelo pronto ou o texto livre — na hora, agendada ou recorrente.",
    {{TemplateTasks}} },
  { "key": "mensagem-teams-epico", "type": "task", "group": "Comunicação",
    "title": "Enviar mensagem no Teams (épico)",
    "description": "Mensagem num grupo do Teams (resumo, lembrete, aviso) — na hora, agendada ou recorrente.",
    "when": { "type": ["epic"] },
    {{TemplateTasks}} }
]
""";

        private static string Q(string value) => "'" + value.Replace("'", "''") + "'";

        private static string SeedSql()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var (name, description) in Groups)
                sb.AppendLine($"""
                    INSERT INTO prform."TeamsGroups" ("Name", "Description", "WebhookUrl", "Active", "Suggested", "DefaultTemplateId", "CreatedById", "CreatedByName", "CreatedAt", "IsDeleted")
                    SELECT {Q(name)}, {Q(description)}, NULL, true, true, NULL, NULL, {Q(Seeder)}, now(), false
                    WHERE NOT EXISTS (SELECT 1 FROM prform."TeamsGroups" WHERE lower("Name") = lower({Q(name)}) AND NOT "IsDeleted");
                    """);
            foreach (var t in Templates)
            {
                var groups = t.Groups.Length == 0 ? "ARRAY[]::integer[]"
                    : $"""COALESCE((SELECT array_agg("Id" ORDER BY "Id") FROM prform."TeamsGroups" WHERE NOT "IsDeleted" AND "Name" IN ({string.Join(", ", t.Groups.Select(Q))})), ARRAY[]::integer[])""";
                sb.AppendLine($"""
                    INSERT INTO prform."TeamsMessageTemplates" ("Name", "Description", "Title", "Body", "ButtonText", "ButtonUrl", "TitleColor", "Active", "Suggested", "GroupIds", "CreatedById", "CreatedByName", "CreatedAt", "IsDeleted")
                    SELECT {Q(t.Name)}, {Q(t.Description)}, {Q(t.Title)}, {Q(t.Body)}, NULLIF({Q(t.Button)}, ''), NULLIF({Q(t.Url)}, ''), {Q(t.Color)}, true, true, {groups}, NULL, {Q(Seeder)}, now(), false
                    WHERE NOT EXISTS (SELECT 1 FROM prform."TeamsMessageTemplates" WHERE lower("Name") = lower({Q(t.Name)}) AND NOT "IsDeleted");
                    """);
                foreach (var g in t.DefaultOf)
                    sb.AppendLine($"""
                        UPDATE prform."TeamsGroups" g SET "DefaultTemplateId" = t."Id"
                        FROM prform."TeamsMessageTemplates" t
                        WHERE g."Name" = {Q(g)} AND NOT g."IsDeleted" AND g."DefaultTemplateId" IS NULL AND g."Suggested"
                          AND t."Name" = {Q(t.Name)} AND NOT t."IsDeleted";
                        """);
            }

            // Plugin do Teams (se faltar) + chaves do envio automático (se faltarem).
            sb.AppendLine($$"""
                INSERT INTO prform."Plugins" ("Description", "CreatedAt", "CreatedBy", "AdminOnly", "IsPersonal", "IsOptional", "IsDeleted", "PersonalFields")
                SELECT '{{TeamsPlugin}}', now(), 'migration:0122', false, true, true, false, '["WebhookUrl"]'
                WHERE NOT EXISTS (SELECT 1 FROM prform."Plugins" WHERE "Description" = '{{TeamsPlugin}}' AND NOT "IsDeleted");

                INSERT INTO prform."PluginConfigurations" ("PluginId", "Options")
                SELECT p."Id", '[{}]'
                FROM prform."Plugins" p
                WHERE p."Description" = '{{TeamsPlugin}}' AND NOT p."IsDeleted"
                  AND NOT EXISTS (SELECT 1 FROM prform."PluginConfigurations" c WHERE c."PluginId" = p."Id");

                DO $mig$
                DECLARE r record; opts jsonb; gid integer;
                BEGIN
                    SELECT "Id" INTO gid FROM prform."TeamsGroups" WHERE "Name" = '{{ApprovalGroup}}' AND NOT "IsDeleted" ORDER BY "Id" LIMIT 1;
                    FOR r IN
                        SELECT c."Id", c."Options" FROM prform."PluginConfigurations" c
                        JOIN prform."Plugins" p ON p."Id" = c."PluginId"
                        WHERE p."Description" = '{{TeamsPlugin}}' AND NOT p."IsDeleted"
                    LOOP
                        BEGIN
                            opts := COALESCE(NULLIF(r."Options", '')::jsonb, '[{}]'::jsonb);
                            IF jsonb_typeof(opts) <> 'array' OR jsonb_typeof(opts -> 0) IS DISTINCT FROM 'object' THEN opts := '[{}]'::jsonb; END IF;
                        EXCEPTION WHEN others THEN
                            CONTINUE;
                        END;
                        IF NULLIF(btrim(COALESCE(opts -> 0 ->> 'ApprovalAutoEnabled', '')), '') IS NULL THEN
                            opts := jsonb_set(opts, '{0,ApprovalAutoEnabled}', to_jsonb('true'::text), true);
                        END IF;
                        IF gid IS NOT NULL AND NULLIF(btrim(COALESCE(opts -> 0 ->> 'ApprovalGroupId', '')), '') IS NULL THEN
                            opts := jsonb_set(opts, '{0,ApprovalGroupId}', to_jsonb(gid::text), true);
                        END IF;
                        UPDATE prform."PluginConfigurations" SET "Options" = opts::text WHERE "Id" = r."Id";
                    END LOOP;
                END
                $mig$;
                """);
            sb.AppendLine(SkillsSql(true));
            return sb.ToString();
        }

        /// <summary>Tipo <c>teams-message</c> e as Ferramentas no "Skills Configurations" (Down tira só o que está como foi posto).</summary>
        private static string SkillsSql(bool up) => $$"""
            DO $mig$
            DECLARE
                r record; opts jsonb; kinds jsonb; tpls jsonb; changed boolean; t jsonb;
                nk jsonb := $nk${{NewKind}}$nk$::jsonb;
                nt jsonb := $nt${{NewTemplates}}$nt$::jsonb;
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
                        tpls := NULLIF(btrim(COALESCE(opts -> 0 ->> 'WorkItemTemplates', '')), '')::jsonb;
                    EXCEPTION WHEN others THEN
                        CONTINUE;
                    END;
                    changed := false;

                    IF kinds IS NOT NULL AND jsonb_typeof(kinds) = 'array' THEN
                        IF {{(up ? "true" : "false")}} AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(kinds) x WHERE x ->> 'kind' = nk ->> 'kind') THEN
                            kinds := kinds || jsonb_build_array(nk);
                            opts := jsonb_set(opts, '{0,WorkItemTaskKinds}', to_jsonb(jsonb_pretty(kinds)), true); changed := true;
                        ELSIF {{(up ? "false" : "true")}} AND EXISTS (SELECT 1 FROM jsonb_array_elements(kinds) x WHERE x = nk) THEN
                            SELECT COALESCE(jsonb_agg(e ORDER BY o), '[]'::jsonb) INTO kinds
                            FROM jsonb_array_elements(kinds) WITH ORDINALITY AS z(e, o) WHERE z.e <> nk;
                            opts := jsonb_set(opts, '{0,WorkItemTaskKinds}', to_jsonb(jsonb_pretty(kinds)), true); changed := true;
                        END IF;
                    END IF;

                    IF tpls IS NOT NULL AND jsonb_typeof(tpls) = 'array' THEN
                        FOR t IN SELECT * FROM jsonb_array_elements(nt) LOOP
                            IF {{(up ? "true" : "false")}} AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(tpls) x WHERE x ->> 'key' = t ->> 'key') THEN
                                tpls := tpls || jsonb_build_array(t); changed := true;
                            ELSIF {{(up ? "false" : "true")}} AND EXISTS (SELECT 1 FROM jsonb_array_elements(tpls) x WHERE x = t) THEN
                                SELECT COALESCE(jsonb_agg(e ORDER BY o), '[]'::jsonb) INTO tpls
                                FROM jsonb_array_elements(tpls) WITH ORDINALITY AS z(e, o) WHERE z.e <> t;
                                changed := true;
                            END IF;
                        END LOOP;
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

        /// <summary>Down: tira as chaves do envio automático (o resto do plugin fica) e o tipo/Ferramentas ainda iguais aos semeados.</summary>
        private static string UnseedSql() => $$"""
            UPDATE prform."PluginConfigurations" c
            SET "Options" = jsonb_set(c."Options"::jsonb, '{0}', ((c."Options"::jsonb) -> 0) - 'ApprovalAutoEnabled' - 'ApprovalGroupId')::text
            FROM prform."Plugins" p
            WHERE p."Id" = c."PluginId" AND p."Description" = '{{TeamsPlugin}}' AND NULLIF(c."Options", '') IS NOT NULL
              AND jsonb_typeof(c."Options"::jsonb -> 0) = 'object';
            {{SkillsSql(false)}}
            """;
    }
}
