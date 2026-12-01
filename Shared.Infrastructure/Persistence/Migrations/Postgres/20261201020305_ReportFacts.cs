using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shared.Infrastructure.Persistence.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class ReportFacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "FirstOpenedAtUtc",
                table: "Incidents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ArrestChargeFacts",
                columns: table => new
                {
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Level = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    NibrsCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    FbiCategory = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    CrimeAgainst = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DpsOffenseCode = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ArrestDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ArrestYear = table.Column<int>(type: "integer", nullable: false),
                    ArrestMonth = table.Column<int>(type: "integer", nullable: false),
                    ArrestDay = table.Column<int>(type: "integer", nullable: false),
                    ArrestHour = table.Column<int>(type: "integer", nullable: true),
                    ArrestedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ArrestType = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    NibrsArrestOffenseCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    MostSeriousChargeId = table.Column<Guid>(type: "uuid", nullable: true),
                    MostSeriousLevel = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    MostSeriousNibrsCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    PersonNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    AgeBand = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Sex = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Race = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Ethnicity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    AreaZip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    AreaCity = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    HundredBlock = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ChargeCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrestChargeFacts", x => new { x.ArrestId, x.ChargeId });
                });

            migrationBuilder.CreateTable(
                name: "ArrestFacts",
                columns: table => new
                {
                    ArrestId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceVersion = table.Column<long>(type: "bigint", nullable: false),
                    SourceContentVersion = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ArrestDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ArrestYear = table.Column<int>(type: "integer", nullable: false),
                    ArrestMonth = table.Column<int>(type: "integer", nullable: false),
                    ArrestDay = table.Column<int>(type: "integer", nullable: false),
                    ArrestHour = table.Column<int>(type: "integer", nullable: true),
                    ArrestedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ArrestType = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    NibrsArrestOffenseCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    MostSeriousChargeId = table.Column<Guid>(type: "uuid", nullable: true),
                    MostSeriousLevel = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    MostSeriousNibrsCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    PersonNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    AgeBand = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Sex = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Race = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Ethnicity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    AreaZip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    AreaCity = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    HundredBlock = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ChargeCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrestFacts", x => x.ArrestId);
                });

            migrationBuilder.CreateTable(
                name: "CaseFacts",
                columns: table => new
                {
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    IncidentRecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Disposition = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    AssignedUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    InvestigatorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    OpenedDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OpenedYear = table.Column<int>(type: "integer", nullable: false),
                    OpenedMonth = table.Column<int>(type: "integer", nullable: false),
                    OpenedDay = table.Column<int>(type: "integer", nullable: false),
                    AssignedDate = table.Column<DateOnly>(type: "date", nullable: true),
                    AssignedYear = table.Column<int>(type: "integer", nullable: true),
                    AssignedMonth = table.Column<int>(type: "integer", nullable: true),
                    AssignedDay = table.Column<int>(type: "integer", nullable: true),
                    ClosedDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ClosedYear = table.Column<int>(type: "integer", nullable: true),
                    ClosedMonth = table.Column<int>(type: "integer", nullable: true),
                    ClosedDay = table.Column<int>(type: "integer", nullable: true),
                    StatusChangedDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LastActivityDate = table.Column<DateOnly>(type: "date", nullable: true),
                    FirstActivityDate = table.Column<DateOnly>(type: "date", nullable: true),
                    OpenTaskCount = table.Column<int>(type: "integer", nullable: false),
                    NextTaskDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ScreeningDecision = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SolvabilityFactorCount = table.Column<int>(type: "integer", nullable: false),
                    LatestFilingStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SourceVersion = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseFacts", x => x.CaseId);
                });

            migrationBuilder.CreateTable(
                name: "CitationFacts",
                columns: table => new
                {
                    CitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceVersion = table.Column<long>(type: "bigint", nullable: false),
                    SourceContentVersion = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    IssueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    IssueYear = table.Column<int>(type: "integer", nullable: false),
                    IssueMonth = table.Column<int>(type: "integer", nullable: false),
                    IssueDay = table.Column<int>(type: "integer", nullable: false),
                    IssueHour = table.Column<int>(type: "integer", nullable: true),
                    IssuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CourtId = table.Column<Guid>(type: "uuid", nullable: true),
                    OfficerKey = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    PersonNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    AgeBand = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Sex = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Race = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Ethnicity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    AreaZip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    AreaCity = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    HundredBlock = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ViolationCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CitationFacts", x => x.CitationId);
                });

            migrationBuilder.CreateTable(
                name: "ClearanceFacts",
                columns: table => new
                {
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClearedDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ClearedYear = table.Column<int>(type: "integer", nullable: false),
                    ClearedMonth = table.Column<int>(type: "integer", nullable: false),
                    ClearedDay = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClearanceFacts", x => new { x.IncidentId, x.SourceId });
                });

            migrationBuilder.CreateTable(
                name: "IncidentFacts",
                columns: table => new
                {
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReviewStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    HasGroupAOffense = table.Column<bool>(type: "boolean", nullable: false),
                    AllOffensesUnfounded = table.Column<bool>(type: "boolean", nullable: false),
                    BiasMotivation = table.Column<bool>(type: "boolean", nullable: false),
                    FirearmUsed = table.Column<bool>(type: "boolean", nullable: false),
                    HasCfsNumber = table.Column<bool>(type: "boolean", nullable: false),
                    SourceVersion = table.Column<long>(type: "bigint", nullable: false),
                    SourceContentVersion = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    AwaitingReview = table.Column<bool>(type: "boolean", nullable: false),
                    OccurredDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OccurredYear = table.Column<int>(type: "integer", nullable: false),
                    OccurredMonth = table.Column<int>(type: "integer", nullable: false),
                    OccurredDay = table.Column<int>(type: "integer", nullable: false),
                    OccurredHour = table.Column<int>(type: "integer", nullable: true),
                    OccurredEstimated = table.Column<bool>(type: "boolean", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EnteredDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EnteredYear = table.Column<int>(type: "integer", nullable: false),
                    EnteredMonth = table.Column<int>(type: "integer", nullable: false),
                    EnteredDay = table.Column<int>(type: "integer", nullable: false),
                    EnteredHour = table.Column<int>(type: "integer", nullable: false),
                    EnteredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ApprovedDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ApprovedYear = table.Column<int>(type: "integer", nullable: false),
                    ApprovedMonth = table.Column<int>(type: "integer", nullable: false),
                    ApprovedDay = table.Column<int>(type: "integer", nullable: false),
                    ApprovedHour = table.Column<int>(type: "integer", nullable: false),
                    ApprovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    AreaZip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    AreaCity = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    HundredBlock = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    FamilyViolence = table.Column<bool>(type: "boolean", nullable: false),
                    ExceptionalClearance = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    ExceptionalClearanceDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ExceptionalClearanceYear = table.Column<int>(type: "integer", nullable: true),
                    ExceptionalClearanceMonth = table.Column<int>(type: "integer", nullable: true),
                    ExceptionalClearanceDay = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IncidentFacts", x => x.IncidentId);
                });

            migrationBuilder.CreateTable(
                name: "OffenseFacts",
                columns: table => new
                {
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    OffenseCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    FbiCategory = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    CrimeAgainst = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Attempted = table.Column<bool>(type: "boolean", nullable: false),
                    Unfounded = table.Column<bool>(type: "boolean", nullable: false),
                    LocationType = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    MethodOfEntry = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    FirearmUsed = table.Column<bool>(type: "boolean", nullable: false),
                    BiasMotivation = table.Column<bool>(type: "boolean", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    AwaitingReview = table.Column<bool>(type: "boolean", nullable: false),
                    OccurredDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OccurredYear = table.Column<int>(type: "integer", nullable: false),
                    OccurredMonth = table.Column<int>(type: "integer", nullable: false),
                    OccurredDay = table.Column<int>(type: "integer", nullable: false),
                    OccurredHour = table.Column<int>(type: "integer", nullable: true),
                    OccurredEstimated = table.Column<bool>(type: "boolean", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EnteredDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EnteredYear = table.Column<int>(type: "integer", nullable: false),
                    EnteredMonth = table.Column<int>(type: "integer", nullable: false),
                    EnteredDay = table.Column<int>(type: "integer", nullable: false),
                    EnteredHour = table.Column<int>(type: "integer", nullable: false),
                    EnteredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ApprovedDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ApprovedYear = table.Column<int>(type: "integer", nullable: false),
                    ApprovedMonth = table.Column<int>(type: "integer", nullable: false),
                    ApprovedDay = table.Column<int>(type: "integer", nullable: false),
                    ApprovedHour = table.Column<int>(type: "integer", nullable: false),
                    ApprovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    AreaZip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    AreaCity = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    HundredBlock = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    FamilyViolence = table.Column<bool>(type: "boolean", nullable: false),
                    ExceptionalClearance = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    ExceptionalClearanceDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ExceptionalClearanceYear = table.Column<int>(type: "integer", nullable: true),
                    ExceptionalClearanceMonth = table.Column<int>(type: "integer", nullable: true),
                    ExceptionalClearanceDay = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OffenseFacts", x => new { x.IncidentId, x.OffenseCode });
                });

            migrationBuilder.CreateTable(
                name: "ReportFactsQueue",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    QueuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportFactsQueue", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReportFactsState",
                columns: table => new
                {
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    FirstFillQueuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FirstFillCompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastRefreshAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    BuilderVersion = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportFactsState", x => x.AgencyId);
                });

            migrationBuilder.CreateTable(
                name: "VictimFacts",
                columns: table => new
                {
                    VictimId = table.Column<Guid>(type: "uuid", nullable: false),
                    OffenseCode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    FbiCategory = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    CrimeAgainst = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Attempted = table.Column<bool>(type: "boolean", nullable: false),
                    Unfounded = table.Column<bool>(type: "boolean", nullable: false),
                    VictimType = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    AgeBand = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Sex = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Race = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Ethnicity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    ResidentStatus = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    InjuryPresent = table.Column<bool>(type: "boolean", nullable: false),
                    RelationshipCategory = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    AwaitingReview = table.Column<bool>(type: "boolean", nullable: false),
                    OccurredDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OccurredYear = table.Column<int>(type: "integer", nullable: false),
                    OccurredMonth = table.Column<int>(type: "integer", nullable: false),
                    OccurredDay = table.Column<int>(type: "integer", nullable: false),
                    OccurredHour = table.Column<int>(type: "integer", nullable: true),
                    OccurredEstimated = table.Column<bool>(type: "boolean", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EnteredDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EnteredYear = table.Column<int>(type: "integer", nullable: false),
                    EnteredMonth = table.Column<int>(type: "integer", nullable: false),
                    EnteredDay = table.Column<int>(type: "integer", nullable: false),
                    EnteredHour = table.Column<int>(type: "integer", nullable: false),
                    EnteredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ApprovedDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ApprovedYear = table.Column<int>(type: "integer", nullable: false),
                    ApprovedMonth = table.Column<int>(type: "integer", nullable: false),
                    ApprovedDay = table.Column<int>(type: "integer", nullable: false),
                    ApprovedHour = table.Column<int>(type: "integer", nullable: false),
                    ApprovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    AreaZip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    AreaCity = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    HundredBlock = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    FamilyViolence = table.Column<bool>(type: "boolean", nullable: false),
                    ExceptionalClearance = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    ExceptionalClearanceDate = table.Column<DateOnly>(type: "date", nullable: true),
                    ExceptionalClearanceYear = table.Column<int>(type: "integer", nullable: true),
                    ExceptionalClearanceMonth = table.Column<int>(type: "integer", nullable: true),
                    ExceptionalClearanceDay = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VictimFacts", x => new { x.VictimId, x.OffenseCode });
                });

            migrationBuilder.CreateTable(
                name: "ViolationFacts",
                columns: table => new
                {
                    CitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChargeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Level = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    NibrsCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    FbiCategory = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    CrimeAgainst = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DpsOffenseCode = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    JurisdictionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordNumber = table.Column<long>(type: "bigint", nullable: false),
                    OwningUnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    IssueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    IssueYear = table.Column<int>(type: "integer", nullable: false),
                    IssueMonth = table.Column<int>(type: "integer", nullable: false),
                    IssueDay = table.Column<int>(type: "integer", nullable: false),
                    IssueHour = table.Column<int>(type: "integer", nullable: true),
                    IssuedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CourtId = table.Column<Guid>(type: "uuid", nullable: true),
                    OfficerKey = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    PersonNameId = table.Column<Guid>(type: "uuid", nullable: true),
                    AgeBand = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Sex = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Race = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Ethnicity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    AreaZip = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    AreaCity = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    HundredBlock = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ViolationCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ViolationFacts", x => new { x.CitationId, x.ChargeId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArrestChargeFacts_AgencyId_ArrestDate",
                table: "ArrestChargeFacts",
                columns: new[] { "AgencyId", "ArrestDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ArrestChargeFacts_AgencyId_NibrsCode_ArrestDate",
                table: "ArrestChargeFacts",
                columns: new[] { "AgencyId", "NibrsCode", "ArrestDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ArrestChargeFacts_ChargeId",
                table: "ArrestChargeFacts",
                column: "ChargeId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrestFacts_AgencyId_ArrestDate",
                table: "ArrestFacts",
                columns: new[] { "AgencyId", "ArrestDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ArrestFacts_AgencyId_NibrsArrestOffenseCode_ArrestDate",
                table: "ArrestFacts",
                columns: new[] { "AgencyId", "NibrsArrestOffenseCode", "ArrestDate" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFacts_AgencyId_OpenedDate",
                table: "CaseFacts",
                columns: new[] { "AgencyId", "OpenedDate" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFacts_AgencyId_Status",
                table: "CaseFacts",
                columns: new[] { "AgencyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseFacts_IncidentId",
                table: "CaseFacts",
                column: "IncidentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CitationFacts_AgencyId_IssueDate",
                table: "CitationFacts",
                columns: new[] { "AgencyId", "IssueDate" });

            migrationBuilder.CreateIndex(
                name: "IX_CitationFacts_AgencyId_OfficerKey_IssueDate",
                table: "CitationFacts",
                columns: new[] { "AgencyId", "OfficerKey", "IssueDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ClearanceFacts_AgencyId_ClearedDate",
                table: "ClearanceFacts",
                columns: new[] { "AgencyId", "ClearedDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ClearanceFacts_SourceId",
                table: "ClearanceFacts",
                column: "SourceId");

            migrationBuilder.CreateIndex(
                name: "IX_IncidentFacts_AgencyId_ApprovedDate",
                table: "IncidentFacts",
                columns: new[] { "AgencyId", "ApprovedDate" });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentFacts_AgencyId_EnteredDate",
                table: "IncidentFacts",
                columns: new[] { "AgencyId", "EnteredDate" });

            migrationBuilder.CreateIndex(
                name: "IX_IncidentFacts_AgencyId_OccurredDate",
                table: "IncidentFacts",
                columns: new[] { "AgencyId", "OccurredDate" });

            migrationBuilder.CreateIndex(
                name: "IX_OffenseFacts_AgencyId_EnteredDate",
                table: "OffenseFacts",
                columns: new[] { "AgencyId", "EnteredDate" });

            migrationBuilder.CreateIndex(
                name: "IX_OffenseFacts_AgencyId_OccurredDate",
                table: "OffenseFacts",
                columns: new[] { "AgencyId", "OccurredDate" });

            migrationBuilder.CreateIndex(
                name: "IX_OffenseFacts_AgencyId_OffenseCode_OccurredDate",
                table: "OffenseFacts",
                columns: new[] { "AgencyId", "OffenseCode", "OccurredDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportFactsQueue_JurisdictionId_AgencyId_QueuedAtUtc",
                table: "ReportFactsQueue",
                columns: new[] { "JurisdictionId", "AgencyId", "QueuedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportFactsQueue_RecordId",
                table: "ReportFactsQueue",
                column: "RecordId");

            migrationBuilder.CreateIndex(
                name: "IX_ReportFactsState_JurisdictionId",
                table: "ReportFactsState",
                column: "JurisdictionId");

            migrationBuilder.CreateIndex(
                name: "IX_VictimFacts_AgencyId_EnteredDate",
                table: "VictimFacts",
                columns: new[] { "AgencyId", "EnteredDate" });

            migrationBuilder.CreateIndex(
                name: "IX_VictimFacts_AgencyId_OccurredDate",
                table: "VictimFacts",
                columns: new[] { "AgencyId", "OccurredDate" });

            migrationBuilder.CreateIndex(
                name: "IX_VictimFacts_AgencyId_OffenseCode_OccurredDate",
                table: "VictimFacts",
                columns: new[] { "AgencyId", "OffenseCode", "OccurredDate" });

            migrationBuilder.CreateIndex(
                name: "IX_VictimFacts_IncidentId",
                table: "VictimFacts",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_ViolationFacts_AgencyId_IssueDate",
                table: "ViolationFacts",
                columns: new[] { "AgencyId", "IssueDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ViolationFacts_AgencyId_NibrsCode_IssueDate",
                table: "ViolationFacts",
                columns: new[] { "AgencyId", "NibrsCode", "IssueDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ViolationFacts_ChargeId",
                table: "ViolationFacts",
                column: "ChargeId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArrestChargeFacts");

            migrationBuilder.DropTable(
                name: "ArrestFacts");

            migrationBuilder.DropTable(
                name: "CaseFacts");

            migrationBuilder.DropTable(
                name: "CitationFacts");

            migrationBuilder.DropTable(
                name: "ClearanceFacts");

            migrationBuilder.DropTable(
                name: "IncidentFacts");

            migrationBuilder.DropTable(
                name: "OffenseFacts");

            migrationBuilder.DropTable(
                name: "ReportFactsQueue");

            migrationBuilder.DropTable(
                name: "ReportFactsState");

            migrationBuilder.DropTable(
                name: "VictimFacts");

            migrationBuilder.DropTable(
                name: "ViolationFacts");

            migrationBuilder.DropColumn(
                name: "FirstOpenedAtUtc",
                table: "Incidents");
        }
    }
}
