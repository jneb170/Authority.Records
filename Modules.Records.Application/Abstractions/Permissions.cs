namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The fixed catalogue of permissions (roadmap 1.3, decision D5). Each one names a check the code makes,
/// so the list lives in code; which roles hold each one is data each agency controls. <see cref="RolePermissions"/>
/// holds the default bundles; an agency's changes to them are stored per agency and applied by
/// <see cref="IAgencyRolePermissions"/>.
/// </summary>
/// <remarks>
/// Names follow <c>area.action</c>, as in the agency-structure-and-permissions skill's catalogue. Read is
/// always split from write, and write from supervisory acts, so a role can be given one without the other.
/// Requests carry <see cref="RequiresPermissionAttribute"/>; pages and buttons ask the same permission through
/// the UI's permission policies, so the screen offers exactly what the server allows.
/// </remarks>
public static class Permissions
{
    // Incidents
    public const string IncidentRead = "incident.read";
    public const string IncidentWrite = "incident.write";
    /// <summary>Delete a draft or restore a deleted incident, and list deleted incidents.</summary>
    public const string IncidentDelete = "incident.delete";
    /// <summary>Reopen a closed report.</summary>
    public const string IncidentReopen = "incident.reopen";
    public const string IncidentArchive = "incident.archive";
    /// <summary>Void a report that should never have existed, with a reason.</summary>
    public const string IncidentVoid = "incident.void";
    /// <summary>
    /// Approve or return an incident report or supplement submitted for review, and see the review queue
    /// (roadmap 1.1). Split from write so the people who write reports and the people who approve them can differ.
    /// </summary>
    public const string IncidentApprove = "incident.approve";
    /// <summary>
    /// Set, replace or remove an incident's NIBRS exceptional clearance (DE 4 and DE 5), directly or by
    /// closing or approving the closure of its case as cleared exceptionally. Changes the agency's
    /// clearance statistics, so it is split from writing the report.
    /// </summary>
    public const string IncidentClear = "incident.clear";
    /// <summary>Correct a report's incident number, with a reason (the owner's ruling of 14 December 2026): read only otherwise.</summary>
    public const string IncidentCorrectNumber = "incident.correct-number";
    /// <summary>
    /// Check approved incident reports for Records, or send them back to the officer (post-MVP item 14,
    /// <c>Documents/specs/records-review.md</c>), and see Records' lists of them. It opens no report: reading one is
    /// <see cref="IncidentRead"/>, with its visibility and restrictions.
    /// </summary>
    public const string IncidentRecordsCheck = "incident.records-check";

    // Arrests
    public const string ArrestRead = "arrest.read";
    public const string ArrestWrite = "arrest.write";
    public const string ArrestDelete = "arrest.delete";

    /// <summary>
    /// Approve or return an arrest report submitted for supervisor review (roadmap 1.1 PR 7), where the agency reviews
    /// arrest reports (off by default).
    /// </summary>
    public const string ArrestApprove = "arrest.approve";

    // Citations
    public const string CitationRead = "citation.read";
    public const string CitationWrite = "citation.write";
    public const string CitationDelete = "citation.delete";

    // Master name index
    public const string NameRead = "name.read";
    public const string NameWrite = "name.write";
    public const string NameDelete = "name.delete";
    /// <summary>Review possible duplicates, and merge, unmerge and relink master names. Hard to undo.</summary>
    public const string NameMerge = "name.merge";

    // Locations
    public const string LocationRead = "location.read";
    public const string LocationWrite = "location.write";
    public const string LocationDelete = "location.delete";

    // Master property index (roadmap 1.10). What happens to an item on a report (stolen, recovered)
    // is an involvement, under the records permissions like the people on a report.
    public const string PropertyRead = "property.read";
    public const string PropertyWrite = "property.write";
    /// <summary>Delete and restore property items. Supervisory: an item may be on another agency's report.</summary>
    public const string PropertyDelete = "property.delete";

