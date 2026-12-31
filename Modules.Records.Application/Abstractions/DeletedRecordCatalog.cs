namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Every soft-deletable type the database holds, and who sees it once deleted (roadmap 1.3, D30): the table in
/// "Deleted records (D30)" of <c>Documents/specs/1.3-permissions-remaining.md</c>, in code. Every entity with a soft-delete
/// flag (<c>IsDeleted</c>, which every aggregate inherits) is listed once, as a record type with the permission that
/// sees and restores its deleted rows, as part of another type (it is seen with its owner), as removed for everyone,
/// or as reference data. <c>DeletedRecordCatalogTests</c> fails when an entity with the flag is missing, so a new
/// soft-deletable type cannot be added without deciding who sees it deleted.
/// </summary>
/// <remarks>
/// The rule itself is in <see cref="RecordAccess"/> (<c>CanSeeDeleted…</c>) and in <c>WhereVisibleTo</c> and the owner
/// checks (<c>AgencyRecordAccess</c>); this catalogue names it per type so it cannot be forgotten.
/// </remarks>
public static class DeletedRecordCatalog
{
    /// <summary>How a type's deleted rows are seen.</summary>
    public enum Kind
    {
        /// <summary>A record type: its deleted rows are seen only by holders of <see cref="Entry.Permission"/>.</summary>
        Record,

        /// <summary>Part of another type (<see cref="Entry.PartOf"/>): seen, deleted or not, only with its owner.</summary>
        PartOf,

        /// <summary>Deleted for everyone: nobody sees or restores a deleted row.</summary>
        RemovedForEveryone,

        /// <summary>Reference data, configuration or a log, not a record: deactivated or never deleted, seen by its administrators.</summary>
        NotARecord,
    }

    /// <param name="Type">The entity's CLR type name.</param>
    /// <param name="Kind">How its deleted rows are seen.</param>
    /// <param name="Permission">For a record type, the permission that sees (and restores) its deleted rows.</param>
    /// <param name="Scope">For a record type, where that permission reaches: the agency, or the jurisdiction (shared index).</param>
    /// <param name="PartOf">For a part, the type (or types, joined by "and") it is seen with.</param>
    /// <param name="Why">Why it is classed so.</param>
    public sealed record Entry(string Type, Kind Kind, string? Permission, string? Scope, string? PartOf, string Why);

    private const string Agency = "Agency";
    private const string Jurisdiction = "Jurisdiction";

