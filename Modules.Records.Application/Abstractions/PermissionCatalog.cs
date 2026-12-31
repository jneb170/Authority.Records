namespace Modules.Records.Application.Abstractions;

/// <summary>One permission as the Roles page shows it: the area it belongs to and what it lets someone do.</summary>
public sealed record PermissionInfo(string Permission, string Area, string Description);

/// <summary>
/// Plain-language descriptions of the agency permissions and of the default roles, for the Roles page
/// (roadmap 1.3R: "a preview shows, in plain language, what someone with the role can see and do").
/// <c>PermissionCatalogTests</c> fails when a permission or role has no description.
/// </summary>
public static class PermissionCatalog
{
    public static readonly IReadOnlyList<PermissionInfo> AgencyPermissions =
    [
        new(Permissions.IncidentRead, "Incidents", "View incident reports"),
        new(Permissions.IncidentWrite, "Incidents", "Create and edit incident reports"),
        new(Permissions.IncidentDelete, "Incidents", "Delete draft reports, restore deleted ones and list them"),
        new(Permissions.IncidentReopen, "Incidents", "Reopen a closed report"),
        new(Permissions.IncidentArchive, "Incidents", "Archive a closed report"),
        new(Permissions.IncidentVoid, "Incidents", "Void a report that should never have existed"),
        new(Permissions.IncidentApprove, "Incidents", "Approve or return reports submitted for review"),
        new(Permissions.IncidentClear, "Incidents", "Clear an incident by exceptional means for NIBRS, or remove that clearance"),
        new(Permissions.IncidentCorrectNumber, "Incidents", "Correct a report's incident number, with a reason"),
        new(Permissions.IncidentRecordsCheck, "Incidents", "Check approved reports for Records, or send them back"),

        new(Permissions.ArrestRead, "Arrests", "View arrests"),
        new(Permissions.ArrestWrite, "Arrests", "Create and edit arrests"),
        new(Permissions.ArrestDelete, "Arrests", "Delete and restore arrests"),
        new(Permissions.ArrestApprove, "Arrests", "Approve or return arrest reports submitted for review"),

        new(Permissions.CitationRead, "Citations", "View citations"),
        new(Permissions.CitationWrite, "Citations", "Create, edit and issue citations"),
        new(Permissions.CitationDelete, "Citations", "Delete and restore citations"),

        new(Permissions.NameRead, "Names", "View the master name index"),
        new(Permissions.NameWrite, "Names", "Add and edit names"),
        new(Permissions.NameDelete, "Names", "Delete and restore names"),
        new(Permissions.NameMerge, "Names", "Review possible duplicates and merge, unmerge or relink names (merging also takes seeing every victim's name that a pseudonym hides)"),

        new(Permissions.LocationRead, "Locations", "View the location index"),
        new(Permissions.LocationWrite, "Locations", "Add and edit locations"),
        new(Permissions.LocationDelete, "Locations", "Delete and restore locations"),

        new(Permissions.PropertyRead, "Property", "View the property index"),
        new(Permissions.PropertyWrite, "Property", "Add and edit property items"),
        new(Permissions.PropertyDelete, "Property", "Delete and restore property items"),
        new(Permissions.EvidenceRead, "Property and evidence", "View evidence items, their chains of custody and the storage locations"),
        new(Permissions.EvidenceIntake, "Property and evidence", "Submit items into evidence, hand over and return what you hold, and confirm as a witness or receiver"),
        new(Permissions.EvidenceCustody, "Property and evidence", "Work as a custodian: accept, move, check out and in, recount, count locations, and request and carry out dispositions"),
        new(Permissions.EvidenceApproveDisposition, "Property and evidence", "Approve or deny the disposal of evidence, and confirm a change of reason or class or an item missing"),
        new(Permissions.EvidenceHold, "Property and evidence", "Place and lift holds on evidence, and release the holds a voided report or a prosecution places"),
        new(Permissions.EvidenceAudit, "Property and evidence", "Audit a storage location, independently of those who moved its items"),
        new(Permissions.EvidenceManage, "Property and evidence", "Manage the storage locations and the evidence settings"),
        new(Permissions.VehicleRead, "Vehicles", "View the vehicle index"),
        new(Permissions.VehicleWrite, "Vehicles", "Add and edit vehicles and their plates"),
        new(Permissions.VehicleDelete, "Vehicles", "Delete and restore vehicles"),
        new(Permissions.VehicleSupervise, "Vehicles", "Record or remove a supervised vehicle status, such as released"),
        new(Permissions.ProtectionOrderRead, "Protection orders", "View protection orders, and the orders on a person's name record"),
        new(Permissions.ProtectionOrderServe, "Protection orders", "Record that an order was served, or that service was attempted"),
        new(Permissions.ProtectionOrderWrite, "Protection orders", "Enter and change protection orders and their history"),
        new(Permissions.ProtectionOrderConfidential, "Protection orders", "See and change a protected person's contact details and the protected places"),
        new(Permissions.ProtectionOrderDelete, "Protection orders", "Delete and restore a protection order entered in error"),
        new(Permissions.WarrantRead, "Warrants", "View warrants, and the active warrants on a person's name record"),
        new(Permissions.WarrantServe, "Warrants", "Record a confirmation, a service attempt, a locate or the service of a warrant"),
        new(Permissions.WarrantRecall, "Warrants", "Record that the court recalled or quashed a warrant, and a confirmation with the court before service"),
        new(Permissions.WarrantWrite, "Warrants", "Enter and change warrants, close them and record their state file entries"),
        new(Permissions.WarrantValidate, "Warrants", "Record a warrant's second-party check and its validations"),
        new(Permissions.WarrantConfidential, "Warrants", "See and seal sealed warrants"),
        new(Permissions.WarrantDelete, "Warrants", "Delete and restore a warrant entered in error"),
        new(Permissions.FieldContactRead, "Field contacts", "View field contacts: observations, encounters, detentions and motor vehicle stops"),
        new(Permissions.FieldContactWrite, "Field contacts", "Record field contacts, and change your own until they are reviewed"),
        new(Permissions.FieldContactReview, "Field contacts", "Review submitted contacts or return them, and change or link others' contacts"),
        new(Permissions.FieldContactDelete, "Field contacts", "Delete and restore a contact entered in error"),
        new(Permissions.FieldContactManage, "Field contacts", "Hold contacts past their retention period, and dispose of the expired ones; a disposal cannot be undone"),

        new(Permissions.RecordsRead, "On every record", "View narratives, people on reports, mugshots, related records and the home page"),
        new(Permissions.RecordsWrite, "On every record", "Add and edit narratives, people on reports, mugshots and related records"),
        new(Permissions.RecordsDelete, "On every record", "Delete and restore narratives"),
        new(Permissions.RecordsRoute, "On every record", "Move an incident, arrest, citation or field contact to another unit, which changes who sees and supervises it"),
        new(Permissions.RecordsPrint, "On every record", "Print incident, arrest and case reports and the name record; each print is logged"),
        new(Permissions.RecordsExport, "On every record", "Export records lists to CSV; each export is logged"),
        new(Permissions.RecordsPseudonym, "On every record", "Record or withdraw a victim's pseudonym on an incident, which replaces the name on every copy that leaves, and see the victim's true name where the screens show the pseudonym (each view is audited)"),
        new(Permissions.ReleaseRead, "Records release", "View the records request log, its release copies and the files issued"),
        new(Permissions.ReleaseWrite, "Records release", "Log records requests and work them: steps, status, assignment, closing"),
        new(Permissions.ReleasePrepare, "Records release", "Prepare release copies: decide what each includes and withholds"),
        new(Permissions.ReleaseIssue, "Records release", "Issue a release copy to the requester; it cannot be recalled"),
        new(Permissions.CourtOrderRead, "Court orders", "View the court order register: expunction, nondisclosure and sealing orders and the records in their scope"),
        new(Permissions.CourtOrderWrite, "Court orders", "Log court orders and work them: details, the records each covers, holds, closing without an effect"),
        new(Permissions.CourtOrderConfirm, "Court orders", "Confirm, as a second person, the records a court order covers"),
        new(Permissions.CourtOrderCarryOut, "Court orders", "Carry out a confirmed court order; removed records cannot be brought back"),
        new(Permissions.RetentionRead, "Records retention", "See where a record stands on the agency's retention schedule"),
        new(Permissions.RetentionHold, "Records retention", "Hold records so that they are kept whatever the schedule says, and release the hold"),
        new(Permissions.RetentionWrite, "Records retention", "Propose records whose retention period has ended for destruction"),
        new(Permissions.RetentionApprove, "Records retention", "Change how long records are kept, with the permission to change settings, and approve a destruction of records"),
        new(Permissions.RetentionCarryOut, "Records retention", "Carry out an approved destruction of records; destroyed records cannot be brought back"),
        new(Permissions.NibrsReport, "On every record", "Record that the state accepted or deleted a NIBRS report, and see the NIBRS work queue"),
        new(Permissions.NibrsSubmit, "On every record", "Prepare, download and send the agency's monthly NIBRS submission and record the state's responses; the file holds every reported record's data, restricted records included"),

        new(Permissions.InterfaceRead, "Interfaces", "See the connections to other systems, their status and history, the message monitor, and how the monthly reports to the state stand, without what a message carries"),
        new(Permissions.InterfaceConfigure, "Interfaces", "Set up connections to other systems and change their details, agreements, mappings, crosswalks, rules and settings, as drafts"),
        new(Permissions.InterfaceActivate, "Interfaces", "Turn a connection on, pause it or retire it, put a mapping or a rule live, and have a connection start drafts and correct reports with no one checking first"),
        new(Permissions.InterfaceKeys, "Interfaces", "Make, replace and revoke the keys other systems use, and set stored secrets; a key is shown once"),
        new(Permissions.InterfaceReview, "Interfaces", "Work the review queue of what other systems sent; accepting also needs the record's own permission"),
        new(Permissions.InterfaceReplay, "Interfaces", "Process a received message again, or send a message again"),
        new(Permissions.InterfaceContent, "Interfaces", "Open what a message carried, for records you may see; each open is logged"),
        new(Permissions.InterfaceAudit, "Interfaces", "See and print what left the agency through its interfaces and which monthly reports went to the state, and what was held back and why"),
        new(Permissions.CallRead, "Calls for service", "See the calls for service dispatch sent, and start a report from a call"),
        new(Permissions.CallRemarks, "Calls for service", "See a call's remarks and its caller, on the call's own page; each view is logged"),

        new(Permissions.LookupRun, "State and national lookups", "Ask the state and national files about a person, a vehicle, a driver license, a gun, an article or a boat, one at a time; also needs a current operator record, and each lookup is logged"),
        new(Permissions.LookupHistory, "State and national lookups", "Ask for criminal history, once that kind of lookup is offered; also needs the permission to run lookups"),
        new(Permissions.LookupFile, "State and national lookups", "Keep an answer with a record you may change, where the agency allows it, and finish a colleague's confirmation of a hit"),
        new(Permissions.LookupAnswers, "State and national lookups", "Open an answer kept with a record you may see; each opening is logged"),
        new(Permissions.LookupDisseminate, "State and national lookups", "Record that a colleague's answer was passed on outside the agency, and print an answer kept with a record"),
        new(Permissions.LookupAudit, "State and national lookups", "See who looked up what, when and why, and find it by a plate or a number; see lookups in the audit log"),
        new(Permissions.LookupOperators, "State and national lookups", "Keep the list of people the state lets use its system: their state ID, access level and training dates; never your own"),
        new(Permissions.LookupConfigure, "State and national lookups", "Change the settings of state and national lookups"),

        new(Permissions.ReportsRun, "Reports", "Run the standard reports and reports shared with you, and see the analytics page; counts include only the records you may open"),
        new(Permissions.ReportsBuild, "Reports", "Build, save and share custom reports and code groups"),
        new(Permissions.ReportsOfficer, "Reports", "See report figures for each officer or investigator, such as citations by officer"),
        new(Permissions.ReportsPublic, "Reports", "Prepare and issue the media blotter and public statistics; what is issued cannot be recalled"),

        new(Permissions.RestrictedJuvenile, "Restricted records", "See juvenile records you did not take part in; each open is logged"),
        new(Permissions.RestrictedSensitive, "Restricted records", "See records marked Sensitive that you did not take part in; each open is logged"),
        new(Permissions.RestrictedInternal, "Restricted records", "See records marked Internal that you did not take part in; each open is logged"),
        new(Permissions.RestrictedNondisclosure, "Restricted records", "See records a court ordered restricted from the public, where the agency's settings keep them to holders of this permission"),
        new(Permissions.RestrictedSealed, "Restricted records", "Open records a court sealed, and lift a seal; only the Custodian of records role can hold it"),
        new(Permissions.RecordRestrict, "Restricted records", "Mark a record you can see Sensitive or Internal, lift the mark, and choose who else may see it"),

        new(Permissions.CaseRead, "Cases", "View cases"),
        new(Permissions.CaseWork, "Cases", "Work a case: activity, tasks, closure and suspension requests, prosecutor filings"),
        new(Permissions.CaseSupervise, "Cases", "Open, screen and assign cases, approve closure and suspension, see the caseload"),

        new(Permissions.ChargeRead, "Reference data", "Look up charges"),
        new(Permissions.ChargeSeed, "Reference data", "Load the state's charge catalog into the agency"),
        new(Permissions.PicklistRead, "Reference data", "Read picklists"),
        new(Permissions.ConfigRead, "Reference data", "Read the agency's settings"),

        new(Permissions.AdminCharges, "Administration", "Manage the charge catalog"),
        new(Permissions.AdminPicklists, "Administration", "Manage picklist items and picklist settings"),
        new(Permissions.AdminCodeTables, "Administration", "Load NCIC code tables and convert legacy descriptor codes"),
        new(Permissions.AdminConfig, "Administration", "Change the agency's settings"),
        new(Permissions.AdminNameIndex, "Administration", "Manage nicknames"),
        new(Permissions.AdminMaintenance, "Administration", "Rebuild the read models"),
        new(Permissions.AdminUsers, "Administration", "Manage users and their roles"),
        new(Permissions.AdminAgencies, "Administration", "Manage agencies"),
        new(Permissions.AdminRoles, "Administration", "Change which permissions each role holds, and which modules the agency uses"),
        new(Permissions.AdminOrg, "Administration", "Manage units, shifts and who is assigned where"),
        new(Permissions.AdminGeofile, "Administration", "Maintain beats, districts and reporting areas"),
        new(Permissions.AuditRead, "Administration", "Read the audit log"),
        new(Permissions.AuditManage, "Administration", "Manage the audit log: its retention and settings, and see who read the log and what its integrity checks found"),
    ];

