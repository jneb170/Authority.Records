using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Queries.PreviewRoleGrants;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3R, R7: the words of a role's preview. How far each scope reaches for each kind of record, with the agency organized
/// by unit and not; what a module switched off or limited, a missing requirement and a role that cannot hold a permission say;
/// and the restricted access a role opens. That the preview agrees with what is granted is
/// <c>RoleGrantPreviewResolutionTests</c>' (integration).
/// </summary>
public sealed class RoleGrantPreviewTests
{
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Patrol = Guid.NewGuid();

    [Theory]
    [InlineData(Permissions.IncidentRead, PermissionScope.Own, "only reports they wrote or are the reporting officer of")]
    [InlineData(Permissions.IncidentWrite, PermissionScope.Assigned,
        "only reports they wrote or are the reporting officer of, and those of a case they investigate or have an open task on")]
    [InlineData(Permissions.IncidentRead, PermissionScope.Unit,
        "reports of their unit and the units under it, those no unit owns, and those they wrote, are the reporting officer of, or are assigned to")]
    [InlineData(Permissions.ArrestRead, PermissionScope.Division,
        "arrests of their division and the units under it, those no unit owns, and those they wrote, are the arresting officer of, or are assigned to")]
    [InlineData(Permissions.CitationRead, PermissionScope.Unit,
        "citations of their unit and the units under it, those no unit owns, and those they wrote or are assigned to")]
    [InlineData(Permissions.ArrestRead, PermissionScope.Own, "only arrests they wrote or are the arresting officer of")]
    [InlineData(Permissions.CitationWrite, PermissionScope.Own, "only citations they wrote")]
    // A case brings its report, arrests and citations, never a field contact (RecordRestrictionStamper.SyncCaseGrantsAsync).
    [InlineData(Permissions.FieldContactRead, PermissionScope.Own, "only field contacts they wrote or are the reporting officer of")]
    [InlineData(Permissions.FieldContactRead, PermissionScope.Assigned, "only field contacts they wrote or are the reporting officer of")]
    [InlineData(Permissions.FieldContactWrite, PermissionScope.Unit,
        "field contacts of their unit and the units under it, those no unit owns, and those they wrote or are the reporting officer of")]
    [InlineData(Permissions.CaseRead, PermissionScope.Own, "only cases on reports they wrote or are the reporting officer of")]
    [InlineData(Permissions.CaseWork, PermissionScope.Assigned,
        "only cases they investigate or have an open task on, and cases on reports they wrote or are the reporting officer of")]
    [InlineData(Permissions.EvidenceRead, PermissionScope.Own, "only items they submitted, hold, or must receive or confirm")]
    [InlineData(Permissions.EvidenceRead, PermissionScope.Unit,
        "items of their unit and the units under it, those no unit owns, and those they submitted, hold, must receive or confirm, or are assigned to")]
    [InlineData(Permissions.RecordsPrint, PermissionScope.Own,
        "only records they wrote or are the reporting or arresting officer of, and evidence they submitted, hold, or must receive or confirm")]
    [InlineData(Permissions.RecordsWrite, PermissionScope.Own, "only records they wrote or are the reporting or arresting officer of")]
    [InlineData(Permissions.RestrictedJuvenile, PermissionScope.Unit, "records of their unit and the units under it, and those no unit owns")]
    [InlineData(Permissions.RecordsRoute, PermissionScope.Unit,
        "records of their unit and the units under it, those no unit owns, and those they wrote, are the reporting or arresting officer of, or are assigned to, moved only to one of those units")]
    [InlineData(Permissions.IncidentRead, PermissionScope.Agency, "the whole agency")]
    [InlineData(Permissions.NameRead, PermissionScope.Agency, "the whole index, which the agencies of the jurisdiction share")]
    [InlineData(Permissions.VehicleWrite, PermissionScope.Agency, "the whole index, which the agencies of the jurisdiction share")]
    [InlineData(Permissions.RecordsRead, PermissionScope.Agency, "every record they may see")]
    [InlineData(Permissions.RecordsWrite, PermissionScope.Agency, "every record they may see")]
    [InlineData(Permissions.NibrsSubmit, PermissionScope.Agency, "the whole agency")]
    [InlineData(Permissions.AdminNameIndex, PermissionScope.Agency, "every agency of the jurisdiction")]
    [InlineData(Permissions.AdminMaintenance, PermissionScope.Agency, "every agency of the jurisdiction")]
    [InlineData(Permissions.AdminUsers, PermissionScope.Agency, "the whole agency")]
    [InlineData(Permissions.RecordsExport, PermissionScope.Agency, "the records they may see")]
    public void A_scope_reads_as_it_reaches_where_the_agency_organizes_access_by_unit(string permission, PermissionScope scope, string expected)
        => Assert.Equal(expected, PermissionScopeTexts.Of(permission, scope, scopesByUnit: true));

