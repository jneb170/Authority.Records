namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The default role set: which permissions each role holds until an agency changes it (roadmap 1.3), and at what scope. The
/// thirteen agency roles are 1.3 PR 6's (<c>Documents/specs/1.3-permissions-remaining.md</c>, "Default roles"), with what
/// later tracks added to each. Each agency may then change any role but <see cref="RoleNames.Super"/>: its changes are
/// stored per agency and applied by <see cref="IAgencyRolePermissions"/>, and a role it never changed, or reset, follows
/// this map. An agency that had data before PR 6 keeps its roles on their legacy basis (D26, <see cref="Legacy"/>).
/// </summary>
/// <remarks>
/// <c>RequestRolesBaseline.tsv</c> records, for each request, the roles that hold its permission by default and the scope
/// of each that is narrower than agency, so a change here is a visible edit to that file.
/// </remarks>
public static partial class RolePermissions
{
    private static readonly string[] Reads =
    [
        Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.NameRead,
        Permissions.LocationRead, Permissions.PropertyRead, Permissions.VehicleRead, Permissions.ProtectionOrderRead, Permissions.WarrantRead, Permissions.RecordsRead, Permissions.CaseRead, Permissions.ChargeRead,
        Permissions.PicklistRead, Permissions.ConfigRead, Permissions.RecordsPrint,
    ];

    /// <summary>
    /// What a dispatcher reads (1.3 PR 6): the shared indices, warrants and orders on a person, mugshots on names
    /// (<c>records.read</c>) and reference data, but no incident, arrest, citation or case, whose narratives and the like need
    /// their owner's read permission (D5).
    /// </summary>
    private static readonly string[] IndexReads =
    [
        Permissions.NameRead, Permissions.LocationRead, Permissions.PropertyRead, Permissions.VehicleRead, Permissions.ProtectionOrderRead,
        Permissions.WarrantRead, Permissions.RecordsRead, Permissions.ChargeRead, Permissions.PicklistRead, Permissions.ConfigRead,
        Permissions.RecordsPrint,
    ];

    /// <summary>The writes on the shared indices and on what hangs off any record, and serving orders and warrants.</summary>
    private static readonly string[] IndexWrites =
    [
        Permissions.NameWrite, Permissions.LocationWrite, Permissions.PropertyWrite, Permissions.VehicleWrite, Permissions.ProtectionOrderServe,
        Permissions.WarrantServe, Permissions.RecordsWrite,
    ];

    private static readonly string[] Writes =
    [
        Permissions.IncidentWrite, Permissions.ArrestWrite, Permissions.CitationWrite, .. IndexWrites,
    ];

    /// <summary>Supervisory acts on records and the agency set-up supervisors share with administrators.</summary>
    private static readonly string[] Supervision =
    [
        Permissions.IncidentDelete, Permissions.IncidentReopen, Permissions.IncidentArchive, Permissions.IncidentVoid,
        Permissions.IncidentApprove, Permissions.IncidentClear, Permissions.NibrsReport,
        Permissions.ArrestDelete, Permissions.ArrestApprove, Permissions.CitationDelete, Permissions.NameDelete, Permissions.LocationDelete,
        Permissions.PropertyDelete, Permissions.VehicleDelete, Permissions.VehicleSupervise, Permissions.ProtectionOrderDelete, Permissions.WarrantDelete, Permissions.RecordsDelete, Permissions.ChargeSeed, Permissions.AdminPicklists,
        // Moving a record to another unit (1.3, D38): supervisory once scopes apply, so not an officer's.
        Permissions.RecordsRoute,
    ];

    /// <summary>The warrants desk (roadmap 1.16, D23): entering, closing, recalling and validating warrants.</summary>
    private static readonly string[] WarrantDesk =
    [
        Permissions.WarrantWrite, Permissions.WarrantRecall, Permissions.WarrantValidate,
    ];

    /// <summary>
    /// Running and building reports (roadmap 1.21 and 1.28, D27): every role that reads records runs them; Admin, Command,
    /// Supervisor, Records, the records supervisor and Analyst build them. Officer-level measures and public outputs are
    /// restricted access, given role by role below.
    /// </summary>
    private static readonly string[] ReportRunning = [Permissions.ReportsRun];