    // Property and evidence custody (roadmap 1.11, Documents/specs/1.11-evidence-custody.md, D23): what the agency holds
    // of a property item, where it is, who has had it and what became of it. Split by who does what in a property room, so
    // the person who moves an item is never the one who approves its disposal (D15). Custody, approval and holds are
    // restricted access (RolePermissions.RestrictedAccess): duties kept apart from administration.
    /// <summary>
    /// View evidence items, their chains of custody and the storage locations. Takes a scope (D23): own (items the user
    /// submitted, holds, or must receive or confirm), assigned (items on a report whose case is assigned to them), unit,
    /// division or agency; the storage location tree, which holds no item, is the same at every scope.
    /// </summary>
    public const string EvidenceRead = "evidence.read";
    /// <summary>Submit an item into evidence, hand over, withdraw and return what one holds, and confirm as a witness or receiver.</summary>
    public const string EvidenceIntake = "evidence.intake";
    /// <summary>
    /// The custodian's work: accept or reject a submission, move, check out and in, record hand-offs to outside parties,
    /// recount, report missing and found, correct, count a location, and request and carry out dispositions.
    /// </summary>
    public const string EvidenceCustody = "evidence.custody";
    /// <summary>Approve or deny a disposition, confirm a change of reason or class, and confirm an item missing (D15).</summary>
    public const string EvidenceApproveDisposition = "evidence.approve-disposition";
    /// <summary>Place and lift holds on an item or a report, and release the holds a voided report or a prosecution places (D11).</summary>
    public const string EvidenceHold = "evidence.hold";
    /// <summary>Conduct an audit of a storage location, independent of those who moved its items (D19).</summary>
    public const string EvidenceAudit = "evidence.audit";
    /// <summary>
    /// Manage the storage locations and the evidence settings (D10, D27). An evidence setting also needs
    /// <see cref="AdminConfig"/>, the settings command's own permission.
    /// </summary>
    public const string EvidenceManage = "evidence.manage";

    // Master vehicle index (roadmap 1.9). What a vehicle did on a report (suspect vehicle, towed) is the
    // report's and needs records.write; a stolen or recovered vehicle is property (1.9, D24).
    public const string VehicleRead = "vehicle.read";
    public const string VehicleWrite = "vehicle.write";
    /// <summary>Delete and restore vehicles. Supervisory: a vehicle may be on another agency's report.</summary>
    public const string VehicleDelete = "vehicle.delete";
    /// <summary>Record or remove a vehicle status the agency marks as supervised (default: released), roadmap 1.9 D8.</summary>
    public const string VehicleSupervise = "vehicle.supervise";
    // Protection orders (roadmap 1.18). An agency record whose parties link to the shared name index. Officers read
    // orders and record service; entering an order from the court's document is a records task. The protected
    // person's contact details and the protected places' descriptions are confidential and need their own permission.
    public const string ProtectionOrderRead = "protection-order.read";
    /// <summary>Record that an order was served, or that service was attempted.</summary>
    public const string ProtectionOrderServe = "protection-order.serve";
    /// <summary>Enter and change orders and their history (modifications, expiry changes, termination).</summary>
    public const string ProtectionOrderWrite = "protection-order.write";
    /// <summary>
    /// Read and change a protected person's contact details and the protected places' descriptions (Family Code
    /// 85.007, 82.011). Need to know (CJIS AC-6): the Records role only by default, not administrators.
    /// </summary>
    public const string ProtectionOrderConfidential = "protection-order.confidential";
    /// <summary>Delete and restore an order entered in error. Supervisory.</summary>
    public const string ProtectionOrderDelete = "protection-order.delete";

    // Warrants (roadmap 1.16). An agency record whose subject links to the shared name index. Officers and dispatchers
    // read warrants; entering one from the court's paper is a records task; service is an officer's. Sealed warrants
    // need their own permission (D21).
    public const string WarrantRead = "warrant.read";
    /// <summary>Record a confirmation, a service attempt, a locate or the service of a warrant (D15, D16, D31, D33).</summary>
    public const string WarrantServe = "warrant.serve";
    /// <summary>Record that the court recalled or quashed a warrant, at any hour (D23; CCP art. 45A.104(g)).</summary>
    public const string WarrantRecall = "warrant.recall";
    /// <summary>Enter and change warrants, every closing entry and the state file entries.</summary>
    public const string WarrantWrite = "warrant.write";
    /// <summary>Record a warrant's second-party check and its validations (D17, D18).</summary>
    public const string WarrantValidate = "warrant.validate";
    /// <summary>See and seal sealed warrants (D21). Need to know (CJIS AC-6): the Records role only by default.</summary>
    public const string WarrantConfidential = "warrant.confidential";
    /// <summary>Delete and restore a warrant entered in error before anything was recorded on it (D25). Supervisory.</summary>
    public const string WarrantDelete = "warrant.delete";