    /// <summary>
    /// The actions that act on a record of their area besides the area's writes and deletes (D34): each needs the area's read,
    /// as approving a report one cannot read, or working a case one cannot open, would be given something one cannot use.
    /// </summary>
    private static readonly HashSet<string> ActsOnTheArea = new(StringComparer.Ordinal)
    {
        Permissions.IncidentApprove, Permissions.IncidentReopen, Permissions.IncidentArchive, Permissions.IncidentVoid,
        Permissions.IncidentCorrectNumber, Permissions.IncidentRecordsCheck,
        // Approving an arrest report (1.1, after D34 was written) is incident.approve's counterpart.
        Permissions.ArrestApprove,
        Permissions.CaseWork, Permissions.CaseSupervise,
        // Every evidence act is on items or locations the actor must be able to see (roadmap 1.11, D23 and D24): an approver
        // must see every item of a request, and a custodian the item they move.
        Permissions.EvidenceIntake, Permissions.EvidenceCustody, Permissions.EvidenceApproveDisposition, Permissions.EvidenceHold,
        Permissions.EvidenceAudit, Permissions.EvidenceManage,
        // Records retention (roadmap 1.20R, D24): every act is on records whose place on the schedule the actor must be able to see.
        Permissions.RetentionHold, Permissions.RetentionApprove, Permissions.RetentionCarryOut,
        // The interface engine (roadmap 1G.0, D35): every act on connections, keys, messages and the ledger is on
        // connections the actor must be able to see; working the review queue is not (its reviewers see what they review),
        // and a call's remarks are on a call the reader must be able to see.
        Permissions.InterfaceConfigure, Permissions.InterfaceActivate, Permissions.InterfaceKeys, Permissions.InterfaceReplay,
        Permissions.InterfaceContent, Permissions.InterfaceAudit,
        Permissions.CallRemarks,
        // A field contact's review, holds and disposal (roadmap 1.17, D16) are on contacts the actor must be able to see.
        Permissions.FieldContactReview, Permissions.FieldContactManage,
    };

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> RequiresByPermission = BuildRequires();