    private static readonly string[] ReportBuilding = [Permissions.ReportsRun, Permissions.ReportsBuild];

    /// <summary>
    /// Evidence an officer, investigator or clerk takes in (roadmap 1.11, D23 and its "Permissions, scopes and visibility"):
    /// seeing it, submitting it, and handing over, returning and confirming what they hold.
    /// </summary>
    private static readonly string[] EvidenceIntake = [Permissions.EvidenceRead, Permissions.EvidenceIntake];

    /// <summary>
    /// The second person over the property room (roadmap 1.11, D15 and D23): holds and the approval of a disposition, kept
    /// apart from custody so the person who moves an item never approves its disposal.
    /// </summary>
    private static readonly string[] EvidenceOversight = [Permissions.EvidenceRead, Permissions.EvidenceHold, Permissions.EvidenceApproveDisposition];

    /// <summary>
    /// The interface engine's connections, monitor and ledger as those who oversee them read them (roadmap 1G.0, D35): no
    /// set-up, no keys, no content.
    /// </summary>
    private static readonly string[] InterfaceOversight = [Permissions.InterfaceRead, Permissions.InterfaceAudit];

    /// <summary>
    /// Everything of the interface engine but a call's remarks (roadmap 1G.0, D35), which are restricted access: the agency
    /// administrator's.
    /// </summary>
    private static readonly string[] InterfaceAdministration =
    [
        Permissions.InterfaceRead, Permissions.InterfaceConfigure, Permissions.InterfaceActivate, Permissions.InterfaceKeys,
        Permissions.InterfaceReview, Permissions.InterfaceReplay, Permissions.InterfaceContent, Permissions.InterfaceAudit,
        Permissions.CallRead,
    ];

    /// <summary>
    /// Recording field contacts (roadmap 1.17, D16). <c>fieldcontact.read</c> is given role by role and is not one of
    /// <see cref="Reads"/>: a dispatcher, an evidence technician, internal affairs and an auditor have no investigative use
    /// for who officers spoke to (need to know).
    /// </summary>
    private static readonly string[] FieldContactWork = [Permissions.FieldContactRead, Permissions.FieldContactWrite];

    /// <summary>Reviewing field contacts, and deleting those entered in error (roadmap 1.17, D10, D11).</summary>
    private static readonly string[] FieldContactOversight = [Permissions.FieldContactReview, Permissions.FieldContactDelete];

    /// <summary>
    /// Seeing where a record stands on the retention schedule and holding it (roadmap 1.20R, D24): whoever may know of a claim, a request or
    /// an inquiry that must keep a record.
    /// </summary>
    private static readonly string[] RetentionHolding = [Permissions.RetentionRead, Permissions.RetentionHold];

    private static readonly string[] Administration =
    [
        Permissions.AdminCharges, Permissions.AdminCodeTables, Permissions.AdminConfig, Permissions.AdminNameIndex,
        Permissions.AdminMaintenance, Permissions.AdminUsers, Permissions.AdminAgencies, Permissions.AdminRoles,
        Permissions.AdminOrg, Permissions.AdminGeofile, Permissions.AuditRead,
        // Managing the audit log (roadmap 1.4, D20): the agency administrator only, not Command, who reads the log.
        Permissions.AuditManage,
    ];

