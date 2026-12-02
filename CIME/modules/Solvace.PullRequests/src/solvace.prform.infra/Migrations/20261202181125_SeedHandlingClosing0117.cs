using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// 0117 (card 79155) — idempotente e só acrescenta no "Skills Configurations" a ferramenta <c>fechamento-tratamento</c>: o
    /// fechamento do Bug tratado sem a análise do botão (ou num fluxo atípico), com os textos gerados a partir de TODOS os itens
    /// do card (<c>prmake_handling</c>). É o que a sugestão "Fechar o card pelo PRMake?" monta. JSON inválido do admin: a linha
    /// fica como está. Down tira só o que ainda está exatamente como esta migração pôs.
    /// </summary>
    public partial class SeedHandlingClosing0117 : Migration
    {
        private const string SkillsPlugin = "Skills Configurations";

        public const string NewTemplate = """
{
  "key": "fechamento-tratamento", "type": "closing", "group": "Fechamento",
  "title": "Fechamento do tratamento: texto do PRMake, root cause, classificação, resumo e Remaining",
  "description": "Fecha o Bug a partir de TUDO o que foi feito no card — todos os itens de trabalho, planos, chamados, PRs e a situação atual. Serve para o card tratado sem a análise do botão ou num fluxo atípico (ex.: paliativo no banco + correção pontual de código): texto do PRMake (descrição + RCA), root cause, classificação + Bug Type pela evidência, resumo PT/EN na discussion e Remaining zerado. Não muda o estado do card: Ready for QA só depois da validação em QA; Test in Production com autorização da pessoa.",
  "when": { "type": ["bug"] },
  "tasks": [
    { "title": "Juntar o tratamento do card (todos os itens, chamados, PRs e a situação)", "kind": "research",
      "params": { "scope": "handling", "how": "prmake_handling(card): ler cada item que faz parte da solução, o resultado das sub-tarefas, os chamados e os PRs (diff de cada PR com código). Gravar o resumo do que foi feito em tratamento.md no item." } },
    { "title": "Texto do PRMake (descrição e RCA de tudo o que foi feito)", "kind": "pr-text",
      "params": { "source": "handling", "repository": "", "branch": "" } },
    { "title": "Root cause no card", "kind": "devops-action", "params": { "action": "rootcause", "value": "" } },
    { "title": "Classificar pela evidência (com o Bug Type)", "kind": "devops-action", "params": { "action": "classify", "value": "" } },
    { "title": "Resumo PT/EN na discussion", "kind": "devops-action", "params": { "action": "summary", "value": "" } },
    { "title": "Zerar o Remaining Work", "kind": "devops-action", "params": { "action": "zero-remaining", "value": "" } }
  ]
}
""";

        private static string Swap(bool up) => $$"""
            DO $mig$
            DECLARE
                r record; opts jsonb; tpls jsonb; changed boolean;
                nt jsonb := $nt${{NewTemplate}}$nt$::jsonb;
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
                    EXCEPTION WHEN others THEN
                        CONTINUE;
                    END;
                    changed := false;

                    IF tpls IS NOT NULL AND jsonb_typeof(tpls) = 'array' THEN
                        IF {{(up ? "true" : "false")}} AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(tpls) x WHERE x ->> 'key' = nt ->> 'key') THEN
                            tpls := tpls || jsonb_build_array(nt);
                            opts := jsonb_set(opts, '{0,WorkItemTemplates}', to_jsonb(jsonb_pretty(tpls)), true); changed := true;
                        ELSIF {{(up ? "false" : "true")}} AND EXISTS (SELECT 1 FROM jsonb_array_elements(tpls) x WHERE x = nt) THEN
                            SELECT COALESCE(jsonb_agg(e ORDER BY o), '[]'::jsonb) INTO tpls
                            FROM jsonb_array_elements(tpls) WITH ORDINALITY AS t(e, o) WHERE t.e <> nt;
                            opts := jsonb_set(opts, '{0,WorkItemTemplates}', to_jsonb(jsonb_pretty(tpls)), true); changed := true;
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