    /// <summary>
    /// The permissions <paramref name="permission"/> requires (roadmap 1.3, D34): every <c>*.write</c> and <c>*.delete</c>,
    /// <c>incident.approve</c>, <c>incident.reopen</c>, <c>incident.archive</c>, <c>incident.void</c>, <c>incident.correct-number</c>, <c>incident.records-check</c>, <c>arrest.approve</c>,
    /// <c>case.work</c>, <c>case.supervise</c> and every <c>evidence.*</c>, <c>retention.*</c> and <c>fieldcontact.*</c> act require their area's <c>*.read</c>, and
    /// <c>admin.org</c> and <c>admin.roles</c> require <c>config.read</c>, which reads the units, shifts and settings their screens
    /// work on (1.3R PR 4, the rulings of 9 and 13 December 2026), as <c>admin.geofile</c> does <c>location.read</c>, which reads
    /// the layers its screen changes (roadmap 1.12 PR 5a). A permission is held only together with
    /// what it requires (<see cref="IAgencyRolePermissions.IsGranted(Guid, string, Func{string, bool})"/>), and a role is
    /// saved only with them; empty for a permission that requires nothing.
    /// </summary>
    public static IReadOnlySet<string> Requires(string permission)
        => RequiresByPermission.TryGetValue(permission, out var required) ? required : NothingRequired;