    public static IReadOnlyList<Entry> All { get; } =
    [
        // Record types (the D30 table).
        new("Incident", Kind.Record, Permissions.IncidentDelete, Agency, null, "A draft incident deleted by mistake; restored by incident.delete."),
        new("Arrest", Kind.Record, Permissions.ArrestDelete, Agency, null, "A draft arrest (D31); restored by arrest.delete."),
        new("Citation", Kind.Record, Permissions.CitationDelete, Agency, null, "A draft citation (D31); restored by citation.delete."),
        new("Narrative", Kind.Record, Permissions.RecordsDelete, Agency, null, "Its owner must also be readable (D5)."),
        new("Attachment", Kind.Record, Permissions.RecordsDelete, Agency, null,
            "A file on a record removed with a reason (1.8, D8 and D27); its owner must also be readable, as a narrative's."),
        new("Name", Kind.Record, Permissions.NameDelete, Jurisdiction, null, "The shared index (D29)."),
        new("Location", Kind.Record, Permissions.LocationDelete, Jurisdiction, null, "The shared index (D29)."),
        new("PropertyItem", Kind.Record, Permissions.PropertyDelete, Jurisdiction, null, "The shared index (D29); an item that cannot be told apart stays its agency's."),
        new("Vehicle", Kind.Record, Permissions.VehicleDelete, Jurisdiction, null,
            "The vehicle index (1.9), shared like names (D29); a deleted vehicle is shown to no one yet, and restored by vehicle.delete, by id."),
        new("ProtectionOrder", Kind.Record, Permissions.ProtectionOrderDelete, Agency, null,
            "An order entered by mistake (1.18); restored by protection-order.delete, by id. No list or read shows a deleted order yet."),
        new("Warrant", Kind.Record, Permissions.WarrantDelete, Agency, null,
            "A warrant entered in error with nothing recorded on it (1.16, D25); restored by warrant.delete, by id. No list or read shows a deleted warrant yet."),
        new("FieldContact", Kind.Record, Permissions.FieldContactDelete, Agency, null,
            "A field contact entered in error (1.17, D10); restored by fieldcontact.delete. No request reads one yet."),

        // Parts of a record type, seen with it.
        new("IncidentReadModel", Kind.PartOf, null, null, "Incident", "The incident's projection; it keeps deleted incidents, filtered by WhereVisibleTo."),
        new("FieldContactReadModel", Kind.PartOf, null, null, "FieldContact", "The field contact's projection (1.17); it keeps deleted contacts, flagged, for those who may see them and for retention (D19)."),
        new("Case", Kind.PartOf, null, null, "Incident", "A case is never deleted on its own; it follows its incident (incident.delete)."),
        new("CaseActivity", Kind.PartOf, null, null, "Case", "The case's activity log."),
        new("CaseTask", Kind.PartOf, null, null, "Case", "The case's tasks."),
        new("CaseSolvabilityAssessment", Kind.PartOf, null, null, "Case", "The case's screening history."),
        new("CaseFiling", Kind.PartOf, null, null, "Case", "A filing with the prosecutor on the case."),
        new("CaseFilingExport", Kind.PartOf, null, null, "Case", "A filing packet's export log."),
        new("IncidentChargeLink", Kind.PartOf, null, null, "Incident", "A charge on the incident."),
        new("IncidentFamilyViolence", Kind.PartOf, null, null, "Incident", "The incident's family violence section: the notice to each victim, their injuries, the emergency order (post-MVP item 7)."),
        new("ArrestChargeLink", Kind.PartOf, null, null, "Arrest", "A charge on the arrest."),
        new("ArrestTracking", Kind.PartOf, null, null, "Arrest", "The arrest's booking and state tracking numbers (post-MVP item 5)."),
        new("ArrestCustody", Kind.PartOf, null, null, "Arrest", "Where the arrested person went, the magistrate, the release, and a juvenile's parent and referral (post-MVP items 5 and 6)."),
        new("ArrestAffidavit", Kind.PartOf, null, null, "Arrest", "What makes a narrative of the arrest its probable cause affidavit, and how it was sworn (post-MVP item 12). Deleting one deletes its narrative; this row is never deleted by itself."),
        new("CitationChargeLink", Kind.PartOf, null, null, "Citation", "A charge on the citation."),
        new("ArrestNameSnapshot", Kind.PartOf, null, null, "Arrest", "The arrest's copy of the arrestee."),
        new("CitationNameSnapshot", Kind.PartOf, null, null, "Citation", "The citation's copy of the defendant."),
        new("IncidentArrestLink", Kind.PartOf, null, null, "Incident and Arrest", "A link between two records: seen only when both ends are."),
        new("IncidentCitationLink", Kind.PartOf, null, null, "Incident and Citation", "A link between two records: seen only when both ends are."),
        new("NameInvolvement", Kind.PartOf, null, null, "Incident, Arrest or Citation", "A person on a report, seen with the report (its owner)."),
        new("LocationInvolvement", Kind.PartOf, null, null, "Incident, Arrest or Citation", "A place on a report, seen with the report (its owner)."),
        new("PropertyInvolvement", Kind.PartOf, null, null, "Incident, Arrest or Citation", "Property on a report, seen with the report (its owner)."),
        new("VehicleInvolvement", Kind.PartOf, null, null, "Incident or Arrest", "A vehicle on a report, seen with the report (its owner)."),
        new("NarrativeLink", Kind.PartOf, null, null, "Narrative", "Where a narrative is attached; seen with the narrative and its owner."),
        new("MugshotLink", Kind.PartOf, null, null, "Mugshot", "Where a photo is attached; removed with the link."),
        new("NameProposedUpdate", Kind.PartOf, null, null, "Name", "A proposed update to a name record."),
        new("NameDuplicateCandidate", Kind.PartOf, null, null, "Name", "A possible-duplicate pair of names."),
        new("NameMerge", Kind.PartOf, null, null, "Name", "A name merge; undone, never deleted."),
        new("CitationVehicleLink", Kind.PartOf, null, null, "Citation",
            "Which index vehicle a citation's vehicle is (1.9, D16), seen with the citation and only in its agency; handed back to the indexer, never deleted."),
        new("PremiseNote", Kind.PartOf, null, null, "Location",
            "One agency's hazard note on a place (1.12), seen with the location; one that no longer holds is removed with a reason and kept, never deleted."),
        new("VehicleStatusEntry", Kind.PartOf, null, null, "Vehicle",
            "One agency's entry in a vehicle's status history (1.9), seen with the vehicle and only in its own agency; an entry made in error is removed with a reason and stays in the history, never deleted."),

        // Deleted for everyone.
        new("ReleaseRequest", Kind.RemovedForEveryone, null, null, null,
            "A public information request (1.19) is kept, never deleted; were one deleted, no one would see it. A delete added later joins the record types."),
        new("ReleaseCopy", Kind.RemovedForEveryone, null, null, null,
            "A release copy (1.19) is kept with its request, never deleted; were one deleted, no one would see it."),
        new("ReleaseLetter", Kind.RemovedForEveryone, null, null, null,
            "A letter to a records requester (3.4) is never deleted: one that did not go out is thrown away with a reason and stays a row."),
        new("CourtOrder", Kind.RemovedForEveryone, null, null, null,
            "A court order is withdrawn or closed, never deleted (roadmap 1.20 and 3.3): no request sets the flag, and a row that carried it would be seen by nobody."),
        new("FieldContactDisposal", Kind.RemovedForEveryone, null, null, null,
            "The record of a disposal of expired field contacts (1.17, D20) is confirmed or withdrawn, never deleted: no request sets the flag, and a row that carried it would be seen by nobody."),
        new("VictimPseudonym", Kind.RemovedForEveryone, null, null, null,
            "A victim's pseudonym (1.19) is kept so every release names them the same way, never deleted; were one deleted, no one would see it."),
        new("DigitalEvidenceReference", Kind.RemovedForEveryone, null, null, null,
            "A reference to a recording another system holds (1.11, D22): withdrawn with a reason and kept, never deleted; were one deleted, no one would see it."),
        new("NibrsReportState", Kind.RemovedForEveryone, null, null, null,
            "What the state program holds of a report (1.2): kept, never deleted (a report the state deleted is a status of the row); were a row deleted, no one would see it. "
            + "It is not part of its source: it stays listed after the source is deleted, which is when the state must be asked to delete the report (the ruling of 2026-11-29)."),
        new("SavedReport", Kind.RemovedForEveryone, null, null, null,
            "A custom report's definition (1.28, D25): deleted by its owner or an administrator, it no longer lists or runs, and nothing restores it; its change rows keep each version."),
        new("ReportCodeGroup", Kind.RemovedForEveryone, null, null, null,
            "An agency code group (1.28, D26): deleted as a saved report is, and nothing restores it."),
        new("Mugshot", Kind.RemovedForEveryone, null, null, null,
            "A photo is deleted when its last link is removed (records.write), and its stored file with it; nothing restores it, so nobody sees a deleted one."),

        // Reference data, configuration and logs.
        new("Charge", Kind.NotARecord, null, null, null, "The agency's charge catalog: retired rows leave the pickers; seen by its administrators."),
        new("PicklistItem", Kind.NotARecord, null, null, null, "Picklist values: deactivated, seen by their administrators."),
        new("ReleaseLetterWording", Kind.NotARecord, null, null, null, "An agency's own wording of a kind of letter (3.4): changed or emptied, never deleted; seen by its administrators."),
        new("NarrativeTemplate", Kind.NotARecord, null, null, null, "An agency's narrative template (2.4): switched off, never deleted; seen by its administrators."),
        new("ReportEntryType", Kind.NotARecord, null, null, null, "One of an agency's \"What happened?\" types (4.13): switched off, never deleted; seen by its administrators."),
        new("AddedField", Kind.NotARecord, null, null, null, "A field an agency added to its reports (4.11): deleted for good, with its wordings, while no report holds an answer; its change row keeps its name."),
        new("PicklistSetting", Kind.NotARecord, null, null, null, "Picklist configuration."),
        new("AgencyConfiguration", Kind.NotARecord, null, null, null, "An agency setting: deleting it restores the default."),
        new("JurisdictionSetting", Kind.NotARecord, null, null, null, "A region's setting (3.11): deleting it restores the default for its agencies."),
        new("JurisdictionPicklist", Kind.NotARecord, null, null, null, "A region's published picklist (3.11): deleted when it stops publishing it; each agency keeps its own items."),
        new("JurisdictionPicklistCopy", Kind.NotARecord, null, null, null, "What a region's list gave an agency's picklist item (3.11): never deleted."),
        new("AgencyRole", Kind.NotARecord, null, null, null, "An agency's changed role."),
        new("AgencyRoleSetting", Kind.NotARecord, null, null, null, "A role's setting (3.11): deleting it gives its people the agency's."),
        new("AgencyModule", Kind.NotARecord, null, null, null, "An agency's module state."),
        new("PermissionConflict", Kind.NotARecord, null, null, null,
            "An agency's pair of permissions kept apart (1.3 PR 7c): removed by its command, its change rows kept."),
        new("AgencyPrintLogo", Kind.NotARecord, null, null, null, "The agency's print logo."),
        new("OrgUnit", Kind.NotARecord, null, null, null, "A unit: deactivated, never deleted (1.3)."),
        new("Shift", Kind.NotARecord, null, null, null, "A shift: deactivated, never deleted (1.3)."),
        new("AreaLayer", Kind.NotARecord, null, null, null, "A layer of an agency's areas, such as its beats (1.12, D14): never deleted."),
        new("AreaLayerVersion", Kind.NotARecord, null, null, null,
            "A layer's boundaries from a date on (1.12, D14): a draft's deletion removes it for good, and one put in force is never deleted."),
        new("AreaStampRun", Kind.NotARecord, null, null, null, "A pass that gave an agency's reports their areas (1.12, D21, D22): never deleted."),
        new("EvidenceStorageLocation", Kind.NotARecord, null, null, null, "An evidence storage location: deactivated, never deleted (1.11, D10)."),
        new("EvidenceItem", Kind.NotARecord, null, null, null,
            "An evidence item (1.11, D6): never deleted or soft deleted, the save refuses it; its custody ends by a disposition, and its chain of custody is insert-only. "
            + "A court order that removes the report it was taken in on takes both for good (1.20 PR 4d-1)."),
        new("EvidenceInventory", Kind.NotARecord, null, null, null,
            "An inventory or audit of a storage location (1.11, D19): cancelled or completed, never deleted or soft deleted, the save refuses it; its lines are insert-only."),
        new("EvidenceHold", Kind.NotARecord, null, null, null,
            "A hold on evidence (1.11, D11): never edited, deleted or soft deleted, the save and the database refuse it; a lift ends it and both are kept. "
            + "A court order that removes the report takes it for good, with the report's evidence (1.20 PR 4d-1), and leaves nothing to list here."),
        new("EvidenceHoldRelease", Kind.NotARecord, null, null, null,
            "The lift or release of a hold on evidence (1.11, D11): insert-only, like the hold."),
        new("EvidenceDispositionRequest", Kind.NotARecord, null, null, null,
            "A request to dispose of evidence (1.11, D14): cancelled or decided, never deleted or soft deleted, the save and the database refuse it; "
            + "a court order that removes the report of its last item takes it for good (1.20 PR 4d-1)."),
        new("Personnel", Kind.NotARecord, null, null, null, "Dated assignments: ended or cancelled, never deleted (1.3)."),
        new("NameNickname", Kind.NotARecord, null, null, null, "The jurisdiction's nickname table (William and Bill), not a name's own: pairs are switched off, never deleted."),
        new("RecordOutput", Kind.NotARecord, null, null, null, "The print and export log (1.7): never deleted."),
        new("PreparedPublicOutput", Kind.NotARecord, null, null, null,
            "A media blotter or public statistics table prepared for release (1.21, D40): kept with its decisions, never deleted; a correction is prepared afresh."),
        new("IssuedPublicOutput", Kind.NotARecord, null, null, null,
            "What left the agency (1.21, D40): the issued output, its records and its cells, kept with its stored file and never deleted."),
        new("NibrsSubmission", Kind.NotARecord, null, null, null,
            "A log of what was sent to the state program (1.15, D1, D24): a month's NIBRS submission with its items, file and responses, discarded or withdrawn but never deleted."),
        new("InterfaceConnection", Kind.NotARecord, null, null, null,
            "An agency's set-up of an outside system (1G.0, D2): retired, never deleted (its delete refuses), seen by its administrators with its history."),
        new("Lookup", Kind.NotARecord, null, null, null,
            "A state or national lookup (1G.1, D11): the log of who asked what, never deleted by a person (its delete refuses)."),
        new("LookupOperator", Kind.NotARecord, null, null, null,
            "A person's record as an operator of the state's system (1G.1, D7): ended, never deleted (its delete refuses), kept with its history."),
        new("InterfaceMessage", Kind.NotARecord, null, null, null,
            "A message to or from an outside system (1G.0, D8, D9): a log, never soft deleted (its delete refuses); its content goes after the agency's period, a test message after 7 days."),
        new("InterfaceMapping", Kind.NotARecord, null, null, null,
            "A version of a connection's mapping (1G.0 PR 4): never deleted (its delete refuses); a draft is discarded, a live version gives way to a later one."),
        new("InterfaceRule", Kind.NotARecord, null, null, null,
            "A version of what a connection is sent (1G.0 PR 12b, D26): never deleted (its delete refuses); a draft is discarded, a live version gives way to a later one or is turned off."),
        new("InterfaceSendState", Kind.NotARecord, null, null, null,
            "Where a record stands with a connection (1G.0 PR 12b, D21): the delivery worker's own, never deleted by a person (its delete refuses); it goes when a court order removes its record."),
        new("InterfaceOutsideReference", Kind.NotARecord, null, null, null,
            "What a jail's system says of an arrest it was sent (1G.0 PR 13b, D24): never deleted by a person (its delete refuses); it goes when a court order removes its record."),
        new("InterfaceCrosswalkEntry", Kind.NotARecord, null, null, null,
            "A value of theirs in a connection's crosswalk and its answer (1G.0 PR 4, D9): never deleted (its delete refuses), answered instead."),
        new("CallForService", Kind.NotARecord, null, null, null,
            "Dispatch's call for service (1G.0 PR 5a, D10): dispatch's record, replaced by its newer messages, never deleted by a person (its delete refuses)."),
        new("CallIncidentLink", Kind.NotARecord, null, null, null,
            "A report and the call it was started from (1G.0 PR 5a, D12): it says where the report came from, never deleted (its delete refuses)."),
        new("InterfaceSuggestion", Kind.NotARecord, null, null, null,
            "What an outside system's message proposes for a report (1G.0 PR 5b, D14): answered by a person, never deleted by one (its delete refuses); it goes with its call."),
        new("InterfaceRecordSource", Kind.NotARecord, null, null, null,
            "Which message a report or a change to it came from (1G.0 PR 5b, D15): never deleted (its delete refuses); undoing the accept is noted on it."),
    ];

    /// <summary>The entry for <paramref name="type"/> (a CLR type name), or null when the type is not listed.</summary>
    public static Entry? Find(string type) => All.FirstOrDefault(e => e.Type == type);
}
