using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddReportReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ApprovalWasSelf",
                table: "Incidents",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovedAtUtc",
                table: "Incidents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "Incidents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewStatus",
                table: "Incidents",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotRequired");

            migrationBuilder.AddColumn<string>(
                name: "ReviewStatus",
                table: "IncidentReadModels",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotRequired");

            // Roadmap 1.1, existing data: drafts are not yet part of the record, so they go through review; every
            // other report was opened before review existed and keeps NotRequired (the column default).
            migrationBuilder.Sql("UPDATE Incidents SET ReviewStatus = 'NotSubmitted' WHERE Status = 0;");
            migrationBuilder.Sql("UPDATE IncidentReadModels SET ReviewStatus = 'NotSubmitted' WHERE Status = 'Draft';");

            // A role an agency customised stores its whole permission list, so the new incident.approve would never
            // reach it and that agency's reports could not leave Draft. Grant it to each customised role that holds
            // incident.reopen, the supervisory act closest to approval, and write the change into the agency's audit
            // trail first, as a system change (no user), so the agency can see who now holds the new privilege.
            migrationBuilder.Sql(
                "INSERT INTO AuditTrailEntries (Id, EventId, EventType, Severity, OccurredOnUtc, JurisdictionId, AgencyId, " +
                "AggregateId, AggregateVersion, RecordType, ActionType, UserId, UserDisplayName, Message, Payload) " +
                "SELECT (SELECT upper(substr(h,1,8)||'-'||substr(h,9,4)||'-'||substr(h,13,4)||'-'||substr(h,17,4)||'-'||substr(h,21,12)) FROM (SELECT hex(randomblob(16)) || substr(Id, 1, 0) AS h)), (SELECT upper(substr(h,1,8)||'-'||substr(h,9,4)||'-'||substr(h,13,4)||'-'||substr(h,17,4)||'-'||substr(h,21,12)) FROM (SELECT hex(randomblob(16)) || substr(RoleName, 1, 0) AS h)), 'SystemPermissionGranted', 'Warning', strftime('%Y-%m-%d %H:%M:%f', 'now'), JurisdictionId, AgencyId, " +
                "Id, Version, 'Role', 'PermissionsChanged', NULL, 'System', " +
                "'Role ' || RoleName || ' changed: added incident.approve, granted by the report review release (roadmap 1.1) because the role holds incident.reopen.', " +
                "'{\"RoleName\":\"' || RoleName || '\",\"Added\":[\"incident.approve\"],\"Reason\":\"Granted by the report review release (roadmap 1.1) to a customised role holding incident.reopen\"}' " +
                "FROM AgencyRoles WHERE Permissions IS NOT NULL AND (' ' || Permissions || ' ') LIKE '% incident.reopen %' AND (' ' || Permissions || ' ') NOT LIKE '% incident.approve %';");
            migrationBuilder.Sql(
                "UPDATE AgencyRoles SET Permissions = Permissions || ' incident.approve' WHERE Permissions IS NOT NULL AND (' ' || Permissions || ' ') LIKE '% incident.reopen %' AND (' ' || Permissions || ' ') NOT LIKE '% incident.approve %';");

            migrationBuilder.CreateTable(
                name: "IncidentContributors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AgencyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    IncidentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    LastChangedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentContributors", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentContributors_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "IncidentReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    IncidentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SubmittedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SubmittedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    DecidedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Comments = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    IsSelfApproval = table.Column<bool>(type: "INTEGER", nullable: false),
                    NibrsErrorCount = table.Column<int>(type: "INTEGER", nullable: false),
                    NibrsWarningCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentReviews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentReviews_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_AgencyId_ReviewStatus",
                table: "Incidents",
                columns: new[] { "AgencyId", "ReviewStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentContributors_IncidentId_UserId",
                table: "IncidentContributors",
                columns: new[] { "IncidentId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentContributors_JurisdictionId_AgencyId",
                table: "IncidentContributors",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentReviews_IncidentId_SubmittedAtUtc",
                table: "IncidentReviews",
                columns: new[] { "IncidentId", "SubmittedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentReviews_Outcome_SubmittedAtUtc",
                table: "IncidentReviews",
                columns: new[] { "Outcome", "SubmittedAtUtc" });
            // Report authors (who may not approve): changes before this release were not tracked, so each draft's
            // last modifier other than its creator is recorded as a contributor. Only drafts: on an opened report the
            // last modifier may only have opened or closed it, which is not authorship, and an opened report's
            // contributors only count again after a reopen, from when this release tracks them.
            migrationBuilder.Sql(
                "INSERT INTO IncidentContributors (Id, JurisdictionId, AgencyId, IncidentId, UserId, LastChangedAtUtc) " +
                "SELECT (SELECT upper(substr(h,1,8)||'-'||substr(h,9,4)||'-'||substr(h,13,4)||'-'||substr(h,17,4)||'-'||substr(h,21,12)) FROM (SELECT hex(randomblob(16)) || substr(i.Id, 1, 0) AS h)), i.JurisdictionId, i.AgencyId, i.Id, i.ModifiedBy, COALESCE(i.ModifiedAt, i.CreatedAt) " +
                "FROM Incidents i WHERE i.Status = 0 AND i.ModifiedBy IS NOT NULL AND i.ModifiedBy <> i.CreatedBy AND i.ModifiedBy <> '00000000-0000-0000-0000-000000000000';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IncidentContributors");

            migrationBuilder.DropTable(
                name: "IncidentReviews");

            migrationBuilder.DropIndex(
                name: "IX_Incidents_AgencyId_ReviewStatus",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ApprovalWasSelf",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ApprovedAtUtc",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ReviewStatus",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ReviewStatus",
                table: "IncidentReadModels");
        }
    }
}
