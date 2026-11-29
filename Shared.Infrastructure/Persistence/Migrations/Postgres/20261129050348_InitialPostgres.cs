using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class InitialPostgres : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AgencyConfigurations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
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
                    table.PrimaryKey("PK_AgencyConfigurations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AgencyModules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ModuleKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    LimitedToUnits = table.Column<string>(type: "character varying(3300)", maxLength: 3300, nullable: true),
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
                    table.PrimaryKey("PK_AgencyModules", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AgencyPrintLogos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    StorageKey = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ContentType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: true),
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
                    table.PrimaryKey("PK_AgencyPrintLogos", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AgencyRoles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Permissions = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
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
                    table.PrimaryKey("PK_AgencyRoles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AgencySequenceCounters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CounterKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    NextValue = table.Column<long>(type: "bigint", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgencySequenceCounters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ArrestChargeLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargeId = table.Column<Guid>(type: "uuid", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_ArrestChargeLinks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ArrestReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    NameId = table.Column<Guid>(type: "uuid", nullable: true),
                    ArrestedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ArrestedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ArrestedAtOffsetMinutes = table.Column<short>(type: "smallint", nullable: true),
                    TimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ArrestedAtTimeUnknown = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    IsLocked = table.Column<bool>(type: "boolean", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ArrestTypeId = table.Column<Guid>(type: "uuid", nullable: true),
                    ArrestNum = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    PrimaryIncidentId = table.Column<Guid>(type: "uuid", nullable: true),
                    PrimaryMugshotUrl = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrestReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuditTrailEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventType = table.Column<string>(type: "text", nullable: false),
                    Severity = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    OccurredOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: true),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: true),
                    AggregateId = table.Column<Guid>(type: "uuid", nullable: false),
                    AggregateVersion = table.Column<long>(type: "bigint", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActionType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UserDisplayName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Message = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    Category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "Change"),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "Succeeded"),
                    Source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "System"),
                    ClientAddress = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SessionId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CorrelationId = table.Column<Guid>(type: "uuid", nullable: true),
                    RequestName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    DurationMs = table.Column<int>(type: "integer", nullable: true),
                    ResponseBytes = table.Column<long>(type: "bigint", nullable: true),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    SubjectCount = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditTrailEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CaseReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentRecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    IncidentNum = table.Column<string>(type: "text", nullable: false),
                    IncidentSummary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    IncidentOccurredOn = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IncidentRemoved = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PrimaryInvestigatorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AssignedUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Disposition = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    OpenedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AssignedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StatusChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastActivityAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastSupplementAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OpenTaskCount = table.Column<int>(type: "integer", nullable: false),
                    NextTaskDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    AwaitingScreening = table.Column<bool>(type: "boolean", nullable: false),
                    ScreeningDecision = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ScreenedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SolvabilityFactors = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    SolvabilityAssessedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PendingRequestKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PendingRequestDisposition = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    PendingRequestedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PendingRequestedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    RequestReturnedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FilingDraftCount = table.Column<int>(type: "integer", nullable: false),
                    FilingsAwaitingDecision = table.Column<int>(type: "integer", nullable: false),
                    FilingNeedsRefiling = table.Column<bool>(type: "boolean", nullable: false),
                    UnfiledArrestAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FilingInCustodySinceUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LatestFilingStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Cases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PrimaryInvestigatorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AssignedUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    OpenedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AssignedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StatusChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Disposition = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DispositionReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ScreeningDecision = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ScreeningDeclineReason = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ScreenedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ScreenedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_Cases", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Charges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    OffenseName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    UcrCategory = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    NibrsGroup = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    CrimeAgainst = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    UcrCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ChargeLevel = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    StateClass = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    OffenseLevel = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    StatuteCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    StatuteCitation = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DpsOffenseCode = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    EffectiveTo = table.Column<DateOnly>(type: "date", nullable: true),
                    DpsListVersion = table.Column<int>(type: "integer", nullable: true),
                    NibrsMappingKind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    NibrsCandidateCodes = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    NibrsMappingText = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    IsCitationEligible = table.Column<bool>(type: "boolean", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_Charges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CitationChargeLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    CitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargeId = table.Column<Guid>(type: "uuid", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_CitationChargeLinks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CitationReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    DefendantNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    Description = table.Column<string>(type: "text", nullable: false),
                    IssueDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IssuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IssuedAtOffsetMinutes = table.Column<short>(type: "smallint", nullable: true),
                    TimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CourtAppearanceTimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    IssuedAtTimeUnknown = table.Column<bool>(type: "boolean", nullable: false),
                    IsIssued = table.Column<bool>(type: "boolean", nullable: false),
                    IsLocked = table.Column<bool>(type: "boolean", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CourtId = table.Column<Guid>(type: "uuid", nullable: true),
                    CitationNum = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CitationReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Citations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Description = table.Column<string>(type: "text", nullable: false),
                    IsFinalized = table.Column<bool>(type: "boolean", nullable: false),
                    IssueDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IssuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IssuedAtOffsetMinutes = table.Column<short>(type: "smallint", nullable: true),
                    TimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CourtAppearanceTimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    IssuedAtTimeUnknown = table.Column<bool>(type: "boolean", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'10000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CitationNum = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CourtId = table.Column<Guid>(type: "uuid", nullable: true),
                    DefendantNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsIssued = table.Column<bool>(type: "boolean", nullable: false),
                    NibrsArrestOffenseCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    NibrsArmedWith = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    NibrsAge = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    NibrsSex = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    NibrsRace = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    NibrsEthnicity = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    NibrsResidentStatus = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    NibrsJuvenileDisposition = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Citations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DeadLetterMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OriginalMessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurredOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Type = table.Column<string>(type: "text", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    DeadLetteredOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastError = table.Column<string>(type: "text", nullable: true),
                    RetryCount = table.Column<int>(type: "integer", nullable: false),
                    RequeuedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeadLetterMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IncidentArrestLinkReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentRecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    IncidentNum = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentArrestLinkReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IncidentArrestLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReportAsArrestee = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_IncidentArrestLinks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IncidentChargeLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargeId = table.Column<Guid>(type: "uuid", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_IncidentChargeLinks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IncidentCitationLinkReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentRecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    IncidentNum = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentCitationLinkReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IncidentCitationLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    CitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReportAsArrestee = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_IncidentCitationLinks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IncidentReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    IncidentNum = table.Column<string>(type: "text", nullable: false),
                    LocalNum = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: ""),
                    Description = table.Column<string>(type: "text", nullable: false),
                    CFSNum = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: ""),
                    Status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    IsLocked = table.Column<bool>(type: "boolean", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ArrestCount = table.Column<int>(type: "integer", nullable: false),
                    CitationCount = table.Column<int>(type: "integer", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    OccurredOn = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OccurredOnOffsetMinutes = table.Column<short>(type: "smallint", nullable: true),
                    TimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    VoidReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    VoidedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    VoidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReopenReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ReopenedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReopenedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "NotRequired")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Incidents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'10000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    OccurredOn = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OccurredOnOffsetMinutes = table.Column<short>(type: "smallint", nullable: true),
                    TimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    VoidReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    VoidedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    VoidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReopenReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ReopenedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReopenedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    IncidentNum = table.Column<string>(type: "text", nullable: false),
                    LocalNum = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: ""),
                    Description = table.Column<string>(type: "text", nullable: false),
                    CFSNum = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: ""),
                    CargoTheft = table.Column<bool>(type: "boolean", nullable: true),
                    ExceptionalClearance = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    ExceptionalClearanceDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ReviewStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "NotRequired"),
                    ApprovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovalWasSelf = table.Column<bool>(type: "boolean", nullable: false),
                    TexasFamilyViolenceOverride = table.Column<bool>(type: "boolean", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Incidents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvolvementReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    IndexType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IndexEntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvolvedOn = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SequenceNumber = table.Column<int>(type: "integer", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvolvementReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JurisdictionConfigurations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    MustCloseAllArrests = table.Column<bool>(type: "boolean", nullable: false),
                    MustCloseAllCitations = table.Column<bool>(type: "boolean", nullable: false),
                    MustCloseArrestsBeforeIncidentClose = table.Column<bool>(type: "boolean", nullable: false),
                    HotkeyNew = table.Column<string>(type: "text", nullable: true),
                    HotkeyModify = table.Column<string>(type: "text", nullable: true),
                    HotkeySave = table.Column<string>(type: "text", nullable: true),
                    HotkeyRelease = table.Column<string>(type: "text", nullable: true),
                    GoogleMapsApiKey = table.Column<string>(type: "text", nullable: true),
                    AutoLinkNamesOnDefinitiveIdentifier = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JurisdictionConfigurations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LocationReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    StreetNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PreDirectionId = table.Column<Guid>(type: "uuid", nullable: true),
                    StreetAddress = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    StreetTypeId = table.Column<Guid>(type: "uuid", nullable: true),
                    PostDirectionId = table.Column<Guid>(type: "uuid", nullable: true),
                    City = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    StateId = table.Column<Guid>(type: "uuid", nullable: true),
                    CountryId = table.Column<Guid>(type: "uuid", nullable: true),
                    Zip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    AptSuite = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Coordinates = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CommonPlaceName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    Comments = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsLocked = table.Column<bool>(type: "boolean", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Locations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'20000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StreetNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PreDirectionId = table.Column<Guid>(type: "uuid", nullable: true),
                    StreetAddress = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    StreetTypeId = table.Column<Guid>(type: "uuid", nullable: true),
                    PostDirectionId = table.Column<Guid>(type: "uuid", nullable: true),
                    City = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    StateId = table.Column<Guid>(type: "uuid", nullable: true),
                    CountryId = table.Column<Guid>(type: "uuid", nullable: true),
                    Zip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    AptSuite = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Coordinates = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CommonPlaceName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    Comments = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LockedByAgencyId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Locations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MugshotLinkReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    MugshotId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsPrimary = table.Column<bool>(type: "boolean", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MugshotLinkReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MugshotLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    MugshotId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsPrimary = table.Column<bool>(type: "boolean", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_MugshotLinks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MugshotReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileName = table.Column<string>(type: "text", nullable: false),
                    ContentType = table.Column<string>(type: "text", nullable: false),
                    FileSizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    StoragePath = table.Column<string>(type: "text", nullable: false),
                    PublicUrl = table.Column<string>(type: "text", nullable: false),
                    CapturedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MugshotReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Mugshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    FileSizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    StoragePath = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    PublicUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CapturedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("PK_Mugshots", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NameDuplicateScanStates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastScanStartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastScanCompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastNamesScanned = table.Column<int>(type: "integer", nullable: false),
                    LastPairsFound = table.Column<int>(type: "integer", nullable: false),
                    LastPairsClosed = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameDuplicateScanStates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NameMatchKeyReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    KeySource = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SourceItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IsUnidentified = table.Column<bool>(type: "boolean", nullable: false),
                    LastNameKey = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    LastNameSoundex = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    FirstNameKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FirstNameSoundex = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    DateOfBirth = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    DriversLicenseKey = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DriversLicenseStateId = table.Column<Guid>(type: "uuid", nullable: true),
                    FbiNumberKey = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    StateIdKey = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    StateIdIssuerKey = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameMatchKeyReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NameNicknames",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    GivenName = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Nickname = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    GivenNameKey = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    NicknameKey = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    IsStandard = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_NameNicknames", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NameReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LastOrBusinessName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    FirstName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    MiddleName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SexId = table.Column<Guid>(type: "uuid", nullable: true),
                    RaceId = table.Column<Guid>(type: "uuid", nullable: true),
                    DateOfBirth = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    DriversLicenseNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DriversLicenseStateId = table.Column<Guid>(type: "uuid", nullable: true),
                    HeightInches = table.Column<int>(type: "integer", nullable: true),
                    WeightLbs = table.Column<int>(type: "integer", nullable: true),
                    HairColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    EyeColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    SuffixId = table.Column<Guid>(type: "uuid", nullable: true),
                    PlaceOfBirth = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FbiNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    LocalNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PrimaryPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    PrimaryPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    WorkPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    WorkPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    OtherPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    OtherPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    SocialSecurityNumber = table.Column<string>(type: "character varying(11)", maxLength: 11, nullable: true),
                    IsCitizen = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    DeceasedDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsLocked = table.Column<bool>(type: "boolean", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PrimaryLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    SecondaryLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    PrimaryMugshotUrl = table.Column<string>(type: "text", nullable: true),
                    EthnicityId = table.Column<Guid>(type: "uuid", nullable: true),
                    SkinToneId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsUnidentified = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    FingerprintClassification = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ModusOperandi = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    MergedIntoNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    MergedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Names",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LastOrBusinessName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    FirstName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    MiddleName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SexId = table.Column<Guid>(type: "uuid", nullable: true),
                    RaceId = table.Column<Guid>(type: "uuid", nullable: true),
                    DateOfBirth = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    DriversLicenseNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DriversLicenseStateId = table.Column<Guid>(type: "uuid", nullable: true),
                    HeightInches = table.Column<int>(type: "integer", nullable: true),
                    WeightLbs = table.Column<int>(type: "integer", nullable: true),
                    HairColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    EyeColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    SuffixId = table.Column<Guid>(type: "uuid", nullable: true),
                    PlaceOfBirth = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FbiNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    LocalNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PrimaryPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    PrimaryPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    WorkPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    WorkPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    OtherPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    OtherPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    SocialSecurityNumber = table.Column<string>(type: "character varying(11)", maxLength: 11, nullable: true),
                    IsCitizen = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    DeceasedDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'10000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DeletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PrimaryLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    SecondaryLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    EthnicityId = table.Column<Guid>(type: "uuid", nullable: true),
                    SkinToneId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsUnidentified = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    FingerprintClassification = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ModusOperandi = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    MergedIntoNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    MergedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Names", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NarrativeLinkReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    NarrativeId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsSupplement = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NarrativeLinkReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NarrativeLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    NarrativeId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsSupplement = table.Column<bool>(type: "boolean", nullable: false),
                    ReviewStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "NotRequired"),
                    ApprovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovalWasSelf = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_NarrativeLinks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NarrativeReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    IsLocked = table.Column<bool>(type: "boolean", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NarrativeReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Narratives",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'30000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    DeletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LockedByAgencyId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Narratives", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NibrsReportStates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceRecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    ReportType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    AcceptedProjection = table.Column<string>(type: "text", nullable: false),
                    AcceptedProjectionVersion = table.Column<int>(type: "integer", nullable: false),
                    AcceptedFingerprint = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    AcceptedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    AcceptedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AcceptedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AcceptedReference = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    AcceptedOri = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    AcceptedNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    AcceptedDate = table.Column<DateOnly>(type: "date", nullable: true),
                    CurrentFingerprint = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ChangeSummary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DeletedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_NibrsReportStates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OrgUnits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TypeLabel = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    Path = table.Column<string>(type: "character varying(528)", maxLength: 528, nullable: false),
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
                    table.PrimaryKey("PK_OrgUnits", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AggregateId = table.Column<Guid>(type: "uuid", nullable: false),
                    AggregateVersion = table.Column<long>(type: "bigint", nullable: false),
                    OccurredOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Type = table.Column<string>(type: "text", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    ProcessedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ProcessingStartedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RetryCount = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: true),
                    IsFailedPermanently = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    NextRetryOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Personnel",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_Personnel", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PicklistItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    PicklistType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Value = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    IsSystemDefault = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_PicklistItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PicklistSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    PicklistType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsRequired = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_PicklistSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PropertyItemReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    PropertyDescriptionCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    IsIdentifiable = table.Column<bool>(type: "boolean", nullable: false),
                    ArticleTypeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Make = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    MakeKey = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Model = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    SerialNumberState = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    SerialNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    SerialNumberAsMarked = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    SerialLookAlikeKey = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    OwnerAppliedNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    GunTypeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    GunMakeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Caliber = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    Color = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsLocked = table.Column<bool>(type: "boolean", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PropertyItemReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'50000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TypeId = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuingCourtName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IssuingCourtOri = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    IssuingState = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    JudgeName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CourtCaseNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    IssuedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    EffectiveOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ExpiryKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ExpiresOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ExpiresAtTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceivedFrom = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    BradyIndicator = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RestrainedStreet = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    RestrainedCity = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    RestrainedState = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    RestrainedZip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    RestrainedCounty = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    RestrainedCountyCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    OtherTerms = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    RestrainedPersonIsJuvenile = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeleteReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RecordOutputs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OutputType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Format = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SubjectRecordType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    SubjectRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    Sections = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Recipient = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    FilterDescription = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    RowCount = table.Column<int>(type: "integer", nullable: true),
                    WithheldCount = table.Column<int>(type: "integer", nullable: true),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("PK_RecordOutputs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseCopies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IssuedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    OutputId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContentSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    IncludedCount = table.Column<int>(type: "integer", nullable: true),
                    WithheldCount = table.Column<int>(type: "integer", nullable: true),
                    WithholdsUnderRuling = table.Column<bool>(type: "boolean", nullable: false),
                    DiscardedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DiscardedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DiscardReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_ReleaseCopies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseCopyFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CopyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Length = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseCopyFiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false),
                    RequesterName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    RequesterOrganization = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    RequesterContact = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RequesterKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceivedVia = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PostmarkedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    ClockStartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    StatutoryDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    OriginalStatutoryDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ProductionDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ProductionPromisedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    TargetDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    DueOnSetByHand = table.Column<DateOnly>(type: "date", nullable: true),
                    DueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    RulingSubmissionDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ClarificationSentOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ClarificationMethod = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ClarificationWithdrawalOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Disposition = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ClosingSummary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AssignedToUserId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_ReleaseRequests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Shifts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    StartsAt = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    EndsAt = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("PK_Shifts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "VehicleReadModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    VinState = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Vin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    VinLookAlikeKey = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    VinWarnings = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    IsIdentified = table.Column<bool>(type: "boolean", nullable: false),
                    ModelYear = table.Column<int>(type: "integer", nullable: true),
                    MakeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    ModelCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    Model = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    StyleCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    PrimaryColorCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    SecondaryColorCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    VehicleTypeCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    OwnerAppliedNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    CurrentPlateNumber = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    CurrentPlateStateCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    IsLocked = table.Column<bool>(type: "boolean", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VehicleReadModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Vehicles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedFromOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    CreatedFromOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'50000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    VinState = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Vin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    VinWarnings = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    IsIdentified = table.Column<bool>(type: "boolean", nullable: false),
                    ModelYear = table.Column<int>(type: "integer", nullable: true),
                    MakeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    ModelCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    Model = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    StyleCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    PrimaryColorCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    SecondaryColorCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    VehicleTypeCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    OwnerAppliedNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    OwnerAppliedNumberAsMarked = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Features = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LockedByAgencyId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Vehicles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "VictimPseudonyms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvolvementId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Pseudonym = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Basis = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    BasisCitation = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    FormReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawalReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_VictimPseudonyms", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuditEntrySubjects",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AuditEntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: true),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEntrySubjects", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AuditEntrySubjects_AuditTrailEntries_AuditEntryId",
                        column: x => x.AuditEntryId,
                        principalTable: "AuditTrailEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseActivities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    TypeCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PerformedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PerformedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LoggedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LoggedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Summary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    NarrativeId = table.Column<Guid>(type: "uuid", nullable: true),
                    StruckOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StruckByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    StrikeReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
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
                    table.PrimaryKey("PK_CaseActivities", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseActivities_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaseAssignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ToUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    OnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseAssignments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseAssignments_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseClosureRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Disposition = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DecisionNote = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ExceptionalClearanceCode = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    ExceptionalClearanceDate = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseClosureRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseClosureRequests_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    DefendantNameId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProsecutorOfficeId = table.Column<Guid>(type: "uuid", nullable: false),
                    CustodyStatus = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RefilesFilingId = table.Column<Guid>(type: "uuid", nullable: true),
                    DraftedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DraftedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    FiledAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FiledByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    FilingMethod = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ProsecutorCaseNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DecidedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeclineReason = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DecisionNote = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    DiscardedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DiscardedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_CaseFilings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilings_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaseSolvabilityAssessments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Factors = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    AssessedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AssessedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_CaseSolvabilityAssessments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseSolvabilityAssessments_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaseStatusChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ToStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Disposition = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    OnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseStatusChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseStatusChanges_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseTasks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    TypeCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Instructions = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    AssigneeUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DueOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AssignedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AssignedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CompletedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CompletedActivityId = table.Column<Guid>(type: "uuid", nullable: true),
                    CancelledOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelledByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CancelReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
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
                    table.PrimaryKey("PK_CaseTasks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseTasks_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CitationNameSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceNameRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    LastCopiedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastCopiedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    NameType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LastOrBusinessName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    FirstName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    MiddleName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SexId = table.Column<Guid>(type: "uuid", nullable: true),
                    RaceId = table.Column<Guid>(type: "uuid", nullable: true),
                    DateOfBirth = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    DriversLicenseNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DriversLicenseStateId = table.Column<Guid>(type: "uuid", nullable: true),
                    HeightInches = table.Column<int>(type: "integer", nullable: true),
                    WeightLbs = table.Column<int>(type: "integer", nullable: true),
                    HairColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    EyeColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    SuffixId = table.Column<Guid>(type: "uuid", nullable: true),
                    PlaceOfBirth = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FbiNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    LocalNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PrimaryPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    PrimaryPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    WorkPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    WorkPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    OtherPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    OtherPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    SocialSecurityNumber = table.Column<string>(type: "character varying(11)", maxLength: 11, nullable: true),
                    IsCitizen = table.Column<bool>(type: "boolean", nullable: false),
                    DeceasedDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    PrimaryLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    PrimaryLocationRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    PrimaryLocationAddress = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SecondaryLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    SecondaryLocationRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    SecondaryLocationAddress = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_CitationNameSnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CitationNameSnapshots_Citations_CitationId",
                        column: x => x.CitationId,
                        principalTable: "Citations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CitationOffenseDetails",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ViolationSourceTypeId = table.Column<Guid>(type: "uuid", nullable: true),
                    ViolationSection = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ViolationGroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    PrimaryViolationDescription = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    SpeedMph = table.Column<int>(type: "integer", nullable: true),
                    ZoneMph = table.Column<int>(type: "integer", nullable: true),
                    SpeedBandId = table.Column<Guid>(type: "uuid", nullable: true),
                    NarrativeOtherViolations = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    OccurredAtText = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    CourtAppearanceDateTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CourtAppearanceLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    AffidavitSignedDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ComplainantSignatureText = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    DefendantSignatureText = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    AcceptedBondNotes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ReceiptNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DefendantDemandedEarlierHearing = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CitationOffenseDetails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CitationOffenseDetails_Citations_CitationId",
                        column: x => x.CitationId,
                        principalTable: "Citations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CitationOfficerProfiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceNameRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    OfficerName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    Title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BadgeOrIdentifier = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    UnitNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CitationOfficerProfiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CitationOfficerProfiles_Citations_CitationId",
                        column: x => x.CitationId,
                        principalTable: "Citations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CitationTexasDetails",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocketNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    PageNumber = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CitationTexasDetails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CitationTexasDetails_Citations_CitationId",
                        column: x => x.CitationId,
                        principalTable: "Citations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CitationVehicles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlateNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PlateStateId = table.Column<Guid>(type: "uuid", nullable: true),
                    PlateYear = table.Column<int>(type: "integer", nullable: true),
                    ModelYear = table.Column<int>(type: "integer", nullable: true),
                    Make = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Style = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Color = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    IsCommercial = table.Column<bool>(type: "boolean", nullable: false),
                    CarriesHazardousMaterial = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CitationVehicles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CitationVehicles_Citations_CitationId",
                        column: x => x.CitationId,
                        principalTable: "Citations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CitationViolationFlags",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SourceChargeLinkId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CitationViolationFlags", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CitationViolationFlags_Citations_CitationId",
                        column: x => x.CitationId,
                        principalTable: "Citations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "IncidentAmendments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FirstChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentAmendments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentAmendments_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "IncidentContributors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
                name: "IncidentOffenders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    SequenceNumber = table.Column<int>(type: "integer", nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: true),
                    Age = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    Sex = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    Race = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    Ethnicity = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    AddedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AddedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentOffenders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentOffenders_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "IncidentOffenses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    OffenseCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    AttemptedCompleted = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    OffenderSuspectedOfUsing = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    BiasMotivations = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LocationType = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    PremisesEntered = table.Column<int>(type: "integer", nullable: true),
                    MethodOfEntry = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    CriminalActivities = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Weapons = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AddedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AddedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentOffenses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentOffenses_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "IncidentReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmittedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmittedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Comments = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    IsSelfApproval = table.Column<bool>(type: "boolean", nullable: false),
                    NibrsErrorCount = table.Column<int>(type: "integer", nullable: false),
                    NibrsWarningCount = table.Column<int>(type: "integer", nullable: false)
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

            migrationBuilder.CreateTable(
                name: "IncidentTexasSexOffenses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    VictimSequenceNumber = table.Column<int>(type: "integer", nullable: false),
                    OffenderSequenceNumber = table.Column<int>(type: "integer", nullable: false),
                    Codes = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    HasExtended = table.Column<bool>(type: "boolean", nullable: false),
                    VictimAge = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    VictimSex = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    VictimRace = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    VictimEthnicity = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    OffenderAge = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    OffenderSex = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    OffenderRace = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    OffenderEthnicity = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    Relationship = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    Weapons = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Injuries = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    LocationType = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    OffenderSuspectedOfUsing = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: false),
                    BiasMotivations = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: false),
                    AddedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AddedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentTexasSexOffenses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentTexasSexOffenses_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "IncidentVictims",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    SequenceNumber = table.Column<int>(type: "integer", nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: true),
                    VictimType = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                    OffenseCodes = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Age = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    Sex = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    Race = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    Ethnicity = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    ResidentStatus = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    OfficerActivity = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    OfficerAssignment = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    OfficerOtherOri = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    Circumstances = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    JustifiableHomicideCircumstance = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    Injuries = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Relationships = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    AddedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AddedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentVictims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IncidentVictims_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LocationInvolvements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvolvedOn = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SequenceNumber = table.Column<int>(type: "integer", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UnlinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UnlinkedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationInvolvements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LocationInvolvements_Locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Arrests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    NameId = table.Column<Guid>(type: "uuid", nullable: true),
                    ArrestedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ArrestedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ArrestedAtOffsetMinutes = table.Column<short>(type: "smallint", nullable: true),
                    TimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ArrestedAtTimeUnknown = table.Column<bool>(type: "boolean", nullable: false),
                    IsFinalized = table.Column<bool>(type: "boolean", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'10000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ArrestNum = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ArrestTypeId = table.Column<Guid>(type: "uuid", nullable: true),
                    PrimaryIncidentId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    NibrsTypeOfArrest = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    NibrsArrestOffenseCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    NibrsArmedWith = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    NibrsAge = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    NibrsSex = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    NibrsRace = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    NibrsEthnicity = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    NibrsResidentStatus = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    NibrsJuvenileDisposition = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Arrests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Arrests_Incidents_PrimaryIncidentId",
                        column: x => x.PrimaryIncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Arrests_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NameAdditionalDatesOfBirth",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DateOfBirth = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameAdditionalDatesOfBirth", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameAdditionalDatesOfBirth_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameAddresses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AddressTypeId = table.Column<Guid>(type: "uuid", nullable: true),
                    FromDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ToDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameAddresses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameAddresses_Locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NameAddresses_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameAliases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AliasTypeId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastOrBusinessName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    FirstName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    MiddleName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameAliases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameAliases_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameDescriptorHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HeightInches = table.Column<int>(type: "integer", nullable: true),
                    WeightLbs = table.Column<int>(type: "integer", nullable: true),
                    HairColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    EyeColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    SkinToneId = table.Column<Guid>(type: "uuid", nullable: true),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    EffectiveDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameDescriptorHistory", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameDescriptorHistory_Names_SubjectId",
                        column: x => x.SubjectId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameDuplicateCandidates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    FirstNameId = table.Column<Guid>(type: "uuid", nullable: false),
                    SecondNameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ClosedReason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Score = table.Column<int>(type: "integer", nullable: false),
                    Strength = table.Column<int>(type: "integer", nullable: false),
                    EvidenceCodes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    FirstFoundAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastFoundAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReviewedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("PK_NameDuplicateCandidates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameDuplicateCandidates_Names_FirstNameId",
                        column: x => x.FirstNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NameDuplicateCandidates_Names_SecondNameId",
                        column: x => x.SecondNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NameEmails",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Address = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameEmails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameEmails_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameEmployers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployerName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    EmployerNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    Occupation = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FromDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ToDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameEmployers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameEmployers_Names_EmployerNameId",
                        column: x => x.EmployerNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NameEmployers_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameIdentifiers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IdentifierTypeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Value = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    IssuingAuthority = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameIdentifiers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameIdentifiers_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameInvolvements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Snapshot_NameType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Snapshot_LastOrBusinessName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    Snapshot_FirstName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Snapshot_MiddleName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Snapshot_SuffixId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_SexId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_RaceId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_EthnicityId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_DateOfBirth = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Snapshot_HeightInches = table.Column<int>(type: "integer", nullable: true),
                    Snapshot_WeightLbs = table.Column<int>(type: "integer", nullable: true),
                    Snapshot_HairColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_EyeColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_SkinToneId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_IsUnidentified = table.Column<bool>(type: "boolean", nullable: true),
                    Snapshot_Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Snapshot_Phone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    Snapshot_PhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_SourceNameRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    Snapshot_CapturedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Snapshot_CapturedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    StatementTaken = table.Column<bool>(type: "boolean", nullable: true),
                    EstimatedAgeLow = table.Column<int>(type: "integer", nullable: true),
                    EstimatedAgeHigh = table.Column<int>(type: "integer", nullable: true),
                    DescriptionAtTime = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvolvedOn = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SequenceNumber = table.Column<int>(type: "integer", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UnlinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UnlinkedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameInvolvements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameInvolvements_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NameMerges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SurvivorNameId = table.Column<Guid>(type: "uuid", nullable: false),
                    RetiredNameId = table.Column<Guid>(type: "uuid", nullable: false),
                    DuplicateCandidateId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    EvidenceCodes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    MergedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    MergedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UnmergedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UnmergedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UnmergeReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_NameMerges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameMerges_Names_RetiredNameId",
                        column: x => x.RetiredNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NameMerges_Names_SurvivorNameId",
                        column: x => x.SurvivorNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NameProposedUpdates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProposedByAgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProposedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProposedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FieldNames = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Values = table.Column<string>(type: "text", nullable: false),
                    ResolvedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolvedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("PK_NameProposedUpdates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameProposedUpdates_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NameScarsMarksTattoos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TypeId = table.Column<Guid>(type: "uuid", nullable: true),
                    BodyLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameScarsMarksTattoos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameScarsMarksTattoos_Names_NameId",
                        column: x => x.NameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SupplementReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NarrativeLinkId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmittedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmittedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Comments = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    IsSelfApproval = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplementReviews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplementReviews_NarrativeLinks_NarrativeLinkId",
                        column: x => x.NarrativeLinkId,
                        principalTable: "NarrativeLinks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SupplementWriters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NarrativeLinkId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    FirstChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplementWriters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplementWriters_NarrativeLinks_NarrativeLinkId",
                        column: x => x.NarrativeLinkId,
                        principalTable: "NarrativeLinks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UnitAssignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PersonnelId = table.Column<Guid>(type: "uuid", nullable: false),
                    UnitId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ShiftId = table.Column<Guid>(type: "uuid", nullable: true),
                    StartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    EndsOn = table.Column<DateOnly>(type: "date", nullable: true),
                    AssignedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    EndedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelledByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CancelledAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitAssignments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UnitAssignments_Personnel_PersonnelId",
                        column: x => x.PersonnelId,
                        principalTable: "Personnel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderConditionLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProtectionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConditionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AppliesTo = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Details = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderConditionLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderConditionLines_ProtectionOrders_ProtectionOr~",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderCustodyNotices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OccurredOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceivedFrom = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ProtectionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderCustodyNotices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderCustodyNotices_ProtectionOrders_ProtectionOr~",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderExpiryChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PreviousKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PreviousExpiresOn = table.Column<DateOnly>(type: "date", nullable: true),
                    PreviousExpiresAtTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    NewKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    NewExpiresOn = table.Column<DateOnly>(type: "date", nullable: true),
                    NewExpiresAtTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceivedFrom = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ProtectionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderExpiryChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderExpiryChanges_ProtectionOrders_ProtectionOrd~",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderModifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceivedFrom = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CourtText = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ProtectionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderModifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderModifications_ProtectionOrders_ProtectionOrd~",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderParties",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProtectionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameAsOnOrder = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    RelationshipId = table.Column<Guid>(type: "uuid", nullable: true),
                    CourtExcludedDetails = table.Column<bool>(type: "boolean", nullable: false),
                    ApplicantAddressProtected = table.Column<bool>(type: "boolean", nullable: false),
                    PseudonymOnFile = table.Column<bool>(type: "boolean", nullable: false),
                    AddressConfidentialityParticipant = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderParties", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderParties_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderPlaces",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProtectionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    MinimumDistance = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: true),
                    DistanceUnit = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    DescriptionOmittedByCourt = table.Column<bool>(type: "boolean", nullable: false),
                    Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderPlaces", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderPlaces_ProtectionOrders_ProtectionOrderId",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderProtectedContacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProtectionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    PartyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Street = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    City = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    State = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    Zip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    County = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CountyCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    Phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    WorkplaceName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    WorkplaceStreet = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    WorkplaceCity = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    WorkplaceState = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    WorkplaceZip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    WorkplaceCounty = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    WorkplaceCountyCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    ChildCareOrSchool = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderProtectedContacts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderProtectedContacts_ProtectionOrders_Protectio~",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderRelatedOrders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProtectionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    OtherOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderRelatedOrders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderRelatedOrders_ProtectionOrders_ProtectionOrd~",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderServiceEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ModificationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ServedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ServedAtTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    MethodId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServedByText = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    Place = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ProtectionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderServiceEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderServiceEntries_ProtectionOrders_ProtectionOr~",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProtectionOrderTerminations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EffectiveOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ReceivedFrom = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CourtText = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SupersedingOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ProtectionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WithdrawnByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProtectionOrderTerminations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProtectionOrderTerminations_ProtectionOrders_ProtectionOrde~",
                        column: x => x.ProtectionOrderId,
                        principalTable: "ProtectionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseCopyConfirmations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CopyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseCopyConfirmations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReleaseCopyConfirmations_ReleaseCopies_CopyId",
                        column: x => x.CopyId,
                        principalTable: "ReleaseCopies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseCopyDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CopyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ElementKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Decision = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReasonCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ReasonLabel = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    PrintedCitation = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Reviewed = table.Column<bool>(type: "boolean", nullable: false),
                    SpansText = table.Column<string>(type: "text", nullable: true),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DecidedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseCopyDecisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReleaseCopyDecisions_ReleaseCopies_CopyId",
                        column: x => x.CopyId,
                        principalTable: "ReleaseCopies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseCopyPreparers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CopyId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseCopyPreparers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReleaseCopyPreparers_ReleaseCopies_CopyId",
                        column: x => x.CopyId,
                        principalTable: "ReleaseCopies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseRequestEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    OnDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseRequestEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReleaseRequestEntries_ReleaseRequests_RequestId",
                        column: x => x.RequestId,
                        principalTable: "ReleaseRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReleaseRequestRecordLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseRequestRecordLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReleaseRequestRecordLinks_ReleaseRequests_RequestId",
                        column: x => x.RequestId,
                        principalTable: "ReleaseRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PropertyItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'40000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PropertyDescriptionCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    IsIdentifiable = table.Column<bool>(type: "boolean", nullable: false),
                    ArticleTypeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Make = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Model = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    SerialNumberState = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    SerialNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    SerialNumberAsMarked = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    OwnerAppliedNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    OwnerAppliedNumberAsMarked = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Color = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Size = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    GunTypeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    GunMakeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Caliber = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    BarrelLength = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                    Finish = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Importer = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LockedByAgencyId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LockedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    LockedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContentVersion = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PropertyItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PropertyItems_Vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "Vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VehiclePersonLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Basis = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    FromDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ToDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByAgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VehiclePersonLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VehiclePersonLinks_Vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "Vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VehiclePlates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    LookAlikeKey = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    StateCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    ExpiryYear = table.Column<int>(type: "integer", nullable: true),
                    IsNonExpiring = table.Column<bool>(type: "boolean", nullable: false),
                    PlateTypeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    FromDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ToDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordedByAgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VehiclePlates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VehiclePlates_Vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "Vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VehicleStatusEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: false),
                    StatusId = table.Column<Guid>(type: "uuid", nullable: false),
                    EffectiveDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    SourceOwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceOwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Remarks = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    RemovedReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_VehicleStatusEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VehicleStatusEntries_Vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "Vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VictimPseudonymDuties",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PseudonymId = table.Column<Guid>(type: "uuid", nullable: false),
                    Duty = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    OnDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VictimPseudonymDuties", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VictimPseudonymDuties_VictimPseudonyms_PseudonymId",
                        column: x => x.PseudonymId,
                        principalTable: "VictimPseudonyms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingCharges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FilingId = table.Column<Guid>(type: "uuid", nullable: false),
                    Stage = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    ChargeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Counts = table.Column<int>(type: "integer", nullable: false),
                    OffenseName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    StatuteCitation = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    OffenseLevel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DpsOffenseCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilingCharges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingCharges_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingChecklistAnswers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FilingId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    ItemCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Answer = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilingChecklistAnswers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingChecklistAnswers_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingDisclosedItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FilingId = table.Column<Guid>(type: "uuid", nullable: false),
                    DisclosureNumber = table.Column<int>(type: "integer", nullable: false),
                    ItemType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilingDisclosedItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingDisclosedItems_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingDisclosures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FilingId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    DisclosedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CertifiedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilingDisclosures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingDisclosures_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingExports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    FilingId = table.Column<Guid>(type: "uuid", nullable: false),
                    DisclosureNumber = table.Column<int>(type: "integer", nullable: true),
                    ExportedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExportedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("PK_CaseFilingExports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingExports_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaseFilingPackets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    FilingId = table.Column<Guid>(type: "uuid", nullable: false),
                    DisclosureNumber = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFilingPackets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseFilingPackets_CaseFilings_FilingId",
                        column: x => x.FilingId,
                        principalTable: "CaseFilings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ArrestNameSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceNameRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    LastCopiedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastCopiedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    NameType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LastOrBusinessName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    FirstName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    MiddleName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SexId = table.Column<Guid>(type: "uuid", nullable: true),
                    RaceId = table.Column<Guid>(type: "uuid", nullable: true),
                    DateOfBirth = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    DriversLicenseNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DriversLicenseStateId = table.Column<Guid>(type: "uuid", nullable: true),
                    HeightInches = table.Column<int>(type: "integer", nullable: true),
                    WeightLbs = table.Column<int>(type: "integer", nullable: true),
                    HairColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    EyeColorId = table.Column<Guid>(type: "uuid", nullable: true),
                    SuffixId = table.Column<Guid>(type: "uuid", nullable: true),
                    PlaceOfBirth = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FbiNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    LocalNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PrimaryPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    PrimaryPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    WorkPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    WorkPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    OtherPhone = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: true),
                    OtherPhoneExtension = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    SocialSecurityNumber = table.Column<string>(type: "character varying(11)", maxLength: 11, nullable: true),
                    IsCitizen = table.Column<bool>(type: "boolean", nullable: false),
                    DeceasedDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    PrimaryLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    PrimaryLocationRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    PrimaryLocationAddress = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SecondaryLocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    SecondaryLocationRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    SecondaryLocationAddress = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_ArrestNameSnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrestNameSnapshots_Arrests_ArrestId",
                        column: x => x.ArrestId,
                        principalTable: "Arrests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NameMergeEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MergeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    FieldKey = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    PreviousValue = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    MergedValue = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Detail = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameMergeEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NameMergeEntries_NameMerges_MergeId",
                        column: x => x.MergeId,
                        principalTable: "NameMerges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PropertyInvolvements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PropertyItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemNumber = table.Column<int>(type: "integer", nullable: false),
                    Snapshot_PropertyDescriptionCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_IsIdentifiable = table.Column<bool>(type: "boolean", nullable: true),
                    Snapshot_ArticleTypeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_Make = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Snapshot_Model = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Snapshot_SerialNumberState = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_SerialNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Snapshot_SerialNumberAsMarked = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Snapshot_OwnerAppliedNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Snapshot_OwnerAppliedNumberAsMarked = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Snapshot_Color = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Snapshot_Size = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Snapshot_Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Snapshot_GunTypeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_GunMakeCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Snapshot_Caliber = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    Snapshot_BarrelLength = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                    Snapshot_SourceRecordNumber = table.Column<long>(type: "bigint", nullable: true),
                    Snapshot_CopiedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Snapshot_CopiedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Snapshot_TakenFromVehicle = table.Column<bool>(type: "boolean", nullable: true),
                    Quantity = table.Column<int>(type: "integer", nullable: true),
                    Value = table.Column<long>(type: "bigint", nullable: true),
                    IsValueUnknown = table.Column<bool>(type: "boolean", nullable: false),
                    ValueSourceId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    OwnerNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    Remarks = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvolvedOn = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SequenceNumber = table.Column<int>(type: "integer", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UnlinkedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UnlinkedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PropertyInvolvements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PropertyInvolvements_Names_OwnerNameId",
                        column: x => x.OwnerNameId,
                        principalTable: "Names",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PropertyInvolvements_PropertyItems_PropertyItemId",
                        column: x => x.PropertyItemId,
                        principalTable: "PropertyItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PropertyReportItemNumbers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    PropertyItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemNumber = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PropertyReportItemNumbers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PropertyReportItemNumbers_PropertyItems_PropertyItemId",
                        column: x => x.PropertyItemId,
                        principalTable: "PropertyItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PropertyInvolvementDrugs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PropertyInvolvementId = table.Column<Guid>(type: "uuid", nullable: false),
                    LineNumber = table.Column<int>(type: "integer", nullable: false),
                    DrugTypeId = table.Column<Guid>(type: "uuid", nullable: false),
                    DrugTypeCode = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    MeasurementId = table.Column<Guid>(type: "uuid", nullable: false),
                    MeasurementCode = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PropertyInvolvementDrugs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PropertyInvolvementDrugs_PropertyInvolvements_PropertyInvol~",
                        column: x => x.PropertyInvolvementId,
                        principalTable: "PropertyInvolvements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AgencyConfigurations_JurisdictionId_AgencyId_Key",
                table: "AgencyConfigurations",
                columns: new[] { "JurisdictionId", "AgencyId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AgencyModules_JurisdictionId_AgencyId_ModuleKey",
                table: "AgencyModules",
                columns: new[] { "JurisdictionId", "AgencyId", "ModuleKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AgencyPrintLogos_AgencyId",
                table: "AgencyPrintLogos",
                column: "AgencyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AgencyRoles_JurisdictionId_AgencyId_RoleName",
                table: "AgencyRoles",
                columns: new[] { "JurisdictionId", "AgencyId", "RoleName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AgencySequenceCounters_JurisdictionId_AgencyId_CounterKey_Y~",
                table: "AgencySequenceCounters",
                columns: new[] { "JurisdictionId", "AgencyId", "CounterKey", "Year" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArrestChargeLinks_ArrestId",
                table: "ArrestChargeLinks",
                column: "ArrestId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrestChargeLinks_ArrestId_ChargeId",
                table: "ArrestChargeLinks",
                columns: new[] { "ArrestId", "ChargeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArrestChargeLinks_ChargeId",
                table: "ArrestChargeLinks",
                column: "ChargeId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrestNameSnapshots_ArrestId",
                table: "ArrestNameSnapshots",
                column: "ArrestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArrestReadModels_JurisdictionId",
                table: "ArrestReadModels",
                column: "JurisdictionId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrestReadModels_NameId",
                table: "ArrestReadModels",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrestReadModels_PrimaryIncidentId",
                table: "ArrestReadModels",
                column: "PrimaryIncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrestReadModels_Status",
                table: "ArrestReadModels",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_Arrests_NameId",
                table: "Arrests",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_Arrests_PrimaryIncidentId",
                table: "Arrests",
                column: "PrimaryIncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_Arrests_RecordNumber",
                table: "Arrests",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntrySubjects_AuditEntryId",
                table: "AuditEntrySubjects",
                column: "AuditEntryId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntrySubjects_RecordId",
                table: "AuditEntrySubjects",
                column: "RecordId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntrySubjects_RecordType_RecordNumber",
                table: "AuditEntrySubjects",
                columns: new[] { "RecordType", "RecordNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_ActionType",
                table: "AuditTrailEntries",
                column: "ActionType");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_AggregateId",
                table: "AuditTrailEntries",
                column: "AggregateId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_CorrelationId",
                table: "AuditTrailEntries",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_EventType",
                table: "AuditTrailEntries",
                column: "EventType");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_JurisdictionId",
                table: "AuditTrailEntries",
                column: "JurisdictionId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_JurisdictionId_AgencyId_OccurredOnUtc",
                table: "AuditTrailEntries",
                columns: new[] { "JurisdictionId", "AgencyId", "OccurredOnUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_JurisdictionId_OccurredOnUtc",
                table: "AuditTrailEntries",
                columns: new[] { "JurisdictionId", "OccurredOnUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_OccurredOnUtc",
                table: "AuditTrailEntries",
                column: "OccurredOnUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_RecordType",
                table: "AuditTrailEntries",
                column: "RecordType");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_RecordType_RecordNumber",
                table: "AuditTrailEntries",
                columns: new[] { "RecordType", "RecordNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_SessionId",
                table: "AuditTrailEntries",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_Severity",
                table: "AuditTrailEntries",
                column: "Severity");

            migrationBuilder.CreateIndex(
                name: "IX_AuditTrailEntries_UserId",
                table: "AuditTrailEntries",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseActivities_CaseId_PerformedOnUtc",
                table: "CaseActivities",
                columns: new[] { "CaseId", "PerformedOnUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseActivities_JurisdictionId_AgencyId",
                table: "CaseActivities",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseAssignments_CaseId",
                table: "CaseAssignments",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseAssignments_ToUserId",
                table: "CaseAssignments",
                column: "ToUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseClosureRequests_CaseId",
                table: "CaseClosureRequests",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingCharges_ChargeId",
                table: "CaseFilingCharges",
                column: "ChargeId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingCharges_FilingId",
                table: "CaseFilingCharges",
                column: "FilingId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingChecklistAnswers_FilingId",
                table: "CaseFilingChecklistAnswers",
                column: "FilingId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingDisclosedItems_FilingId",
                table: "CaseFilingDisclosedItems",
                column: "FilingId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingDisclosedItems_ItemType_ItemId",
                table: "CaseFilingDisclosedItems",
                columns: new[] { "ItemType", "ItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingDisclosures_FilingId_Number",
                table: "CaseFilingDisclosures",
                columns: new[] { "FilingId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingExports_FilingId_ExportedAtUtc",
                table: "CaseFilingExports",
                columns: new[] { "FilingId", "ExportedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingExports_JurisdictionId_AgencyId",
                table: "CaseFilingExports",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingPackets_FilingId_DisclosureNumber",
                table: "CaseFilingPackets",
                columns: new[] { "FilingId", "DisclosureNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilingPackets_JurisdictionId_AgencyId",
                table: "CaseFilingPackets",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilings_CaseId_Number",
                table: "CaseFilings",
                columns: new[] { "CaseId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilings_DefendantNameId",
                table: "CaseFilings",
                column: "DefendantNameId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseFilings_JurisdictionId_AgencyId_Status",
                table: "CaseFilings",
                columns: new[] { "JurisdictionId", "AgencyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseReadModels_IncidentId",
                table: "CaseReadModels",
                column: "IncidentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseReadModels_IncidentRecordNumber",
                table: "CaseReadModels",
                column: "IncidentRecordNumber");

            migrationBuilder.CreateIndex(
                name: "IX_CaseReadModels_JurisdictionId_AgencyId_Status",
                table: "CaseReadModels",
                columns: new[] { "JurisdictionId", "AgencyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseReadModels_PrimaryInvestigatorUserId",
                table: "CaseReadModels",
                column: "PrimaryInvestigatorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Cases_IncidentId",
                table: "Cases",
                column: "IncidentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Cases_JurisdictionId_AgencyId_Status",
                table: "Cases",
                columns: new[] { "JurisdictionId", "AgencyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Cases_PrimaryInvestigatorUserId",
                table: "Cases",
                column: "PrimaryInvestigatorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseSolvabilityAssessments_CaseId_AssessedOnUtc",
                table: "CaseSolvabilityAssessments",
                columns: new[] { "CaseId", "AssessedOnUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseSolvabilityAssessments_JurisdictionId_AgencyId",
                table: "CaseSolvabilityAssessments",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseStatusChanges_CaseId",
                table: "CaseStatusChanges",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseTasks_AssigneeUserId_Status_DueOn",
                table: "CaseTasks",
                columns: new[] { "AssigneeUserId", "Status", "DueOn" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseTasks_CaseId_Status",
                table: "CaseTasks",
                columns: new[] { "CaseId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseTasks_JurisdictionId_AgencyId",
                table: "CaseTasks",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_Charges_IsActive",
                table: "Charges",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_DpsOffenseCode_EffectiveFrom",
                table: "Charges",
                columns: new[] { "JurisdictionId", "AgencyId", "DpsOffenseCode", "EffectiveFrom" },
                unique: true,
                filter: "\"DpsListVersion\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_State_UcrCode_OffenseName",
                table: "Charges",
                columns: new[] { "JurisdictionId", "AgencyId", "State", "UcrCode", "OffenseName" },
                unique: true,
                filter: "\"DpsListVersion\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Charges_JurisdictionId_AgencyId_StatuteCode_StatuteCitation",
                table: "Charges",
                columns: new[] { "JurisdictionId", "AgencyId", "StatuteCode", "StatuteCitation" });

            migrationBuilder.CreateIndex(
                name: "IX_CitationChargeLinks_ChargeId",
                table: "CitationChargeLinks",
                column: "ChargeId");

            migrationBuilder.CreateIndex(
                name: "IX_CitationChargeLinks_CitationId",
                table: "CitationChargeLinks",
                column: "CitationId");

            migrationBuilder.CreateIndex(
                name: "IX_CitationChargeLinks_CitationId_ChargeId",
                table: "CitationChargeLinks",
                columns: new[] { "CitationId", "ChargeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CitationNameSnapshots_CitationId",
                table: "CitationNameSnapshots",
                column: "CitationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CitationOffenseDetails_CitationId",
                table: "CitationOffenseDetails",
                column: "CitationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CitationOfficerProfiles_CitationId",
                table: "CitationOfficerProfiles",
                column: "CitationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CitationReadModels_IsIssued",
                table: "CitationReadModels",
                column: "IsIssued");

            migrationBuilder.CreateIndex(
                name: "IX_CitationReadModels_JurisdictionId",
                table: "CitationReadModels",
                column: "JurisdictionId");

            migrationBuilder.CreateIndex(
                name: "IX_CitationReadModels_UpdatedAtUtc",
                table: "CitationReadModels",
                column: "UpdatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Citations_RecordNumber",
                table: "Citations",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CitationTexasDetails_CitationId",
                table: "CitationTexasDetails",
                column: "CitationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CitationVehicles_CitationId",
                table: "CitationVehicles",
                column: "CitationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CitationViolationFlags_CitationId_Key",
                table: "CitationViolationFlags",
                columns: new[] { "CitationId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CitationViolationFlags_Key",
                table: "CitationViolationFlags",
                column: "Key");

            migrationBuilder.CreateIndex(
                name: "IX_CitationViolationFlags_SourceChargeLinkId",
                table: "CitationViolationFlags",
                column: "SourceChargeLinkId");

            migrationBuilder.CreateIndex(
                name: "IX_DeadLetterMessages_DeadLetteredOnUtc",
                table: "DeadLetterMessages",
                column: "DeadLetteredOnUtc");

            migrationBuilder.CreateIndex(
                name: "IX_DeadLetterMessages_JurisdictionId",
                table: "DeadLetterMessages",
                column: "JurisdictionId");

            migrationBuilder.CreateIndex(
                name: "IX_DeadLetterMessages_OriginalMessageId",
                table: "DeadLetterMessages",
                column: "OriginalMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentAmendments_IncidentId_StartedAtUtc",
                table: "IncidentAmendments",
                columns: new[] { "IncidentId", "StartedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentArrestLinkReadModels_ArrestId",
                table: "IncidentArrestLinkReadModels",
                column: "ArrestId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentArrestLinkReadModels_IncidentId",
                table: "IncidentArrestLinkReadModels",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentArrestLinks_ArrestId",
                table: "IncidentArrestLinks",
                column: "ArrestId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentArrestLinks_IncidentId",
                table: "IncidentArrestLinks",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentArrestLinks_IncidentId_ArrestId",
                table: "IncidentArrestLinks",
                columns: new[] { "IncidentId", "ArrestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentChargeLinks_ChargeId",
                table: "IncidentChargeLinks",
                column: "ChargeId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentChargeLinks_IncidentId",
                table: "IncidentChargeLinks",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentChargeLinks_IncidentId_ChargeId",
                table: "IncidentChargeLinks",
                columns: new[] { "IncidentId", "ChargeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentCitationLinkReadModels_CitationId",
                table: "IncidentCitationLinkReadModels",
                column: "CitationId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentCitationLinkReadModels_IncidentId",
                table: "IncidentCitationLinkReadModels",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentCitationLinks_CitationId",
                table: "IncidentCitationLinks",
                column: "CitationId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentCitationLinks_IncidentId",
                table: "IncidentCitationLinks",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentCitationLinks_IncidentId_CitationId",
                table: "IncidentCitationLinks",
                columns: new[] { "IncidentId", "CitationId" },
                unique: true);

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
                name: "IX_IncidentOffenders_IncidentId_SequenceNumber",
                table: "IncidentOffenders",
                columns: new[] { "IncidentId", "SequenceNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentOffenders_NameId",
                table: "IncidentOffenders",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentOffenses_IncidentId_OffenseCode",
                table: "IncidentOffenses",
                columns: new[] { "IncidentId", "OffenseCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentOffenses_OffenseCode",
                table: "IncidentOffenses",
                column: "OffenseCode");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentReadModels_JurisdictionId",
                table: "IncidentReadModels",
                column: "JurisdictionId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentReadModels_Status",
                table: "IncidentReadModels",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentReadModels_UpdatedAtUtc",
                table: "IncidentReadModels",
                column: "UpdatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentReviews_IncidentId_SubmittedAtUtc",
                table: "IncidentReviews",
                columns: new[] { "IncidentId", "SubmittedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentReviews_Outcome_SubmittedAtUtc",
                table: "IncidentReviews",
                columns: new[] { "Outcome", "SubmittedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_AgencyId_ReviewStatus",
                table: "Incidents",
                columns: new[] { "AgencyId", "ReviewStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_JurisdictionId_AgencyId_IncidentNum",
                table: "Incidents",
                columns: new[] { "JurisdictionId", "AgencyId", "IncidentNum" },
                unique: true,
                filter: "\"IncidentNum\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_RecordNumber",
                table: "Incidents",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentTexasSexOffenses_IncidentId_VictimSequenceNumber_Of~",
                table: "IncidentTexasSexOffenses",
                columns: new[] { "IncidentId", "VictimSequenceNumber", "OffenderSequenceNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentVictims_IncidentId_SequenceNumber",
                table: "IncidentVictims",
                columns: new[] { "IncidentId", "SequenceNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IncidentVictims_NameId",
                table: "IncidentVictims",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_InvolvementReadModels_JurisdictionId_IndexType_IndexEntryId",
                table: "InvolvementReadModels",
                columns: new[] { "JurisdictionId", "IndexType", "IndexEntryId" });

            migrationBuilder.CreateIndex(
                name: "IX_InvolvementReadModels_JurisdictionId_OwnerType_OwnerId",
                table: "InvolvementReadModels",
                columns: new[] { "JurisdictionId", "OwnerType", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionConfigurations_JurisdictionId",
                table: "JurisdictionConfigurations",
                column: "JurisdictionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LocationInvolvements_JurisdictionId_OwnerType_OwnerId_RoleId",
                table: "LocationInvolvements",
                columns: new[] { "JurisdictionId", "OwnerType", "OwnerId", "RoleId" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationInvolvements_LocationId",
                table: "LocationInvolvements",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_LocationInvolvements_OwnerType_OwnerId_LocationId_RoleId",
                table: "LocationInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "LocationId", "RoleId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_LocationInvolvements_OwnerType_OwnerId_RoleId_SequenceNumber",
                table: "LocationInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "RoleId", "SequenceNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LocationReadModels_JurisdictionId_City",
                table: "LocationReadModels",
                columns: new[] { "JurisdictionId", "City" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationReadModels_JurisdictionId_CommonPlaceName",
                table: "LocationReadModels",
                columns: new[] { "JurisdictionId", "CommonPlaceName" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationReadModels_JurisdictionId_StateId",
                table: "LocationReadModels",
                columns: new[] { "JurisdictionId", "StateId" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationReadModels_JurisdictionId_StreetAddress",
                table: "LocationReadModels",
                columns: new[] { "JurisdictionId", "StreetAddress" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationReadModels_JurisdictionId_Zip",
                table: "LocationReadModels",
                columns: new[] { "JurisdictionId", "Zip" });

            migrationBuilder.CreateIndex(
                name: "IX_Locations_JurisdictionId_City",
                table: "Locations",
                columns: new[] { "JurisdictionId", "City" });

            migrationBuilder.CreateIndex(
                name: "IX_Locations_JurisdictionId_CommonPlaceName",
                table: "Locations",
                columns: new[] { "JurisdictionId", "CommonPlaceName" });

            migrationBuilder.CreateIndex(
                name: "IX_Locations_JurisdictionId_StateId",
                table: "Locations",
                columns: new[] { "JurisdictionId", "StateId" });

            migrationBuilder.CreateIndex(
                name: "IX_Locations_JurisdictionId_StreetAddress",
                table: "Locations",
                columns: new[] { "JurisdictionId", "StreetAddress" });

            migrationBuilder.CreateIndex(
                name: "IX_Locations_JurisdictionId_Zip",
                table: "Locations",
                columns: new[] { "JurisdictionId", "Zip" });

            migrationBuilder.CreateIndex(
                name: "IX_Locations_RecordNumber",
                table: "Locations",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MugshotLinkReadModels_JurisdictionId_OwnerType_OwnerId",
                table: "MugshotLinkReadModels",
                columns: new[] { "JurisdictionId", "OwnerType", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_MugshotLinks_MugshotId_OwnerType_OwnerId",
                table: "MugshotLinks",
                columns: new[] { "MugshotId", "OwnerType", "OwnerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MugshotLinks_OwnerType_OwnerId",
                table: "MugshotLinks",
                columns: new[] { "OwnerType", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_Mugshots_JurisdictionId_CapturedAtUtc",
                table: "Mugshots",
                columns: new[] { "JurisdictionId", "CapturedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_NameAdditionalDatesOfBirth_NameId",
                table: "NameAdditionalDatesOfBirth",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameAddresses_LocationId",
                table: "NameAddresses",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_NameAddresses_NameId",
                table: "NameAddresses",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameAliases_NameId",
                table: "NameAliases",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameDescriptorHistory_JurisdictionId_SubjectId_EffectiveDate",
                table: "NameDescriptorHistory",
                columns: new[] { "JurisdictionId", "SubjectId", "EffectiveDate" });

            migrationBuilder.CreateIndex(
                name: "IX_NameDescriptorHistory_SubjectId",
                table: "NameDescriptorHistory",
                column: "SubjectId");

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateCandidates_FirstNameId",
                table: "NameDuplicateCandidates",
                column: "FirstNameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateCandidates_JurisdictionId_FirstNameId_SecondNa~",
                table: "NameDuplicateCandidates",
                columns: new[] { "JurisdictionId", "FirstNameId", "SecondNameId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateCandidates_JurisdictionId_SecondNameId",
                table: "NameDuplicateCandidates",
                columns: new[] { "JurisdictionId", "SecondNameId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateCandidates_JurisdictionId_Status_Score",
                table: "NameDuplicateCandidates",
                columns: new[] { "JurisdictionId", "Status", "Score" });

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateCandidates_SecondNameId",
                table: "NameDuplicateCandidates",
                column: "SecondNameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameDuplicateScanStates_JurisdictionId",
                table: "NameDuplicateScanStates",
                column: "JurisdictionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameEmails_NameId",
                table: "NameEmails",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameEmployers_EmployerNameId",
                table: "NameEmployers",
                column: "EmployerNameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameEmployers_NameId",
                table: "NameEmployers",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameIdentifiers_NameId",
                table: "NameIdentifiers",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameInvolvements_JurisdictionId_OwnerType_OwnerId_RoleId",
                table: "NameInvolvements",
                columns: new[] { "JurisdictionId", "OwnerType", "OwnerId", "RoleId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameInvolvements_NameId",
                table: "NameInvolvements",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameInvolvements_OwnerType_OwnerId_NameId_RoleId",
                table: "NameInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "NameId", "RoleId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_NameInvolvements_OwnerType_OwnerId_RoleId_SequenceNumber",
                table: "NameInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "RoleId", "SequenceNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_DriversLicenseKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "DriversLicenseKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_FbiNumberKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "FbiNumberKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_NameType_FirstNameKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "NameType", "FirstNameKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_NameType_LastNameKey_~",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "NameType", "LastNameKey", "FirstNameKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_NameType_LastNameSoun~",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "NameType", "LastNameSoundex", "FirstNameSoundex" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_JurisdictionId_StateIdKey",
                table: "NameMatchKeyReadModels",
                columns: new[] { "JurisdictionId", "StateIdKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMatchKeyReadModels_NameId_KeySource_SourceItemId_LastNa~",
                table: "NameMatchKeyReadModels",
                columns: new[] { "NameId", "KeySource", "SourceItemId", "LastNameKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameMergeEntries_MergeId_Kind",
                table: "NameMergeEntries",
                columns: new[] { "MergeId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMerges_JurisdictionId_RetiredNameId",
                table: "NameMerges",
                columns: new[] { "JurisdictionId", "RetiredNameId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMerges_JurisdictionId_SurvivorNameId",
                table: "NameMerges",
                columns: new[] { "JurisdictionId", "SurvivorNameId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameMerges_RetiredNameId",
                table: "NameMerges",
                column: "RetiredNameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameMerges_SurvivorNameId",
                table: "NameMerges",
                column: "SurvivorNameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameNicknames_JurisdictionId_GivenNameKey_NicknameKey",
                table: "NameNicknames",
                columns: new[] { "JurisdictionId", "GivenNameKey", "NicknameKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameNicknames_JurisdictionId_NicknameKey",
                table: "NameNicknames",
                columns: new[] { "JurisdictionId", "NicknameKey" });

            migrationBuilder.CreateIndex(
                name: "IX_NameProposedUpdates_JurisdictionId_NameId_Status",
                table: "NameProposedUpdates",
                columns: new[] { "JurisdictionId", "NameId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_NameProposedUpdates_NameId",
                table: "NameProposedUpdates",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_DriversLicenseNumber",
                table: "NameReadModels",
                column: "DriversLicenseNumber");

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_DateOfBirth",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "DateOfBirth" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_DeceasedDate",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "DeceasedDate" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_EyeColorId",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "EyeColorId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_FirstName",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "FirstName" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_HairColorId",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "HairColorId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_HeightInches",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "HeightInches" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_LastOrBusinessName",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "LastOrBusinessName" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_MergedIntoNameId",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "MergedIntoNameId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_NameType",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "NameType" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_RaceId",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "RaceId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_SexId",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "SexId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_SuffixId",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "SuffixId" });

            migrationBuilder.CreateIndex(
                name: "IX_NameReadModels_JurisdictionId_WeightLbs",
                table: "NameReadModels",
                columns: new[] { "JurisdictionId", "WeightLbs" });

            migrationBuilder.CreateIndex(
                name: "IX_Names_MergedIntoNameId",
                table: "Names",
                column: "MergedIntoNameId");

            migrationBuilder.CreateIndex(
                name: "IX_Names_RecordNumber",
                table: "Names",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NameScarsMarksTattoos_NameId",
                table: "NameScarsMarksTattoos",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_NarrativeLinkReadModels_JurisdictionId_OwnerType_OwnerId",
                table: "NarrativeLinkReadModels",
                columns: new[] { "JurisdictionId", "OwnerType", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_NarrativeLinkReadModels_NarrativeId",
                table: "NarrativeLinkReadModels",
                column: "NarrativeId");

            migrationBuilder.CreateIndex(
                name: "IX_NarrativeLinks_NarrativeId_OwnerType_OwnerId",
                table: "NarrativeLinks",
                columns: new[] { "NarrativeId", "OwnerType", "OwnerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NarrativeLinks_OwnerType_OwnerId",
                table: "NarrativeLinks",
                columns: new[] { "OwnerType", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_NarrativeLinks_ReviewStatus_OwnerType",
                table: "NarrativeLinks",
                columns: new[] { "ReviewStatus", "OwnerType" });

            migrationBuilder.CreateIndex(
                name: "IX_NarrativeReadModels_JurisdictionId",
                table: "NarrativeReadModels",
                column: "JurisdictionId");

            migrationBuilder.CreateIndex(
                name: "IX_Narratives_JurisdictionId",
                table: "Narratives",
                column: "JurisdictionId");

            migrationBuilder.CreateIndex(
                name: "IX_Narratives_RecordNumber",
                table: "Narratives",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NibrsReportStates_AgencyId_SourceKind_SourceId_ReportType",
                table: "NibrsReportStates",
                columns: new[] { "AgencyId", "SourceKind", "SourceId", "ReportType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NibrsReportStates_JurisdictionId_AgencyId_Status_ChangedAtU~",
                table: "NibrsReportStates",
                columns: new[] { "JurisdictionId", "AgencyId", "Status", "ChangedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OrgUnits_JurisdictionId_AgencyId_ParentId",
                table: "OrgUnits",
                columns: new[] { "JurisdictionId", "AgencyId", "ParentId" });

            migrationBuilder.CreateIndex(
                name: "IX_OrgUnits_Path",
                table: "OrgUnits",
                column: "Path");

            migrationBuilder.CreateIndex(
                name: "IX_Personnel_JurisdictionId_AgencyId_UserId",
                table: "Personnel",
                columns: new[] { "JurisdictionId", "AgencyId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PicklistItems_JurisdictionId_AgencyId_PicklistType_Value",
                table: "PicklistItems",
                columns: new[] { "JurisdictionId", "AgencyId", "PicklistType", "Value" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PicklistSettings_JurisdictionId_AgencyId_PicklistType",
                table: "PicklistSettings",
                columns: new[] { "JurisdictionId", "AgencyId", "PicklistType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvementDrugs_PropertyInvolvementId_LineNumber",
                table: "PropertyInvolvementDrugs",
                columns: new[] { "PropertyInvolvementId", "LineNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_JurisdictionId_OwnerType_OwnerId_RoleId",
                table: "PropertyInvolvements",
                columns: new[] { "JurisdictionId", "OwnerType", "OwnerId", "RoleId" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_OwnerNameId",
                table: "PropertyInvolvements",
                column: "OwnerNameId");

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_OwnerType_OwnerId_PropertyItemId",
                table: "PropertyInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "PropertyItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_OwnerType_OwnerId_PropertyItemId_RoleId",
                table: "PropertyInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "PropertyItemId", "RoleId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_OwnerType_OwnerId_RoleId_SequenceNumber",
                table: "PropertyInvolvements",
                columns: new[] { "OwnerType", "OwnerId", "RoleId", "SequenceNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PropertyInvolvements_PropertyItemId",
                table: "PropertyInvolvements",
                column: "PropertyItemId");

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_JurisdictionId_OwnerAppliedNumber",
                table: "PropertyItemReadModels",
                columns: new[] { "JurisdictionId", "OwnerAppliedNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_JurisdictionId_PropertyDescriptionCo~",
                table: "PropertyItemReadModels",
                columns: new[] { "JurisdictionId", "PropertyDescriptionCode", "MakeKey" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_JurisdictionId_SerialLookAlikeKey",
                table: "PropertyItemReadModels",
                columns: new[] { "JurisdictionId", "SerialLookAlikeKey" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_JurisdictionId_SerialNumber",
                table: "PropertyItemReadModels",
                columns: new[] { "JurisdictionId", "SerialNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItemReadModels_RecordNumber",
                table: "PropertyItemReadModels",
                column: "RecordNumber");

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItems_JurisdictionId_AgencyId",
                table: "PropertyItems",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItems_JurisdictionId_SerialNumber",
                table: "PropertyItems",
                columns: new[] { "JurisdictionId", "SerialNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItems_RecordNumber",
                table: "PropertyItems",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PropertyItems_VehicleId",
                table: "PropertyItems",
                column: "VehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_PropertyReportItemNumbers_OwnerType_OwnerId_ItemNumber",
                table: "PropertyReportItemNumbers",
                columns: new[] { "OwnerType", "OwnerId", "ItemNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PropertyReportItemNumbers_OwnerType_OwnerId_PropertyItemId",
                table: "PropertyReportItemNumbers",
                columns: new[] { "OwnerType", "OwnerId", "PropertyItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PropertyReportItemNumbers_PropertyItemId",
                table: "PropertyReportItemNumbers",
                column: "PropertyItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderConditionLines_ProtectionOrderId",
                table: "ProtectionOrderConditionLines",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderCustodyNotices_ProtectionOrderId",
                table: "ProtectionOrderCustodyNotices",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderExpiryChanges_ProtectionOrderId",
                table: "ProtectionOrderExpiryChanges",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderModifications_ProtectionOrderId",
                table: "ProtectionOrderModifications",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderParties_NameId",
                table: "ProtectionOrderParties",
                column: "NameId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderParties_ProtectionOrderId",
                table: "ProtectionOrderParties",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderPlaces_ProtectionOrderId",
                table: "ProtectionOrderPlaces",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderProtectedContacts_PartyId",
                table: "ProtectionOrderProtectedContacts",
                column: "PartyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderProtectedContacts_ProtectionOrderId",
                table: "ProtectionOrderProtectedContacts",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderRelatedOrders_OtherOrderId",
                table: "ProtectionOrderRelatedOrders",
                column: "OtherOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderRelatedOrders_ProtectionOrderId",
                table: "ProtectionOrderRelatedOrders",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrders_AgencyId_ExpiresOn",
                table: "ProtectionOrders",
                columns: new[] { "AgencyId", "ExpiresOn" });

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrders_AgencyId_ReceivedOn",
                table: "ProtectionOrders",
                columns: new[] { "AgencyId", "ReceivedOn" });

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrders_ArrestId",
                table: "ProtectionOrders",
                column: "ArrestId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrders_IncidentId",
                table: "ProtectionOrders",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrders_RecordNumber",
                table: "ProtectionOrders",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderServiceEntries_ProtectionOrderId",
                table: "ProtectionOrderServiceEntries",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProtectionOrderTerminations_ProtectionOrderId",
                table: "ProtectionOrderTerminations",
                column: "ProtectionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_RecordOutputs_AgencyId_SubjectId",
                table: "RecordOutputs",
                columns: new[] { "AgencyId", "SubjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_RecordOutputs_AgencyId_Year_Number",
                table: "RecordOutputs",
                columns: new[] { "AgencyId", "Year", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RecordOutputs_JurisdictionId_AgencyId_AtUtc",
                table: "RecordOutputs",
                columns: new[] { "JurisdictionId", "AgencyId", "AtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseCopies_AgencyId_RecordType_RecordId",
                table: "ReleaseCopies",
                columns: new[] { "AgencyId", "RecordType", "RecordId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseCopies_RequestId_Sequence",
                table: "ReleaseCopies",
                columns: new[] { "RequestId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseCopyConfirmations_CopyId",
                table: "ReleaseCopyConfirmations",
                column: "CopyId");

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseCopyDecisions_CopyId_ElementKey",
                table: "ReleaseCopyDecisions",
                columns: new[] { "CopyId", "ElementKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseCopyFiles_CopyId",
                table: "ReleaseCopyFiles",
                column: "CopyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseCopyPreparers_CopyId_UserId",
                table: "ReleaseCopyPreparers",
                columns: new[] { "CopyId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseRequestEntries_RequestId",
                table: "ReleaseRequestEntries",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseRequestRecordLinks_RecordType_RecordId",
                table: "ReleaseRequestRecordLinks",
                columns: new[] { "RecordType", "RecordId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseRequestRecordLinks_RequestId",
                table: "ReleaseRequestRecordLinks",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseRequests_AgencyId_Status_DueOn",
                table: "ReleaseRequests",
                columns: new[] { "AgencyId", "Status", "DueOn" });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseRequests_AgencyId_Year_Number",
                table: "ReleaseRequests",
                columns: new[] { "AgencyId", "Year", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Shifts_JurisdictionId_AgencyId",
                table: "Shifts",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplementReviews_NarrativeLinkId_SubmittedAtUtc",
                table: "SupplementReviews",
                columns: new[] { "NarrativeLinkId", "SubmittedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplementWriters_NarrativeLinkId_UserId",
                table: "SupplementWriters",
                columns: new[] { "NarrativeLinkId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UnitAssignments_PersonnelId",
                table: "UnitAssignments",
                column: "PersonnelId");

            migrationBuilder.CreateIndex(
                name: "IX_UnitAssignments_UnitId",
                table: "UnitAssignments",
                column: "UnitId");

            migrationBuilder.CreateIndex(
                name: "IX_VehiclePersonLinks_JurisdictionId_NameId",
                table: "VehiclePersonLinks",
                columns: new[] { "JurisdictionId", "NameId" });

            migrationBuilder.CreateIndex(
                name: "IX_VehiclePersonLinks_VehicleId",
                table: "VehiclePersonLinks",
                column: "VehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_VehiclePlates_JurisdictionId_LookAlikeKey",
                table: "VehiclePlates",
                columns: new[] { "JurisdictionId", "LookAlikeKey" });

            migrationBuilder.CreateIndex(
                name: "IX_VehiclePlates_JurisdictionId_Number",
                table: "VehiclePlates",
                columns: new[] { "JurisdictionId", "Number" });

            migrationBuilder.CreateIndex(
                name: "IX_VehiclePlates_VehicleId",
                table: "VehiclePlates",
                column: "VehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_JurisdictionId_MakeCode_ModelYear",
                table: "VehicleReadModels",
                columns: new[] { "JurisdictionId", "MakeCode", "ModelYear" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_JurisdictionId_OwnerAppliedNumber",
                table: "VehicleReadModels",
                columns: new[] { "JurisdictionId", "OwnerAppliedNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_JurisdictionId_Vin",
                table: "VehicleReadModels",
                columns: new[] { "JurisdictionId", "Vin" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_JurisdictionId_VinLookAlikeKey",
                table: "VehicleReadModels",
                columns: new[] { "JurisdictionId", "VinLookAlikeKey" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleReadModels_RecordNumber",
                table: "VehicleReadModels",
                column: "RecordNumber");

            migrationBuilder.CreateIndex(
                name: "IX_Vehicles_JurisdictionId_AgencyId",
                table: "Vehicles",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_Vehicles_JurisdictionId_Vin",
                table: "Vehicles",
                columns: new[] { "JurisdictionId", "Vin" });

            migrationBuilder.CreateIndex(
                name: "IX_Vehicles_RecordNumber",
                table: "Vehicles",
                column: "RecordNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VehicleStatusEntries_JurisdictionId_AgencyId",
                table: "VehicleStatusEntries",
                columns: new[] { "JurisdictionId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_VehicleStatusEntries_VehicleId_AgencyId",
                table: "VehicleStatusEntries",
                columns: new[] { "VehicleId", "AgencyId" });

            migrationBuilder.CreateIndex(
                name: "IX_VictimPseudonymDuties_PseudonymId",
                table: "VictimPseudonymDuties",
                column: "PseudonymId");

            migrationBuilder.CreateIndex(
                name: "IX_VictimPseudonyms_AgencyId_OwnerType_OwnerId",
                table: "VictimPseudonyms",
                columns: new[] { "AgencyId", "OwnerType", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_VictimPseudonyms_InvolvementId",
                table: "VictimPseudonyms",
                column: "InvolvementId",
                unique: true,
                filter: "\"WithdrawnAtUtc\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AgencyConfigurations");

            migrationBuilder.DropTable(
                name: "AgencyModules");

            migrationBuilder.DropTable(
                name: "AgencyPrintLogos");

            migrationBuilder.DropTable(
                name: "AgencyRoles");

            migrationBuilder.DropTable(
                name: "AgencySequenceCounters");

            migrationBuilder.DropTable(
                name: "ArrestChargeLinks");

            migrationBuilder.DropTable(
                name: "ArrestNameSnapshots");

            migrationBuilder.DropTable(
                name: "ArrestReadModels");

            migrationBuilder.DropTable(
                name: "AuditEntrySubjects");

            migrationBuilder.DropTable(
                name: "CaseActivities");

            migrationBuilder.DropTable(
                name: "CaseAssignments");

            migrationBuilder.DropTable(
                name: "CaseClosureRequests");

            migrationBuilder.DropTable(
                name: "CaseFilingCharges");

            migrationBuilder.DropTable(
                name: "CaseFilingChecklistAnswers");

            migrationBuilder.DropTable(
                name: "CaseFilingDisclosedItems");

            migrationBuilder.DropTable(
                name: "CaseFilingDisclosures");

            migrationBuilder.DropTable(
                name: "CaseFilingExports");

            migrationBuilder.DropTable(
                name: "CaseFilingPackets");

            migrationBuilder.DropTable(
                name: "CaseReadModels");

            migrationBuilder.DropTable(
                name: "CaseSolvabilityAssessments");

            migrationBuilder.DropTable(
                name: "CaseStatusChanges");

            migrationBuilder.DropTable(
                name: "CaseTasks");

            migrationBuilder.DropTable(
                name: "Charges");

            migrationBuilder.DropTable(
                name: "CitationChargeLinks");

            migrationBuilder.DropTable(
                name: "CitationNameSnapshots");

            migrationBuilder.DropTable(
                name: "CitationOffenseDetails");

            migrationBuilder.DropTable(
                name: "CitationOfficerProfiles");

            migrationBuilder.DropTable(
                name: "CitationReadModels");

            migrationBuilder.DropTable(
                name: "CitationTexasDetails");

            migrationBuilder.DropTable(
                name: "CitationVehicles");

            migrationBuilder.DropTable(
                name: "CitationViolationFlags");

            migrationBuilder.DropTable(
                name: "DeadLetterMessages");

            migrationBuilder.DropTable(
                name: "IncidentAmendments");

            migrationBuilder.DropTable(
                name: "IncidentArrestLinkReadModels");

            migrationBuilder.DropTable(
                name: "IncidentArrestLinks");

            migrationBuilder.DropTable(
                name: "IncidentChargeLinks");

            migrationBuilder.DropTable(
                name: "IncidentCitationLinkReadModels");

            migrationBuilder.DropTable(
                name: "IncidentCitationLinks");

            migrationBuilder.DropTable(
                name: "IncidentContributors");

            migrationBuilder.DropTable(
                name: "IncidentOffenders");

            migrationBuilder.DropTable(
                name: "IncidentOffenses");

            migrationBuilder.DropTable(
                name: "IncidentReadModels");

            migrationBuilder.DropTable(
                name: "IncidentReviews");

            migrationBuilder.DropTable(
                name: "IncidentTexasSexOffenses");

            migrationBuilder.DropTable(
                name: "IncidentVictims");

            migrationBuilder.DropTable(
                name: "InvolvementReadModels");

            migrationBuilder.DropTable(
                name: "JurisdictionConfigurations");

            migrationBuilder.DropTable(
                name: "LocationInvolvements");

            migrationBuilder.DropTable(
                name: "LocationReadModels");

            migrationBuilder.DropTable(
                name: "MugshotLinkReadModels");

            migrationBuilder.DropTable(
                name: "MugshotLinks");

            migrationBuilder.DropTable(
                name: "MugshotReadModels");

            migrationBuilder.DropTable(
                name: "Mugshots");

            migrationBuilder.DropTable(
                name: "NameAdditionalDatesOfBirth");

            migrationBuilder.DropTable(
                name: "NameAddresses");

            migrationBuilder.DropTable(
                name: "NameAliases");

            migrationBuilder.DropTable(
                name: "NameDescriptorHistory");

            migrationBuilder.DropTable(
                name: "NameDuplicateCandidates");

            migrationBuilder.DropTable(
                name: "NameDuplicateScanStates");

            migrationBuilder.DropTable(
                name: "NameEmails");

            migrationBuilder.DropTable(
                name: "NameEmployers");

            migrationBuilder.DropTable(
                name: "NameIdentifiers");

            migrationBuilder.DropTable(
                name: "NameInvolvements");

            migrationBuilder.DropTable(
                name: "NameMatchKeyReadModels");

            migrationBuilder.DropTable(
                name: "NameMergeEntries");

            migrationBuilder.DropTable(
                name: "NameNicknames");

            migrationBuilder.DropTable(
                name: "NameProposedUpdates");

            migrationBuilder.DropTable(
                name: "NameReadModels");

            migrationBuilder.DropTable(
                name: "NameScarsMarksTattoos");

            migrationBuilder.DropTable(
                name: "NarrativeLinkReadModels");

            migrationBuilder.DropTable(
                name: "NarrativeReadModels");

            migrationBuilder.DropTable(
                name: "Narratives");

            migrationBuilder.DropTable(
                name: "NibrsReportStates");

            migrationBuilder.DropTable(
                name: "OrgUnits");

            migrationBuilder.DropTable(
                name: "OutboxMessages");

            migrationBuilder.DropTable(
                name: "PicklistItems");

            migrationBuilder.DropTable(
                name: "PicklistSettings");

            migrationBuilder.DropTable(
                name: "PropertyInvolvementDrugs");

            migrationBuilder.DropTable(
                name: "PropertyItemReadModels");

            migrationBuilder.DropTable(
                name: "PropertyReportItemNumbers");

            migrationBuilder.DropTable(
                name: "ProtectionOrderConditionLines");

            migrationBuilder.DropTable(
                name: "ProtectionOrderCustodyNotices");

            migrationBuilder.DropTable(
                name: "ProtectionOrderExpiryChanges");

            migrationBuilder.DropTable(
                name: "ProtectionOrderModifications");

            migrationBuilder.DropTable(
                name: "ProtectionOrderParties");

            migrationBuilder.DropTable(
                name: "ProtectionOrderPlaces");

            migrationBuilder.DropTable(
                name: "ProtectionOrderProtectedContacts");

            migrationBuilder.DropTable(
                name: "ProtectionOrderRelatedOrders");

            migrationBuilder.DropTable(
                name: "ProtectionOrderServiceEntries");

            migrationBuilder.DropTable(
                name: "ProtectionOrderTerminations");

            migrationBuilder.DropTable(
                name: "RecordOutputs");

            migrationBuilder.DropTable(
                name: "ReleaseCopyConfirmations");

            migrationBuilder.DropTable(
                name: "ReleaseCopyDecisions");

            migrationBuilder.DropTable(
                name: "ReleaseCopyFiles");

            migrationBuilder.DropTable(
                name: "ReleaseCopyPreparers");

            migrationBuilder.DropTable(
                name: "ReleaseRequestEntries");

            migrationBuilder.DropTable(
                name: "ReleaseRequestRecordLinks");

            migrationBuilder.DropTable(
                name: "Shifts");

            migrationBuilder.DropTable(
                name: "SupplementReviews");

            migrationBuilder.DropTable(
                name: "SupplementWriters");

            migrationBuilder.DropTable(
                name: "UnitAssignments");

            migrationBuilder.DropTable(
                name: "VehiclePersonLinks");

            migrationBuilder.DropTable(
                name: "VehiclePlates");

            migrationBuilder.DropTable(
                name: "VehicleReadModels");

            migrationBuilder.DropTable(
                name: "VehicleStatusEntries");

            migrationBuilder.DropTable(
                name: "VictimPseudonymDuties");

            migrationBuilder.DropTable(
                name: "Arrests");

            migrationBuilder.DropTable(
                name: "AuditTrailEntries");

            migrationBuilder.DropTable(
                name: "CaseFilings");

            migrationBuilder.DropTable(
                name: "Citations");

            migrationBuilder.DropTable(
                name: "Locations");

            migrationBuilder.DropTable(
                name: "NameMerges");

            migrationBuilder.DropTable(
                name: "PropertyInvolvements");

            migrationBuilder.DropTable(
                name: "ProtectionOrders");

            migrationBuilder.DropTable(
                name: "ReleaseCopies");

            migrationBuilder.DropTable(
                name: "ReleaseRequests");

            migrationBuilder.DropTable(
                name: "NarrativeLinks");

            migrationBuilder.DropTable(
                name: "Personnel");

            migrationBuilder.DropTable(
                name: "VictimPseudonyms");

            migrationBuilder.DropTable(
                name: "Incidents");

            migrationBuilder.DropTable(
                name: "Cases");

            migrationBuilder.DropTable(
                name: "Names");

            migrationBuilder.DropTable(
                name: "PropertyItems");

            migrationBuilder.DropTable(
                name: "Vehicles");
        }
    }
}
