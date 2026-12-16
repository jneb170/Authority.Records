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
    public void No_typed_text_is_written_into_a_message_unmasked()
    {
        // Any reason the factory puts in a message goes through Scrubbed(...). A new message that interpolates one
        // directly fails here, whichever event it is for.
        var source = File.ReadAllText(Path.Combine(SolutionRoot(), "Shared.Infrastructure", "Audit", "AuditLogEntryFactory.cs"));
        const string names = "Reason|Comments?|Notes?|Remarks|Explanation|Justification|Recipient|FilterDescription|Reference|RoleDisplayName|RoleDescription";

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
