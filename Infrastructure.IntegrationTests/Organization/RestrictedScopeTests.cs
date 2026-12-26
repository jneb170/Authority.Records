using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.AssignCaseTask;
using Modules.Records.Application.Cases.Commands.CancelCaseTask;
using Modules.Records.Application.Cases.Commands.ChangeCaseTask;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.FileCase;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Cases.Queries.GetCasesPage;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// Roadmap 1.3, PR 5 (second part): <c>restricted.juvenile</c>, <c>restricted.sensitive</c> and <c>restricted.internal</c> at
/// unit or division scope. A holder at unit scope qualifies for the category on the records owned by their units and those
/// beneath, or by no unit (D9); at division scope, on those of their division; at agency scope, on all, as every holder did
/// before. Unit and division reach agency-wide until the agency sets <c>OrganizationScope</c> to <c>Units</c> (D8), and every
/// role stored before scopes, and every default role, holds each restricted permission agency-wide, so no existing agency's
/// access changes. Checked through every check that decides record by record: the aggregates' Visibility filter and the
/// read models' <c>WhereVisibleTo</c> (which must agree), a case through its incident or the unit it is assigned to (owner, 6
/// December 2026), the juvenile-only name (D15), the audit viewer's redaction, the access log, the stamper's contributor grant
/// and releasing a lock.
/// </summary>
public sealed class RestrictedScopeTests : OrganizationHarness
{
    private readonly CaseDirectory _cases = new();
    private readonly Dictionary<Guid, string> _roles = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ICaseAssigneeDirectory>(_cases);
        services.AddScoped<ILifecyclePolicy<Incident>>(_ => new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        services.AddScoped<IJurisdictionRulesService, Modules.Records.Infrastructure.Services.JurisdictionRulesService>();
        services.AddScoped<Modules.Records.Domain.Services.IncidentCloseDomainService>();
        // Another user's access (a lock holder's), from their role in this agency, as Identity would give it.
        services.AddScoped<IUserRecordAccess>(sp => new RoleRecordAccess(
            _roles, sp.GetRequiredService<IAgencyRolePermissions>(), sp.GetRequiredService<IUserOrganization>()));
        // The prints read the agency's logo; none is stored here.
        services.AddSingleton<IMugshotStorageService, NoFiles>();
        // A case's files (roadmap 1.8), held in memory.
        services.AddSingleton<IRecordFileStore>(new MemoryRecordFileStore());
        services.AddSingleton<IAttachmentScanner, Shared.Infrastructure.Attachments.NoAttachmentScanner>();
    }

    private sealed class NoFiles : IMugshotStorageService
    {
        public Task<MugshotStorageSaveResult> SaveAsync(Guid jurisdictionId, Guid mugshotId, byte[] content, string fileName,
            string contentType, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Stream?> OpenReadAsync(string storagePath, CancellationToken cancellationToken) => Task.FromResult<Stream?>(null);

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>
    /// Patrol (a division) holds North and South; Investigations (a division) holds Vice. Officer A works North, A2 South,
    /// A3 Vice; the supervisor has no unit. One incident by each, the supervisor's owned by no unit.
    /// </summary>
    private sealed record Layout(Guid North, Guid South, Guid Vice, Guid ByA, Guid ByA2, Guid ByA3, Guid Unowned);

    private async Task<Layout> LayoutAsync()
    {
        var patrol = await CreateUnitAsync("Patrol", kind: OrgUnitKind.Division);
        var north = await CreateUnitAsync("North", patrol);
        var south = await CreateUnitAsync("South", patrol);
        var investigations = await CreateUnitAsync("Investigations", kind: OrgUnitKind.Division);
        var vice = await CreateUnitAsync("Vice", investigations);
        await AssignAsync(OfficerA, north, Today.AddDays(-30));
        await AssignAsync(OfficerA2, south, Today.AddDays(-30));
        await AssignAsync(OfficerA3, vice, Today.AddDays(-30));
        _roles[OfficerA] = RoleNames.Officer;
        _roles[OfficerA2] = RoleNames.Officer;
        _roles[OfficerA3] = RoleNames.Officer;
        _roles[SupervisorA] = RoleNames.Supervisor;

        await using (var db = CreateDb())
        {
            TestReportApproval.OpenReportsWithoutReview(db, JurisdictionId, AgencyA);
            if (!await db.AgencyConfigurations.AnyAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.IncidentRequiredFields))
            {
                db.AgencyConfigurations.Add(new AgencyConfiguration(
                    JurisdictionId, AgencyA, ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None));
                await db.SaveChangesAsync();
            }
        }

        return new Layout(north, south, vice,
            await IncidentByAsync(OfficerA), await IncidentByAsync(OfficerA2), await IncidentByAsync(OfficerA3),
            await IncidentByAsync(SupervisorA, RoleNames.Supervisor));
    }

    private async Task<Guid> IncidentByAsync(Guid author, string role = RoleNames.Officer)
    {
        ActAs(author, AgencyA, role);
        var id = (await CreateIncidentAsync()).Id;
        AsAdminA();
        return id;
    }