    /// <summary>The records clerk's work (roadmap 1.9, 1.19, 1.20 and the rest): the records supervisor holds it too.</summary>
    private static readonly string[] RecordsWork =
    [
        .. Reads, .. Writes, Permissions.NameMerge, Permissions.IncidentClear, Permissions.NibrsReport, Permissions.RecordsExport,
        Permissions.RecordsRoute,
        // Correcting a report's incident number (the owner's ruling of 14 December 2026): the records unit fixes the numbers
        // the state rejects. Admin holds it too; no other role by default.
        Permissions.IncidentCorrectNumber,
        // Records' own check of approved reports (post-MVP item 14): the records unit's alone, restricted access, so Admin
        // does not hold it by default. It does nothing until the agency switches the check on.
        Permissions.IncidentRecordsCheck,
        // The monthly NIBRS submission (roadmap 1.15, D23; the owner's decision 1 of 6 December 2026): the records unit's
        // alone, restricted access, kept apart from administration as release.issue is.
        Permissions.NibrsSubmit,
        // Records processes vehicle releases (roadmap 1.9, D8) and records releases (roadmap 1.19).
        Permissions.VehicleSupervise, Permissions.ProtectionOrderWrite, Permissions.ProtectionOrderConfidential,
        .. WarrantDesk, Permissions.WarrantConfidential,
        Permissions.RecordsPseudonym, Permissions.ReleaseRead, Permissions.ReleaseWrite, Permissions.ReleasePrepare, Permissions.ReleaseIssue,
        // The records unit answers for what a court keeps from the public (3.3 D15), and prepares the copies that must leave it out.
        Permissions.RestrictedJuvenile, Permissions.RestrictedNondisclosure,
        // Court orders are the records unit's work (roadmap 1.20); nobody else holds them by default.
        Permissions.CourtOrderRead, Permissions.CourtOrderWrite, Permissions.CourtOrderConfirm, Permissions.CourtOrderCarryOut,
        // The records unit proposes a scheduled destruction and carries it out (roadmap 1.20R, D24); the records management officer, a
        // person the agency names, approves it.
        .. RetentionHolding, Permissions.RetentionWrite, Permissions.RetentionCarryOut,
        .. ReportBuilding,
        // Records staff take evidence in as officers do; the custodian is the evidence technician (roadmap 1.11; the owner's
        // decision 8 of 6 December 2026 made Records the custodian only until 1.3 PR 6 added that role).
        .. EvidenceIntake,
        // The interface engine (roadmap 1G.0, D35): the records unit works the review queue of what other systems sent, and
        // reads the calls for service with their remarks and callers.
        Permissions.InterfaceReview, Permissions.CallRead, Permissions.CallRemarks,
        // Field contacts (roadmap 1.17, D16): recorded for officers, and their holds and disposal, a records duty.
        .. FieldContactWork, Permissions.FieldContactManage,
        .. LookupWork,
    ];

