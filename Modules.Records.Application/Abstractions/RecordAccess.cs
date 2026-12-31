using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// What the current user may see of the agency's records, as every list, search, count and related-record query
/// applies it through <c>WhereVisibleTo</c> (roadmap 1.3). Today: the active agency, which record types the user
/// can read, so a record type whose module is switched off, or whose read permission the user's roles lack,
/// disappears from every surface that shows it, not only from its own pages; and which types' deleted records the
/// user may see (D30). Record restrictions and scopes extend this snapshot in later slices of 1.3.
/// </summary>
/// <remarks>
/// A snapshot: take it once per query (<see cref="IApplicationDbContext.Access"/>). A case is readable only with
/// both <see cref="Permissions.CaseRead"/> and <see cref="Permissions.IncidentRead"/>, because a case is the
/// follow-up of one incident and shows it.
/// <para>
/// Deleted records (D30): a soft-deleted record of a type is visible only to a user who holds that type's delete
/// permission (which also restores it) besides its read permission, and is absent for everyone else wherever it could
/// surface, answered as "not found" like an id that does not exist. <see cref="DeletedRecordCatalog"/> lists every
/// soft-deletable type and the permission that sees it; a case follows its incident.
/// </para>
/// <para>
/// Record restrictions (D11 to D21): an incident, arrest, citation or field contact carrying a restriction (<see cref="RestrictedRecord"/>)
/// is visible only to a user who holds the permission for each of its categories at a scope that reaches the record (see
/// "Restricted access at a scope" below), or who took part in it (a <see cref="RecordAccessGrant"/>); a case and the
/// children of a record follow it. Anyone else gets "not
/// found" (D17). The context supplies the tables the check reads (<see cref="WithRestrictionSources"/>); outside system
/// mode a user with no id takes part in nothing.
/// </para>
/// <para>
/// Scopes (roadmap 1.3, PR 5): the scope at which the user reads incidents, arrests, citations and cases
/// (<see cref="ReadScopeOf"/>) narrows which of the type's records they see, record by record: their own (an author grant),
/// those they are assigned to (an investigator or task assignee grant), or those owned by their units or division, or by no
/// unit (D9). Unit and division scope reach as far as agency scope while the agency's <c>OrganizationScope</c> is
/// <c>AgencyWide</c> (D8), and every grant stored before scopes is agency scope (D24), so nothing narrows until an agency
/// gives a role a narrower scope.
/// </para>
/// <para>
/// Restricted access at a scope (roadmap 1.3, PR 5, second part): <see cref="Permissions.RestrictedJuvenile"/>,
/// <see cref="Permissions.RestrictedSensitive"/> and <see cref="Permissions.RestrictedInternal"/> held at agency scope qualify
/// the user for the category on every record of the agency (<see cref="Qualifies"/>); held at unit or division scope, only on
/// the records owned by a unit in their unit or division subtree, or by no unit (<see cref="QualifiesInUnitSubtree"/>,
/// <see cref="QualifiesInDivisionSubtree"/>, <see cref="UnqualifiedOn"/>). As with reads, unit and division reach agency-wide
/// while the agency's <c>OrganizationScope</c> is <c>AgencyWide</c> (D8), so nothing narrows until an agency both organises by
/// unit and gives a role a narrower restricted grant.
/// </para>
/// <para>
/// Records under an order of nondisclosure (roadmap 1.20; 3.3 D15): <see cref="RecordRestrictions.Nondisclosed"/> closes no
/// record to anyone in the agency while its <c>NondisclosureAccess</c> is <c>AllReaders</c>, the default: everyone qualifies for
/// it. At <c>PermissionOnly</c> only a holder of <see cref="Permissions.RestrictedNondisclosure"/> does, and nobody's part in the
/// record opens it (<see cref="HiddenWhateverTheirPart"/>). What leaves the agency does not ask this at all: it is closed for
/// every reader (<c>PublicOutputRestrictions</c>).
/// </para>
/// <para>
/// Sealed records (roadmap 1.20; 3.3 D18): <see cref="RecordRestrictions.Sealed"/> is qualified for by
/// <see cref="Permissions.RestrictedSealed"/> alone, which one role can hold (<see cref="RolePermissions.HeldOnlyBy"/>), and nobody's
/// part in the record opens it (<see cref="HiddenWhateverTheirPart"/>): not its writer's, an investigator's or a place on its access
/// list. Each other mark the record carries still needs its own permission (D11), the custodian's as anybody's.
/// </para>
/// </remarks>
public sealed class RecordAccess
{
    private RecordAccess(
        Guid agencyId,
        Guid userId,
        bool incidents,
        bool arrests,
        bool citations,
        bool cases,
        bool names,
        bool locations,
        bool protectionOrders,
        bool release,
        bool property,
        bool warrants,
        bool sealedWarrants,
        bool courtOrders,
        bool vehicles,
        bool calls,
        bool fieldContacts,
        DeletedRecordTypes deleted,
        Lazy<RestrictedQualification>? qualifies = null,
        IQueryable<RestrictedRecord>? restrictedRecords = null,
        IQueryable<RecordAccessGrant>? grants = null,
        Lazy<IReadOnlyList<Guid>>? coveringUnits = null,
        IQueryable<RecordAccessListEntry>? accessLists = null,
        IQueryable<JuvenileOnlyNameRecord>? juvenileOnlyNames = null,
        Lazy<ReadScopes>? readScopes = null,
        Lazy<ScopeUnits>? scopeUnits = null,
        RecordUnitSources? recordUnits = null,
        Func<string, PermissionScope?>? scopeOf = null,
        bool everything = false,
        Lazy<FieldContactCutoffs>? fieldContactCutoffs = null,
        FieldContactKeepingSources? fieldContactKeeping = null)
    {
        AgencyId = agencyId;
        UserId = userId;
        CanReadIncidents = incidents;
        CanReadArrests = arrests;
        CanReadCitations = citations;
        CanReadCases = cases;
        CanReadNames = names;
        CanReadLocations = locations;
        CanReadProtectionOrders = protectionOrders;
        CanReadRelease = release;
        CanReadProperty = property;
        CanReadWarrants = warrants;
        CanReadSealedWarrants = warrants && sealedWarrants;
        CanReadCourtOrders = courtOrders;
        CanReadVehicles = vehicles;
        CanReadCalls = calls;
        CanReadFieldContacts = fieldContacts;
        _deleted = deleted;
        _qualifies = qualifies ?? QualifiesEverywhere;
        RestrictedRecords = restrictedRecords;
        Grants = grants;
        _coveringUnits = coveringUnits ?? NoUnits;
        AccessLists = accessLists;
        JuvenileOnlyNames = juvenileOnlyNames;
        _readScopes = readScopes ?? AgencyWideScopes;
        _scopeUnits = scopeUnits ?? NoScopeUnits;
        RecordUnits = recordUnits;
        _scopeOf = scopeOf ?? HeldAgencyWide;
        _everything = everything;
        _fieldContactCutoffs = fieldContactCutoffs ?? UnknownCutoffs;
        FieldContactKeeping = fieldContactKeeping;
    }