    // Field contacts (roadmap 1.17, D16): observations, consensual encounters, detentions and motor vehicle stops, kept apart
    // from incident reports. Reading records in general is not enough to see one.
    public const string FieldContactRead = "fieldcontact.read";
    /// <summary>Record contacts and change one's own (D10); another officer's needs <see cref="FieldContactReview"/>.</summary>
    public const string FieldContactWrite = "fieldcontact.write";
    /// <summary>
    /// The review queue, changes to others' drafts and to reviewed contacts, late links and the reporting officer (D8, D10, D11).
    /// </summary>
    public const string FieldContactReview = "fieldcontact.review";
    /// <summary>Delete and restore a contact entered in error, and see deleted ones (D10). Supervisory.</summary>
    public const string FieldContactDelete = "fieldcontact.delete";
    /// <summary>Holds, the retention queue and disposal (D19, D20): a records duty.</summary>
    public const string FieldContactManage = "fieldcontact.manage";

    // What hangs off any record: narratives, people on reports, mugshots, related records, and the home
    // page built from them. A later stage checks the owning record too.
    public const string RecordsRead = "records.read";
    public const string RecordsWrite = "records.write";
    /// <summary>Delete and restore narratives.</summary>
    public const string RecordsDelete = "records.delete";
    /// <summary>
    /// Move an incident, arrest, citation or field contact to another unit (roadmap 1.3, D38). Supervisory once scopes apply: a move
    /// changes who sees and supervises the record under unit and division scope, so the mover's scope must cover both the
    /// record's unit and the new one. The record type's own write permission is needed as well.
    /// </summary>
    public const string RecordsRoute = "records.route";
    /// <summary>
    /// Print a record (an incident, arrest or case report, or the name record): a dissemination of criminal justice
    /// information, recorded in the output log (1.7). The record's own read permission is needed as well. A report's PDF
    /// (roadmap 1.21, D32) needs it too, beside <see cref="ReportsRun"/>.
    /// </summary>
    public const string RecordsPrint = "records.print";
    /// <summary>
    /// Export a records list to a file (1.7), recorded in the output log. The list's read permission is needed as well. A
    /// report's CSV (roadmap 1.21, D32) needs it too, beside <see cref="ReportsRun"/>.
    /// </summary>
    public const string RecordsExport = "records.export";
    /// <summary>
    /// Record or withdraw a victim's pseudonym on an incident (roadmap 1.19; Texas: Code of Criminal Procedure ch. 58),
    /// and see the victim's true name where the agency's screens show the pseudonym in its place (roadmap 1.27), each view
    /// of it named on the request's audit row. Held by default by those assisting the investigation (Investigator,
    /// Supervisor) and the records unit (Records), and by the agency administrator. A core permission: the pseudonym
    /// protects the victim whether or not the agency uses the release module.
    /// </summary>
    public const string RecordsPseudonym = "records.pseudonym";

    // Records release (roadmap 1.19): public information requests and release copies.
    /// <summary>The request log, its requests, release copies and the files issued.</summary>
    public const string ReleaseRead = "release.read";
    /// <summary>Log a request and work it: details, steps, status, assignment, closing.</summary>
    public const string ReleaseWrite = "release.write";
    /// <summary>Create release copies and decide what each includes and withholds.</summary>
    public const string ReleasePrepare = "release.prepare";
    /// <summary>Issue a release copy: the copy leaves the agency and cannot be recalled.</summary>
    public const string ReleaseIssue = "release.issue";

