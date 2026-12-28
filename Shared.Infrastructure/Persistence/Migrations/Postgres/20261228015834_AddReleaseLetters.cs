using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddReleaseLetters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReleaseLetterFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    LetterId = table.Column<Guid>(type: "uuid", nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Length = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseLetterFiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseLetters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecipientName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    About = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    AvailableOn = table.Column<DateOnly>(type: "date", nullable: true),
                    AvailableAt = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    Unavailability = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Determination = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    EnclosureConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    SignerUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    SignerName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SignerTitle = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Opening = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Closing = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    LetterDate = table.Column<DateOnly>(type: "date", nullable: true),
                    OutputId = table.Column<Guid>(type: "uuid", nullable: true),
                    OutputNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ContentSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    TypedSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    DrawnForState = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    FinalAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FinalByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    SentOn = table.Column<DateOnly>(type: "date", nullable: true),
                    SentMethod = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    CertifiedMailNumber = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    SentAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SentByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DiscardedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DiscardedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DiscardReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_ReleaseLetters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseLetterWordings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Opening = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Closing = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    ReviewedFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ReviewedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_ReleaseLetterWordings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseLetterFiles_LetterId",
                table: "ReleaseLetterFiles",
                column: "LetterId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseLetters_AgencyId_Status",
                table: "ReleaseLetters",
                columns: new[] { "AgencyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseLetters_RequestId_Sequence",
                table: "ReleaseLetters",
                columns: new[] { "RequestId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseLetterWordings_AgencyId_Kind",
                table: "ReleaseLetterWordings",
                columns: new[] { "AgencyId", "Kind" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReleaseLetterFiles");

            migrationBuilder.DropTable(
                name: "ReleaseLetters");

            migrationBuilder.DropTable(
                name: "ReleaseLetterWordings");
        }
    }
}