    // Nobody in particular reads (AllOf): nothing is hidden, a name on another agency's sealed record included.
    private readonly bool _everything;

    private readonly Lazy<FieldContactCutoffs> _fieldContactCutoffs;
    private static readonly Lazy<FieldContactCutoffs> UnknownCutoffs = new(FieldContactCutoffs.Unknown);
    private static readonly Lazy<FieldContactCutoffs> NoCutoffs = new(FieldContactCutoffs.Never);

    // The scope at which the user's roles hold a permission, before OrganizationScope applies (PR 5, third part).
    private readonly Func<string, PermissionScope?> _scopeOf;
    private static readonly Func<string, PermissionScope?> HeldAgencyWide = _ => PermissionScope.Agency;

    /// <summary>
    /// The scope at which the user holds <paramref name="permission"/>, as it applies in the agency (roadmap 1.3, PR 5, third
    /// part): unit and division become agency while the agency's <c>OrganizationScope</c> is <c>AgencyWide</c> (D8); null when
    /// they do not hold it. What a command's permission reaches, record by record (<c>RecordScopeCheck</c>).
    /// </summary>
    public PermissionScope? ScopeFor(string permission) => Effective(_scopeOf(permission));

    /// <summary><paramref name="scope"/> as it applies in the agency: unit and division are agency until it organises access by unit (D8).</summary>
    public PermissionScope? Effective(PermissionScope? scope)
        => scope is PermissionScope.Unit or PermissionScope.Division && !_scopeUnits.Value.ByUnit ? PermissionScope.Agency : scope;

    private readonly DeletedRecordTypes _deleted;

    // Worked out on first use, as the covering units are: whether unit and division scope reach agency-wide needs the agency's
    // OrganizationScope, read with the structure through a context of its own, which a save's own steps must not wait on.
    private readonly Lazy<ReadScopes> _readScopes;
    private readonly Lazy<ScopeUnits> _scopeUnits;
    private static readonly Lazy<ScopeUnits> NoScopeUnits = new(() => ScopeUnits.None);
    private static readonly Lazy<ReadScopes> AgencyWideScopes = new(() => ReadScopes.AgencyWide);

    /// <summary>
    /// The scope at which the user reads records of <paramref name="recordType"/> (<c>Incident</c>, <c>Arrest</c>,
    /// <c>Citation</c>, <c>FieldContact</c> or <c>Case</c>), as it applies in the agency (roadmap 1.3, PR 5): unit and division become agency
    /// while the agency's <c>OrganizationScope</c> is <c>AgencyWide</c> (D8). Agency for a type the user does not read at
    /// all (the type's read permission keeps them out of it) and for any other type.
    /// </summary>
    public PermissionScope ReadScopeOf(string recordType) => recordType switch
    {
        RestrictableRecordTypes.Incident => _readScopes.Value.Incident,
        RestrictableRecordTypes.Arrest => _readScopes.Value.Arrest,
        RestrictableRecordTypes.Citation => _readScopes.Value.Citation,
        RestrictableRecordTypes.FieldContact => _readScopes.Value.FieldContact,
        CaseRecordType => _readScopes.Value.Case,
        _ => PermissionScope.Agency,
    };

    /// <summary>The record type <see cref="ReadScopeOf"/> takes for a case.</summary>
    public const string CaseRecordType = "Case";

    /// <summary>True when the user reads every type agency-wide: no scope narrows what they see (every user before PR 5).</summary>
    public bool ReadsAgencyWide => _readScopes.Value == ReadScopes.AgencyWide;

    /// <summary>
    /// What unit scope covers for the user: their units today and every unit beneath them (<c>IUserOrganization</c>).
    /// Worked out on first use, and only for a user who reads something, or holds a restricted-access permission, at unit or
    /// division scope.
    /// </summary>
    public IReadOnlyList<Guid> UnitSubtree => _scopeUnits.Value.UnitSubtree;

    /// <summary>What division scope covers for the user: each of their units' divisions and everything beneath them.</summary>
    public IReadOnlyList<Guid> DivisionSubtree => _scopeUnits.Value.DivisionSubtree;

    /// <summary>
    /// The read models a scope looks a record's owning unit up in, where the row at hand does not carry it (a person on a
    /// report, a NIBRS report, a case's incident); null for a context without them.
    /// </summary>
    public RecordUnitSources? RecordUnits { get; }

    private const RecordRestrictions AllRestrictions =
        RecordRestrictions.Juvenile | RecordRestrictions.Sealed | RecordRestrictions.Sensitive | RecordRestrictions.Internal
        | RecordRestrictions.HeldForCourtOrder | RecordRestrictions.Nondisclosed;