    private async Task UnitsOnAsync()
    {
        AsAdminA();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units));
    }

    /// <summary>Marks each incident Sensitive, as the default Supervisor (who holds <c>record.restrict</c> and the category).</summary>
    private async Task SensitiveAsync(params Guid[] incidents)
    {
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        foreach (var id in incidents)
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, id, RestrictionCategories.Sensitive, "Officer-involved shooting."));
        AsAdminA();
    }

    /// <summary>
    /// The Officer role as stored: its defaults, <paramref name="extra"/> added agency-wide, and <paramref name="restricted"/>
    /// at <paramref name="scope"/> (not held when null).
    /// </summary>
    private Task OfficerHoldsAsync(string restricted, PermissionScope? scope, params string[] extra)
        => SetRolePermissionsAsync(AgencyA, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer), .. extra, .. scope is { } s ? [PermissionScopes.Grant(restricted, s)] : Array.Empty<string>()]);

    /// <summary>
    /// The incidents among <paramref name="ids"/> <paramref name="user"/> sees as an officer: by id and in the list (the read
    /// model's <c>WhereVisibleTo</c>), and through the aggregate's Visibility filter (what every command, print and case loads
    /// through), which must all agree.
    /// </summary>
    private async Task<HashSet<Guid>> IncidentsSeenAsync(Guid user, params Guid[] ids)
    {
        ActAs(user, AgencyA, RoleNames.Officer);
        var byId = new HashSet<Guid>();
        foreach (var id in ids)
            if (await Send(new GetIncidentByIdQuery(id)) is not null)
                byId.Add(id);
        var listed = (await Send(new GetIncidentsPageQuery(PageSize: 100))).Page.Items.Select(i => i.Id).Where(ids.Contains).ToHashSet();
        Assert.Equal(byId.Order(), listed.Order());
        await using (var db = CreateDb())
            Assert.Equal(byId.Order(), (await db.Incidents.Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync()).Order());
        AsAdminA();
        return byId;
    }

    [Theory]
    [InlineData(PermissionScope.Agency, true, true, true)]
    [InlineData(PermissionScope.Division, true, false, true)]
    [InlineData(PermissionScope.Unit, false, false, true)]
    [InlineData(null, false, false, false)]
    public async Task Each_scope_qualifies_for_what_the_spec_says_once_access_is_organised_by_unit(
        PermissionScope? scope, bool sameDivision, bool otherDivision, bool unowned)
    {
        var layout = await LayoutAsync();
        await SensitiveAsync(layout.ByA, layout.ByA2, layout.ByA3, layout.Unowned);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, scope);

        var seen = await IncidentsSeenAsync(OfficerA, layout.ByA, layout.ByA2, layout.ByA3, layout.Unowned);

        Assert.Contains(layout.ByA, seen); // the author, whatever they hold (D21)
        Assert.Equal(sameDivision, seen.Contains(layout.ByA2));
        Assert.Equal(otherDivision, seen.Contains(layout.ByA3));
        Assert.Equal(unowned, seen.Contains(layout.Unowned));
    }

    [Theory]
    [InlineData(PermissionScope.Unit)]
    [InlineData(PermissionScope.Division)]
    public async Task Unit_and_division_restricted_grants_reach_agency_wide_until_the_agency_organises_access_by_unit(PermissionScope scope)
    {
        var layout = await LayoutAsync();
        await SensitiveAsync(layout.ByA2, layout.ByA3, layout.Unowned);
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, scope);

        Assert.Equal(3, (await IncidentsSeenAsync(OfficerA, layout.ByA2, layout.ByA3, layout.Unowned)).Count);
    }

    [Fact]
    public async Task A_unit_grant_follows_the_users_units_on_the_day()
    {
        var layout = await LayoutAsync();
        await SensitiveAsync(layout.ByA3);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit);
        Assert.Empty(await IncidentsSeenAsync(OfficerA, layout.ByA3));

        await AssignAsync(OfficerA, layout.Vice, Today, kind: AssignmentKind.Temporary);

        Assert.Single(await IncidentsSeenAsync(OfficerA, layout.ByA3));
    }

    [Fact]
    public async Task Each_category_is_decided_by_its_own_scope()
    {
        var layout = await LayoutAsync();
        await SensitiveAsync(layout.ByA2);
        await UnitsOnAsync();
        // Sensitive at division covers South; Internal, which it does not carry, is not needed; but Sensitive at unit, with
        // Juvenile at division, does not cover it: each category the record carries needs its own grant to cover it.
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Division, PermissionScopes.Grant(Permissions.RestrictedInternal, PermissionScope.Unit));
        Assert.Single(await IncidentsSeenAsync(OfficerA, layout.ByA2));

        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit, PermissionScopes.Grant(Permissions.RestrictedJuvenile, PermissionScope.Division));
        Assert.Empty(await IncidentsSeenAsync(OfficerA, layout.ByA2));
    }

    [Fact]
    public async Task A_juvenile_record_and_its_juvenile_only_name_follow_the_juvenile_grants_scope()
    {
        var layout = await LayoutAsync();
        var (nameId, nameNumber) = await JuvenileSuspectOnAsync(layout.ByA2);
        await UnitsOnAsync();

        async Task<(bool Incident, bool NameById, bool NameByNumber, bool NameListed)> SeenAsync()
        {
            var incident = (await IncidentsSeenAsync(OfficerA, layout.ByA2)).Count == 1;
            ActAs(OfficerA, AgencyA, RoleNames.Officer);
            var byId = await Send(new GetNameByIdQuery(nameId)) is not null;
            var byNumber = await Send(new GetNameByRecordNumberQuery(nameNumber)) is not null;
            var listed = (await Send(new GetNamesPageQuery(PageSize: 200))).Items.Any(n => n.Id == nameId);
            AsAdminA();
            return (incident, byId, byNumber, listed);
        }

        await OfficerHoldsAsync(Permissions.RestrictedJuvenile, PermissionScope.Unit);
        Assert.Equal((false, false, false, false), await SeenAsync());

        await OfficerHoldsAsync(Permissions.RestrictedJuvenile, PermissionScope.Division);
        Assert.Equal((true, true, true, true), await SeenAsync());
    }

    /// <summary>
    /// 3.3 D18: a detail in the shared index learned from another agency's restricted report, which no unit owns there. A unit or a division
    /// is of the reader's own agency, so only an agency-wide grant opens it.
    /// </summary>
    [Fact]
    public async Task A_detail_learned_from_another_agencys_restricted_report_needs_the_grant_agency_wide()
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        AsAdminA();
        var made = await Send(new CreateNameCommand("Person", "Marlow", "Dexter", null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null));
        var nameId = (await Send(new GetNameByRecordNumberQuery(made.RecordNumber)))!.Id;
        async Task LearnedFromAsync(Guid author, Guid agencyId, string role, string alias, Guid? report = null)
        {
            ActAs(author, agencyId, role);
            var source = report ?? (await CreateIncidentAsync()).Id;
            await Send(new SaveNameAliasCommand(nameId, null, null, alias, null, null, InvolvementOwnerTypes.Incident, source));
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, source, RestrictionCategories.Sensitive, "Officer-involved shooting."));
        }
        await LearnedFromAsync(OfficerB, AgencyB, RoleNames.Supervisor, "QUILLFEATHER");
        await LearnedFromAsync(SupervisorA, AgencyA, RoleNames.Supervisor, "MARLOWE", layout.Unowned);

        async Task<IEnumerable<string>> AliasesAsync()
        {
            ActAs(OfficerA, AgencyA, RoleNames.Officer);
            return (await Send(new GetNameProfileQuery(nameId)))!.Aliases.Select(a => a.LastOrBusinessName).Order();
        }
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, null);
        Assert.Empty(await AliasesAsync());
        foreach (var scope in new[] { PermissionScope.Unit, PermissionScope.Division })
        {
            await OfficerHoldsAsync(Permissions.RestrictedSensitive, scope);
            Assert.Equal(["MARLOWE"], await AliasesAsync());
        }
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Agency);
        Assert.Equal(["MARLOWE", "QUILLFEATHER"], await AliasesAsync());
    }

    [Fact]
    public async Task A_case_follows_its_incidents_restriction_and_the_incidents_unit()
    {
        var layout = await LayoutAsync();
        var caseId = await OpenCaseAsync(layout.ByA2);
        await SensitiveAsync(layout.ByA2);
        await UnitsOnAsync();

        async Task<bool> SeenAsync()
        {
            ActAs(OfficerA, AgencyA, RoleNames.Officer);
            var seen = await Send(new GetCaseByIdQuery(caseId)) is not null;
            AsAdminA();
            return seen;
        }

        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit);
        Assert.False(await SeenAsync());
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Division);
        Assert.True(await SeenAsync());
    }

    /// <summary>
    /// The owner's ruling of 6 December 2026 (15:41 UTC): a restricted case is covered by the unit it is assigned to as well as
    /// by its incident's. Vice's incident (the Investigations division) is Sensitive; Officer A works North (Patrol). A unit
    /// grant covers the case assigned to North, not to South; a division grant covers it assigned to South, not to Vice; an
    /// unassigned case is covered by its incident's unit alone. Its incident keeps its own unit's test.
    /// </summary>
    [Theory]
    [InlineData(PermissionScope.Unit, nameof(Layout.North), true)]
    [InlineData(PermissionScope.Unit, nameof(Layout.South), false)]
    [InlineData(PermissionScope.Unit, null, false)]
    [InlineData(PermissionScope.Division, nameof(Layout.South), true)]
    [InlineData(PermissionScope.Division, nameof(Layout.Vice), false)]
    [InlineData(PermissionScope.Division, null, false)]
    [InlineData(null, nameof(Layout.North), false)]
    public async Task A_restricted_case_is_covered_by_the_unit_it_is_assigned_to_as_well_as_by_its_incidents(
        PermissionScope? scope, string? assignedTo, bool seen)
    {
        var layout = await LayoutAsync();
        var caseId = await OpenCaseAsync(layout.ByA3, UnitNamed(layout, assignedTo));
        await SensitiveAsync(layout.ByA3);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, scope);

        Assert.Equal(seen, await CaseSeenAsync(OfficerA, caseId));
        Assert.Empty(await IncidentsSeenAsync(OfficerA, layout.ByA3));
    }

    [Fact]
    public async Task A_restricted_case_is_covered_by_its_incidents_unit_whatever_unit_it_is_assigned_to()
    {
        var layout = await LayoutAsync();
        // South's incident, assigned to Vice: a division grant in Patrol covers it by its incident's unit.
        var caseId = await OpenCaseAsync(layout.ByA2, layout.Vice);
        await SensitiveAsync(layout.ByA2);
        await UnitsOnAsync();

        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Division);
        Assert.True(await CaseSeenAsync(OfficerA, caseId));
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit);
        Assert.False(await CaseSeenAsync(OfficerA, caseId));
    }

    /// <summary>
    /// A case seen through the unit it is assigned to opens and prints by its own id, its incident staying hidden: the case
    /// says so (IncidentHidden) and shows its activity log without the incident's supplements. Addressed by the incident's
    /// number (the requests then name the incident), it is not found, and no open of the incident is recorded.
    /// </summary>
    [Fact]
    public async Task A_case_seen_through_the_unit_it_is_assigned_to_opens_and_prints_by_its_own_id_only()
    {
        var layout = await LayoutAsync();
        var caseId = await OpenCaseAsync(layout.ByA3, layout.North);
        // An entry on the case's log linked to a supplement on the incident, while the administrator may see it.
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        var supplementNumber = await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, layout.ByA3, "SECRETTITLE lab", "Prints."));
        Guid supplementId;
        long number;
        await using (var db = CreateDb())
        {
            supplementId = await db.Narratives.IgnoreQueryFilters().Where(n => n.RecordNumber == supplementNumber).Select(n => n.Id).SingleAsync();
            number = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == layout.ByA3).Select(i => (long)i.RecordNumber).SingleAsync();
        }
        await Send(new LogCaseActivityCommand(caseId, "WitnessInterview", DateTime.UtcNow.AddHours(-1), "Lab results in.", supplementId));
        // Roadmap 1.8 PR 7a: a file on the case and one on its incident, for the case's print.
        await using var uploads = new TestUploads();
        await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Case, caseId,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Canvass notes"));
        await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Incident, layout.ByA3,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "SECRETTITLE scene"));
        var asHolder = (await Send(new GetCaseByIdQuery(caseId)))!;
        Assert.False(asHolder.IncidentHidden);
        Assert.Equal("SECRETTITLE lab", Assert.Single(asHolder.Activities, a => a.Summary == "Lab results in.").NarrativeTitle);
        await SensitiveAsync(layout.ByA3);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit, Permissions.CaseWork, Permissions.CaseSupervise);

        Assert.True(await CaseSeenAsync(OfficerA, caseId));
        Assert.Empty(await IncidentsSeenAsync(OfficerA, layout.ByA3));
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        // Linking the incident's supplement to an entry is refused, with the reason.
        var linking = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new LogCaseActivityCommand(caseId, "WitnessInterview", DateTime.UtcNow.AddMinutes(-5), "Called the lab.", supplementId)));
        Assert.Contains("needs sight of the case's incident", linking.Message);
        var asUnit = (await Send(new GetCaseByIdQuery(caseId)))!;
        Assert.True(asUnit.IncidentHidden);
        var entry = Assert.Single(asUnit.Activities, a => a.Summary == "Lab results in.");
        Assert.Equal(((Guid?)null, (long?)null, (string?)null), (entry.NarrativeId, entry.NarrativeRecordNumber, entry.NarrativeTitle));
        var printed = await Send(new Modules.Records.Application.Printing.Reports.PrintCaseReportCommand(CaseId: caseId));
        // Its attachments index (roadmap 1.8, D25) lists the case's own file only: the incident's are named as left out, and
        // nothing of them prints.
        var section = printed.Sections.Single(s => s.Code == PrintSections.Attachments);
        var files = section.Blocks.OfType<Modules.Records.Application.Printing.Reports.ReportTable>().First();
        Assert.Equal(["CASE-A1"], files.Rows.Select(r => r[0]));
        // The section says so itself, on whatever page it falls.
        Assert.Equal(new Modules.Records.Application.Printing.Reports.ReportNote(
            Modules.Records.Application.Printing.Reports.AttachmentPrintSection.CaseFilesOnly), section.Blocks[0]);
        Assert.Contains(Modules.Records.Application.Printing.Reports.PrintCaseReportHandler.IncidentFilesNotIncluded, printed.NotIncluded);
        Assert.DoesNotContain(Infrastructure.IntegrationTests.Printing.RecordPrintFlowTests.AllText(printed),
            t => t.Contains("SECRETTITLE", StringComparison.Ordinal) || t.Contains("INC-A", StringComparison.Ordinal));
        Assert.Null(await Send(new GetCaseByIncidentQuery(number)));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new Modules.Records.Application.Printing.Reports.PrintCaseReportCommand(IncidentRecordNumber: number)));
        Assert.Equal("Case record not found.", refused.Message);
        AsAdminA();

        await using var check = CreateDb();
        Assert.False(await check.AuditLogReadModels.IgnoreQueryFilters().AnyAsync(a => a.UserId == OfficerA
            && a.EventType == IRestrictedRecordAccessLog.Opened && a.RecordType == AuditSubjects.Incident));
        // Logged as it printed: the case's files only.
        Assert.Contains($"{PrintSections.Attachments}:case", (await check.RecordOutputs.IgnoreQueryFilters()
            .Where(o => o.ByUserId == OfficerA).Select(o => o.Sections).SingleAsync())!.Split(','));
    }

    [Fact]
    public async Task A_case_seen_through_the_unit_it_is_assigned_to_is_not_found_once_its_hidden_incident_is_deleted()
    {
        var layout = await LayoutAsync();
        var caseId = await OpenCaseAsync(layout.ByA3, layout.North);
        await SensitiveAsync(layout.ByA3);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit);
        Assert.True(await CaseSeenAsync(OfficerA, caseId));

        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == layout.ByA3).ExecuteUpdateAsync(u => u.SetProperty(i => i.IsDeleted, true));

        // D30: a case follows its incident; whether the incident is deleted is read past its Visibility filter, which the
        // reader of the case does not pass.
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Null(await Send(new GetCaseByIdQuery(caseId)));
        AsAdminA();
    }

    [Fact]
    public async Task Clearing_the_incident_of_a_case_seen_only_through_its_unit_is_refused_with_the_reason()
    {
        var layout = await LayoutAsync();
        var caseId = await OpenCaseAsync(layout.ByA3, layout.North);
        await SensitiveAsync(layout.ByA3);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit,
            Permissions.CaseWork, Permissions.CaseSupervise, Permissions.IncidentClear);

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new CloseCaseCommand(caseId,
            CaseDispositions.ClearedExceptionally, "Prosecution declined.",
            new CaseClearanceInput("D", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1), true))));
        Assert.Contains("needs sight of the case's incident", refused.Message);
        AsAdminA();
    }

    /// <summary>
    /// A supervisor who sees a case only through the unit it is assigned to may not name themselves its investigator or a
    /// task's assignee, which would write a grant that opens the incident to them (owner, 7 December 2026, on #572). Naming a
    /// colleague is the unit's workflow and goes through, as does changing a task's due date alone.
    /// </summary>
    [Fact]
    public async Task A_supervisor_who_sees_a_case_only_through_its_unit_may_not_assign_it_or_a_task_on_it_to_themselves()
    {
        var layout = await LayoutAsync();
        var caseId = await OpenCaseAsync(layout.ByA3, layout.North);
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        var due = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        var taskId = await Send(new AssignCaseTaskCommand(caseId, "WitnessInterview", "Canvass the street.", Investigator, due));
        var colleague = Guid.NewGuid();
        _cases.Add(colleague, AgencyA);
        await SensitiveAsync(layout.ByA3);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit, Permissions.CaseWork, Permissions.CaseSupervise);

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        foreach (var naming in new Func<Task>[]
                 {
                     () => Send(new AssignCaseCommand(caseId, OfficerA, layout.North, null)),
                     () => Send(new AssignCaseTaskCommand(caseId, "WitnessInterview", "Interview the owner.", OfficerA, due)),
                     () => Send(new ChangeCaseTaskCommand(taskId, OfficerA, due)),
                 })
            Assert.Contains("would open the case's incident to you", (await Assert.ThrowsAsync<UnauthorizedAccessException>(naming)).Message);
        // A colleague, and the task's due date alone.
        await Send(new ChangeCaseTaskCommand(taskId, Investigator, due.AddDays(1)));
        await Send(new AssignCaseTaskCommand(caseId, "WitnessInterview", "Interview the owner.", colleague, due));
        await Send(new AssignCaseCommand(caseId, colleague, layout.North, null));
        AsAdminA();

        Assert.Empty(await IncidentsSeenAsync(OfficerA, layout.ByA3));
        await using var db = CreateDb();
        Assert.False(await db.CaseTasks.IgnoreQueryFilters().AnyAsync(t => t.CaseId == caseId && t.AssigneeUserId == OfficerA));
        Assert.Equal(colleague, await db.Cases.IgnoreQueryFilters().Where(c => c.Id == caseId).Select(c => c.PrimaryInvestigatorUserId).SingleAsync());
    }

    /// <summary>
    /// A filing packet carries the incident's narratives and people, so a reader who sees the case only through the unit it
    /// is assigned to is refused it, stored (the record of what was disclosed) as well as drafted, with the reason; the case's
    /// filings show them the filing, without the incident's narratives (as items not yet disclosed, or in the count) or the
    /// people on its report (as defendant choices).
    /// </summary>
    [Fact]
    public async Task A_filing_packet_stored_or_drafted_is_refused_to_a_reader_who_sees_only_the_case()
    {
        var layout = await LayoutAsync();
        var caseId = await OpenCaseAsync(layout.ByA3, layout.North);
        // While the administrator may still see the incident: a suspect, a charge, the report narrative, a filing, and the
        // case filed, which stores packet 1.
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.ProsecutorOffice));
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.FilingChecklistItem));
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.NameInvolvementRole));
        Guid defendantId, chargeId, officeId;
        await using (var db = CreateDb())
        {
            var suspectRole = await db.PicklistItems.SingleAsync(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == "Suspect");
            officeId = await db.PicklistItems.Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.ProsecutorOffice && p.Value == "DistrictAttorney")
                .Select(p => p.Id).SingleAsync();
            var incident = await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == layout.ByA3);
            var defendant = new Name(JurisdictionId, AgencyA, NameTypes.Person, "DOYLE", "MARTIN", "J", null, null,
                new DateTime(1990, 4, 2), "12345678", null, 70, 180, null, null, null, null, null, null, null, true, null);
            db.Names.Add(defendant);
            db.NameInvolvements.Add(new NameInvolvement(JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, incident.Id,
                defendant.Id, suspectRole.Id, incident.OccurredOn, 1, OfficerA3));
            var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF BUILDING", "Burglary", "A", "Property", "220",
                OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990004");
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            (defendantId, chargeId) = (defendant.Id, charge.Id);
        }
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, layout.ByA3, "Original report", "Rear door pried."));
        var filingId = await Send(new StartCaseFilingCommand(caseId, defendantId, null, officeId, CaseFilings.InCustody,
            [new FilingChargeInput(chargeId, 1)]));
        Assert.Equal(1, await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0500")));
        // A supplement since, which the prosecutor has not received.
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, layout.ByA3, "Lab supplement", "SECRETTITLE prints."));
        // And a citation on the report (roadmap 1.8): which are on it is the report's to tell.
        Guid citationId;
        await using (var db = CreateDb())
        {
            var number = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == layout.ByA3).Select(i => i.RecordNumber).SingleAsync();
            var cited = await Send(new CreateCitationCommand("Speeding", DateTime.UtcNow.Date.AddDays(-2), [number], "C-26-SEEN", DefendantNameId: defendantId));
            citationId = await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == cited).Select(c => c.Id).SingleAsync();
        }
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Citation, citationId, "Stop", "Drove off."));
        var asHolder = (await Send(new GetCaseFilingsQuery(caseId)))!;
        Assert.Contains(asHolder.Filings.Single().Undisclosed, u => u.Label.Contains("C-26-SEEN"));
        Assert.Contains(asHolder.Filings.Single().Undisclosed, u => u.ItemType == CaseFilings.NarrativeItem);
        Assert.Contains(asHolder.Defendants!, d => d.NameId == defendantId);
        await SensitiveAsync(layout.ByA3);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit, Permissions.CaseWork, Permissions.CaseSupervise);
        Assert.True(await CaseSeenAsync(OfficerA, caseId));

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        foreach (var disclosure in new int?[] { 1, null })
        {
            var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ExportFilingPacketCommand(filingId, disclosure)));
            Assert.Contains("needs sight of the case's incident", refused.Message);
        }
        var asUnit = (await Send(new GetCaseFilingsQuery(caseId)))!;
        Assert.Equal(filingId, Assert.Single(asUnit.Filings).Id);
        Assert.DoesNotContain(asUnit.Filings.Single().Undisclosed, u => u.ItemType == CaseFilings.NarrativeItem);
        Assert.DoesNotContain(asUnit.Filings.Single().Undisclosed, u => u.Label.Contains("SECRETTITLE"));
        await using (var db = CreateDb())
            Assert.True(await db.Citations.AnyAsync(c => c.Id == citationId)); // they may open the citation itself
        Assert.DoesNotContain(asUnit.Filings.Single().Undisclosed, u => u.Label.Contains("C-26-SEEN"));
        Assert.Equal(asHolder.Filings.Single().DisclosableCount - 4, asUnit.Filings.Single().DisclosableCount);
        Assert.Empty(asUnit.Defendants!);
        // Nor may they name a person on the hidden report as a defendant: refused as any name not on the case is, so the
        // refusal tells nothing of who is on the report.
        foreach (var named in new[] { defendantId, Guid.NewGuid() })
        {
            var notOnCase = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new StartCaseFilingCommand(
                caseId, named, null, officeId, CaseFilings.InCustody, [new FilingChargeInput(chargeId, 1)])));
            Assert.Equal("Choose the defendant from the people on the report or an arrest linked to it.", notOnCase.Message);
        }
        AsAdminA();
    }

    /// <summary>
    /// Categories held at different scopes: Juvenile at division, Sensitive at unit. South's incident, Juvenile and Sensitive,
    /// is covered by the division grant for Juvenile only; its case, assigned to North, is covered for both by the grants at
    /// North, so the case is seen (by the filter, the read model and by id alike), logged on both grants at their reach, and
    /// the incident is not.
    /// </summary>
    [Fact]
    public async Task Categories_held_at_unit_and_division_cover_a_case_together_by_its_assigned_unit()
    {
        var layout = await LayoutAsync();
        var caseId = await OpenCaseAsync(layout.ByA2, layout.North);
        await JuvenileSuspectOnAsync(layout.ByA2);
        await SensitiveAsync(layout.ByA2);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit,
            PermissionScopes.Grant(Permissions.RestrictedJuvenile, PermissionScope.Division));

        Assert.True(await CaseSeenAsync(OfficerA, caseId));
        Assert.Empty(await IncidentsSeenAsync(OfficerA, layout.ByA2));

        await using var db = CreateDb();
        var opened = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.EventType == IRestrictedRecordAccessLog.Opened && a.UserId == OfficerA && a.AggregateId == caseId)
            .FirstAsync();
        var record = Assert.Single(JsonDocument.Parse(opened.Payload).RootElement.GetProperty("Records").EnumerateArray());
        Assert.Equal(["restricted.juvenile@division", "restricted.sensitive@unit"],
            record.GetProperty("QualifiedBy").EnumerateArray().Select(e => e.GetString()).Order());
    }

    [Fact]
    public async Task A_case_seen_through_the_unit_it_is_assigned_to_is_logged_on_that_grant_and_its_audit_rows_are_shown()
    {
        var layout = await LayoutAsync();
        var covered = await OpenCaseAsync(layout.ByA3, layout.North);
        var outside = await OpenCaseAsync(layout.ByA2, layout.South);
        // A task on each: its rows are typed Case with the task's own id, the incident in their payload.
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        var due = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
        var coveredTask = await Send(new AssignCaseTaskCommand(covered, "WitnessInterview", "Canvass the street.", Investigator, due));
        var outsideTask = await Send(new AssignCaseTaskCommand(outside, "WitnessInterview", "Canvass the street.", Investigator, due));
        // A refused change to each task: its row names the task as such (roadmap 1.4, #500), with no incident in its payload.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new CancelCaseTaskCommand(coveredTask, "")));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new CancelCaseTaskCommand(outsideTask, "")));
        await SensitiveAsync(layout.ByA3, layout.ByA2);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit, Permissions.AuditRead);

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.NotNull(await Send(new GetCaseByIdQuery(covered)));
        Assert.Null(await Send(new GetCaseByIdQuery(outside)));
        var rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordType: AuditSubjects.Case, PageSize: 200)))).Items;
        var refusedTaskRows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordType: AuditSubjects.CaseTask, PageSize: 200)))).Items;
        AsAdminA();
        await DrainRefusalChecksAsync();

        await using (var db = CreateDb())
        {
            var opened = await db.AuditLogReadModels.IgnoreQueryFilters()
                .SingleAsync(a => a.EventType == IRestrictedRecordAccessLog.Opened && a.UserId == OfficerA);
            Assert.Equal(covered, opened.AggregateId);
            var record = Assert.Single(JsonDocument.Parse(opened.Payload).RootElement.GetProperty("Records").EnumerateArray());
            Assert.Equal(["restricted.sensitive@unit"], record.GetProperty("QualifiedBy").EnumerateArray().Select(e => e.GetString()));
            var refused = await db.AuditLogReadModels.IgnoreQueryFilters()
                .SingleAsync(a => a.EventType == IRestrictedRecordAccessLog.Refused && a.UserId == OfficerA);
            Assert.Equal(outside, refused.AggregateId);
        }

        // The rows about the covered case and its task keep their text; those about the other are withheld.
        var aboutCovered = rows.Where(r => r.AggregateId == covered && r.EventType != IRestrictedRecordAccessLog.Opened).ToList();
        Assert.NotEmpty(aboutCovered);
        Assert.All(aboutCovered, r => Assert.False(r.RecordRestricted));
        var aboutOutside = rows.Where(r => r.AggregateId == outside && r.EventType != IRestrictedRecordAccessLog.Refused).ToList();
        Assert.NotEmpty(aboutOutside);
        Assert.All(aboutOutside, r => Assert.True(r.RecordRestricted));
        var aboutCoveredTask = rows.Where(r => r.AggregateId == coveredTask).ToList();
        Assert.NotEmpty(aboutCoveredTask);
        Assert.All(aboutCoveredTask, r => Assert.False(r.RecordRestricted));
        var aboutOutsideTask = rows.Where(r => r.AggregateId == outsideTask).ToList();
        Assert.NotEmpty(aboutOutsideTask);
        Assert.All(aboutOutsideTask, r => Assert.True(r.RecordRestricted));

        // The refused changes' rows, typed as the task, are decided by the task's case as its change rows are.
        Assert.False(Assert.Single(refusedTaskRows, r => r.AggregateId == coveredTask).RecordRestricted);
        Assert.True(Assert.Single(refusedTaskRows, r => r.AggregateId == outsideTask).RecordRestricted);
    }

    /// <summary>
    /// Roadmap 1.8, D10 and D34: a file on a case is the case's, so a case seen through the unit it is assigned to shows its
    /// files and the audit rows about them, its incident staying hidden; the other case's file's rows are withheld.
    /// </summary>
    [Fact]
    public async Task A_case_seen_through_the_unit_it_is_assigned_to_shows_its_files_and_their_audit_rows()
    {
        var layout = await LayoutAsync();
        var covered = await OpenCaseAsync(layout.ByA3, layout.North);
        var outside = await OpenCaseAsync(layout.ByA2, layout.South);
        await using var uploads = new TestUploads();
        var coveredFile = await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Case, covered,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "SECRETTITLE lab report"));
        var outsideFile = await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Case, outside,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "SECRETTITLE lab report"));
        await SensitiveAsync(layout.ByA3, layout.ByA2);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit, Permissions.AuditRead);

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Equal(coveredFile.Id, Assert.Single((await Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Case, covered))).Items).Id);
        Assert.Empty(await IncidentsSeenAsync(OfficerA, layout.ByA3));
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordType: AuditSubjects.Attachment, PageSize: 200)))).Items;
        AsAdminA();

        // The file's added row names it by its title; the officer's own list is about the case.
        var aboutCovered = rows.Where(r => r.AggregateId == coveredFile.Id).ToList();
        Assert.Contains(aboutCovered, r => r.Payload.Contains("SECRETTITLE", StringComparison.Ordinal));
        Assert.All(aboutCovered, r => Assert.False(r.RecordRestricted, r.ActionType));
        var aboutOutside = rows.Where(r => r.AggregateId == outsideFile.Id).ToList();
        Assert.NotEmpty(aboutOutside);
        Assert.All(aboutOutside, r =>
        {
            Assert.True(r.RecordRestricted, r.ActionType);
            Assert.DoesNotContain("SECRETTITLE", r.Payload);
        });
    }

    [Fact]
    public async Task The_audit_viewer_withholds_only_the_rows_about_records_outside_the_restricted_grants_scope()
    {
        var layout = await LayoutAsync();
        await SensitiveAsync(layout.ByA2, layout.ByA3);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Division, Permissions.AuditRead);

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(ActionType: "RecordRestrictionApplied", PageSize: 200)))).Items;
        AsAdminA();

        var south = Assert.Single(rows, r => r.AggregateId == layout.ByA2);
        Assert.False(south.RecordRestricted);
        Assert.Contains("Sensitive", south.Message);
        var vice = Assert.Single(rows, r => r.AggregateId == layout.ByA3);
        Assert.True(vice.RecordRestricted);
        Assert.Equal(AuditLogQueryExecutor.RestrictedMessage, vice.Message);
        Assert.Equal(string.Empty, vice.Payload);
    }

    [Fact]
    public async Task The_access_log_names_the_scoped_grant_an_open_was_made_on_and_records_a_refusal_outside_it()
    {
        var layout = await LayoutAsync();
        await SensitiveAsync(layout.ByA2, layout.ByA3);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Division);

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(layout.ByA2)));
        Assert.Null(await Send(new GetIncidentByIdQuery(layout.ByA3)));
        AsAdminA();
        await DrainRefusalChecksAsync();

        await using var db = CreateDb();
        var opened = await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.EventType == IRestrictedRecordAccessLog.Opened && a.UserId == OfficerA);
        Assert.Equal(layout.ByA2, opened.AggregateId);
        var record = Assert.Single(JsonDocument.Parse(opened.Payload).RootElement.GetProperty("Records").EnumerateArray());
        Assert.Equal(["restricted.sensitive@division"], record.GetProperty("QualifiedBy").EnumerateArray().Select(e => e.GetString()));
        var refused = await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.EventType == IRestrictedRecordAccessLog.Refused && a.UserId == OfficerA);
        Assert.Equal(layout.ByA3, refused.AggregateId);
    }

    [Theory]
    [InlineData(PermissionScope.Division, true)]
    [InlineData(PermissionScope.Unit, false)]
    public async Task A_contributor_grant_is_given_on_a_record_the_scoped_grant_let_its_user_see(PermissionScope scope, bool granted)
    {
        var layout = await LayoutAsync();
        await SensitiveAsync(layout.ByA2);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, scope);
        var nameId = await NewNameAsync();
        var witness = await RoleAsync("Witness");

        // Linking a person to the South report: one they see through their division grant, or one "not found" to them.
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Equal(granted, await LinkAsync(layout.ByA2, nameId, witness));

        await using (var db = CreateDb())
            Assert.Equal(granted, await db.RecordAccessGrants.IgnoreQueryFilters()
                .AnyAsync(g => g.RecordId == layout.ByA2 && g.UserId == OfficerA && g.Reason == RecordAccessReason.Contributor));
        // Their part in it stands when their grant narrows (D21), as it would for an agency-wide holder.
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Unit);
        Assert.Equal(granted, (await IncidentsSeenAsync(OfficerA, layout.ByA2)).Count == 1);
    }

    [Theory]
    [InlineData(PermissionScope.Division, true)]
    [InlineData(PermissionScope.Unit, false)]
    public async Task Marking_a_record_releases_the_lock_of_a_holder_whose_grant_does_not_reach_it(PermissionScope scope, bool kept)
    {
        var layout = await LayoutAsync();
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, scope);
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Send(new AcquireIncidentLockCommand(layout.ByA2));
        AsAdminA();

        await SensitiveAsync(layout.ByA2);

        await using var db = CreateDb();
        var holder = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == layout.ByA2).Select(i => i.LockedByUserId).SingleAsync();
        Assert.Equal(kept ? OfficerA : null, holder);
    }

    [Theory]
    [InlineData(PermissionScope.Division, true)]
    [InlineData(PermissionScope.Unit, false)]
    public async Task Arrests_and_citations_follow_the_restricted_grants_scope(PermissionScope scope, bool seen)
    {
        var layout = await LayoutAsync();
        // Officer A2's (South) arrest and citation, marked Sensitive.
        ActAs(OfficerA2, AgencyA, RoleNames.Officer);
        var nameId = await NewNameAsync();
        ActAs(OfficerA2, AgencyA, RoleNames.Officer);
        var arrestNumber = await Send(new CreateArrestCommand(nameId, TestAgencyTime.Now.AddHours(-1), []));
        var citationNumber = await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), []));
        AsAdminA();
        Guid arrestId, citationId;
        await using (var db = CreateDb())
        {
            arrestId = await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == arrestNumber).Select(a => a.Id).SingleAsync();
            citationId = await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == citationNumber).Select(c => c.Id).SingleAsync();
            Assert.Equal(layout.South, await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrestId).Select(a => a.OwningUnitId).SingleAsync());
        }
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, arrestId, RestrictionCategories.Sensitive, "Officer-involved shooting."));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Citation, citationId, RestrictionCategories.Sensitive, "Officer-involved shooting."));
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, scope);

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Equal(seen, await Send(new GetArrestByIdQuery(arrestId)) is not null);
        Assert.Equal(seen, (await Send(new GetArrestsPageQuery(PageSize: 100))).Items.Any(a => a.Id == arrestId));
        Assert.Equal(seen, await Send(new GetCitationByIdQuery(citationId)) is not null);
        Assert.Equal(seen, (await Send(new GetCitationsPageQuery(PageSize: 100))).Items.Any(c => c.Id == citationId));
        await using (var db = CreateDb())
        {
            Assert.Equal(seen, await db.Arrests.AnyAsync(a => a.Id == arrestId));
            Assert.Equal(seen, await db.Citations.AnyAsync(c => c.Id == citationId));
        }
        AsAdminA();
    }

    [Theory]
    [InlineData(PermissionScope.Agency, true, true, true)]
    [InlineData(PermissionScope.Division, true, false, true)]
    [InlineData(PermissionScope.Unit, false, false, true)]
    [InlineData(null, false, false, false)]
    public async Task Field_contacts_the_names_only_on_them_and_their_audit_rows_follow_the_restricted_grants_scope(
        PermissionScope? scope, bool sameDivision, bool otherDivision, bool unowned)
    {
        await LayoutAsync();
        var bySouth = await JuvenileContactByAsync(OfficerA2);
        var byVice = await JuvenileContactByAsync(OfficerA3);
        var byNoUnit = await JuvenileContactByAsync(SupervisorA, RoleNames.Supervisor);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedJuvenile, scope, Permissions.AuditRead);

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordType: "FieldContact", PageSize: 200)))).Items;
        await using (var db = CreateDb())
        {
            foreach (var ((contactId, childId), seen) in new[] { (bySouth, sameDivision), (byVice, otherDivision), (byNoUnit, unowned) })
            {
                Assert.Equal(seen, await db.FieldContacts.AnyAsync(c => c.Id == contactId));
                Assert.Equal(seen, await db.FieldContactReadModels.WhereVisibleTo(db.Access).AnyAsync(c => c.Id == contactId));
                Assert.Equal(seen, await db.Names.AnyAsync(n => n.Id == childId));
                Assert.Equal(seen, await db.NameReadModels.WhereVisibleTo(db.Access).AnyAsync(n => n.Id == childId));
                var about = rows.Where(r => r.AggregateId == contactId).ToList();
                Assert.NotEmpty(about);
                Assert.All(about, r => Assert.Equal(!seen, r.RecordRestricted));
            }
        }
        AsAdminA();
    }

    /// <summary>A contact <paramref name="author"/> records with a fifteen-year-old, whose name is on nothing else.</summary>
    private async Task<(Guid ContactId, Guid ChildId)> JuvenileContactByAsync(Guid author, string role = RoleNames.Officer)
    {
        var childId = await NewNameAsync(DateTime.UtcNow.Date.AddYears(-15).AddDays(-10));
        ActAs(author, AgencyA, role);
        await using var db = CreateDb();
        var child = await db.Names.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.Id == childId);
        var place = new LocationFactory().Create(JurisdictionId, "Main " + Guid.NewGuid().ToString("N")[..6], "Austin", streetNumber: "100");
        db.Locations.Add(place);
        await db.SaveChangesAsync();
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, place.Id, author, TestFieldContacts.Named(child, author));
        db.FieldContacts.Add(contact);
        await db.SaveChangesAsync();
        AsAdminA();
        return (contact.Id, childId);
    }

    [Fact]
    public async Task A_units_default_restriction_and_a_unit_grant_together_let_a_member_past_both_categories()
    {
        var layout = await LayoutAsync();
        // Vice marks every record it owns Sensitive, with Vice on the record's list for that category only (PR 4c, third
        // part). A record of Vice's with a juvenile suspect is Juvenile too: a second Vice officer is let past Sensitive by the
        // list and past Juvenile only by a juvenile grant that reaches Vice.
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new SetUnitDefaultRestrictionCommand(layout.Vice, RestrictionCategories.Sensitive, "Undercover operations."));
        var viceRecord = await IncidentByAsync(OfficerA3);
        await JuvenileSuspectOnAsync(viceRecord, linkedBy: OfficerA3);
        var colleague = Guid.NewGuid();
        Directory.Add(colleague, AgencyA, "Vic Vice", RoleNames.Officer);
        _roles[colleague] = RoleNames.Officer;
        await AssignAsync(colleague, layout.Vice, Today.AddDays(-30));
        await UnitsOnAsync();

        await OfficerHoldsAsync(Permissions.RestrictedJuvenile, PermissionScope.Unit);
        Assert.Single(await IncidentsSeenAsync(colleague, viceRecord));
        // Officer A (North) holds the same grant, but it does not reach Vice, and the list names Vice only.
        Assert.Empty(await IncidentsSeenAsync(OfficerA, viceRecord));

        // Without a juvenile grant the list's entry, which lets them past Sensitive only, is not enough.
        await OfficerHoldsAsync(Permissions.RestrictedJuvenile, null);
        Assert.Empty(await IncidentsSeenAsync(colleague, viceRecord));
    }

    [Fact]
    public async Task A_holder_who_moves_a_record_out_of_their_reach_keeps_it_as_one_who_took_part()
    {
        var layout = await LayoutAsync();
        await SensitiveAsync(layout.ByA2);
        await UnitsOnAsync();
        // records.route agency-wide (D38), so the move itself is not what a scope refuses.
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, PermissionScope.Division, Permissions.RecordsRoute);

        // Officer A saw the South report through their division grant when they moved it to Vice: the move is their part in
        // it (D21), decided by where it was when the save began (D44).
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Send(new SetRecordOwningUnitCommand(RestrictableRecordTypes.Incident, layout.ByA2, layout.Vice));
        AsAdminA();

        await using (var db = CreateDb())
        {
            Assert.Equal(layout.Vice, await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == layout.ByA2).Select(i => i.OwningUnitId).SingleAsync());
            Assert.True(await db.RecordAccessGrants.IgnoreQueryFilters()
                .AnyAsync(g => g.RecordId == layout.ByA2 && g.UserId == OfficerA && g.Reason == RecordAccessReason.Contributor));
        }
        Assert.Single(await IncidentsSeenAsync(OfficerA, layout.ByA2));
        // Officer A2's other colleagues in the division, who took no part, no longer reach it.
        var southColleague = Guid.NewGuid();
        Directory.Add(southColleague, AgencyA, "Sid South", RoleNames.Officer);
        await AssignAsync(southColleague, layout.South, Today.AddDays(-30));
        Assert.Empty(await IncidentsSeenAsync(southColleague, layout.ByA2));
    }

    [Theory]
    [InlineData(PermissionScope.Unit)]
    [InlineData(PermissionScope.Division)]
    public async Task A_name_merge_by_a_scoped_holder_gives_a_grant_only_on_the_records_their_grant_reached(PermissionScope scope)
    {
        // D44: a merge moves the person's links on every record, those the merger cannot see included; taking part in a
        // record they could not see must open nothing. The retired name is a witness on Vice's and South's Sensitive reports.
        var layout = await LayoutAsync();
        var witness = await RoleAsync("Witness");
        var retired = await NewNameAsync();
        var survivor = await NewNameAsync();
        AsAdminA();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, layout.ByA3, retired, witness));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, layout.ByA2, retired, witness));
        // And on a report that is open: a name only on reports closed to the merger is one they do not find (3.3 D18).
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, layout.Unowned, retired, witness));
        await SensitiveAsync(layout.ByA2, layout.ByA3);
        await UnitsOnAsync();
        await OfficerHoldsAsync(Permissions.RestrictedSensitive, scope, Permissions.NameMerge);
        Assert.Empty(await IncidentsSeenAsync(OfficerA, layout.ByA3));

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person"));
        AsAdminA();

        await using (var db = CreateDb())
        {
            Assert.True(await db.NameInvolvements.IgnoreQueryFilters().AnyAsync(i => i.OwnerId == layout.ByA3 && i.NameId == survivor && !i.IsDeleted));
            Assert.False(await db.RecordAccessGrants.IgnoreQueryFilters().AnyAsync(g => g.RecordId == layout.ByA3 && g.UserId == OfficerA));
            // South is within a division grant's reach, not a unit grant's: a part in it only where they could see it.
            Assert.Equal(scope == PermissionScope.Division, await db.RecordAccessGrants.IgnoreQueryFilters()
                .AnyAsync(g => g.RecordId == layout.ByA2 && g.UserId == OfficerA && g.Reason == RecordAccessReason.Contributor));
        }
        Assert.Empty(await IncidentsSeenAsync(OfficerA, layout.ByA3));
    }

    [Fact]
    public async Task The_default_roles_and_a_role_stored_before_scopes_keep_exactly_the_restricted_access_they_had()
    {
        // Existing agencies and roles keep exactly the access they have today: every default role, and every role an agency
        // saved before scopes (bare permission names), holds each restricted permission agency-wide, so it qualifies on every
        // record of the agency, even once the agency organises access by unit.
        var layout = await LayoutAsync();
        var (_, nameNumber) = await JuvenileSuspectOnAsync(layout.ByA3);
        var (_, childNumber) = await JuvenileSuspectOnAsync(await IncidentByAsync(OfficerA2));
        await SensitiveAsync(layout.ByA2, layout.ByA3, layout.Unowned);
        await UnitsOnAsync();
        // The Supervisor as an agency stored it before PR 5: its own list, bare names, one permission taken away.
        await SetRolePermissionsAsync(AgencyA, RoleNames.Supervisor,
            [.. RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.IncidentDelete)]);
        var supervisor = Guid.NewGuid();
        var records = Guid.NewGuid();
        Directory.Add(supervisor, AgencyA, "Sue Supervisor", RoleNames.Supervisor);
        Directory.Add(records, AgencyA, "Rae Records", RoleNames.Records);
        await AssignAsync(supervisor, layout.North, Today.AddDays(-30));
        await AssignAsync(records, layout.North, Today.AddDays(-30));

        async Task<(int Incidents, bool Name, bool Child)> SeenAsync(Guid user, string role)
        {
            ActAs(user, AgencyA, role);
            var ids = new[] { layout.ByA2, layout.ByA3, layout.Unowned };
            var seen = 0;
            foreach (var id in ids)
                if (await Send(new GetIncidentByIdQuery(id)) is not null)
                    seen++;
            var listed = (await Send(new GetIncidentsPageQuery(PageSize: 100))).Page.Items.Count(i => ids.Contains(i.Id));
            Assert.Equal(seen, listed);
            var name = await Send(new GetNameByRecordNumberQuery(nameNumber)) is not null;
            var child = await Send(new GetNameByRecordNumberQuery(childNumber)) is not null;
            AsAdminA();
            return (seen, name, child);
        }

        // Supervisor: restricted.juvenile and restricted.sensitive agency-wide, as before: every record and the juveniles' names.
        Assert.Equal((3, true, true), await SeenAsync(supervisor, RoleNames.Supervisor));
        // Records: restricted.juvenile only: the name on a juvenile record is seen, as before. The one whose record is Sensitive too is
        // hidden with it, since 3.3 (D18) widened D15 to every mark.
        Assert.Equal((0, false, true), await SeenAsync(records, RoleNames.Records));
        // Officer: no restricted permission: neither, as before.
        Assert.Equal((0, false, false), await SeenAsync(OfficerA, RoleNames.Officer));

        ActAs(supervisor, AgencyA, RoleNames.Supervisor);
        Assert.Equal(PermissionScope.Agency, CurrentUserScopeOf(Permissions.RestrictedJuvenile));
        Assert.Equal(PermissionScope.Agency, CurrentUserScopeOf(Permissions.RestrictedSensitive));
        AsAdminA();
    }

    // ---- arrangement ----

    private async Task<Guid> NewNameAsync(DateTime? dateOfBirth = null)
    {
        AsAdminA();
        var record = (await Send(new CreateNameCommand(
            "Person", "Smith" + Guid.NewGuid().ToString("N")[..6], "John", null, null, null, dateOfBirth, null, null, null, null, null, null,
            null, null, null, null, null, false, null))).RecordNumber;
        return (await Send(new GetNameByRecordNumberQuery(record)))!.Id;
    }

    /// <summary>The agency's name involvement role <paramref name="value"/>, its picklist seeded as the administrator.</summary>
    private async Task<Guid> RoleAsync(string value)
    {
        AsAdminA();
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.NameInvolvementRole));
        await using var db = CreateDb();
        return await db.PicklistItems
            .Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == value)
            .Select(p => p.Id).SingleAsync();
    }

    /// <summary>Links the name to the incident as the acting officer; false when the incident is "not found" to them.</summary>
    private async Task<bool> LinkAsync(Guid incidentId, Guid nameId, Guid roleId)
    {
        try
        {
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, roleId));
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
        finally
        {
            AsAdminA();
        }
    }

    /// <summary>
    /// A suspect aged 14 on the incident, which makes it Juvenile and the name juvenile-only (D12, D15), linked by the
    /// administrator, or by <paramref name="linkedBy"/> (an officer) where the administrator cannot see the incident.
    /// </summary>
    private async Task<(Guid NameId, long NameNumber)> JuvenileSuspectOnAsync(Guid incidentId, Guid? linkedBy = null)
    {
        var nameId = await NewNameAsync(DateTime.UtcNow.Date.AddYears(-14).AddDays(-10));
        var suspect = await RoleAsync("Suspect");
        if (linkedBy is { } officer)
            ActAs(officer, AgencyA, RoleNames.Officer);
        else
            AsAdminA();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, suspect));
        AsAdminA();
        await using var db = CreateDb();
        Assert.True(await db.RestrictedRecords.IgnoreQueryFilters()
            .AnyAsync(r => r.RecordId == incidentId && (r.Restrictions & (int)RecordRestrictions.Juvenile) != 0));
        var number = await db.Names.IgnoreQueryFilters().Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
        return (nameId, number);
    }

    /// <summary>An investigator outside the layout's units, so a case assigned to them gives Officer A no grant.</summary>
    private static readonly Guid Investigator = Guid.NewGuid();

    /// <summary>Opens the incident, which opens its case, and assigns the case to <paramref name="unit"/> when one is given.</summary>
    private async Task<Guid> OpenCaseAsync(Guid incidentId, Guid? unit = null)
    {
        _cases.Add(OfficerA, AgencyA);
        _cases.Add(Investigator, AgencyA);
        AsAdminA();
        await Send(new OpenIncidentCommand(incidentId));
        Guid caseId;
        await using (var db = CreateDb())
            caseId = await db.Cases.IgnoreQueryFilters().Where(c => c.IncidentId == incidentId).Select(c => c.Id).SingleAsync();
        if (unit is { } assigned)
            await Send(new AssignCaseCommand(caseId, Investigator, assigned, null));
        return caseId;
    }

    private static Guid? UnitNamed(Layout layout, string? name) => name switch
    {
        nameof(Layout.North) => layout.North,
        nameof(Layout.South) => layout.South,
        nameof(Layout.Vice) => layout.Vice,
        _ => null,
    };

    /// <summary>
    /// Whether <paramref name="user"/> sees the case as an officer: by id, in the open queue (the read model's
    /// <c>WhereVisibleTo</c>) and through the aggregate's Visibility filter (what every case command loads through), which
    /// must all agree.
    /// </summary>
    private async Task<bool> CaseSeenAsync(Guid user, Guid caseId)
    {
        ActAs(user, AgencyA, RoleNames.Officer);
        var byId = await Send(new GetCaseByIdQuery(caseId)) is not null;
        var listed = (await Send(new GetCasesPageQuery(CaseQueue.Open, PageSize: 100))).Items.Any(c => c.Id == caseId);
        bool loaded;
        await using (var db = CreateDb())
            loaded = await db.Cases.AnyAsync(c => c.Id == caseId);
        AsAdminA();
        Assert.Equal(byId, listed);
        Assert.Equal(byId, loaded);
        return byId;
    }

    /// <summary>A user's access from their role in the agency and their units, as <c>UserRecordAccess</c> gives it from Identity.</summary>
    private sealed class RoleRecordAccess(Dictionary<Guid, string> roles, IAgencyRolePermissions agencyRoles, IUserOrganization organization)
        : IUserRecordAccess
    {
        public Task<RecordAccess> ForAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default)
        {
            if (!roles.TryGetValue(userId, out var role))
                return Task.FromResult(RecordAccess.For(agencyId, userId, static _ => false));
            bool IsInRole(string r) => r == role;
            return Task.FromResult(RecordAccess.For(
                agencyId, userId,
                permission => agencyRoles.IsGranted(agencyId, userId, permission, IsInRole),
                () => organization.For(agencyId, userId).UnitsAndAncestors,
                permission => agencyRoles.ScopeOf(agencyId, userId, permission, IsInRole),
                () => organization.ScopesByUnit(agencyId)
                    ? new ScopeUnits(true, [.. organization.For(agencyId, userId).UnitSubtree], [.. organization.For(agencyId, userId).DivisionSubtree])
                    : new ScopeUnits(false, [], [])));
        }
    }

    private sealed class CaseDirectory : ICaseAssigneeDirectory
    {
        private readonly HashSet<(Guid, Guid)> _holders = [];

        public void Add(Guid userId, Guid agencyId) => _holders.Add((userId, agencyId));

        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>(_holders.Where(h => h.Item2 == agencyId)
                .Select(h => new CaseAssigneeDto(h.Item1, h.Item1.ToString(), RoleNames.Investigator)).ToList());

        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_holders.Contains((userId, agencyId)));
    }
}
