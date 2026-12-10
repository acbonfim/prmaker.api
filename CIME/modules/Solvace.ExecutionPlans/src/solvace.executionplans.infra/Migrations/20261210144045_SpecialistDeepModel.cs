using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.executionplans.infra.Migrations
{
    /// <inheritdoc />
    public partial class SpecialistDeepModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "DeepModel",
                schema: "execution",
                table: "ExecutionRequests",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Pedidos que já estavam "a fundo" seguem com o modelo de investigação (como antes desta coluna).
            migrationBuilder.Sql("UPDATE execution.\"ExecutionRequests\" SET \"DeepModel\" = \"Deep\" WHERE \"Deep\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DeepModel",
                schema: "execution",
                table: "ExecutionRequests");
        }
    }
}