    /// <summary>The marks nobody's part in a record lets them past, all a court's: held for its order, under an order of nondisclosure, and sealed.</summary>
    private const RecordRestrictions WhateverTheirPart =
        RecordRestrictions.HeldForCourtOrder | RecordRestrictions.Nondisclosed | RecordRestrictions.Sealed;

    /// <summary>
    /// The restriction categories the user sees on every record of the agency without taking part in it:
    /// <see cref="Permissions.RestrictedJuvenile"/>, <see cref="Permissions.RestrictedSensitive"/> and
    /// <see cref="Permissions.RestrictedInternal"/> held at agency scope (or at unit or division scope while the agency's
    /// <c>OrganizationScope</c> is <c>AgencyWide</c>, D8), and Sealed for the custodian of records
    /// (<see cref="Permissions.RestrictedSealed"/>, 3.3 D18). What does not decide record by record (a report's juvenile split, the protection-order mask, a
    /// public output) asks this, so a category held only for some units counts there as not held: it fails closed.
    /// </summary>
    public RecordRestrictions Qualifies => _qualifies.Value.Agency;

    /// <summary>
    /// The categories the user qualifies for on a record owned by a unit in their unit subtree, or by no unit (D9), beyond
    /// <see cref="Qualifies"/>: those held at unit or division scope (PR 5, second part), since the unit subtree lies inside
    /// the division subtree (<see cref="IUserOrganization"/>). None while the agency's <c>OrganizationScope</c> is
    /// <c>AgencyWide</c>, when they are in <see cref="Qualifies"/>.
    /// </summary>
    public RecordRestrictions QualifiesInUnitSubtree => _qualifies.Value.UnitSubtree;

    /// <summary>
    /// The categories the user qualifies for on a record owned by a unit in their division subtree, or by no unit, beyond
    /// <see cref="Qualifies"/>: those held at division scope (PR 5, second part).
    /// </summary>
    public RecordRestrictions QualifiesInDivisionSubtree => _qualifies.Value.DivisionSubtree;

    /// <summary>True when the user holds a restricted-access permission for some units only: a record's unit then decides.</summary>
    public bool QualifiesByUnit => _qualifies.Value.UnitSubtree != RecordRestrictions.None;

    /// <summary>
    /// True when a scope of the user's needs their unit and division subtrees: a read, or a restricted-access permission, held
    /// at a scope narrower than agency where the agency organises access by unit.
    /// </summary>
    public bool UsesUnitScopes => !ReadsAgencyWide || QualifiesByUnit;

    private readonly Lazy<RestrictedQualification> _qualifies;
    private static readonly Lazy<RestrictedQualification> QualifiesEverywhere =
        new(() => new RestrictedQualification(AllRestrictions, RecordRestrictions.None, RecordRestrictions.None));

    /// <summary>The categories the user does not qualify for on every record of the agency, as the bits the visibility check tests.</summary>
    public int UnqualifiedRestrictions => (int)(AllRestrictions & ~Qualifies);

    /// <summary>
    /// Of <paramref name="restrictions"/> (a record's flags), the categories the user does not qualify for by permission on a
    /// record of their agency owned by <paramref name="owningUnit"/> (null: no unit): those not held agency-wide, less those a
    /// unit or division grant covers there (PR 5, second part). Their part in the record (a grant, its access list) is the
    /// caller's to add. For a record not of the user's agency, or whose owning unit cannot be read, use
    /// <c>restrictions &amp; UnqualifiedRestrictions</c>: no unit grant covers it.
    /// </summary>
    public int UnqualifiedOn(int restrictions, Guid? owningUnit)
    {
        var lacking = restrictions & UnqualifiedRestrictions;
        if (lacking == 0 || !QualifiesByUnit)
            return lacking;
        if (owningUnit is not { } unit || UnitSubtree.Contains(unit))
            return lacking & ~(int)QualifiesInUnitSubtree;
        if (DivisionSubtree.Contains(unit))
            return lacking & ~(int)QualifiesInDivisionSubtree;
        return lacking;
    }

    /// <summary>
    /// The categories the user does not qualify for by permission on a case, whose restrictions (<paramref name="restrictions"/>)
    /// are its incident's: those lacking on the incident (<paramref name="lackingOnIncident"/>, as <see cref="UnqualifiedOn"/>
    /// gave them for the incident's owning unit, or agency-wide grants alone where that unit could not be read), less those a
    /// unit or division grant covers at the unit the case is assigned to (<paramref name="assignedUnit"/>; null, unassigned,
    /// adds nothing) (owner, 6 December 2026, 15:41 UTC). A category is lacking only when neither unit's grants cover it.
    /// </summary>
    public int UnqualifiedOnCase(int restrictions, int lackingOnIncident, Guid? assignedUnit)
        => lackingOnIncident == 0 || assignedUnit is not { } assigned
            ? lackingOnIncident
            : lackingOnIncident & UnqualifiedOn(restrictions, assigned);

    /// <summary>
    /// True when no restricted record is hidden from the user: they qualify for every category, a sealed record's among them,
    /// or the context has no restriction tables (design time, hand-built test contexts).
    /// </summary>
    public bool SeesEveryRestriction => RestrictedRecords is null || Grants is null || QualifiesForEveryRestriction;

    /// <summary>
    /// The units whose place on a record's access list lets the user see it (PR 4c): the units the user is assigned to
    /// today and every unit above them, since a unit on the list covers its members and the units beneath it. Worked out
    /// on first use only: a save's own steps take this snapshot inside their transaction, and the agency's structure is
    /// read with a context of its own, which must not wait on that transaction for nothing.
    /// </summary>
    public IReadOnlyList<Guid> CoveringUnitIds => _coveringUnits.Value;

    private readonly Lazy<IReadOnlyList<Guid>> _coveringUnits;

    private static readonly Lazy<IReadOnlyList<Guid>> NoUnits = new(() => []);

    /// <summary>The access-list entries of the context this snapshot was taken from; null for a context without them.</summary>
    public IQueryable<RecordAccessListEntry>? AccessLists { get; }

