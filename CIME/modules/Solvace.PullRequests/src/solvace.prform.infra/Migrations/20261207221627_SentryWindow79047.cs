using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.prform.infra.Migrations
{
    /// <summary>
    /// Card 79047: a janela máxima da busca no Sentry sobe de 7 para 30 dias — a investigação começa curta (dia do relato
    /// ±1) e amplia em degraus quando vem vazia, em vez de parar em "sem ocorrências". Só muda quem ainda está no 7
    /// semeado pela 0118 (valor do admin fica).
    /// </summary>
    public partial class SentryWindow79047 : Migration
    {
        public const string MaxDays = "30";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Set("7", MaxDays));

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Set(MaxDays, "7"));

        private static string Set(string from, string to) => $$"""
            UPDATE prform."PluginConfigurations" c
            SET "Options" = jsonb_set(NULLIF(c."Options", '')::jsonb, '{0,MaxDays}', '"{{to}}"'::jsonb)::text
            FROM prform."Plugins" p
            WHERE p."Id" = c."PluginId" AND p."Description" = 'Sentry Configurations' AND NOT p."IsDeleted"
              AND NULLIF(c."Options", '')::jsonb -> 0 ->> 'MaxDays' = '{{from}}';
            """;
    }
}