    /// <summary>
    /// Asking the state and national files and keeping an answer (roadmap 1G.1, D6; the owner's ruling 5 of 27 December 2026, with the
    /// investigations supervisor and the evidence technician by its question 9). Who asks also needs an operator record (D7).
    /// </summary>
    private static string[] LookupWork => [Permissions.LookupRun, Permissions.LookupFile, Permissions.LookupAnswers];

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> ByRole =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [RoleNames.Super] = Set(Permissions.SuperAuditRead, Permissions.SuperAuditManage, Permissions.SuperJurisdictions),
            // Every agency permission another default role holds, but the restricted-access ones (RestrictedAccess): the
            // agency administrator gives users their roles, and may give only what they hold (D37; 1.3R's owner decision 10
            // keeps this, where the 1.3 table had given Admin no records). So it sees juvenile and sensitive records only
            // where it took part in them (D16, D27); an agency that wants its administrators to see them adds the permission
            // on its Roles page.
            [RoleNames.Admin] = Set([.. Reads, .. Writes, .. Supervision, Permissions.CaseSupervise, .. Administration, Permissions.NameMerge, Permissions.CaseWork, Permissions.RecordsExport,
                Permissions.IncidentCorrectNumber,
                Permissions.ProtectionOrderWrite, .. WarrantDesk, Permissions.RecordsPseudonym, Permissions.ReleaseRead, Permissions.ReleaseWrite,
                .. ReportBuilding,
                // State and national lookups (roadmap 1G.1, D6): their settings, and neither a lookup nor who made one.
                Permissions.LookupConfigure,
                // Evidence (roadmap 1.11, D23): the locations and settings, and what other roles hold that is not restricted
                // access; custody, approval and holds are restricted access, so an administrator who can create accounts
                // never holds the powers the separation rules split (D15).
                .. EvidenceIntake, Permissions.EvidenceAudit, Permissions.EvidenceManage,
                // The interface engine (roadmap 1G.0, D35): set-up, activation, keys, replay and content are the
                // administrator's; a call's remarks are restricted access.
                .. InterfaceAdministration,
                // Records retention (roadmap 1.20R, D24): approving and carrying out a destruction are restricted access.
                .. RetentionHolding, Permissions.RetentionWrite,
                .. FieldContactWork, .. FieldContactOversight, Permissions.FieldContactManage]),
            // Command prepares and issues the outputs that leave the agency (1.21, D27 and the owner's ruling on open
            // question 2), since it already holds both restricted-record permissions they need.
            [RoleNames.Command] = Set([.. Reads, Permissions.AuditRead, Permissions.RecordsExport, Permissions.ReleaseRead,
                Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive,
                // Internal records (PR 4c): Command sees them, the narrowest role that oversees the whole agency, and changes
                // nothing, so it holds no record.restrict (the owner's ruling of 6 December 2026): lifting Internal is the
                // internal affairs role's, which holds both.
                Permissions.RestrictedInternal,
                .. ReportBuilding, Permissions.ReportsOfficer, Permissions.ReportsPublic,
                // Oversight of the property room (roadmap 1.11, D23): holds, approving dispositions, and audits.
                .. EvidenceOversight, Permissions.EvidenceAudit,
                // The interface engine (roadmap 1G.0, D35): connections, the monitor and what left the agency, and the calls.
                .. InterfaceOversight, Permissions.CallRead, Permissions.FieldContactRead, .. RetentionHolding,
                // Who asked the state and national files about whom, and the answers kept with records (roadmap 1G.1, D6): Command asks nothing.
                Permissions.LookupAnswers, Permissions.LookupAudit]),
            // Cases are screened, assigned and supervised by the investigations supervisor (PR 6): a patrol supervisor works
            // the cases they are assigned to.
            [RoleNames.Supervisor] = Set([.. Reads, .. Writes, .. Supervision, Permissions.NameMerge, Permissions.CaseWork, Permissions.RecordsExport,
                Permissions.ProtectionOrderWrite, .. WarrantDesk, Permissions.RecordsPseudonym, Permissions.ReleaseRead, Permissions.ReleaseWrite,
                Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive,
                // Marking a record Sensitive or Internal is a supervisor's call (1.3 PR 4c), restricted access (D27).
                Permissions.RecordRestrict,
                .. ReportBuilding, Permissions.ReportsOfficer,
                // Evidence (roadmap 1.11, D23): an officer's intake, and the second person who places holds and approves a
                // disposition.
                .. EvidenceIntake, .. EvidenceOversight,
                // The interface engine (roadmap 1G.0, D35): the review queue, and the calls with their remarks.
                Permissions.InterfaceReview, Permissions.CallRead, Permissions.CallRemarks,
                .. RetentionHolding,
                .. FieldContactWork, .. FieldContactOversight,
                .. LookupWork, Permissions.LookupDisseminate]),
            // The calls for service (roadmap 1G.0, D35): an officer starts a report from one; an investigator reads its remarks.
            [RoleNames.Officer] = Set([.. Reads, .. Writes, Permissions.CaseWork, .. ReportRunning, .. EvidenceIntake, Permissions.CallRead, .. FieldContactWork, .. LookupWork]),
            [RoleNames.Investigator] = Set([.. Reads, .. Writes, Permissions.CaseWork, Permissions.RecordsPseudonym, .. ReportRunning, .. EvidenceIntake,
                Permissions.CallRead, Permissions.CallRemarks, .. FieldContactWork, .. LookupWork]),
            // Evidence and field contacts as the investigators it supervises hold them (roadmap 1.11: its table names the investigator's grants, and a
            // role 1.3 PR 6 added gets what its kind of work implies).
            [RoleNames.InvestigationsSupervisor] = Set([.. Reads, .. IndexWrites, Permissions.CaseWork, Permissions.CaseSupervise,
                Permissions.RecordsPseudonym, Permissions.RestrictedJuvenile, .. ReportRunning, .. EvidenceIntake, .. FieldContactWork,
                .. LookupWork, Permissions.LookupDisseminate]),
            [RoleNames.Records] = Set(RecordsWork),
            // The records clerk's work, plus deleting and restoring incidents, arrests and citations, and the restricted records a
            // court order can reach: a court order's candidates that are sensitive or internal records of another person must
            // be decided by someone who can open them (3.3 Q11, the owner's ruling of 6 December 2026). No record.restrict: the
            // owner's ruling of the same day keeps marking records to the patrol supervisor and internal affairs.
            // Holds and the approval of a disposition too (roadmap 1.11, D23): the second person over evidence the records unit
            // takes in.
            [RoleNames.RecordsSupervisor] = Set([.. RecordsWork, Permissions.RestrictedSensitive, Permissions.RestrictedInternal,
                Permissions.IncidentDelete, Permissions.ArrestDelete, Permissions.CitationDelete, .. EvidenceOversight,
                // The interface engine (roadmap 1G.0, D35): the records supervisor also reads connections, the monitor and
                // what left the agency.
                .. InterfaceOversight,
                // The agency's coordinator for the state's system is normally in the records unit (roadmap 1G.1, D6, D7): the operators, the log and the settings.
                Permissions.LookupDisseminate, Permissions.LookupAudit, Permissions.LookupOperators, Permissions.LookupConfigure]),
            // The property room's custodian (roadmap 1.11, D23; its spec's "Permissions, scopes and visibility"): intake,
            // custody and the storage locations and settings. No approval or holds: the separation rules keep those apart
            // from custody (D15).
            [RoleNames.EvidenceTechnician] = Set([.. Reads, .. ReportRunning, .. EvidenceIntake, Permissions.EvidenceCustody, Permissions.EvidenceManage,
                .. LookupWork]),
            // Holds both record.restrict and restricted.internal, so someone can lift Internal from a record (the owner's
            // ruling of 6 December 2026, 15:36 UTC), and restricted.sensitive, so it can also lift Sensitive and mark Internal
            // on a record already Sensitive, since a change of restrictions needs every one the record carries (the owner's
            // decision of 8 December 2026).
            [RoleNames.InternalAffairs] = Set([.. Reads, Permissions.RecordsWrite, Permissions.IncidentWrite,
                Permissions.RestrictedSensitive, Permissions.RestrictedInternal, Permissions.RecordRestrict, .. ReportRunning]),
            // Dispatchers take a court's recall at any hour (roadmap 1.16, D23).
            [RoleNames.Dispatcher] = Set([.. IndexReads, Permissions.WarrantRecall, Permissions.CallRead, Permissions.LookupRun]),
            [RoleNames.Analyst] = Set([.. Reads, Permissions.RecordsExport, .. ReportBuilding, Permissions.CallRead, Permissions.FieldContactRead]),
            // The audit log, and what it needs to read its codes and settings; no record (1.3 PR 6). Evidence audits (roadmap
            // 1.11, D19 and D23), whose conductor must have moved none of the items counted.
            [RoleNames.Auditor] = Set([Permissions.AuditRead, Permissions.PicklistRead, Permissions.ConfigRead,
                Permissions.EvidenceRead, Permissions.EvidenceAudit,
                // What left the agency through its interfaces, and what was held back (roadmap 1G.0, D35).
                .. InterfaceOversight,
                // Who asked the state and national files about whom (roadmap 1G.1, D18).
                Permissions.LookupAudit]),
            // The custodian of records (roadmap 1.20; 3.3 D18): opens what a court sealed, and works the orders that seal it. No
            // record type's read: a custodian holds a role that reads records as well, normally Records.
            [RoleNames.CustodianOfRecords] = Set(Permissions.RestrictedSealed,
                Permissions.CourtOrderRead, Permissions.CourtOrderWrite, Permissions.CourtOrderConfirm, Permissions.CourtOrderCarryOut),
            // The records management officer (roadmap 1.20R, D24): decides how long records are kept and approves a destruction, which the
            // records unit proposes and carries out. No record type's read and no settings: the officer holds a role with those as well.
            [RoleNames.RecordsManagementOfficer] = Set([.. RetentionHolding, Permissions.RetentionApprove]),
        };

    /// <summary>
    /// The default grants held at a scope narrower than agency (1.3 PR 6, the table in "Default roles"). Unit and division
    /// scope reach as far as agency until an agency sets <c>OrganizationScope</c> to <c>Units</c> (D8); own and assigned
    /// apply whatever the setting.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, PermissionScope>> NarrowerByRole =
        new Dictionary<string, IReadOnlyDictionary<string, PermissionScope>>(StringComparer.Ordinal)
        {
            // Incidents, arrests and citations and their supervisory acts, deleting what hangs off them, routing, marking
            // and the restricted records of the supervisor's unit; the cases they are assigned to.
            [RoleNames.Supervisor] = Scoped(PermissionScope.Unit,
                    Permissions.IncidentWrite, Permissions.ArrestWrite, Permissions.CitationWrite,
                    Permissions.IncidentDelete, Permissions.IncidentReopen, Permissions.IncidentArchive, Permissions.IncidentVoid,
                    Permissions.IncidentApprove, Permissions.IncidentClear, Permissions.ArrestDelete, Permissions.ArrestApprove,
                    Permissions.CitationDelete, Permissions.RecordsDelete, Permissions.RecordsRoute,
                    Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive, Permissions.RecordRestrict)
                .With(Permissions.CaseWork, PermissionScope.Assigned),
            // The reports, arrests and citations the officer wrote; the cases they are assigned to; the evidence they submitted,
            // hold, or must receive or confirm (roadmap 1.11, D23).
            [RoleNames.Officer] = Scoped(PermissionScope.Own, Permissions.IncidentWrite, Permissions.ArrestWrite, Permissions.CitationWrite,
                    Permissions.EvidenceRead)
                .With(Permissions.CaseWork, PermissionScope.Assigned),
            // The incidents, arrests and citations they wrote or are assigned to through a case (a case's investigator and its
            // task assignees hold a grant on the arrests and citations linked to its incident), so the investigator assigned
            // the case records the arrest that clears it (the owner's decision of 8 December 2026).
            [RoleNames.Investigator] = Scoped(PermissionScope.Assigned,
                    Permissions.IncidentWrite, Permissions.ArrestWrite, Permissions.CitationWrite)
                .With(Permissions.CaseWork, PermissionScope.Assigned),
            [RoleNames.InvestigationsSupervisor] = Scoped(PermissionScope.Unit,
                Permissions.CaseWork, Permissions.CaseSupervise, Permissions.RestrictedJuvenile),
            [RoleNames.InternalAffairs] = Scoped(PermissionScope.Own, Permissions.IncidentWrite),
        };

    /// <summary>
    /// Permissions a role keeps whatever the agency chooses, so the agency can always manage its users and roles:
    /// the agency administrator always holds <see cref="Permissions.AdminUsers"/> and <see cref="Permissions.AdminRoles"/>, with
    /// <see cref="Permissions.ConfigRead"/>, which the second needs (<see cref="PermissionCatalog.Requires"/>), and the
    /// custodian of records always <see cref="Permissions.RestrictedSealed"/>: without it nobody could open a sealed record or lift
    /// its seal (3.3 D18).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> LockedByRole =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [RoleNames.Admin] = Set(Permissions.AdminUsers, Permissions.AdminRoles, Permissions.ConfigRead),
            [RoleNames.CustodianOfRecords] = Set(Permissions.RestrictedSealed),
        };

    /// <summary>
    /// The permissions one role alone can hold, each with that role (3.3 D18): the law leaves a sealed record to the custodian of
    /// records, so an agency that gave the permission to another role would go below it. Refused in every write of a role's grants
    /// (<c>AgencyRoleWriter</c>, the configuration import), whatever the editor holds, and dropped from a stored role that has it
    /// all the same (<c>RoleGrants.Held</c>).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> HeldOnlyBy = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Permissions.RestrictedSealed] = RoleNames.CustodianOfRecords,
    };

    /// <summary>True when <paramref name="role"/> (a role's key) can hold <paramref name="permission"/> (<see cref="HeldOnlyBy"/>).</summary>
    public static bool CanHold(string role, string permission)
        => !HeldOnlyBy.TryGetValue(permission, out var only) || string.Equals(role, only, StringComparison.Ordinal);

    /// <summary>Why <paramref name="role"/> cannot be given <paramref name="permissions"/> (<see cref="HeldOnlyBy"/>); null when it can.</summary>
    public static string? CannotHold(string role, IEnumerable<string> permissions)
        => permissions.Where(p => !CanHold(role, p)).Order(StringComparer.Ordinal).FirstOrDefault() is { } refused
            ? $"Only the {RoleNames.DisplayName(HeldOnlyBy[refused])} role can hold {refused}. Give that role to the person instead."
            : null;

    /// <summary>
    /// The restricted-access permissions (roadmap 1.3, D27): those that open records or details the rest of the agency may
    /// not see, and those for duties kept apart from administration (records release, for example). The agency
    /// administrator does not hold them by default, and who may give a role that holds them follows D27's separation of
    /// user administration from restricted access (<c>UserRoleAssignmentRule</c>). A track that adds such a permission
    /// adds it here.
    /// </summary>
    public static readonly IReadOnlySet<string> RestrictedAccess = Set(
        Permissions.ProtectionOrderConfidential,
        // Sealed warrants (roadmap 1.16, D21): need to know, the Records role only by default.
        Permissions.WarrantConfidential,
        // Records others may not see (roadmap 1.3, D16): juvenile, sensitive and internal records.
        Permissions.RestrictedJuvenile,
        Permissions.RestrictedSensitive,
        Permissions.RestrictedInternal,
        // Records a court ordered restricted from the public (roadmap 1.20; 3.3 D15), where the agency keeps them to its holders.
        Permissions.RestrictedNondisclosure,
        // Records a court sealed (roadmap 1.20; 3.3 D18): the custodian of records alone (HeldOnlyBy).
        Permissions.RestrictedSealed,
        // Who sees a record is decided by those who may see it (1.3 PR 4c, D37): marking records and their access lists
        // is kept apart from administration.
        Permissions.RecordRestrict,
        // A duty kept apart from administration (roadmap 1.19): preparing a public copy is the records unit's work.
        Permissions.ReleasePrepare,
        // A duty kept apart from administration (roadmap 1.19): an issued copy has left the agency and cannot be recalled.
        Permissions.ReleaseIssue,
        // A duty kept apart from administration (post-MVP item 14): Records' own check of an approved report is the records
        // unit's, so whoever creates accounts does not also sign reports off for Records.
        Permissions.IncidentRecordsCheck,
        // Court orders (roadmap 1.20 and 3.3): the register names people a court has ordered the agency to forget or to
        // shield, so seeing it is restricted in itself, and working it is the records unit's duty, kept apart from
        // administration.
        Permissions.CourtOrderRead,
        Permissions.CourtOrderWrite,
        Permissions.CourtOrderConfirm,
        Permissions.CourtOrderCarryOut,
        // Records retention (roadmap 1.20R, D24): what may be destroyed is decided by the person the agency named, and carried out by the
        // records unit, so whoever creates accounts can do neither.
        Permissions.RetentionApprove,
        Permissions.RetentionCarryOut,
        // Reports (roadmap 1.21, D27): figures per officer or investigator are personnel information, and a public
        // output, once issued, has left the agency and cannot be recalled.
        Permissions.ReportsOfficer,
        Permissions.ReportsPublic,
        // Evidence (roadmap 1.11, D23): custody, approving a disposition and holds are duties kept apart from
        // administration, so an administrator who can create accounts cannot also collect the powers the separation rules
        // split (D15).
        Permissions.EvidenceCustody,
        Permissions.EvidenceApproveDisposition,
        Permissions.EvidenceHold,
        // The monthly NIBRS submission (roadmap 1.15, D23): its file holds the reportable data of every record of the month,
        // juvenile, sensitive and internal ones included, so the permission that reaches it is kept apart from
        // administration, as release.issue is.
        Permissions.NibrsSubmit,
        // A call's remarks and its caller (roadmap 1G.0, D11, D35): dispatch remarks often hold query results from the state
        // and federal files, and a 9-1-1 caller's identity is confidential, so the permission is kept apart from
        // administration and held by the records unit, supervisors and investigators.
        Permissions.CallRemarks,
        // State and national lookups (roadmap 1G.1, D6): whoever administers the application is not an operator of the state's system, and
        // who asked about whom is not theirs to read. Changing the settings (lookup.configure) opens nothing and is not among these.
        Permissions.LookupRun,
        Permissions.LookupHistory,
        Permissions.LookupFile,
        Permissions.LookupAnswers,
        Permissions.LookupDisseminate,
        Permissions.LookupAudit,
        Permissions.LookupOperators);

    /// <summary>The permissions <paramref name="role"/> holds by default; none for an unknown role.</summary>
    public static IReadOnlySet<string> For(string role)
        => ByRole.TryGetValue(role, out var permissions) ? permissions : EmptySet;

    /// <summary>
    /// The scope at which <paramref name="role"/> holds <paramref name="permission"/> by default (roadmap 1.3, PR 5 and PR 6):
    /// agency unless the default role set narrows it; <c>RequestRolesBaseline.tsv</c> names a narrower one beside the role.
    /// Meaningful only for a permission the role holds (<see cref="For"/>).
    /// </summary>
    public static PermissionScope ScopeFor(string role, string permission)
        => NarrowerByRole.TryGetValue(role, out var narrower) && narrower.TryGetValue(permission, out var scope) ? scope : PermissionScope.Agency;

    /// <summary>The permissions an agency cannot take away from <paramref name="role"/>.</summary>
    public static IReadOnlySet<string> LockedFor(string role)
        => LockedByRole.TryGetValue(role, out var permissions) ? permissions : EmptySet;

    /// <summary>Why <paramref name="role"/> keeps its locked permissions, for the refusal that says so.</summary>
    public static string WhyLocked(string role) => role == RoleNames.CustodianOfRecords
        ? "so someone in the agency can always open a sealed record and lift its seal"
        : "so someone in the agency can always manage users and roles";

    /// <summary>True when any role the user is in (asked through <paramref name="isInRole"/>) holds <paramref name="permission"/> by default.</summary>
    public static bool IsGranted(string permission, Func<string, bool> isInRole)
        => ByRole.Any(r => r.Value.Contains(permission) && isInRole(r.Key));

    /// <summary>
    /// The roles that hold <paramref name="permission"/> by default, in <see cref="RoleNames.All"/> order: for a jurisdiction
    /// admin's power, the role that holds it without a home agency (<see cref="IsGrantedInJurisdiction"/>).
    /// </summary>
    public static IReadOnlyList<string> RolesWith(string permission)
        => RoleNames.All.Where(r => For(r).Contains(permission)
            || (JurisdictionByRole.TryGetValue(r, out var held) && held.Contains(permission))).ToArray();

    /// <summary>
    /// The jurisdiction admin's powers (roadmap 1.26 and 3.11): held by the Admin role of a user with no agency of their own. Only
    /// a Super user can make such a user (<c>Pages/Super/JurisdictionAdmins.razor</c>; the Users page refuses an agency
    /// admin a user without one of their agencies), so an agency's own Admin never holds them, and no agency can give them.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> JurisdictionByRole =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [RoleNames.Admin] = Set(Permissions.AgencySetUp, Permissions.JurisdictionSettings),
        };

    /// <summary>
    /// Whether a jurisdiction-level permission (<see cref="Permissions.IsJurisdictionLevel"/>) is held. It follows the
    /// user's own roles and home agency (their <c>agency</c> claim, <see cref="Guid.Empty"/> when they have none), never the
    /// agency they are working in or that agency's version of a role: the Super role's powers by the Super role, a
    /// jurisdiction admin's by an Admin with no home agency who is not a Super user (Super users get no tenant access).
    /// </summary>
    public static bool IsGrantedInJurisdiction(string permission, Guid homeAgencyId, Func<string, bool> isInRole)
    {
        if (!Permissions.IsJurisdictionLevel(permission))
            return false;
        if (For(RoleNames.Super).Contains(permission))
            return isInRole(RoleNames.Super);
        return homeAgencyId == Guid.Empty
            && !isInRole(RoleNames.Super)
            && JurisdictionByRole.Any(r => r.Value.Contains(permission) && isInRole(r.Key));
    }

    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>();

    private static IReadOnlySet<string> Set(params string[] permissions) => new HashSet<string>(permissions, StringComparer.Ordinal);

    private static Dictionary<string, PermissionScope> Scoped(PermissionScope scope, params string[] permissions)
        => permissions.ToDictionary(p => p, _ => scope, StringComparer.Ordinal);

    private static Dictionary<string, PermissionScope> With(this Dictionary<string, PermissionScope> grants, string permission, PermissionScope scope)
    {
        grants[permission] = scope;
        return grants;
    }
}