    /// <summary>
    /// True when the user holds the permission for every category, a sealed record's among them (only a custodian of records
    /// does), and may open a record held for a court order.
    /// </summary>
    public bool QualifiesForEveryRestriction => UnqualifiedRestrictions == 0;

    /// <summary>True when the user holds the permission for every category a person or the system marks a record with in ordinary use.</summary>
    public bool QualifiesForEveryCategory =>
        (UnqualifiedRestrictions & ~(int)(RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder)) == 0;

    /// <summary>
    /// The marks that hide a record from the user whatever part they took in it: <see cref="RecordRestrictions.HeldForCourtOrder"/>
    /// (roadmap 1.20, D29) for a user who may not open a held record, <see cref="RecordRestrictions.Nondisclosed"/> (3.3 D15)
    /// for one without its permission in an agency that keeps such records to its holders, and <see cref="RecordRestrictions.Sealed"/>
    /// (3.3 D18) for everyone but a custodian of records. 0 for a user none of them hides one from.
    /// </summary>
    public int HiddenWhateverTheirPart => UnqualifiedRestrictions & (int)WhateverTheirPart;

    /// <summary>True when a record held for a court order (roadmap 1.20, D29), a case or a name among them, is closed to the user.</summary>
    public bool HeldRecordsHidden => (UnqualifiedRestrictions & (int)RecordRestrictions.HeldForCourtOrder) != 0;

    /// <summary>True when a record a court sealed (roadmap 1.20; 3.3 D18) is closed to the user: they are no custodian of records.</summary>
    public bool SealedRecordsHidden => (UnqualifiedRestrictions & (int)RecordRestrictions.Sealed) != 0;

    /// <summary>
    /// True when no seal can close anything to the reader: nobody in particular reads, or the context has no such table (design time,
    /// hand-built test contexts). Never for a user: the custodian of records of one agency is not another's, so what the shared index
    /// took from a record another agency sealed is closed to them too (<see cref="AgencyScopeExtensions.SealsClosedTo"/>).
    /// </summary>
    public bool SeesEverySeal => _everything || RestrictedRecords is null;

    /// <summary>The restricted records of the context this snapshot was taken from; null for a context without them.</summary>
    public IQueryable<RestrictedRecord>? RestrictedRecords { get; }

    /// <summary>The access grants of the context this snapshot was taken from; null for a context without them.</summary>
    public IQueryable<RecordAccessGrant>? Grants { get; }

    /// <summary>
    /// The names every live record of which is closed to somebody, with their records (D15; 3.3 D18), of the context this snapshot
    /// was taken from; null for a context without them.
    /// </summary>
    public IQueryable<JuvenileOnlyNameRecord>? JuvenileOnlyNames { get; }

    /// <summary>
    /// True when the user qualifies for Juvenile on every record of the agency (<see cref="Permissions.RestrictedJuvenile"/>
    /// reaching agency-wide, <see cref="Qualifies"/>); a holder for some units only is decided record by record.
    /// </summary>
    public bool QualifiesForJuvenile => (Qualifies & RecordRestrictions.Juvenile) != 0;

    /// <summary>
    /// True when no name of the index can be hidden from the user by D15, which 3.3 D18 widened to every restriction: nobody in
    /// particular reads, or the context has no such names or restriction tables to decide with (design time, hand-built test
    /// contexts). Never for a user: a name that is only on another agency's sealed record is hidden from a custodian too.
    /// </summary>
    public bool SeesEveryName => _everything || JuvenileOnlyNames is null || RestrictedRecords is null || Grants is null;

    /// <summary>
    /// The marks that close a record's names (D15; 3.3 D18) to the user where they cannot open the record itself: the categories they do
    /// not qualify for agency-wide, and always Sealed, since the custodian of one agency is not another's. A name on a record of
    /// another agency, or of a type they do not read, that carries none of these stays visible, as the index is shared (D29).
    /// </summary>
    public int NameClosingRestrictions => UnqualifiedRestrictions | (int)RecordRestrictions.Sealed;

    /// <summary>
    /// This snapshot, checking restrictions against <paramref name="restrictedRecords"/> and <paramref name="grants"/>: the
    /// sets of the database context the queries run on, which must be the context that took the snapshot.
    /// </summary>
    public RecordAccess WithRestrictionSources(
        IQueryable<RestrictedRecord> restrictedRecords,
        IQueryable<RecordAccessGrant> grants,
        IQueryable<RecordAccessListEntry>? accessLists = null,
        IQueryable<JuvenileOnlyNameRecord>? juvenileOnlyNames = null,
        RecordUnitSources? recordUnits = null,
        FieldContactKeepingSources? fieldContactKeeping = null) =>
        new(AgencyId, UserId, CanReadIncidents, CanReadArrests, CanReadCitations, CanReadCases, CanReadNames, CanReadLocations,
            CanReadProtectionOrders, CanReadRelease, CanReadProperty, CanReadWarrants, CanReadSealedWarrants, CanReadCourtOrders,
            CanReadVehicles, CanReadCalls, CanReadFieldContacts, _deleted, _qualifies, restrictedRecords, grants, _coveringUnits, accessLists,
            juvenileOnlyNames,
            _readScopes, _scopeUnits, recordUnits, _scopeOf, _everything, _fieldContactCutoffs, fieldContactKeeping);

    /// <summary>
    /// This snapshot, with the agency's retention periods as its settings stand in the database now, not as they were read for everybody some
    /// minutes ago: what a disposal is decided by, since it cannot be undone (roadmap 1.17, D20).
    /// </summary>
    public RecordAccess WithFieldContactCutoffs(FieldContactCutoffs cutoffs) =>
        new(AgencyId, UserId, CanReadIncidents, CanReadArrests, CanReadCitations, CanReadCases, CanReadNames, CanReadLocations,
            CanReadProtectionOrders, CanReadRelease, CanReadProperty, CanReadWarrants, CanReadSealedWarrants, CanReadCourtOrders,
            CanReadVehicles, CanReadCalls, CanReadFieldContacts, _deleted, _qualifies, RestrictedRecords, Grants, _coveringUnits, AccessLists,
            JuvenileOnlyNames,
            _readScopes, _scopeUnits, RecordUnits, _scopeOf, _everything, new Lazy<FieldContactCutoffs>(cutoffs), FieldContactKeeping);