    /// <summary>
    /// <paramref name="permission"/> with its area and description, for a message or a screen; a name the catalogue does not
    /// have describes itself.
    /// </summary>
    public static PermissionInfo Describe(string permission)
        => AgencyPermissions.FirstOrDefault(p => p.Permission == permission) ?? new PermissionInfo(permission, "", permission);

    /// <summary>
    /// The refusal for a role holding <paramref name="permissions"/> (names, at any scope) without what one of them requires:
    /// each such permission named with what it lacks; null when every requirement is there.
    /// </summary>
    public static string? MissingRequirements(IEnumerable<string> permissions)
    {
        var held = permissions.ToHashSet(StringComparer.Ordinal);
        var missing = held.Order(StringComparer.Ordinal)
            .Select(p => (Permission: p, Lacks: Requires(p).Where(r => !held.Contains(r)).Order(StringComparer.Ordinal).ToList()))
            .Where(x => x.Lacks.Count > 0)
            .Select(x => $"{x.Permission} needs {string.Join(" and ", x.Lacks)}")
            .ToList();
        return missing.Count == 0
            ? null
            : $"A role holds a permission only together with what it needs: {string.Join("; ", missing)}. Give the role both, or neither.";
    }

    private static readonly IReadOnlySet<string> NothingRequired = new HashSet<string>();