    [Fact]
    public void Unit_and_division_reach_the_whole_agency_until_it_organizes_access_by_unit_and_no_other_scope_changes()
    {
        foreach (var permission in Permissions.Agency)
            foreach (var scope in PermissionScopes.AllowedFor(permission))
            {
                var agencyWide = PermissionScopeTexts.Of(permission, scope, scopesByUnit: false);
                var byUnit = PermissionScopeTexts.Of(permission, scope, scopesByUnit: true);
                Assert.NotEmpty(byUnit);
                if (scope is PermissionScope.Unit or PermissionScope.Division)
                {
                    Assert.Equal("the whole agency, until the agency organizes access by unit", agencyWide);
                    Assert.Contains(scope == PermissionScope.Unit ? "their unit" : "their division", byUnit);
                }
                else
                {
                    Assert.Equal(byUnit, agencyWide);
                }
            }
    }

    [Fact]
    public void Every_restricted_access_permission_says_what_it_opens_and_a_law_only_where_it_is_the_states()
    {
        foreach (var permission in RolePermissions.RestrictedAccess)
        {
            Assert.True(RestrictedAccessTexts.Has(permission), $"{permission} has no text: add one to RestrictedAccessTexts.");
            var (category, text) = RestrictedAccessTexts.Of(permission, new StateProfile("NM"));
            Assert.False(string.IsNullOrWhiteSpace(category));
            Assert.EndsWith(".", text);
            Assert.DoesNotContain("Code", text);
            Assert.DoesNotContain("Texas", text);
        }
        Assert.EndsWith("(Family Code 58.008(b)(2))", RestrictedAccessTexts.Of(Permissions.RestrictedJuvenile, new StateProfile("TX")).Text);
    }

    [Fact]
    public void Modules_come_in_the_catalogues_order_with_the_permissions_text_and_only_those_the_role_touches()
    {
        var preview = Preview(new FakeModules(), (Permissions.NameRead, PermissionScope.Agency), (Permissions.IncidentWrite, PermissionScope.Own),
            (Permissions.IncidentRead, PermissionScope.Agency));

        Assert.Equal([ModuleCatalog.Incidents, ModuleCatalog.Names], preview.Modules.Select(m => m.Module));
        Assert.All(preview.Modules, m => Assert.Equal((PreviewModuleStates.On, null), (m.State, m.Note)));
        Assert.Equal([Permissions.IncidentRead, Permissions.IncidentWrite], preview.Modules[0].Lines.Select(l => l.Permission));
        Assert.Equal("Create and edit incident reports", preview.Modules[0].Lines[1].Text);
        Assert.Equal("own", preview.Modules[0].Lines[1].Scope);
        Assert.Empty(preview.Restricted);
        Assert.Empty(preview.RequirementsMissing);
        Assert.Empty(preview.Separation);
    }