    /// <summary>The active agency; <see cref="Guid.Empty"/> matches no agency-owned record.</summary>
    public Guid AgencyId { get; }

    /// <summary>The signed-in user; <see cref="Guid.Empty"/> when there is none.</summary>
    public Guid UserId { get; }

    public bool CanReadIncidents { get; }
    public bool CanReadArrests { get; }
    public bool CanReadCitations { get; }
    public bool CanReadCases { get; }
    public bool CanReadNames { get; }
    public bool CanReadLocations { get; }

    /// <summary>The agency's protection orders (roadmap 1.18): the module switched on and <see cref="Permissions.ProtectionOrderRead"/> held.</summary>
    public bool CanReadProtectionOrders { get; }

    /// <summary>The agency's warrants (roadmap 1.16): the module switched on and <see cref="Permissions.WarrantRead"/> held.</summary>
    public bool CanReadWarrants { get; }

    /// <summary>Sealed warrants too (roadmap 1.16, D21): <see cref="Permissions.WarrantConfidential"/> held as well.</summary>
    public bool CanReadSealedWarrants { get; }

    /// <summary>The public information request log and release copies (roadmap 1.19, <see cref="Permissions.ReleaseRead"/>).</summary>
    public bool CanReadRelease { get; }

    /// <summary>The court order register (roadmap 1.20, <see cref="Permissions.CourtOrderRead"/>).</summary>
    public bool CanReadCourtOrders { get; }

    /// <summary>Property on reports (roadmap 1.10): <see cref="Permissions.PropertyRead"/> held.</summary>
    public bool CanReadProperty { get; }

    /// <summary>The vehicle index and vehicles on reports (roadmap 1.9): <see cref="Permissions.VehicleRead"/> held.</summary>
    public bool CanReadVehicles { get; }

    /// <summary>The calls for service dispatch sent (roadmap 1G.0, D11): the module switched on and <see cref="Permissions.CallRead"/> held.</summary>
    public bool CanReadCalls { get; }

    /// <summary>
    /// True when the user sees a record about a child that no unit owns (a call for service, 1G.0 D11): <see cref="Permissions.RestrictedJuvenile"/>
    /// at any scope, since a record of no unit is within every unit and division scope (D9).
    /// </summary>
    public bool QualifiesForUnownedJuvenile => ((Qualifies | QualifiesInUnitSubtree) & RecordRestrictions.Juvenile) != 0;

    /// <summary>
    /// The agency's field contacts (roadmap 1.17, D16): the module switched on and <see cref="Permissions.FieldContactRead"/>
    /// held. <c>records.read</c> is not enough.
    /// </summary>
    public bool CanReadFieldContacts { get; }

    /// <summary>Deleted incidents, and the cases on them (D30): <see cref="Permissions.IncidentDelete"/> with the read.</summary>
    public bool CanSeeDeletedIncidents => (_deleted & DeletedRecordTypes.Incidents) != 0;

    /// <summary>Deleted arrests (D30): <see cref="Permissions.ArrestDelete"/> with the read.</summary>
    public bool CanSeeDeletedArrests => (_deleted & DeletedRecordTypes.Arrests) != 0;

    /// <summary>Deleted citations (D30): <see cref="Permissions.CitationDelete"/> with the read.</summary>
    public bool CanSeeDeletedCitations => (_deleted & DeletedRecordTypes.Citations) != 0;

    /// <summary>Deleted narratives (D30): <see cref="Permissions.RecordsDelete"/>; the owner must still be readable (D5).</summary>
    public bool CanSeeDeletedNarratives => (_deleted & DeletedRecordTypes.Narratives) != 0;

    /// <summary>
    /// Removed attachments (roadmap 1.8, D8 and D27): <see cref="Permissions.RecordsDelete"/>, as a deleted narrative; the owner
    /// must still be readable, so a removed file is shown only beside a record its viewer may open ("Show removed").
    /// </summary>
    public bool CanSeeDeletedAttachments => (_deleted & DeletedRecordTypes.Attachments) != 0;

    /// <summary>Deleted names, jurisdiction-wide like the index (D29, D30): <see cref="Permissions.NameDelete"/> with the read.</summary>
    public bool CanSeeDeletedNames => (_deleted & DeletedRecordTypes.Names) != 0;

    /// <summary>Deleted locations, jurisdiction-wide (D29, D30): <see cref="Permissions.LocationDelete"/> with the read.</summary>
    public bool CanSeeDeletedLocations => (_deleted & DeletedRecordTypes.Locations) != 0;

    /// <summary>Deleted property items, jurisdiction-wide (D29, D30): <see cref="Permissions.PropertyDelete"/> with the read.</summary>
    public bool CanSeeDeletedPropertyItems => (_deleted & DeletedRecordTypes.PropertyItems) != 0;

    /// <summary>Deleted field contacts (D30; roadmap 1.17, D10): <see cref="Permissions.FieldContactDelete"/> with the read.</summary>
    public bool CanSeeDeletedFieldContacts => (_deleted & DeletedRecordTypes.FieldContacts) != 0;

    /// <summary>
    /// When the agency's field contacts pass their retention period (roadmap 1.17, D19): one past it that nothing keeps is on no list,
    /// search or page for anyone, whatever they hold (D17), but the retention queue (<c>AgencyScopeExtensions.ReadExpired</c>). Asked
    /// only when contacts are read.
    /// </summary>
    public FieldContactCutoffs FieldContactCutoffs => _fieldContactCutoffs.Value;