    private static IReadOnlyDictionary<string, IReadOnlySet<string>> BuildRequires()
    {
        var agency = new HashSet<string>(Permissions.Agency, StringComparer.Ordinal);
        var requires = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var permission in Permissions.Agency)
        {
            var dot = permission.IndexOf('.');
            if (dot <= 0)
                continue;
            var action = permission[(dot + 1)..];
            if (action is not ("write" or "delete") && !ActsOnTheArea.Contains(permission))
                continue;
            var read = permission[..dot] + ".read";
            if (agency.Contains(read))
                requires[permission] = new HashSet<string>([read], StringComparer.Ordinal);
        }
        foreach (var structure in new[] { Permissions.AdminOrg, Permissions.AdminRoles })
            requires[structure] = new HashSet<string>([Permissions.ConfigRead], StringComparer.Ordinal);
        requires[Permissions.AdminGeofile] = new HashSet<string>([Permissions.LocationRead], StringComparer.Ordinal);
        // Criminal history is asked as every other kind is (roadmap 1G.1, D6).
        requires[Permissions.LookupHistory] = new HashSet<string>([Permissions.LookupRun], StringComparer.Ordinal);
        return requires;
    }

    private static readonly IReadOnlyDictionary<string, string> RoleDescriptions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [RoleNames.Admin] = "Agency administrator: users, roles, settings and reference data, and full record access.",
        [RoleNames.Command] = "Command staff: view agency-wide, read Internal records, run reports, issue public outputs and read the audit log; oversee the property room (evidence holds, disposal approvals and audits) and see the agency's interfaces with other systems and their audit.",
        [RoleNames.Supervisor] = "Patrol supervisor: everything an officer does, plus supervisory acts on their unit's records and marking records Sensitive or Internal.",
        [RoleNames.Officer] = "Patrol officer: create reports, arrests and citations, edit their own, and work the cases assigned to them.",
        [RoleNames.Investigator] = "Investigator: works the cases assigned to them and edits their incidents, arrests and citations, with an officer's record access.",
        [RoleNames.InvestigationsSupervisor] = "Investigations supervisor: screens, assigns and supervises their unit's cases, and works them.",
        [RoleNames.Dispatcher] = "Dispatcher: looks up names, locations, property, vehicles, warrants and orders, and records a court's recall; no reports.",
        [RoleNames.Records] = "Records clerk: maintain records and the name index, including merges, state reporting, releases and court orders.",
        [RoleNames.RecordsSupervisor] = "Records supervisor: a records clerk's work, plus deleting and restoring reports, the sensitive and internal records a court order reaches, and seeing the agency's interfaces with other systems.",
        [RoleNames.EvidenceTechnician] = "Evidence technician: the property room's custodian, who takes evidence in, stores, moves and hands it off, and manages the storage locations; views records.",
        [RoleNames.InternalAffairs] = "Internal affairs investigator: reads the agency's records, Sensitive and Internal ones included, edits the reports they wrote, and marks records Sensitive or Internal and lifts either.",
        [RoleNames.Analyst] = "Crime analyst: view agency-wide and build reports, with no changes to records.",
        [RoleNames.Auditor] = "Auditor: reads the audit log, audits evidence storage locations and sees the agency's interfaces with other systems and their audit, with no access to reports, arrests or citations.",
        [RoleNames.CustodianOfRecords] = "Custodian of records: the only people who can open a record a court sealed, and who work the court orders that seal one. Reads no records by itself, so give its members a role that does, normally Records clerk. An agency needs at least one custodian before it can seal a record, and two for one to confirm the other's work.",
        [RoleNames.RecordsManagementOfficer] = "Records management officer: decides how long the agency keeps its records, and approves each destruction of records. Reads no records and changes no settings by itself, so give the officer a role that does as well. Until the agency names one, nobody can change the schedule or approve a destruction.",
    };

    /// <summary>What a default role is for; empty for a role without one.</summary>
    public static string DescribeRole(string role) => RoleDescriptions.GetValueOrDefault(role, string.Empty);
}