    // Court orders (roadmap 1.20 and 3.3): expunction, nondisclosure and sealing orders the agency received. All four
    // are restricted access (RolePermissions.RestrictedAccess): knowing that an order exists is itself sensitive.
    /// <summary>The court order register: the queue and each order with the records in its scope.</summary>
    public const string CourtOrderRead = "court-order.read";
    /// <summary>Log an order, correct it, find the records it covers, put it on hold, close it without an effect.</summary>
    public const string CourtOrderWrite = "court-order.write";
    /// <summary>Confirm, as a second person, the scope someone else prepared.</summary>
    public const string CourtOrderConfirm = "court-order.confirm";
    /// <summary>Carry a confirmed order out; what is removed cannot be brought back.</summary>
    public const string CourtOrderCarryOut = "court-order.carry-out";

    // Records retention (roadmap 1.20R, D24): how long records are kept and, from PR 5, their scheduled destruction.
    /// <summary>Where a record stands on the agency's retention schedule.</summary>
    public const string RetentionRead = "retention.read";
    /// <summary>Hold records so that no schedule lets them go, and release the hold.</summary>
    public const string RetentionHold = "retention.hold";
    /// <summary>Propose records for destruction.</summary>
    public const string RetentionWrite = "retention.write";
    /// <summary>
    /// Decide the schedule and approve a destruction, as the agency's records management officer. Restricted access
    /// (<see cref="RolePermissions.RestrictedAccess"/>): the gate is a person the agency chose, not its administrator.
    /// </summary>
    public const string RetentionApprove = "retention.approve";
    /// <summary>Carry out an approved destruction, which cannot be undone. Restricted access as well.</summary>
    public const string RetentionCarryOut = "retention.carry-out";

    // NIBRS reporting (roadmap 1.2)
    /// <summary>
    /// Record that the state accepted or deleted a NIBRS report keyed into its portal, and see the NIBRS work queue of reports
    /// to resubmit or delete and the agency's submissions; sending files is <see cref="NibrsSubmit"/>'s (1.15). Every record
    /// it touches also needs that record's read permission.
    /// </summary>
    public const string NibrsReport = "nibrs.report";

    /// <summary>
    /// Prepare, discard, download and send the agency's monthly NIBRS submission, and load the state's responses and record
    /// outcomes (roadmap 1.15, D23). Restricted access (<see cref="RolePermissions.RestrictedAccess"/>) and agency-wide only
    /// (<see cref="PermissionScopes.AgencyWideOnly"/>): the file is the agency's whole report for the month, so it holds the
    /// reportable data of every record in it, juvenile, sensitive and internal records included.
    /// </summary>
    public const string NibrsSubmit = "nibrs.submit";

    // The interface engine (roadmap 1G.0, D35; Documents/specs/1G.0-interface-engine.md, "Permissions, visibility and audit"):
    // module "interfaces". Configure and activate are separate so an agency can require a second person.
    /// <summary>See connections, their status and the monitor, without what a message carries.</summary>
    public const string InterfaceRead = "interface.read";
    /// <summary>Create and edit a connection, its mapping, crosswalks and rules, as drafts; change the interface settings.</summary>
    public const string InterfaceConfigure = "interface.configure";
    /// <summary>Turn a connection on, pause or retire it; put a mapping or a rule live.</summary>
    public const string InterfaceActivate = "interface.activate";
    /// <summary>Make, rotate and revoke a system's keys; set stored secrets (from PR 3).</summary>
    public const string InterfaceKeys = "interface.keys";
    /// <summary>Work the inbound review queue (from PR 5b). Accepting also needs the record's own permission.</summary>
    public const string InterfaceReview = "interface.review";
    /// <summary>Process a message again, send again (from PR 9).</summary>
    public const string InterfaceReplay = "interface.replay";
    /// <summary>Open what a message carries (from PR 2), with the reader's own access to every record it names (D32).</summary>
    public const string InterfaceContent = "interface.content";
    /// <summary>See and print what left the agency and what was withheld (from PR 12a).</summary>
    public const string InterfaceAudit = "interface.audit";
    /// <summary>See the calls for service list and a call; start a report from one, with the incident's own create permission (from PR 5a).</summary>
    public const string CallRead = "call.read";
    /// <summary>
    /// See a call's remarks and its caller (D11, from PR 5a), as an audited view on the call's own page only. Restricted access:
    /// dispatch remarks often hold query results, and a 9-1-1 caller's identity is confidential.
    /// </summary>
    public const string CallRemarks = "call.remarks";

