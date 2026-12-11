using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace cime.auth.api.Migrations
{
    /// <inheritdoc />
    public partial class PersonalKeyOneYear0130 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Chave criada pela pessoa pode valer até 1 ano: configuração já salva com o máximo antigo (90) sobe para 365.
            migrationBuilder.Sql("UPDATE auth.\"SecuritySettings\" SET \"PersonalKeyMaxDays\" = 365 WHERE \"PersonalKeyMaxDays\" = 90;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE auth.\"SecuritySettings\" SET \"PersonalKeyMaxDays\" = 90, \"PersonalKeyDefaultDays\" = LEAST(\"PersonalKeyDefaultDays\", 90) WHERE \"PersonalKeyMaxDays\" > 90;");
        }
    }
}