    [Fact]
    public void A_module_off_or_limited_says_so_for_itself_and_for_the_module_that_needs_it()
    {
        (string, PermissionScope)[] grants = [(Permissions.IncidentRead, PermissionScope.Agency), (Permissions.CaseRead, PermissionScope.Agency)];

        var off = Preview(new FakeModules { Off = ModuleCatalog.Incidents }, grants);
        Assert.Equal(["Incidents is switched off for this agency.", "Cases needs Incidents, which is switched off for this agency."],
            off.Modules.Select(m => m.Note));
        Assert.All(off.Modules, m => Assert.Equal(m.Note, Assert.Single(m.Lines).NotHeldBecause));

        var limited = Preview(new FakeModules { Limited = (ModuleCatalog.Incidents, new HashSet<Guid> { Patrol }) }, grants);
        Assert.Equal([
            "Incidents is limited to Patrol: only people assigned there, or to a unit beneath, hold these permissions.",
            "Cases needs Incidents, which is limited to Patrol: only people assigned there, or to a unit beneath, hold these permissions.",
        ], limited.Modules.Select(m => m.Note));
        Assert.All(limited.Modules, m => Assert.Null(Assert.Single(m.Lines).NotHeldBecause));

        // Limited to units with none left: nobody uses it.
        var nobody = Preview(new FakeModules { Limited = (ModuleCatalog.Incidents, new HashSet<Guid>()) }, grants);
        Assert.All(nobody.Modules, m => Assert.EndsWith("none is chosen, so nobody uses it.", Assert.Single(m.Lines).NotHeldBecause));
    }

    [Fact]
    public void A_missing_requirement_and_a_permission_another_role_alone_can_hold_are_not_held()
    {
        var preview = Preview(new FakeModules(), (Permissions.ArrestWrite, PermissionScope.Agency), (Permissions.RestrictedSealed, PermissionScope.Agency));

        var lines = preview.Modules.SelectMany(m => m.Lines).ToDictionary(l => l.Permission);
        Assert.Equal("It needs arrest.read, which the role does not hold.", lines[Permissions.ArrestWrite].NotHeldBecause);
        Assert.StartsWith("Only the Custodian of records role can hold restricted.sealed", lines[Permissions.RestrictedSealed].NotHeldBecause);
        Assert.Equal(Permissions.ArrestWrite, Assert.Single(preview.RequirementsMissing).Permission);
        // The caller here holds nothing: neither could be saved.
        Assert.Equal([Permissions.ArrestWrite, Permissions.RestrictedSealed], preview.CannotGrant.Select(g => g.Permission));
        Assert.All(preview.CannotGrant, g => Assert.Null(g.YouHold));
    }

    [Fact]
    public void An_act_or_a_case_reaches_only_what_the_role_reads_and_a_narrower_read_is_said()
    {
        const string ownReports = "It reaches only what the role reads, and incident.read covers only reports they wrote or are the reporting officer of.";
        var own = Notes(false, (Permissions.IncidentRead, PermissionScope.Own), (Permissions.IncidentWrite, PermissionScope.Agency),
            (Permissions.CaseRead, PermissionScope.Agency), (Permissions.EvidenceRead, PermissionScope.Own),
            (Permissions.EvidenceIntake, PermissionScope.Agency), (Permissions.EvidenceManage, PermissionScope.Agency));
        Assert.Null(own[Permissions.IncidentRead]);
        Assert.Equal(ownReports, own[Permissions.IncidentWrite]);
        Assert.Equal(ownReports, own[Permissions.CaseRead]);
        Assert.Equal("It reaches only what the role reads, and evidence.read covers only items they submitted, hold, or must receive or confirm.",
            own[Permissions.EvidenceIntake]);
        // The storage locations hold no item of their own.
        Assert.Null(own[Permissions.EvidenceManage]);

        // Unit scope is narrower than agency only where the agency organizes access by unit; a read as wide needs no word.
        (string, PermissionScope)[] byUnit = [(Permissions.IncidentRead, PermissionScope.Unit), (Permissions.IncidentWrite, PermissionScope.Agency),
            (Permissions.CaseRead, PermissionScope.Own)];
        Assert.All(Notes(false, byUnit).Values, Assert.Null);
        Assert.StartsWith("It reaches only what the role reads, and incident.read covers reports of their unit", Notes(true, byUnit)[Permissions.IncidentWrite]);
        Assert.Null(Notes(true, byUnit)[Permissions.CaseRead]);
    }