    // State and national lookups (roadmap 1G.1, Documents/specs/1G.1-state-and-national-lookups.md, D6). A permission alone sends nothing:
    // the agency's own operator record of the person (D7) and the connection (D33) must also allow it. All but the last are restricted access.
    /// <summary>Ask the state's switch about a person, a vehicle, a licence, a gun, an article or a boat; record what was done with an answer of one's own.</summary>
    public const string LookupRun = "lookup.run";
    /// <summary>Ask for criminal history, when that is built (D1, the owner's ruling 1). Checked with <see cref="LookupRun"/>.</summary>
    public const string LookupHistory = "lookup.history";
    /// <summary>File an answer to a record the holder may change; finish a colleague's confirmation (from PR 18b).</summary>
    public const string LookupFile = "lookup.file";
    /// <summary>Open an answer filed to a record the holder can see (from PR 18b).</summary>
    public const string LookupAnswers = "lookup.answers";
    /// <summary>Record that a colleague's answer was passed on; print a filed answer (from PR 18b).</summary>
    public const string LookupDisseminate = "lookup.disseminate";
    /// <summary>Read the lookup log and see lookups in the general audit log (D18, D34).</summary>
    public const string LookupAudit = "lookup.audit";
    /// <summary>Keep the operator records, never one's own (D7).</summary>
    public const string LookupOperators = "lookup.operators";
    /// <summary>Change the lookup settings. Not restricted access: it opens nothing.</summary>
    public const string LookupConfigure = "lookup.configure";

    // Reports and statistics (roadmap 1.21 and 1.28, Documents/specs/1.21-reports.md, D27). Each run also needs the read
    // permission of every record type it counts, and counts only the records the reader may open (D10): none of these
    // widens what a user can see.
    /// <summary>Run the standard reports and reports shared with you, and use the analytics page.</summary>
    public const string ReportsRun = "reports.run";
    /// <summary>Build, save and share custom reports and agency code groups (1.28). Checked with <see cref="ReportsRun"/>.</summary>
    public const string ReportsBuild = "reports.build";
    /// <summary>
    /// Measures per officer or investigator (D16, D17, D24). Restricted access: officer-level figures are personnel
    /// information. Checked with <see cref="ReportsRun"/>.
    /// </summary>
    public const string ReportsOfficer = "reports.officer";
    /// <summary>
    /// Prepare and issue the media blotter and public statistics, the only outputs that leave the agency (D37 to D43).
    /// Restricted access: what is issued cannot be recalled. Its handlers also require <see cref="RestrictedJuvenile"/>,
    /// <see cref="RestrictedSensitive"/> and the read permission of each record type the output reads.
    /// </summary>
    public const string ReportsPublic = "reports.public";

    // Restricted records (roadmap 1.3, D11, D16): who sees a record carrying a restriction without taking part in it.
    // Who qualifies through their part in a record (author, contributor, investigator, task assignee) is fixed in code.
    /// <summary>See juvenile records (Texas: Family Code 58.008): a subject was under the juvenile age at the conduct.</summary>
    public const string RestrictedJuvenile = "restricted.juvenile";
    /// <summary>See records marked Sensitive by a person.</summary>
    public const string RestrictedSensitive = "restricted.sensitive";
    /// <summary>See records marked Internal by a person, or by their owning unit's default (internal affairs, for example).</summary>
    public const string RestrictedInternal = "restricted.internal";
    /// <summary>
    /// See records a court ordered restricted from the public (roadmap 1.20; 3.3 D15) in an agency whose <c>NondisclosureAccess</c>
    /// setting is <c>PermissionOnly</c>: then only its holders do, the record's own writer included. At the setting's default,
    /// <c>AllReaders</c>, it opens nothing more. Held agency-wide only.
    /// </summary>
    public const string RestrictedNondisclosure = "restricted.nondisclosure";
    /// <summary>
    /// Open a record a court sealed (roadmap 1.20; 3.3 D18): nothing else does, not the reader's part in it, a place on its access
    /// list or any other permission. Held by one role alone, <see cref="RoleNames.CustodianOfRecords"/>
    /// (<see cref="RolePermissions.HeldOnlyBy"/>), and agency-wide only.
    /// </summary>
    public const string RestrictedSealed = "restricted.sealed";
    /// <summary>
    /// Apply Sensitive and Internal to a record one can see, with a reason, lift them, and edit its access list (PR 4c).
    /// Gives no sight of a record of its own (D37): lifting a category needs its own permission, and the list is set only
    /// by a holder of every category the record carries, and only while a person's restriction is on it.
    /// </summary>
    public const string RecordRestrict = "record.restrict";

