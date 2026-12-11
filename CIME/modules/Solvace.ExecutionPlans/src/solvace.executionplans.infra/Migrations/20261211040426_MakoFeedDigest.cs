using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace solvace.executionplans.infra.Migrations
{
    /// <inheritdoc />
    public partial class MakoFeedDigest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Digest",
                schema: "execution",
                table: "MakoFeedItems",
                type: "character varying(1501)",
                maxLength: 1501,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DigestAskedAt",
                schema: "execution",
                table: "MakoFeedItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DigestAt",
                schema: "execution",
                table: "MakoFeedItems",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Digest",
                schema: "execution",
                table: "MakoFeedItems");

            migrationBuilder.DropColumn(
                name: "DigestAskedAt",
                schema: "execution",
                table: "MakoFeedItems");

            migrationBuilder.DropColumn(
                name: "DigestAt",
                schema: "execution",
                table: "MakoFeedItems");
        }
    }
}
