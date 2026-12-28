using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Tests.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Admin;

public sealed class GetAuditLogsHandlerTests
{
    [Fact]
    public async Task JurisdictionHandler_Filters_To_CurrentJurisdiction()
    {
        await using var db = AuditLogTestDbContext.Create();
        var tenantId = Guid.NewGuid();

        db.AuditLogReadModels.AddRange(
            CreateAuditLog(jurisdictionId: tenantId, recordType: "Incident", actionType: "Created"),
            CreateAuditLog(jurisdictionId: Guid.NewGuid(), recordType: "Arrest", actionType: "Created"),
            CreateAuditLog(jurisdictionId: null, recordType: "System", actionType: "LockExpired"));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetJurisdictionAuditLogsHandler(
            db,
            new FakeTenantProvider(tenantId),
            new FakeUserLookupService());

        var result = await handler.Handle(
            new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest()),
            CancellationToken.None);

        Assert.Single(result.Items);
        Assert.All(result.Items, item => Assert.Equal(tenantId, item.JurisdictionId));
    }

    [Fact]
    public async Task SuperHandler_WhenScopeIsSystem_Returns_Only_SystemRows()
    {
        await using var db = AuditLogTestDbContext.Create();

        db.AuditLogReadModels.AddRange(
            CreateAuditLog(jurisdictionId: Guid.NewGuid(), recordType: "Incident", actionType: "Created"),
            CreateAuditLog(jurisdictionId: null, recordType: "System", actionType: "LockExpired"));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetSuperAuditLogsHandler(db, new FakeUserLookupService());

        var result = await handler.Handle(
            new GetSuperAuditLogsQuery(new AuditLogSearchRequest(Scope: AuditLogScopes.System)),
            CancellationToken.None);

        Assert.Single(result.Items);
        Assert.Null(result.Items[0].JurisdictionId);
        Assert.Equal("System", result.Items[0].RecordType);
        Assert.Null(result.Items[0].RecordNumber);
        Assert.Null(result.Items[0].NavigationUrl);
    }

    [Fact]
    public async Task SuperHandler_Applies_User_And_Action_Filters()
    {
        await using var db = AuditLogTestDbContext.Create();
        var actorId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();

        db.AuditLogReadModels.AddRange(
            CreateAuditLog(jurisdictionId: Guid.NewGuid(), recordType: "Incident", actionType: "Updated", userId: actorId, occurredOnUtc: DateTime.UtcNow.AddMinutes(-2)),
            CreateAuditLog(jurisdictionId: Guid.NewGuid(), recordType: "Incident", actionType: "Created", userId: actorId, occurredOnUtc: DateTime.UtcNow.AddMinutes(-1)),
            CreateAuditLog(jurisdictionId: Guid.NewGuid(), recordType: "Incident", actionType: "Updated", userId: otherUserId, occurredOnUtc: DateTime.UtcNow));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetSuperAuditLogsHandler(
            db,
            new FakeUserLookupService(new Dictionary<Guid, string> { [actorId] = "Casey Admin" }));

        var result = await handler.Handle(
            new GetSuperAuditLogsQuery(new AuditLogSearchRequest(
                ActionType: "Updated",
                UserId: actorId,
                SortField: AuditLogSortFields.OccurredOnUtc,
                SortDescending: false)),
            CancellationToken.None);

        Assert.Single(result.Items);
        Assert.Equal("Casey Admin", result.Items[0].ActorDisplayName);
        Assert.Equal("Updated", result.Items[0].ActionType);
        Assert.Equal(actorId, result.Items[0].UserId);
    }

    [Fact]
    public async Task SuperHandler_Populates_RecordNumber_And_NavigationUrl_For_Navigable_RecordTypes()
    {
        await using var db = AuditLogTestDbContext.Create();
        var incidentId = Guid.NewGuid();

        db.IncidentReadModels.Add(CreateIncidentReadModel(incidentId, 12345));
        db.AuditLogReadModels.Add(CreateAuditLog(
            jurisdictionId: Guid.NewGuid(),
            recordType: "Incident",
            actionType: "Created",
            aggregateId: incidentId));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetSuperAuditLogsHandler(db, new FakeUserLookupService());

        var result = await handler.Handle(
            new GetSuperAuditLogsQuery(new AuditLogSearchRequest()),
            CancellationToken.None);

        Assert.Single(result.Items);
        Assert.Equal(12345, result.Items[0].RecordNumber);
        Assert.Equal("/app/incidents/by-number/12345", result.Items[0].NavigationUrl);
    }

    [Fact]
    public async Task SuperHandler_Filters_By_RecordNumber()
    {
        await using var db = AuditLogTestDbContext.Create();
        var matchingIncidentId = Guid.NewGuid();
        var otherIncidentId = Guid.NewGuid();

        db.IncidentReadModels.AddRange(
            CreateIncidentReadModel(matchingIncidentId, 12345),
            CreateIncidentReadModel(otherIncidentId, 54321));

        db.AuditLogReadModels.AddRange(
            CreateAuditLog(
                jurisdictionId: Guid.NewGuid(),
                recordType: "Incident",
                actionType: "Created",
                aggregateId: matchingIncidentId),
            CreateAuditLog(
                jurisdictionId: Guid.NewGuid(),
                recordType: "Incident",
                actionType: "Updated",
                aggregateId: otherIncidentId));
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new GetSuperAuditLogsHandler(db, new FakeUserLookupService());

        var result = await handler.Handle(
            new GetSuperAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: 12345)),
            CancellationToken.None);

        Assert.Single(result.Items);
        Assert.Equal(12345, result.Items[0].RecordNumber);
        Assert.Equal(matchingIncidentId, result.Items[0].AggregateId);
    }

    [Fact]
    public async Task SuperHandler_Shows_Audit_Reads_And_Integrity_Rows_Only_To_A_Holder_Of_Super_Audit_Manage()
    {
        // Roadmap 1.4, D20: who read the log and what the trail's own protection found are for those who manage it.
        await using var db = AuditLogTestDbContext.Create();
        db.AuditLogReadModels.AddRange(
            CreateAuditLog(jurisdictionId: Guid.NewGuid(), recordType: "Incident", actionType: "Created"),
            CreateAccessLog(Modules.Records.Application.Abstractions.Audit.AuditCategories.AuditRead),
            CreateAccessLog(Modules.Records.Application.Abstractions.Audit.AuditCategories.Integrity));
        await db.SaveChangesAsync(CancellationToken.None);
        var query = new GetSuperAuditLogsQuery(new AuditLogSearchRequest());

        var withoutUser = await new GetSuperAuditLogsHandler(db, new FakeUserLookupService()).Handle(query, CancellationToken.None);
        var super = await new GetSuperAuditLogsHandler(db, new FakeUserLookupService(), new RolesUser(RoleNames.Super)).Handle(query, CancellationToken.None);
        // An agency's audit manager holds audit.manage, not super.audit-manage.
        var admin = await new GetSuperAuditLogsHandler(db, new FakeUserLookupService(), new RolesUser(RoleNames.Admin)).Handle(query, CancellationToken.None);

        Assert.Equal("Incident", Assert.Single(withoutUser.Items).RecordType);
        Assert.Equal(3, super.Items.Count);
        Assert.Equal("Incident", Assert.Single(admin.Items).RecordType);
    }

    private static AuditLogReadModel CreateAccessLog(string category) =>
        AuditLogReadModel.CreateAccess(new Modules.Records.Application.Abstractions.Audit.AuditAccessEntry
        {
            Category = category,
            ActionType = category,
            EventType = category,
            Outcome = Modules.Records.Application.Abstractions.Audit.AuditOutcomes.Succeeded,
            Severity = AuditLogSeverities.Information,
            OccurredOnUtc = DateTime.UtcNow,
            Source = Modules.Records.Application.Abstractions.Audit.AuditSources.System,
            Message = $"{category} row.",
        }, userDisplayName: null);

    /// <summary>
    /// The digest of a content that was removed (roadmap 1.20 PR 9) is for the checks of the chains: of an entry that said little more than a record's
    /// number, trying them all would tell which it was.
    /// </summary>
    [Fact]
    public async Task What_backs_a_removed_content_is_listed_without_its_digests()
    {
        await using var db = AuditLogTestDbContext.Create();
        const string payload = """{"contentDigest":"5c1e"}""";
        AuditLogReadModel Row(string action) => AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Integrity, ActionType = action, EventType = "AuditTombstoner", Outcome = AuditOutcomes.Succeeded, Severity = "Information",
            OccurredOnUtc = DateTime.UtcNow, Source = AuditSources.System, Subjects = [AuditSubject.ById(AuditSubjects.AuditEntry, Guid.NewGuid())],
            Message = "The content of an audit entry was removed.", Payload = payload,
        }, null);
        db.AuditLogReadModels.AddRange(Row(IntegrityActions.Redaction), Row(IntegrityActions.RetentionApplied));
        await db.SaveChangesAsync(CancellationToken.None);

        var result = await new GetSuperAuditLogsHandler(db, new FakeUserLookupService(), new RolesUser(RoleNames.Super))
            .Handle(new GetSuperAuditLogsQuery(new AuditLogSearchRequest()), CancellationToken.None);

        Assert.Equal([(IntegrityActions.Redaction, string.Empty), (IntegrityActions.RetentionApplied, payload)],
            result.Items.Select(i => (i.ActionType, i.Payload)).OrderBy(i => i.ActionType, StringComparer.Ordinal));
        Assert.All(result.Items, i => Assert.Equal("The content of an audit entry was removed.", i.Message));
    }

    private sealed class RolesUser(params string[] roles) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roles.Contains(roleName);
        public bool HasPermission(string permission) => Permissions.IsJurisdictionLevel(permission)
            ? RolePermissions.IsGrantedInJurisdiction(permission, Guid.Empty, IsInRole)
            : RolePermissions.IsGranted(permission, IsInRole);
        public bool IsDemoUser => false;
    }

    private static AuditLogReadModel CreateAuditLog(
        Guid? jurisdictionId,
        string recordType,
        string actionType,
        Guid? userId = null,
        DateTime? occurredOnUtc = null,
        Guid? aggregateId = null)
    {
        return AuditLogReadModel.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            $"{recordType}{actionType}DomainEvent",
            AuditLogSeverities.Information,
            occurredOnUtc ?? DateTime.UtcNow,
            jurisdictionId,
            aggregateId ?? Guid.NewGuid(),
            1,
            recordType,
            actionType,
            userId,
            $"{recordType} {actionType.ToLowerInvariant()}.",
            "{}");
    }

    private static IncidentReadModel CreateIncidentReadModel(Guid id, long recordNumber)
    {
        return ReadModelRows.Incident(
            id,
            recordNumber,
            Guid.NewGuid(),
            Guid.NewGuid(),
            new Modules.Records.Domain.ValueObjects.IncidentDetails
            {
                IncidentNum = "INC-12345",
                LocalNum = string.Empty,
                Description = "Test incident",
                CFSNum = string.Empty
            },
            Modules.Records.Domain.Common.RecordStatus.Draft,
            DateTime.UtcNow,
            Guid.NewGuid());
    }

    private sealed class AuditLogTestDbContext : DbContext, IApplicationDbContext
    {
    /// <summary>What the handler under test may see: every record type of this agency (roadmap 1.3).</summary>
    public RecordAccess Access { get; set; } = RecordAccess.AllOf(Guid.Empty);

        public DbSet<AuditLogReadModel> AuditLogReadModels { get; set; } = null!;

        public DbSet<Incident> Incidents => throw new NotImplementedException();
        public IQueryable<Incident> AllIncidentsWithDeleted => throw new NotImplementedException();
        public DbSet<Arrest> Arrests => throw new NotImplementedException();
        public DbSet<ArrestNameSnapshot> ArrestNameSnapshots => throw new NotImplementedException();
        public DbSet<Citation> Citations => throw new NotImplementedException();
        public DbSet<CitationNameSnapshot> CitationNameSnapshots => throw new NotImplementedException();
        public DbSet<CitationOfficerProfile> CitationOfficerProfiles => throw new NotImplementedException();
        public DbSet<CitationTexasDetails> CitationTexasDetails => throw new NotImplementedException();
        public DbSet<CitationOffenseDetails> CitationOffenseDetails => throw new NotImplementedException();
        public DbSet<CitationViolationFlag> CitationViolationFlags => throw new NotImplementedException();
        public DbSet<CitationVehicle> CitationVehicles => throw new NotImplementedException();
        public DbSet<Charge> Charges => throw new NotImplementedException();
        public DbSet<Name> Names => throw new NotImplementedException();
        public DbSet<Location> Locations => throw new NotImplementedException();
        public DbSet<LocationPlaceName> LocationPlaceNames => throw new NotImplementedException();
        public DbSet<PremiseNote> PremiseNotes => throw new NotImplementedException();
        public DbSet<Mugshot> Mugshots => throw new NotImplementedException();
        public DbSet<MugshotLink> MugshotLinks => throw new NotImplementedException();
        public DbSet<Attachment> Attachments => throw new NotImplementedException();
    public DbSet<Narrative> Narratives => throw new NotImplementedException();
    public DbSet<NarrativeLink> NarrativeLinks => throw new NotImplementedException();
    public DbSet<NarrativeReadModel> NarrativeReadModels => throw new NotImplementedException();
    public DbSet<NarrativeLinkReadModel> NarrativeLinkReadModels => throw new NotImplementedException();
        public DbSet<IncidentArrestLink> IncidentArrestLinks => throw new NotImplementedException();
        public DbSet<IncidentCitationLink> IncidentCitationLinks => throw new NotImplementedException();
        public DbSet<ArrestChargeLink> ArrestChargeLinks => throw new NotImplementedException();
        public DbSet<ArrestTracking> ArrestTrackings => throw new NotImplementedException();
        public DbSet<ArrestCustody> ArrestCustodies => throw new NotImplementedException();
        public DbSet<ArrestAffidavit> ArrestAffidavits => throw new NotImplementedException();
        public DbSet<ArrestAffidavitFile> ArrestAffidavitFiles => throw new NotImplementedException();
        public DbSet<IncidentFamilyViolence> IncidentFamilyViolences => throw new NotImplementedException();
        public DbSet<CitationChargeLink> CitationChargeLinks => throw new NotImplementedException();
        public DbSet<IncidentChargeLink> IncidentChargeLinks => throw new NotImplementedException();
        public DbSet<Case> Cases => throw new NotImplementedException();
        public DbSet<CaseActivity> CaseActivities => throw new NotImplementedException();
        public DbSet<CaseTask> CaseTasks => throw new NotImplementedException();
        public DbSet<CaseSolvabilityAssessment> CaseSolvabilityAssessments => throw new NotImplementedException();
        public DbSet<CaseFiling> CaseFilings => throw new NotImplementedException();
        public DbSet<CaseFilingPacket> CaseFilingPackets => throw new NotImplementedException();
        public DbSet<CaseFilingExport> CaseFilingExports => throw new NotImplementedException();
        public DbSet<RecordOutput> RecordOutputs => throw new NotImplementedException();
        public DbSet<NibrsReportState> NibrsReportStates => throw new NotImplementedException();
        public DbSet<AgencyPrintLogo> AgencyPrintLogos => throw new NotImplementedException();
        public DbSet<ReleaseRequest> ReleaseRequests => throw new NotImplementedException();
        public DbSet<VictimPseudonym> VictimPseudonyms => Set<VictimPseudonym>(); // none: the viewer asks (roadmap 1.27 PR 3)
        public DbSet<CourtOrder> CourtOrders => throw new NotImplementedException();
        public DbSet<ReleaseCopy> ReleaseCopies => throw new NotImplementedException();
        public DbSet<ReleaseCopyFile> ReleaseCopyFiles => throw new NotImplementedException();
        public DbSet<CaseReadModel> CaseReadModels => throw new NotImplementedException();
        public DbSet<IncidentReadModel> IncidentReadModels { get; set; } = null!;
        public DbSet<ArrestReadModel> ArrestReadModels { get; set; } = null!;
        public DbSet<CitationReadModel> CitationReadModels { get; set; } = null!;
        public DbSet<FieldContactReadModel> FieldContactReadModels { get; set; } = null!;
        public DbSet<NameReadModel> NameReadModels { get; set; } = null!;
        public DbSet<LocationReadModel> LocationReadModels { get; set; } = null!;
        public DbSet<PropertyItemReadModel> PropertyItemReadModels { get; set; } = null!;
        public DbSet<PropertyItem> PropertyItems { get; set; } = null!;
        public DbSet<Vehicle> Vehicles { get; set; } = null!;
        public DbSet<VehiclePlate> VehiclePlates { get; set; } = null!;
        public DbSet<VehiclePersonLink> VehiclePersonLinks { get; set; } = null!;
        public DbSet<VehicleStatusEntry> VehicleStatusEntries { get; set; } = null!;
        public DbSet<CitationVehicleLink> CitationVehicleLinks { get; set; } = null!;
        public DbSet<VehicleReadModel> VehicleReadModels { get; set; } = null!;
        public DbSet<ProtectionOrder> ProtectionOrders { get; set; } = null!;
        public DbSet<Warrant> Warrants { get; set; } = null!;
        public DbSet<PropertyInvolvement> PropertyInvolvements { get; set; } = null!;
        public DbSet<PropertyReportItemNumber> PropertyReportItemNumbers { get; set; } = null!;
        public DbSet<VehicleInvolvement> VehicleInvolvements { get; set; } = null!;
        public DbSet<ReportVehicleNumber> ReportVehicleNumbers { get; set; } = null!;
        public DbSet<MugshotReadModel> MugshotReadModels => throw new NotImplementedException();
        public DbSet<MugshotLinkReadModel> MugshotLinkReadModels => throw new NotImplementedException();
        public DbSet<IncidentArrestLinkReadModel> IncidentArrestLinkReadModels => throw new NotImplementedException();
        public DbSet<IncidentCitationLinkReadModel> IncidentCitationLinkReadModels => throw new NotImplementedException();
        public DbSet<AgencyConfiguration> AgencyConfigurations => Set<AgencyConfiguration>();
        public DbSet<AgencyRole> AgencyRoles => throw new NotImplementedException();
        public DbSet<AgencyModule> AgencyModules => throw new NotImplementedException();
        public DbSet<PermissionConflict> PermissionConflicts => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Organization.OrgUnit> OrgUnits => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceStorageLocation> EvidenceStorageLocations => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceItem> EvidenceItems => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceCustodyEvent> EvidenceCustodyEvents => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceInventory> EvidenceInventories => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Evidence.EvidenceInventoryLine> EvidenceInventoryLines => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Organization.Shift> Shifts => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.Organization.Personnel> Personnel => throw new NotImplementedException();
        public DbSet<AgencySequenceCounter> AgencySequenceCounters => throw new NotImplementedException();
        public DbSet<IncidentContributor> IncidentContributors => throw new NotImplementedException();
        public DbSet<OfficerOfRecord> OfficersOfRecord => throw new NotImplementedException();
        public DbSet<ArrestContributor> ArrestContributors => throw new NotImplementedException();
        public IQueryable<UserRecordChange> UserRecordChanges => Enumerable.Empty<UserRecordChange>().AsQueryable();
        public DbSet<PinnedRecord> PinnedRecords { get; set; } = null!;
        public DbSet<RecentRecord> RecentRecords { get; set; } = null!;
        public DbSet<WorkNotice> WorkNotices { get; set; } = null!;
        public DbSet<UserSetting> UserSettings { get; set; } = null!;
        public IQueryable<RestrictedRecord> RestrictedRecords => Enumerable.Empty<RestrictedRecord>().AsQueryable();
        public IQueryable<RecordAccessGrant> RecordAccessGrants => Enumerable.Empty<RecordAccessGrant>().AsQueryable();
        public DbSet<PicklistItem> PicklistItems => throw new NotImplementedException();
        public DbSet<JurisdictionPicklist> JurisdictionPicklists => throw new NotImplementedException();
        public DbSet<JurisdictionPicklistCopy> JurisdictionPicklistCopies => throw new NotImplementedException();
        public DbSet<PicklistSetting> PicklistSettings => throw new NotImplementedException();
        public DbSet<NameInvolvement> NameInvolvements => throw new NotImplementedException();
        public DbSet<LocationInvolvement> LocationInvolvements => throw new NotImplementedException();
        public DbSet<InvolvementReadModel> InvolvementReadModels => throw new NotImplementedException();
        public DbSet<NameMatchKeyReadModel> NameMatchKeyReadModels => throw new NotImplementedException();
        public DbSet<NameNickname> NameNicknames => throw new NotImplementedException();
        public DbSet<NameDuplicateCandidate> NameDuplicateCandidates => throw new NotImplementedException();
        public DbSet<NameProposedUpdate> NameProposedUpdates => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Common.JurisdictionConfiguration> JurisdictionConfigurations => throw new NotImplementedException();
        public DbSet<Modules.Records.Domain.Entities.JurisdictionSetting> JurisdictionSettings => Set<Modules.Records.Domain.Entities.JurisdictionSetting>();
        public DbSet<Modules.Records.Domain.Entities.AgencyRoleSetting> AgencyRoleSettings => Set<Modules.Records.Domain.Entities.AgencyRoleSetting>();
        public DbSet<NameDuplicateScanState> NameDuplicateScanStates => throw new NotImplementedException();
        public DbSet<NameMerge> NameMerges => throw new NotImplementedException();

        public AuditLogTestDbContext(DbContextOptions<AuditLogTestDbContext> options) : base(options) { }

        public void Detach<TEntity>(TEntity entity) where TEntity : class =>
            Entry(entity).State = EntityState.Detached;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            // The report's copy of a person is an owned value of the involvement, as in AppDbContext.
            modelBuilder.Entity<NameInvolvement>().OwnsOne(x => x.Snapshot);
            modelBuilder.Entity<PropertyInvolvement>().OwnsOne(x => x.Snapshot);
            modelBuilder.Entity<VehicleInvolvement>().OwnsOne(x => x.Snapshot);
            modelBuilder.Entity<Modules.Records.Domain.Entities.Evidence.EvidenceItem>().OwnsOne(x => x.IntakeCopy);
            modelBuilder.Entity<CourtOrder>().OwnsOne(x => x.Lift);

            // Unused here, and its JSON-converted values need the production mapping.

            modelBuilder.Ignore<NameProposedUpdate>();
            modelBuilder.Ignore<CourtOrderLineInvolvement>();
            modelBuilder.Ignore<CourtOrderLineRowDecision>();
            modelBuilder.Ignore<CourtOrderLineNameField>();
            modelBuilder.Entity<IncidentReadModel>(builder =>
            {
                builder.HasKey(x => x.Id);
                builder.Property(x => x.RecordNumber);
                builder.Property(x => x.IncidentNum).IsRequired();
                builder.Property(x => x.LocalNum).IsRequired();
                builder.Property(x => x.Description).IsRequired();
                builder.Property(x => x.CFSNum).IsRequired();
                builder.Property(x => x.Status).IsRequired();
            });

            modelBuilder.Entity<ArrestReadModel>(builder => builder.HasKey(x => x.Id));
            modelBuilder.Entity<CitationReadModel>(builder => builder.HasKey(x => x.Id));
            modelBuilder.Entity<NameReadModel>(builder => builder.HasKey(x => x.Id));
            modelBuilder.Entity<LocationReadModel>(builder => builder.HasKey(x => x.Id));

            modelBuilder.Entity<AuditLogReadModel>(builder =>
            {
                builder.HasKey(x => x.Id);
                builder.Property(x => x.EventType).IsRequired();
                builder.Property(x => x.Severity).IsRequired();
                builder.Property(x => x.RecordType).IsRequired();
                builder.Property(x => x.ActionType).IsRequired();
                builder.Property(x => x.Message).IsRequired();
                builder.Property(x => x.Payload).IsRequired();
            });
        }

        public static AuditLogTestDbContext Create()
        {
            var options = new DbContextOptionsBuilder<AuditLogTestDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;

            return new AuditLogTestDbContext(options);
        }
    }

    private sealed class FakeTenantProvider : ITenantProvider
    {
        private Guid _jurisdictionId;

        public FakeTenantProvider(Guid jurisdictionId) => _jurisdictionId = jurisdictionId;

        public Guid GetJurisdictionId() => _jurisdictionId;
        public Guid GetAgencyId() => Guid.NewGuid();
        public Guid GetUserId() => Guid.NewGuid();
        public void SetJurisdictionId(Guid jurisdictionId) => _jurisdictionId = jurisdictionId;
    }

    private sealed class FakeUserLookupService : IUserLookupService
    {
        private readonly IReadOnlyDictionary<Guid, string> _names;

        public FakeUserLookupService(IReadOnlyDictionary<Guid, string>? names = null) =>
            _names = names ?? new Dictionary<Guid, string>();

        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_names.TryGetValue(userId, out var name) ? name : null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(userIds
                .Distinct()
                .Where(_names.ContainsKey)
                .ToDictionary(id => id, id => _names[id]));
    }
}