    /// <summary>
    /// Whether the user answers for the retention of the agency's field contacts (roadmap 1.17, D17): <see cref="Permissions.FieldContactManage"/>
    /// for the whole agency, the only scope a role may hold it at, beside the read. Only they are shown an expired contact.
    /// </summary>
    public bool ManagesFieldContactRetention =>
        CanReadFieldContacts && AgencyId != Guid.Empty && ScopeFor(Permissions.FieldContactManage) == PermissionScope.Agency;

    /// <summary>Where the holds and ties that keep a contact past its period are read; null outside a database context.</summary>
    public FieldContactKeepingSources? FieldContactKeeping { get; }

    /// <summary>Access as the user's permissions give it, asked through <paramref name="hasPermission"/>.</summary>
    /// <param name="coveringUnits">See <see cref="CoveringUnitIds"/>, asked for on first use; none when null or when it answers null.</param>
    /// <param name="scopeOf">
    /// The scope at which the user holds a permission (<c>ICurrentUserContext.ScopeOf</c>); every permission agency-wide when
    /// null, as before scopes.
    /// </param>
    /// <param name="scopeUnits">
    /// The agency's <c>OrganizationScope</c> and the user's unit and division subtrees, asked for only when a read or a
    /// restricted-access permission is held at unit or division scope. When null, or when it answers null, such a grant covers
    /// no unit: a read reaches only unowned records and those the user is assigned to, a restricted grant only unowned records
    /// (fails closed).
    /// </param>
    /// <param name="nondisclosureByPermissionOnly">
    /// Whether the agency's <c>NondisclosureAccess</c> is <c>PermissionOnly</c> (<see cref="IUserOrganization.NondisclosureByPermissionOnly"/>),
    /// asked on first use and only for a user without <see cref="Permissions.RestrictedNondisclosure"/>. When null, the setting is
    /// not known and such a record is closed to them (fails closed).
    /// </param>
    /// <param name="fieldContactCutoffs">
    /// When the agency's field contacts pass their retention period now (<see cref="IUserOrganization.FieldContactCutoffs"/>), asked for
    /// when contacts are first read. When null they are not known, and only a contact that a report or a court order keeps is read (fails closed).
    /// </param>
    public static RecordAccess For(
        Guid agencyId, Guid userId, Func<string, bool> hasPermission, Func<IReadOnlyCollection<Guid>?>? coveringUnits = null,
        Func<string, PermissionScope?>? scopeOf = null, Func<ScopeUnits?>? scopeUnits = null, Func<bool>? nondisclosureByPermissionOnly = null,
        Func<FieldContactCutoffs>? fieldContactCutoffs = null)
    {
        var incidents = hasPermission(Permissions.IncidentRead);
        var arrests = hasPermission(Permissions.ArrestRead);
        var citations = hasPermission(Permissions.CitationRead);
        var names = hasPermission(Permissions.NameRead);
        var locations = hasPermission(Permissions.LocationRead);
        var fieldContacts = hasPermission(Permissions.FieldContactRead);

        // A type's delete permission sees its deleted records (D30), only beside its read: deleting is not reading.
        var deleted = DeletedRecordTypes.None;
        if (incidents && hasPermission(Permissions.IncidentDelete)) deleted |= DeletedRecordTypes.Incidents;
        if (arrests && hasPermission(Permissions.ArrestDelete)) deleted |= DeletedRecordTypes.Arrests;
        if (citations && hasPermission(Permissions.CitationDelete)) deleted |= DeletedRecordTypes.Citations;
        if (hasPermission(Permissions.RecordsDelete)) deleted |= DeletedRecordTypes.Narratives | DeletedRecordTypes.Attachments;
        if (names && hasPermission(Permissions.NameDelete)) deleted |= DeletedRecordTypes.Names;
        if (locations && hasPermission(Permissions.LocationDelete)) deleted |= DeletedRecordTypes.Locations;
        if (hasPermission(Permissions.PropertyRead) && hasPermission(Permissions.PropertyDelete)) deleted |= DeletedRecordTypes.PropertyItems;
        if (fieldContacts && hasPermission(Permissions.FieldContactDelete)) deleted |= DeletedRecordTypes.FieldContacts;

        // Read scopes (PR 5). A type the user does not read is left agency-wide here: its read permission keeps them out.
        // A permission held by the first answer but with no scope by the second (the roles changed between the two) is
        // held at own scope: the narrowest, so a change caught half-way never reaches further than either answer.
        PermissionScope Held(string permission, bool isHeld)
            => !isHeld || scopeOf is null ? PermissionScope.Agency : scopeOf(permission) ?? PermissionScope.Own;

        // Restricted access (PR 5, second part): each category's permission at the scope it is held, or not held. Own and
        // assigned (only a scope caught half-way, as no role may hold one) qualify for nothing beyond the user's part in a
        // record, which their grants already let them see.
        var restrictedHeld = new[]
            {
                (Permissions.RestrictedJuvenile, RecordRestrictions.Juvenile),
                (Permissions.RestrictedSensitive, RecordRestrictions.Sensitive),
                (Permissions.RestrictedInternal, RecordRestrictions.Internal),
                // A record held for a court order (roadmap 1.20, D29) is for whoever can carry the order out.
                (Permissions.CourtOrderCarryOut, RecordRestrictions.HeldForCourtOrder),
                // A record under an order of nondisclosure (3.3 D15), where the agency's setting keeps it to the permission.
                (Permissions.RestrictedNondisclosure, RecordRestrictions.Nondisclosed),
                // A record a court sealed (3.3 D18): its custodian alone.
                (Permissions.RestrictedSealed, RecordRestrictions.Sealed),
            }
            .Where(c => hasPermission(c.Item1))
            .Select(c => (Category: c.Item2, Scope: Held(c.Item1, true)))
            .ToList();
        var cases = incidents && hasPermission(Permissions.CaseRead);
        var heldScopes = new ReadScopes(
            Held(Permissions.IncidentRead, incidents),
            Held(Permissions.ArrestRead, arrests),
            Held(Permissions.CitationRead, citations),
            Held(Permissions.CaseRead, cases),
            Held(Permissions.FieldContactRead, fieldContacts));
        var units = new Lazy<ScopeUnits>(() => scopeUnits?.Invoke() ?? ScopeUnits.Unknown);
        // Unit and division reach agency-wide until the agency organises access by unit (D8); the agency's setting is read
        // only for a user who holds a read at one of them.
        PermissionScope Effective(PermissionScope scope)
            => scope is PermissionScope.Unit or PermissionScope.Division && !units.Value.ByUnit ? PermissionScope.Agency : scope;
        var readScopes = heldScopes == ReadScopes.AgencyWide
            ? AgencyWideScopes
            : new Lazy<ReadScopes>(() => new ReadScopes(
                Effective(heldScopes.Incident), Effective(heldScopes.Arrest), Effective(heldScopes.Citation), Effective(heldScopes.Case),
                Effective(heldScopes.FieldContact)));

        // Agency-wide restricted grants decide alone; the agency's setting is read only for a user who holds one at unit or
        // division scope, as for reads.
        RestrictedQualification Qualification(Func<PermissionScope, PermissionScope> effective)
        {
            var agency = RecordRestrictions.None;
            var unitSubtree = RecordRestrictions.None;
            var divisionSubtree = RecordRestrictions.None;
            foreach (var (category, held) in restrictedHeld)
            {
                switch (effective(held))
                {
                    case PermissionScope.Agency:
                        agency |= category;
                        break;
                    case PermissionScope.Division:
                        divisionSubtree |= category;
                        unitSubtree |= category; // the unit subtree lies inside the division subtree
                        break;
                    case PermissionScope.Unit:
                        unitSubtree |= category;
                        break;
                }
            }
            // Without the permission, everyone who reads the record qualifies while the agency's setting leaves it open to them.
            if (!agency.HasFlag(RecordRestrictions.Nondisclosed) && nondisclosureByPermissionOnly?.Invoke() == false)
                agency |= RecordRestrictions.Nondisclosed;
            return new RestrictedQualification(agency, unitSubtree, divisionSubtree);
        }
        var agencyWideOnly = restrictedHeld.All(c => c.Scope == PermissionScope.Agency);
        var qualifies = new Lazy<RestrictedQualification>(() => Qualification(agencyWideOnly ? scope => scope : Effective));

        return new RecordAccess(
            agencyId,
            userId,
            incidents,
            arrests,
            citations,
            cases,
            names,
            locations,
            hasPermission(Permissions.ProtectionOrderRead),
            hasPermission(Permissions.ReleaseRead),
            hasPermission(Permissions.PropertyRead),
            hasPermission(Permissions.WarrantRead),
            hasPermission(Permissions.WarrantConfidential),
            hasPermission(Permissions.CourtOrderRead),
            hasPermission(Permissions.VehicleRead),
            hasPermission(Permissions.CallRead),
            fieldContacts,
            deleted,
            qualifies,
            coveringUnits: coveringUnits is null ? null : new Lazy<IReadOnlyList<Guid>>(() => coveringUnits() is { } covering ? [.. covering] : []),
            readScopes: readScopes,
            scopeUnits: units,
            // Any permission's scope, for the checks a command's own permission takes (PR 5, third part); as Held above.
            scopeOf: permission => hasPermission(permission) ? Held(permission, true) : null,
            fieldContactCutoffs: fieldContactCutoffs is null ? null : new Lazy<FieldContactCutoffs>(fieldContactCutoffs));
    }