    // Cases (follow-up investigations)
    public const string CaseRead = "case.read";
    /// <summary>Work a case: log activity, tasks, closure and suspension requests, prosecutor filings.</summary>
    public const string CaseWork = "case.work";
    /// <summary>Open, screen, assign, approve or return closure, reopen; see the caseload; act on others' cases.</summary>
    public const string CaseSupervise = "case.supervise";

    // Reference data
    public const string ChargeRead = "charge.read";
    /// <summary>Load the state's charge catalog into the agency.</summary>
    public const string ChargeSeed = "charge.seed";
    public const string PicklistRead = "picklist.read";
    public const string ConfigRead = "config.read";

    // Agency administration, each separately grantable. None of them gives access to records.
    public const string AdminCharges = "admin.charges";
    /// <summary>Picklist items and picklist settings.</summary>
    public const string AdminPicklists = "admin.picklists";
    /// <summary>NCIC code tables and the conversion of legacy descriptor codes.</summary>
    public const string AdminCodeTables = "admin.code-tables";
    public const string AdminConfig = "admin.config";
    /// <summary>The nickname list, and reading whether the region links names by itself (its choice: <see cref="JurisdictionSettings"/>).</summary>
    public const string AdminNameIndex = "admin.name-index";
    /// <summary>Rebuild the read models.</summary>
    public const string AdminMaintenance = "admin.maintenance";
    public const string AdminUsers = "admin.users";
    public const string AdminAgencies = "admin.agencies";
    /// <summary>Change which permissions each of the agency's roles holds.</summary>
    public const string AdminRoles = "admin.roles";
    /// <summary>Manage the agency's units, shifts and personnel assignments (roadmap 1.3).</summary>
    public const string AdminOrg = "admin.org";
    /// <summary>
    /// Load the agency's beats, districts and other area layers, and choose from which day each version of them applies (roadmap 1.12, D27).
    /// Every report's area follows from it. Reading them takes <see cref="LocationRead"/> alone.
    /// </summary>
    public const string AdminGeofile = "admin.geofile";

    public const string AuditRead = "audit.read";

    /// <summary>
    /// Manage the audit log (roadmap 1.4, D20; CJIS AU-9(4)): its settings (retention, the purge suspension, recording
    /// reference reads), and see who read the log and what its integrity checks found. Admin only by default, not Command:
    /// someone whose use of the system is being looked into must not see who is looking, nor change how long the trail is kept.
    /// </summary>
    public const string AuditManage = "audit.manage";

    // Jurisdiction-level powers of the Super role, outside any agency.
    public const string SuperAuditRead = "super.audit-read";

    /// <summary>
    /// <see cref="AuditManage"/> for the audit trail outside any one agency (D20): see who read the log and what its integrity
    /// checks found across the jurisdictions, and, from a later part of roadmap 1.4, acknowledge breaks and alerts in the
    /// shared <c>records:</c> and <c>access:system</c> chains.
    /// </summary>
    public const string SuperAuditManage = "super.audit-manage";
    public const string SuperJurisdictions = "super.jurisdictions";

    /// <summary>
    /// Set up a new agency in the jurisdiction and apply its defaults (roadmap 1.26). Held by a jurisdiction admin (the Admin
    /// role of a user with no agency of their own, made on the Super pages), never by an agency's roles: see
    /// <see cref="RolePermissions.IsGrantedInJurisdiction"/>.
    /// </summary>
    public const string AgencySetUp = "jurisdiction.agency-setup";

    /// <summary>
    /// Change the region's settings (roadmap 3.11, D15): a value every agency of the jurisdiction starts from, a lock on one,
    /// name auto-linking and the Google Maps key. Held as <see cref="AgencySetUp"/> is, by a jurisdiction admin alone, and it
    /// gives no access to any agency's records.
    /// </summary>
    public const string JurisdictionSettings = "jurisdiction.settings";