    [Fact]
    public void Restricted_access_without_a_read_it_adds_to_says_so_and_claims_no_more()
    {
        const string closedReports = "It opens a closed report only where the role reads reports of that kind, and the role holds none of "
            + "incident.read, arrest.read, citation.read and fieldcontact.read.";
        var alone = Notes(false, (Permissions.RestrictedJuvenile, PermissionScope.Agency), (Permissions.WarrantConfidential, PermissionScope.Agency),
            (Permissions.ProtectionOrderConfidential, PermissionScope.Agency), (Permissions.CallRemarks, PermissionScope.Agency));
        Assert.Equal(closedReports, alone[Permissions.RestrictedJuvenile]);
        Assert.Equal("It adds to what warrant.read shows, which the role does not hold.", alone[Permissions.WarrantConfidential]);
        Assert.Equal("It adds to what protection-order.read shows, which the role does not hold.", alone[Permissions.ProtectionOrderConfidential]);
        Assert.Equal("It adds to what call.read shows, which the role does not hold.", alone[Permissions.CallRemarks]);

        // Closed reports also show through a call, an order or an audit row: the note speaks of the reports alone. Marking a unit's
        // reports restricted by default takes no read at all.
        var elsewhere = Notes(false, (Permissions.RestrictedJuvenile, PermissionScope.Agency), (Permissions.CallRead, PermissionScope.Agency),
            (Permissions.RecordRestrict, PermissionScope.Agency));
        Assert.Equal(closedReports, elsewhere[Permissions.RestrictedJuvenile]);
        Assert.Null(elsewhere[Permissions.RecordRestrict]);

        Assert.All(Notes(false, (Permissions.RestrictedJuvenile, PermissionScope.Agency), (Permissions.ArrestRead, PermissionScope.Own),
            (Permissions.WarrantConfidential, PermissionScope.Agency), (Permissions.WarrantRead, PermissionScope.Agency)).Values, Assert.Null);

        // The custodian of records reads no records by itself, as its description says.
        var custodian = RoleGrantPreview.Build(Source(new FakeModules(), RoleNames.CustodianOfRecords, [])).Modules.SelectMany(m => m.Lines);
        Assert.Equal(closedReports, custodian.Single(l => l.Permission == Permissions.RestrictedSealed).Note);
    }

    [Fact]
    public void A_role_always_holds_its_locked_permissions()
    {
        var preview = RoleGrantPreview.Build(Source(new FakeModules(), RoleNames.Admin, []));

        Assert.Equal(RolePermissions.LockedFor(RoleNames.Admin).Order(), preview.Modules.SelectMany(m => m.Lines).Select(l => l.Permission).Order());
    }

    private static RoleGrantPreviewDto Preview(FakeModules modules, params (string Permission, PermissionScope Scope)[] grants)
        => RoleGrantPreview.Build(Source(modules, role: null, grants));

    private static Dictionary<string, string?> Notes(bool scopesByUnit, params (string Permission, PermissionScope Scope)[] grants)
        => RoleGrantPreview.Build(Source(new FakeModules(), role: null, grants) with { ScopesByUnit = scopesByUnit })
            .Modules.SelectMany(m => m.Lines).ToDictionary(l => l.Permission, l => l.Note);

    private static RoleGrantPreview.Source Source(FakeModules modules, string? role, (string Permission, PermissionScope Scope)[] grants)
        => new(Agency, role, role, false, grants.ToDictionary(g => g.Permission, g => g.Scope), null, new Dictionary<string, PermissionScope>(),
            modules, new Dictionary<Guid, string> { [Patrol] = "Patrol" },
            new AgencySeparation(Agency, [SeparationRules.UserAdminRestrictedIn(SeparationModes.Default)]), false, new StateProfile("TX"));

    private sealed class FakeModules : IAgencyModules
    {
        public string? Off { get; init; }
        public (string Module, IReadOnlySet<Guid> Units)? Limited { get; init; }

        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => moduleKey != Off;
        public bool IsEnabled(Guid agencyId, string moduleKey)
            => IsSwitchedOn(agencyId, moduleKey) && ModuleCatalog.DependenciesOf(moduleKey).All(d => IsSwitchedOn(agencyId, d));
        public bool Allows(Guid agencyId, string permission) => throw new NotSupportedException();
        public bool Allows(Guid agencyId, Guid userId, string permission) => throw new NotSupportedException();
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => Limited is { } l && l.Module == moduleKey ? l.Units : null;
        public void Invalidate(Guid agencyId) { }
    }
}