    /// <summary>
    /// Every record type of <paramref name="agencyId"/>, deleted and restricted ones included: what a context with no
    /// user-aware access sees (design time, tests that build a context by hand). The request guard still refuses a user
    /// without the permission.
    /// </summary>
    public static RecordAccess AllOf(Guid agencyId, Guid userId = default) =>
        new(agencyId, userId, true, true, true, true, true, true, true, true, true, true, true, true, true, true, true, DeletedRecordTypes.All,
            QualifiesEverywhere, everything: true, fieldContactCutoffs: NoCutoffs);

    /// <summary>
    /// True when the user can read records of <paramref name="ownerType"/>, one of the owner types narratives,
    /// mugshots, involvements and attachments hang off (<c>Incident</c>, <c>Arrest</c>, <c>Citation</c>, <c>Case</c>,
    /// <c>Name</c>, ...). False for an owner type it does not know.
    /// </summary>
    public bool CanReadOwner(string? ownerType) => ownerType switch
    {
        "Incident" => CanReadIncidents,
        "Arrest" => CanReadArrests,
        "Citation" => CanReadCitations,
        // A case is the follow-up of an incident: case.read with incident.read (roadmap 1.8, D10).
        CaseRecordType => CanReadCases,
        "Name" => CanReadNames,
        "Location" => CanReadLocations,
        "Property" => CanReadProperty,
        "Vehicle" => CanReadVehicles,
        RestrictableRecordTypes.FieldContact => CanReadFieldContacts,
        _ => false,
    };

    /// <summary>
    /// True when the user may see a deleted record of <paramref name="ownerType"/> (D30): one of the owner types
    /// narratives, mugshots, involvements, attachments and charge links hang off. False for a type it does not know.
    /// </summary>
    public bool CanSeeDeletedOwner(string? ownerType) => ownerType switch
    {
        "Incident" => CanSeeDeletedIncidents,
        // A case is never deleted on its own: it follows its incident (roadmap 1.8, D10; CaseVisibility).
        CaseRecordType => CanSeeDeletedIncidents,
        "Arrest" => CanSeeDeletedArrests,
        "Citation" => CanSeeDeletedCitations,
        "Name" => CanSeeDeletedNames,
        "Location" => CanSeeDeletedLocations,
        "Property" => CanSeeDeletedPropertyItems,
        RestrictableRecordTypes.FieldContact => CanSeeDeletedFieldContacts,
        _ => false,
    };