    /// <summary>
    /// True for the jurisdiction-level powers (the Super role's, and a jurisdiction admin's), which no agency role can hold:
    /// they are decided by the user's own roles and home agency, never by the agency they are working in.
    /// </summary>
    public static bool IsJurisdictionLevel(string permission) =>
        permission.StartsWith("super.", StringComparison.Ordinal) || permission.StartsWith("jurisdiction.", StringComparison.Ordinal);

    /// <summary>Every permission, in catalogue order.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        IncidentRead, IncidentWrite, IncidentDelete, IncidentReopen, IncidentArchive, IncidentVoid, IncidentApprove, IncidentClear, IncidentCorrectNumber, IncidentRecordsCheck,
        ArrestRead, ArrestWrite, ArrestDelete, ArrestApprove,
        CitationRead, CitationWrite, CitationDelete,
        NameRead, NameWrite, NameDelete, NameMerge,
        LocationRead, LocationWrite, LocationDelete,
        PropertyRead, PropertyWrite, PropertyDelete,
        EvidenceRead, EvidenceIntake, EvidenceCustody, EvidenceApproveDisposition, EvidenceHold, EvidenceAudit, EvidenceManage,
        VehicleRead, VehicleWrite, VehicleDelete, VehicleSupervise,
        ProtectionOrderRead, ProtectionOrderServe, ProtectionOrderWrite, ProtectionOrderConfidential, ProtectionOrderDelete,
        WarrantRead, WarrantServe, WarrantRecall, WarrantWrite, WarrantValidate, WarrantConfidential, WarrantDelete,
        FieldContactRead, FieldContactWrite, FieldContactReview, FieldContactDelete, FieldContactManage,
        RecordsRead, RecordsWrite, RecordsDelete, RecordsRoute, RecordsPrint, RecordsExport, RecordsPseudonym,
        ReleaseRead, ReleaseWrite, ReleasePrepare, ReleaseIssue,
        CourtOrderRead, CourtOrderWrite, CourtOrderConfirm, CourtOrderCarryOut,
        RetentionRead, RetentionHold, RetentionWrite, RetentionApprove, RetentionCarryOut,
        NibrsReport, NibrsSubmit,
        InterfaceRead, InterfaceConfigure, InterfaceActivate, InterfaceKeys, InterfaceReview, InterfaceReplay, InterfaceContent, InterfaceAudit,
        CallRead, CallRemarks,
        LookupRun, LookupHistory, LookupFile, LookupAnswers, LookupDisseminate, LookupAudit, LookupOperators, LookupConfigure,
        ReportsRun, ReportsBuild, ReportsOfficer, ReportsPublic,
        RestrictedJuvenile, RestrictedSensitive, RestrictedInternal, RestrictedNondisclosure, RestrictedSealed, RecordRestrict,
        CaseRead, CaseWork, CaseSupervise,
        ChargeRead, ChargeSeed, PicklistRead, ConfigRead,
        AdminCharges, AdminPicklists, AdminCodeTables, AdminConfig, AdminNameIndex, AdminMaintenance, AdminUsers, AdminAgencies, AdminRoles, AdminOrg, AdminGeofile,
        AuditRead, AuditManage,
        SuperAuditRead, SuperAuditManage, SuperJurisdictions, AgencySetUp, JurisdictionSettings,
    ];

    /// <summary>
    /// Permissions that no longer exist, which a role stored before they went may still name: <c>demo.test-data</c>, the
    /// removed Test Data page's (classic A3, #707; removed with the demo-only request check in classic A3b, the owner's ruling of
    /// 13 December, about 15:34). Nobody holds one (<c>RoleGrants.Held</c> keeps agency permissions only); a start-up step
    /// drops them from the roles that store them (<c>RetiredPermissionCleanup</c>), and a configuration file that names one
    /// imports without it. A retired name is never reused.
    /// </summary>
    public static readonly IReadOnlySet<string> Retired = new HashSet<string>(["demo.test-data"], StringComparer.Ordinal);

    /// <summary>The permissions an agency may give its roles: every one but the jurisdiction-level ones.</summary>
    public static readonly IReadOnlyList<string> Agency = All.Where(p => !IsJurisdictionLevel(p)).ToArray();
}
