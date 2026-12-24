using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// Roadmap 1.4, the conductor's ruling after #333: a reason a user typed into a change is record content, so the record
/// keeps it as typed and its change row keeps it readable. Every SSN- or phone-shaped run in it is still masked, in the
/// row's message and its payload, as it is in search text (CJIS AU-3(3)).
/// </summary>
public sealed class TypedTextAuditTests
{
    private const string Ssn = "123-45-6789";
    private const string Phone = "512-555-0147";
    private const string Typed = "Duplicate of a report for " + Ssn + ", called back on " + Phone;

    public static TheoryData<Type> EventsWithTypedText()
    {
        var data = new TheoryData<Type>();
        foreach (var type in typeof(DomainEvent).Assembly.GetTypes()
                     .Where(t => typeof(IDomainEvent).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false }))
        {
            var closed = type.IsGenericTypeDefinition ? type.MakeGenericType(typeof(Incident)) : type;
            if (AuditLogEntryFactory.TypedTextProperties(closed).Count > 0)
                data.Add(closed);
        }
        return data;
    }

    [Fact]
    public void The_reasons_of_the_changes_the_ruling_names_are_typed_text()
    {
        // The list the spec gives; a new event with a reason joins it by its property's name.
        Type[] named =
        [
            typeof(IncidentVoidedDomainEvent), typeof(IncidentReopenedDomainEvent), typeof(IncidentAmendmentStartedDomainEvent),
            typeof(ArrestAmendmentStartedDomainEvent),
            typeof(LockOverriddenDomainEvent<Incident>), typeof(IncidentExceptionalClearanceChangedDomainEvent),
            typeof(CitationCorrectedDomainEvent), typeof(IncidentNumberCorrectedDomainEvent),
        ];

        Assert.All(named, t => Assert.Contains("Reason", AuditLogEntryFactory.TypedTextProperties(t)));
        // Typed by a records clerk with no format check (1.2), so a pasted SSN or phone number is masked (#369's review).
        Assert.Contains("Reference", AuditLogEntryFactory.TypedTextProperties(typeof(NibrsReportAcceptedDomainEvent)));
    }

    [Fact]
    public void An_attachments_title_description_and_removal_reason_are_typed_text()
    {
        // Roadmap 1.8, D22: what the uploader typed is shown with the record, as a narrative's title is, so a pasted SSN or
        // phone number is masked in the change row. The file's original name is in no event at all.
        foreach (var type in new[] { typeof(AttachmentAddedDomainEvent), typeof(AttachmentDetailsChangedDomainEvent) })
        {
            var typed = AuditLogEntryFactory.TypedTextProperties(type);
            Assert.Contains("AttachmentTitle", typed);
            Assert.Contains("AttachmentDescription", typed);
        }
        Assert.Contains("RemovedReason", AuditLogEntryFactory.TypedTextProperties(typeof(AttachmentRemovedDomainEvent)));
    }

    [Theory]
    [MemberData(nameof(EventsWithTypedText))]
    public void Typed_text_in_a_change_rows_payload_is_masked(Type eventType)
    {
        var domainEvent = WithTypedText(eventType);

        var payload = AuditLogEntryFactory.Payload(domainEvent);

        Assert.DoesNotContain(Ssn, payload);
        Assert.DoesNotContain(Phone, payload);
        Assert.Contains("Duplicate of a report for [SSN], called back on [PHONE]", payload);
    }

    [Fact]
    public void A_voids_reason_is_readable_but_masked_in_its_message()
    {
        var message = Message(new IncidentVoidedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Typed, RecordStatus.Open));

        Assert.Equal("Incident voided (was Open). Reason: Duplicate of a report for [SSN], called back on [PHONE]", message);
    }

    [Fact]
    public void An_amendments_reason_is_masked_in_its_message()
    {
        var message = Message(new IncidentAmendmentStartedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Typed));

        Assert.EndsWith("Reason: Duplicate of a report for [SSN], called back on [PHONE]", message);
    }

    [Fact]
    public void An_arrest_amendments_reason_is_masked_in_its_message()
    {
        var message = Message(new ArrestAmendmentStartedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Typed));

        Assert.Equal("Amendment of the approved arrest report started. Reason: Duplicate of a report for [SSN], called back on [PHONE]", message);
    }

    [Fact]
    public void An_incident_number_corrections_reason_is_readable_but_masked_in_its_message()
    {
        var message = Message(new IncidentNumberCorrectedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), "26-00I07", "26-00107", Typed));

        Assert.Equal(
            "Incident number corrected from 26-00I07 to 26-00107. Reason: Duplicate of a report for [SSN], called back on [PHONE]",
            message);
    }

    [Fact]
    public void A_citation_corrections_reason_is_readable_but_masked_in_its_message()
    {
        var message = Message(new CitationCorrectedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Typed));

        Assert.Equal("Issued citation corrected. Reason: Duplicate of a report for [SSN], called back on [PHONE]", message);
        Assert.Equal("Issued citation corrected. No reason given (the agency does not require one).",
            Message(new CitationCorrectedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null)));
    }

    [Fact]
    public void A_lock_take_overs_reason_is_masked_in_its_message()
    {
        var message = Message(new LockOverriddenDomainEvent<Incident>(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, Typed, DateTime.UtcNow));

        Assert.EndsWith("Reason: Duplicate of a report for [SSN], called back on [PHONE]", message);
    }

    [Fact]
    public void An_attachments_rows_name_it_by_its_reference_and_mask_the_removal_reason()
    {
        // Roadmap 1.8, D21 and D22: typed as attachment rows, named INC-A3 on the record, never by the file's name; the title
        // and description stay out of the message (they are in the payload, masked).
        var attachmentId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var added = AuditLogEntryFactory.CreateFromDomainEvent(new AttachmentAddedDomainEvent(attachmentId, AttachmentOwnerTypes.Incident,
            ownerId, 3, "Photograph", Typed, Typed, null, RecordFileKinds.Image, 1234, new string('a', 64), userId), Guid.NewGuid(), userId);
        var changed = AuditLogEntryFactory.CreateFromDomainEvent(new AttachmentDetailsChangedDomainEvent(attachmentId,
            AttachmentOwnerTypes.Case, ownerId, 2, null, Typed, null, null, userId), Guid.NewGuid(), userId);
        var removed = AuditLogEntryFactory.CreateFromDomainEvent(new AttachmentRemovedDomainEvent(attachmentId, AttachmentOwnerTypes.Arrest,
            ownerId, 1, Typed, userId), Guid.NewGuid(), userId);
        var restored = AuditLogEntryFactory.CreateFromDomainEvent(new AttachmentRestoredDomainEvent(attachmentId, AttachmentOwnerTypes.Citation,
            ownerId, 4, userId), Guid.NewGuid(), userId);

        Assert.All(new[] { added, changed, removed, restored }, row => Assert.Equal("Attachment", row.RecordType));
        Assert.Equal(["Added", "DetailsChanged", "Removed", "Restored"], new[] { added, changed, removed, restored }.Select(r => r.ActionType));
        Assert.Equal("Attachment INC-A3 added (Image).", added.Message);
        Assert.Equal("Details of attachment CASE-A2 changed.", changed.Message);
        Assert.Equal("Attachment ARR-A1 removed as added in error. Reason: Duplicate of a report for [SSN], called back on [PHONE]",
            removed.Message);
        Assert.Equal("Attachment CIT-A4 restored.", restored.Message);
        Assert.Equal("Warning", removed.Severity);
    }

    [Fact]
    public void A_vehicle_status_removals_reason_is_readable_but_masked_in_its_message()
    {
        // Kept readable in the agency's audit trail (roadmap 1.9, #344), so masked as any typed reason.
        var message = Message(new VehicleStatusRemovedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Typed));

        Assert.EndsWith("Reason: Duplicate of a report for [SSN], called back on [PHONE]", message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("C")]
    public void An_exceptional_clearances_reason_is_masked_in_its_message(string? code)
    {
        var clearance = (IncidentExceptionalClearanceChangedDomainEvent)WithTypedText(typeof(IncidentExceptionalClearanceChangedDomainEvent));
        clearance = clearance with { Code = code, PreviousCode = "A", Date = new DateOnly(2026, 11, 1), PreviousDate = new DateOnly(2026, 10, 1) };

        var message = Message(clearance);

        Assert.DoesNotContain(Ssn, message);
        Assert.DoesNotContain(Phone, message);
        Assert.Contains("[SSN]", message);
    }

    [Fact]
    public void A_prints_recipient_and_an_exports_filter_are_masked_in_their_messages()
    {
        // Typed by the user who printed or exported (roadmap 1.7), so masked like a reason (from PR 4b part 2's review).
        var print = new RecordOutputRecordedDomainEvent(Guid.NewGuid(), 2026, 7, RecordOutputs.Print, RecordOutputs.Completed,
            "IncidentReport", "Pdf", "Incident", Guid.NewGuid(), 10023, null, "Jane Roe " + Phone, null, null, null, Guid.NewGuid());
        var export = print with
        {
            Kind = RecordOutputs.Export, OutputType = "NameList", Format = "Csv", Recipient = null,
            FilterDescription = "name contains \"" + Ssn + "\"", RowCount = 3,
        };

        foreach (var output in new IDomainEvent[] { print, export })
        {
            var entry = AuditLogEntryFactory.CreateFromDomainEvent(output, Guid.NewGuid(), Guid.NewGuid());
            Assert.DoesNotContain(Ssn, entry.Message + entry.Payload);
            Assert.DoesNotContain(Phone, entry.Message + entry.Payload);
        }
    }

    [Fact]
    public void A_releases_request_number_reads_as_issued_in_its_message()
    {
        // The recipient of a release (roadmap 1.19, #372) is the request it answers, numbered by the system. It goes
        // through the same mask as a print's recipient, which leaves a request number as it is.
        var release = new RecordOutputRecordedDomainEvent(Guid.NewGuid(), 2026, 7, RecordOutputs.Release, RecordOutputs.Completed,
            RecordOutputs.IncidentRelease, RecordOutputs.Pdf, "Incident", Guid.NewGuid(), 10023, null, "Request R-2026-000012", null, 5, 3,
            Guid.NewGuid());

        Assert.EndsWith(" Request R-2026-000012.", Message(release));
    }

    [Theory]
    [InlineData("DPS-0001", ", confirmation DPS-0001.")]
    [InlineData("123456789", ", confirmation [SSN].")]
    public void A_nibrs_confirmation_number_reads_as_typed_unless_it_is_shaped_like_an_ssn_or_a_phone(string typed, string ending)
    {
        // The state's confirmation number, typed by a records clerk with no format check (1.2). The report keeps it as
        // typed; its change row masks a run shaped like an SSN or a phone number, as any typed text (#369's review).
        var accepted = new NibrsReportAcceptedDomainEvent(Guid.NewGuid(), NibrsReportSourceKind.Incident, Guid.NewGuid(), 10023,
            NibrsReportType.GroupAIncident, "fingerprint", new DateOnly(2026, 11, 27), typed, null, Guid.NewGuid());

        Assert.EndsWith(ending, Message(accepted));
    }

    [Fact]
    public void The_name_and_description_an_agency_gives_a_role_are_readable_but_masked_in_its_messages()
    {
        // Roadmap 1.3R, R4: typed by the agency's administrator, as a report's name is.
        var id = Guid.NewGuid();
        var agency = Guid.NewGuid();
        const string Key = "custom-abcdef123456";
        const string Masked = "Duplicate of a report for [SSN], called back on [PHONE]";

        Assert.Equal($"Role {Key} (\"{Masked}\") created: holds nothing.",
            Message(new AgencyRoleCreatedDomainEvent(id, Guid.NewGuid(), agency, Key, Typed, null, null, [], [])));
        Assert.Equal($"Role {Key} renamed: name \"Reserve officer\" to \"{Masked}\"; description set to \"{Masked}\".",
            Message(new AgencyRoleRenamedDomainEvent(id, Guid.NewGuid(), agency, Key, "Reserve officer", Typed, null, Typed)));
        Assert.Equal($"Role {Key} (\"{Masked}\") described: description changed to \"{Masked}\" (was \"Volunteers\").",
            Message(new AgencyRoleRenamedDomainEvent(id, Guid.NewGuid(), agency, Key, Typed, Typed, "Volunteers", Typed)));
        Assert.Equal($"Role {Key} (\"{Masked}\") described: description cleared (was \"{Masked}\").",
            Message(new AgencyRoleRenamedDomainEvent(id, Guid.NewGuid(), agency, Key, Typed, Typed, Typed, null)));
        Assert.Equal($"Role {Key} (\"{Masked}\") retired: it grants nothing until reinstated.",
            Message(new AgencyRoleRetiredDomainEvent(id, Guid.NewGuid(), agency, Key, Typed)));
        Assert.Equal($"Role {Key} (\"{Masked}\") reinstated (confirmed as restricted access or limited to units: restricted.juvenile).",
            Message(new AgencyRoleReinstatedDomainEvent(id, Guid.NewGuid(), agency, Key, Typed, ["restricted.juvenile"])));
        Assert.Equal($"Role {Key} (\"{Masked}\") changed: added incident.read.",
            Message(new AgencyRolePermissionsChangedDomainEvent(id, Guid.NewGuid(), agency, Key, ["incident.read"], [], false, Typed)));
    }

    [Fact]
    public void The_name_an_agency_gives_an_interface_connection_is_masked_in_its_rows()
    {
        // Roadmap 1G.0, D2: typed by the agency's administrator, as a role's name is, so its payload and message are scrubbed.
        foreach (var type in new[]
                 {
                     typeof(InterfaceConnectionCreatedDomainEvent), typeof(InterfaceConnectionChangedDomainEvent),
                     typeof(InterfaceConnectionStatusChangedDomainEvent), typeof(InterfaceMessagesSentBackDomainEvent),
                     typeof(InterfaceRecordsSentAgainDomainEvent), typeof(InterfaceConnectionCheckedDomainEvent), typeof(InterfaceSigningSecretStoredDomainEvent),
                 })
            Assert.Contains("ConnectionName", AuditLogEntryFactory.TypedTextProperties(type));

        const string Masked = "Duplicate of a report for [SSN], called back on [PHONE]";
        var id = Guid.NewGuid();
        var agency = Guid.NewGuid();
        Assert.Equal($"Interface connection \"{Masked}\" made for the connector loopback, in set-up.",
            Message(new InterfaceConnectionCreatedDomainEvent(id, agency, "loopback", Typed)));
        Assert.Equal($"Interface connection \"{Masked}\": renamed.",
            Message(new InterfaceConnectionChangedDomainEvent(id, agency, Typed, "renamed")));
        Assert.Equal($"Interface connection \"{Masked}\": set-up to test.",
            Message(new InterfaceConnectionStatusChangedDomainEvent(
                id, agency, Typed, Modules.Records.Domain.Entities.Interfaces.InterfaceConnectionStatus.Setup,
                Modules.Records.Domain.Entities.Interfaces.InterfaceConnectionStatus.Test)));
        Assert.Equal($"Interface connection \"{Masked}\": 23 messages sent back to be processed again (Held, UnmatchedCode).",
            Message(new InterfaceMessagesSentBackDomainEvent(
                id, agency, Typed, TestMode: false, Modules.Records.Domain.Entities.Interfaces.InterfaceMessageOutcome.Held,
                Modules.Records.Domain.Entities.Interfaces.InterfaceHeldCause.UnmatchedCode, 23)));
        Assert.Equal($"Interface connection \"{Masked}\": 1 record to be sent again (a single arrest).",
            Message(new InterfaceRecordsSentAgainDomainEvent(id, agency, Typed, "a single arrest", 1)));
        Assert.Equal($"Interface connection \"{Masked}\": records to be sent again (arrests of a period).",
            Message(new InterfaceRecordsSentAgainDomainEvent(id, agency, Typed, "arrests of a period", null)));
        Assert.Equal($"Interface connection \"{Masked}\" checked: the other system answered and took our signature.",
            Message(new InterfaceConnectionCheckedDomainEvent(id, agency, Typed, true, Modules.Records.Domain.Entities.Interfaces.InterfaceFailureCause.None)));
        Assert.Equal($"Interface connection \"{Masked}\" checked: the check ended before an answer was known.",
            Message(new InterfaceConnectionCheckedDomainEvent(id, agency, Typed, false, Modules.Records.Domain.Entities.Interfaces.InterfaceFailureCause.None)));
        Assert.Equal($"Interface connection \"{Masked}\" checked: the other system answered too late.",
            Message(new InterfaceConnectionCheckedDomainEvent(id, agency, Typed, false, Modules.Records.Domain.Entities.Interfaces.InterfaceFailureCause.TimedOut)));
        Assert.Equal($"Interface connection \"{Masked}\" checked: the other system refused the message.",
            Message(new InterfaceConnectionCheckedDomainEvent(id, agency, Typed, false, Modules.Records.Domain.Entities.Interfaces.InterfaceFailureCause.RecordRefused)));
        Assert.Equal($"Interface connection \"{Masked}\": signing secret replaced.",
            Message(new InterfaceSigningSecretStoredDomainEvent(id, agency, Typed, true, DateTime.UnixEpoch)));
    }

    [Fact]
    public void The_name_an_agency_gives_a_field_it_adds_is_masked_in_its_rows()
    {
        // Roadmap 4.11, D12: typed by the agency's administrator, and so is the code of the role a field is about.
        foreach (var type in new[]
                 {
                     typeof(AddedFieldSavedDomainEvent), typeof(AddedFieldActiveChangedDomainEvent), typeof(AddedFieldMovedDomainEvent),
                     typeof(AddedFieldDeletedDomainEvent),
                 })
            Assert.Contains("FieldName", AuditLogEntryFactory.TypedTextProperties(type));
        Assert.Contains("PreviousFieldName", AuditLogEntryFactory.TypedTextProperties(typeof(AddedFieldSavedDomainEvent)));

        const string Masked = "Duplicate of a report for [SSN], called back on [PHONE]";
        var (id, agency) = (Guid.NewGuid(), Guid.NewGuid());
        var (was, now) = (new AddedFieldRules(AddedFieldKind.Number, Typed), new AddedFieldRules(AddedFieldKind.Date));
        Assert.Equal($"Added field \"{Masked}\" changed: renamed from \"{Masked}\"; number, now date; about \"{Masked}\", now about the event.",
            Message(new AddedFieldSavedDomainEvent(id, agency, Typed, Typed, false, now, was, false)), ignoreCase: true);
        // The role stands a level down in the payload, in the rules as they were and in those there are.
        var saved = AuditLogEntryFactory.CreateFromDomainEvent(
            new AddedFieldSavedDomainEvent(id, agency, "Portal report", null, false, was, was with { Prints = false }, false), Guid.NewGuid(), Guid.NewGuid());
        Assert.Contains("AboutRole", saved.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Ssn, saved.Message + saved.Payload);
        Assert.DoesNotContain(Phone, saved.Message + saved.Payload);
        Assert.Equal($"Added field \"{Masked}\" switched off.", Message(new AddedFieldActiveChangedDomainEvent(id, agency, Typed, false)));
        Assert.Equal($"Added field \"{Masked}\" moved from place 3 to 1.", Message(new AddedFieldMovedDomainEvent(id, agency, Typed, 3, 1)));
        Assert.Equal($"Added field \"{Masked}\" deleted.", Message(new AddedFieldDeletedDomainEvent(id, agency, Typed)));
    }

    [Fact]
    public void The_name_an_agency_gives_a_layer_of_its_areas_and_the_file_it_loads_are_masked_in_their_rows()
    {
        // Roadmap 1.12, D14, D23: typed by the agency's administrator, or by whoever named the file.
        Assert.Equal(["LayerName", "ParentLayerName", "PreviousLayerName"], AuditLogEntryFactory.TypedTextProperties(typeof(AreaLayerSavedDomainEvent)).Order(StringComparer.Ordinal));
        Assert.Equal(["FileName", "LayerName"], AuditLogEntryFactory.TypedTextProperties(typeof(AreaVersionChangedDomainEvent)).Order(StringComparer.Ordinal));

        const string Masked = "Duplicate of a report for [SSN], called back on [PHONE]";
        var (id, agency, digest) = (Guid.NewGuid(), Guid.NewGuid(), new string('a', 64));
        Assert.Equal($"Area layer \"{Masked}\" added (kind Beat; not used in what is published).",
            Message(new AreaLayerSavedDomainEvent(id, agency, Typed, null, "Beat", null, false, null, true)));
        Assert.Equal($"Area layer \"{Masked}\" changed, renamed from \"{Masked}\": name,parent,public outputs (kind Beat; may be used in what is published; within \"{Masked}\").",
            Message(new AreaLayerSavedDomainEvent(id, agency, Typed, Typed, "Beat", Typed, true, "name,parent,public outputs", false)));
        Assert.Equal($"Boundaries of area layer \"{Masked}\" from 2026-01-01 put in force (27 areas, 2 refused). It replaced the version of the same date. File of 2048 bytes, SHA-256 {digest}, named \"{Masked}\".",
            Message(new AreaVersionChangedDomainEvent(id, id, agency, AreaVersionChanges.Activated, Typed, new(2026, 1, 1), "GeoJson", Typed, 2048, digest, 27, 2, Guid.NewGuid())));
        Assert.Equal($"Boundaries of area layer \"Beats\" from 2026-01-01 loaded as a draft (27 areas). File of 2048 bytes, SHA-256 {digest}, named \"beats.csv\".",
            Message(new AreaVersionChangedDomainEvent(id, id, agency, AreaVersionChanges.Loaded, "Beats", new(2026, 1, 1), "AddressRanges", "beats.csv", 2048, digest, 27, 0, null)));
        // The longest names there can be push neither the counts nor the digest out of the row.
        var longest = Message(new AreaVersionChangedDomainEvent(
            id, id, agency, AreaVersionChanges.Deleted, new string('n', 100), new(2026, 1, 1), "GeoJson", new string('f', 255), 20_971_520, digest, 2000, 2000, null));
        Assert.Contains($"(2000 areas, 2000 refused). File of 20971520 bytes, SHA-256 {digest}, named \"fff", longest, StringComparison.Ordinal);
    }

    [Fact]
    public void Why_the_areas_of_reports_are_worked_out_again_is_masked_in_its_row()
    {
        // Roadmap 1.12, D21, D22.
        Assert.Equal(["LayerName"], AuditLogEntryFactory.TypedTextProperties(typeof(ReportsFirstStampedDomainEvent)));
        Assert.Equal(["LayerName", "RederiveReason"], AuditLogEntryFactory.TypedTextProperties(typeof(ReportAreasRederiveRequestedDomainEvent)).Order(StringComparer.Ordinal));

        const string Masked = "Duplicate of a report for [SSN], called back on [PHONE]";
        var (id, agency) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal($"The agency's reports were given their areas of layer \"{Masked}\" for the first time (1204 reports).",
            Message(new ReportsFirstStampedDomainEvent(id, id, agency, Typed, 1204)));
        Assert.Equal($"The areas of layer \"{Masked}\" are worked out again for the reports of 2026-01-01 to 2026-06-30 (17 that the user can see). Reason: {Masked}",
            Message(new ReportAreasRederiveRequestedDomainEvent(id, id, agency, Typed, new(2026, 1, 1), new(2026, 6, 30), Typed, 17)));
    }

    [Theory]
    [InlineData(true, false, "Warning")]
    [InlineData(false, true, "Warning")]
    [InlineData(false, false, "Information")]
    public void A_change_of_who_can_change_or_see_an_added_field_is_a_warning_both_ways(bool locked, bool restricted, string severity)
    {
        var (open, now) = (new AddedFieldRules(AddedFieldKind.Number), new AddedFieldRules(AddedFieldKind.Number, IsLocked: locked, IsRestricted: restricted, Prints: false));
        string Severity(AddedFieldRules rules, AddedFieldRules previous) => AuditLogEntryFactory.CreateFromDomainEvent(
            new AddedFieldSavedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), "Portal report", null, false, rules, previous, false), Guid.NewGuid(), Guid.NewGuid()).Severity;

        Assert.Equal((severity, severity), (Severity(now, open), Severity(open, now)));
    }

    [Fact]
    public void Who_can_see_an_added_field_is_never_cut_off_its_row_and_a_role_cannot_imitate_it()
    {
        // Names whose masked runs make them far longer than what was typed.
        var name = string.Concat(Enumerable.Repeat("123456789 ", 40));
        AddedFieldRules Rules(bool restricted, string? role = null) => new(AddedFieldKind.Number, role, IsRestricted: restricted);
        AddedFieldSavedDomainEvent Saved(AddedFieldRules rules, AddedFieldRules? previous) =>
            new(Guid.NewGuid(), Guid.NewGuid(), "Portal report", name, false, rules, previous, Created: previous is null);

        Assert.StartsWith("Added field \"Portal report\" changed: restricted, now anyone can see it; renamed from ", Message(Saved(Rules(false), Rules(true))));

        // A role's code has no rule on its characters: quotes and a line break in one do not read as the row's own words.
        var imitating = Message(Saved(Rules(false, "the event\"; locked;\nrestricted"), null));
        Assert.Contains("anyone can change it; anyone can see it; ", imitating);
        Assert.Contains("about \"the event?; locked;?restricted\"", imitating);
    }

    [Fact]
    public void A_long_confirmation_is_shortened_by_whole_permissions_and_an_assignments_sentence_for_it()
    {
        // Roadmap 1.3R PR 4a: a unit several modules are limited to can open more permissions than the message holds.
        var many = Enumerable.Range(0, 60).Select(i => $"permission.number{i:D2}").ToArray();

        var message = Message(new PersonnelAssignmentChangedDomainEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Assigned", new string('x', 600), many));

        Assert.True(message.Length <= 512);
        Assert.Contains("xxx… (confirmed as restricted access or limited to units: permission.number00, permission.number01, ", message);
        Assert.Matches(@"permission\.number\d\d and \d\d more\)\.$", message);
    }

    [Fact]
    public void A_role_changes_confirmation_is_named_ahead_of_a_list_too_long_for_the_message()
    {
        // Roadmap 1.3R, R10: the row names what was confirmed, however many permissions the change lists.
        var many = Enumerable.Range(0, 60).Select(i => $"permission.number{i:D2}").ToArray();

        var message = Message(new AgencyRolePermissionsChangedDomainEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Records", many, [], true, null, ["restricted.juvenile"]));

        Assert.StartsWith("Role Records changed (confirmed as restricted access or limited to units: restricted.juvenile): added permission.number00", message);
        Assert.True(message.Length <= 512, $"{message.Length} characters");
    }

    [Fact]
    public void An_acceptance_from_the_default_and_a_change_to_the_editors_own_role_say_so_ahead_of_the_lists()
    {
        // Roadmap 1.3R, R9 and R24.
        Assert.Equal("Role Records changed, accepted from the default (beyond what the editor holds: name.merge): added name.merge.",
            Message(RoleChange(["name.merge"], accepted: true, withoutHolding: ["name.merge"])));
        Assert.Equal("Role Records changed, accepted from the default (confirmed as restricted access or limited to units: release.prepare): added release.prepare. It now follows the default.",
            Message(RoleChange(["release.prepare"], accepted: true, confirmed: ["release.prepare"], followsDefault: true)));
        Assert.Equal("Role Records changed (changes the editor's own access): added name.merge.",
            Message(RoleChange(["name.merge"], own: true)));
        Assert.Equal("Role Records reinstated (changes the editor's own access).",
            Message(new AgencyRoleReinstatedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Records", null, [], ChangesEditorsOwnAccess: true)));

        // However long the lists and the name are, every mark is read; the payload holds the lists whole.
        var many = Enumerable.Range(0, 60).Select(i => $"permission.number{i:D2}").ToArray();
        var message = Message(RoleChange(many, accepted: true, withoutHolding: many, confirmed: many, own: true) with
        {
            RoleName = "custom-abcdef123456", RoleDisplayName = new string('n', 60),
        });
        Assert.True(message.Length <= 512, $"{message.Length} characters");
        Assert.StartsWith($"Role custom-abcdef123456 (\"{new string('n', 60)}\") changed, accepted from the default (beyond what the editor holds: permission.number00, ", message);
        Assert.Matches(@"permission\.number\d\d and \d\d more\) \(changes the editor's own access\) \(confirmed as restricted access or limited to units: permission\.number00, .* and \d\d more\): added", message);

        static AgencyRolePermissionsChangedDomainEvent RoleChange(
            string[] added, bool accepted = false, string[]? withoutHolding = null, string[]? confirmed = null, bool own = false, bool followsDefault = false)
            => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Records", added, [], followsDefault, null, confirmed,
                AcceptedFromDefault: accepted, AcceptedWithoutHolding: withoutHolding, ChangesEditorsOwnAccess: own);
    }

    [Fact]
    public void No_typed_text_is_written_into_a_message_unmasked()
    {
        // Any reason the factory puts in a message goes through Scrubbed(...). A new message that interpolates one
        // directly fails here, whichever event it is for.
        var source = File.ReadAllText(Path.Combine(SolutionRoot(), "Shared.Infrastructure", "Audit", "AuditLogEntryFactory.cs"));
        const string names = "Reason|Comments?|Notes?|Remarks|Explanation|Justification|Recipient|\\w*Description|\\w*Title|FileName|Reference|ReportName|GroupName|TemplateName|RoleDisplayName|ConnectionName|\\w*FieldName|\\w*LayerName|AboutRole|\\w*PlaceName|AptSuite";

        var direct = Regex.Matches(source, @"\{[A-Za-z_][\w.]*\.(" + names + @")\}")
            .Concat(Regex.Matches(source, @"\+\s*[A-Za-z_][\w.]*\.(" + names + @")\b"))
            .Concat(Regex.Matches(source, @"(?<!Scrubbed\()ReadProperty\(domainEvent, ""(" + names + @")""\)"))
            .Select(m => m.Value)
            .ToList();

        Assert.True(direct.Count == 0, $"Wrap in Scrubbed(...): {string.Join(", ", direct)}");
    }

    private static string Message(IDomainEvent domainEvent) =>
        AuditLogEntryFactory.CreateFromDomainEvent(domainEvent, Guid.NewGuid(), Guid.NewGuid()).Message;

    /// <summary>An event of <paramref name="type"/> with every typed-text property set to <see cref="Typed"/>.</summary>
    private static IDomainEvent WithTypedText(Type type)
    {
        var domainEvent = (IDomainEvent)RuntimeHelpers.GetUninitializedObject(type);
        foreach (var name in AuditLogEntryFactory.TypedTextProperties(type))
        {
            var property = type.GetProperty(name)!;
            if (property.SetMethod is { } set)
                set.Invoke(domainEvent, [Typed]);
            else
                type.GetField($"<{name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(domainEvent, Typed);
        }
        return domainEvent;
    }

    private static string SolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The solution root was not found.");
    }
}