    /// <summary>
    /// The report types (incident, arrest, citation: what a narrative, mugshot or involvement hangs off) the user can read, for
    /// an <c>IN</c> list in SQL. Every restrictable type, field contacts included, is <see cref="ReadableRestrictableTypes"/>.
    /// </summary>
    public IReadOnlyList<string> ReadableReportTypes
    {
        get
        {
            var types = new List<string>(3);
            if (CanReadIncidents) types.Add("Incident");
            if (CanReadArrests) types.Add("Arrest");
            if (CanReadCitations) types.Add("Citation");
            return types;
        }
    }

    /// <summary>
    /// The restrictable record types (<see cref="RestrictableRecordTypes.All"/>) the user can read, for an <c>IN</c> list in SQL:
    /// what a record that names a juvenile (D15) or carries a restriction may be. Wider than <see cref="ReadableReportTypes"/>
    /// by the field contact (roadmap 1.17, D18), which no narrative, mugshot or involvement hangs off.
    /// </summary>
    public IReadOnlyList<string> ReadableRestrictableTypes => [.. RestrictableRecordTypes.All.Where(CanReadOwner)];

    /// <summary>The restrictable record types whose deleted records the user may see (D30), for an <c>IN</c> list in SQL.</summary>
    public IReadOnlyList<string> DeletedRestrictableTypesSeen => [.. RestrictableRecordTypes.All.Where(CanSeeDeletedOwner)];

    /// <summary>
    /// The types of record by which the user finds a name that is closed to others (D15), for an <c>IN</c> list in SQL: those they read, and the name itself, where it
    /// stays closed once the record that closed it is gone (<see cref="RestrictedRecord.NameStillClosed"/>). Whoever of the agency qualifies for the marks it carries
    /// finds it by that, as by the record: a custodian of records, somebody on a sealed record that a court order destroyed since (roadmap 1.20 PR 7b-4).
    /// </summary>
    public IReadOnlyList<string> NameOpeningTypes => [.. ReadableRestrictableTypes, CourtOrders.NameRecord];

    /// <summary>Those of <see cref="NameOpeningTypes"/> by whose deleted records the user finds one (D30). The name's own row is kept as one of a record that is gone.</summary>
    public IReadOnlyList<string> DeletedNameOpeningTypes => [.. DeletedRestrictableTypesSeen, CourtOrders.NameRecord];

    [Flags]
    private enum DeletedRecordTypes
    {
        None = 0,
        Incidents = 1,
        Arrests = 2,
        Citations = 4,
        Narratives = 8,
        Names = 16,
        Locations = 32,
        PropertyItems = 64,
        Attachments = 128,
        FieldContacts = 256,
        All = Incidents | Arrests | Citations | Narratives | Names | Locations | PropertyItems | Attachments | FieldContacts,
    }
}

/// <summary>
/// The scope at which a user reads each record type (roadmap 1.3, PR 5), as it applies in the agency: unit and division only
/// where the agency's <c>OrganizationScope</c> is <c>Units</c>.
/// </summary>
public sealed record ReadScopes(
    PermissionScope Incident, PermissionScope Arrest, PermissionScope Citation, PermissionScope Case, PermissionScope FieldContact)
{
    /// <summary>Every type read agency-wide: what every user had before scopes.</summary>
    public static readonly ReadScopes AgencyWide =
        new(PermissionScope.Agency, PermissionScope.Agency, PermissionScope.Agency, PermissionScope.Agency, PermissionScope.Agency);
}

/// <summary>
/// The restriction categories a user qualifies for by permission (roadmap 1.3, PR 5, second part), as they apply in the
/// agency: on every record (<paramref name="Agency"/>), and beyond those on the records owned by a unit in their unit subtree
/// (<paramref name="UnitSubtree"/>: held at unit or division scope) or their division subtree (<paramref name="DivisionSubtree"/>:
/// held at division scope), or by no unit.
/// </summary>
public sealed record RestrictedQualification(RecordRestrictions Agency, RecordRestrictions UnitSubtree, RecordRestrictions DivisionSubtree);

/// <summary>
/// What unit and division scope cover for a user (roadmap 1.3, PR 5): whether the agency organises access by unit
/// (<c>OrganizationScope</c> = <c>Units</c>, D8), and the user's unit subtree and division subtree today.
/// </summary>
public sealed record ScopeUnits(bool ByUnit, IReadOnlyList<Guid> UnitSubtree, IReadOnlyList<Guid> DivisionSubtree)
{
    /// <summary>No structure to read (no user, no agency): unit and division scope reach agency-wide, as by default.</summary>
    public static readonly ScopeUnits None = new(false, [], []);

    /// <summary>The structure could not be read: unit and division scope cover no unit (fails closed).</summary>
    public static readonly ScopeUnits Unknown = new(true, [], []);
}

/// <summary>
/// The read models of the context an access was taken from, in which a scope looks up the unit that owns an incident,
/// arrest, citation or field contact when the row being filtered does not carry it (roadmap 1.3, PR 5).
/// </summary>
public sealed record RecordUnitSources(
    IQueryable<IncidentReadModel> Incidents,
    IQueryable<ArrestReadModel> Arrests,
    IQueryable<CitationReadModel> Citations,
    IQueryable<FieldContactReadModel> FieldContacts);

/// <summary>
/// What keeps a field contact past its retention period (roadmap 1.17, D19), in the context an access was taken from: the holds
/// placed on contacts, and the contacts tied to a report that is not deleted.
/// </summary>
public sealed record FieldContactKeepingSources(IQueryable<FieldContactHold> Holds, IQueryable<FieldContactLiveLink> LiveLinks);

/// <summary>Supplies the current user's <see cref="RecordAccess"/> to the database context.</summary>
public interface IRecordAccessContext
{
    /// <summary>The current user's access now; computed on each read, so a role or module change applies at once.</summary>
    RecordAccess Current { get; }
}
