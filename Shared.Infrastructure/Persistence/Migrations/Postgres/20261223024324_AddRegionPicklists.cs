using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddRegionPicklists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "JurisdictionPicklistCopies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    PicklistType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PicklistItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    GivenLabel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    GivenSortOrder = table.Column<int>(type: "integer", nullable: true),
                    GivenIsActive = table.Column<bool>(type: "boolean", nullable: true),
                    OwnLabel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    OwnSortOrder = table.Column<int>(type: "integer", nullable: true),
                    OwnIsActive = table.Column<bool>(type: "boolean", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JurisdictionPicklistCopies", x => x.Id);
                    table.ForeignKey(
                        name: "FK_JurisdictionPicklistCopies_PicklistItems_PicklistItemId",
                        column: x => x.PicklistItemId,
                        principalTable: "PicklistItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "JurisdictionPicklists",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    PicklistType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Locked = table.Column<bool>(type: "boolean", nullable: false),
                    Edition = table.Column<int>(type: "integer", nullable: false),
                    PublishedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JurisdictionPicklists", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JurisdictionPicklistItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionPicklistId = table.Column<Guid>(type: "uuid", nullable: false),
                    Value = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JurisdictionPicklistItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_JurisdictionPicklistItems_JurisdictionPicklists_Jurisdictio~",
                        column: x => x.JurisdictionPicklistId,
                        principalTable: "JurisdictionPicklists",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionPicklistCopies_JurisdictionId_PicklistType_Agen~",
                table: "JurisdictionPicklistCopies",
                columns: new[] { "JurisdictionId", "PicklistType", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionPicklistCopies_PicklistItemId",
                table: "JurisdictionPicklistCopies",
                column: "PicklistItemId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionPicklistItems_JurisdictionPicklistId_Value",
                table: "JurisdictionPicklistItems",
                columns: new[] { "JurisdictionPicklistId", "Value" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionPicklists_JurisdictionId_PicklistType",
                table: "JurisdictionPicklists",
                columns: new[] { "JurisdictionId", "PicklistType" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JurisdictionPicklistCopies");

            migrationBuilder.DropTable(
                name: "JurisdictionPicklistItems");

            migrationBuilder.DropTable(
                name: "JurisdictionPicklists");
        }
    }
}
