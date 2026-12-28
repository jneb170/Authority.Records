using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddNarrativeKinds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "KindValue",
                table: "NarrativeTemplates",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "KindId",
                table: "Narratives",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "KindId",
                table: "NarrativeReadModels",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "KindValue",
                table: "LayerNarrativeTemplates",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "KindValue",
                table: "NarrativeTemplates");

            migrationBuilder.DropColumn(
                name: "KindId",
                table: "Narratives");

            migrationBuilder.DropColumn(
                name: "KindId",
                table: "NarrativeReadModels");

            migrationBuilder.DropColumn(
                name: "KindValue",
                table: "LayerNarrativeTemplates");
        }
    }
}
