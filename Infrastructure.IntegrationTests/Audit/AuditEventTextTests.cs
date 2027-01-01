using System.Reflection;
using System.Text.Json;
using Infrastructure.IntegrationTests.Restrictions;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Attachments.Commands.RestoreAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Attachments;
using Shared.Infrastructure.Audit;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// The words of an entry's own message and event that the record's own screen keeps from a reader are kept from them in the log too: on the page, in the
/// details and by a search (the 1.4 specification, "What an entry's own text keeps back").
/// </summary>
public sealed class AuditEventTextTests : AuditLogOfRecordsHarness, IAsyncLifetime
{
    private const string Phone = "214-555-0143";

    private readonly TestUploads _uploads = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IRecordFileStore>(new MemoryRecordFileStore());
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
        var codes = new AuditValueTests.Codes();
        services.Replace(ServiceDescriptor.Singleton<IAuditIdentifierTokenizer>(codes));
        services.AddSingleton<IAuditIdentifierTokenLookup>(codes);
        services.AddSingleton<AuditIdentifierLookupLimiter>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    private void AsEditor()
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
    }

    /// <summary>The change entry of <paramref name="action"/> as the reader of the moment is shown it, which is listed whoever reads.</summary>
    private async Task<AuditLogEntryDto> EntryAsync(string recordType, string action) => Assert.Single(await RowsAsync(new(RecordType: recordType)),
        r => r.ActionType == action && r.Category == AuditCategories.Change);

    /// <summary>How many change entries of <paramref name="recordType"/> the reader of the moment finds by a word of the text.</summary>
    private async Task<int> FoundAsync(string recordType, string text) =>
        (await RowsAsync(new(RecordType: recordType, SearchText: text))).Count(r => r.Category == AuditCategories.Change);

    /// <summary>As <see cref="FoundAsync"/>, by the telephone number, as the code of one in a typed text is made: of its digits.</summary>
    private async Task<int> FoundByPhoneAsync(string recordType) =>
        (await RowsAsync(new(RecordType: recordType, IdentifierKind: nameof(AuditIdentifier.Phone), Identifier: "2145550143"))).Count(r => r.Category == AuditCategories.Change);

    private static void AssertLeftOut(AuditLogEntryDto entry, params string[] words)
    {
        foreach (var word in words)
        {
            Assert.DoesNotContain(word, entry.Message);
            Assert.DoesNotContain(word, entry.Payload);
        }
        Assert.Equal(AuditLogEventTexts.WithheldMessage, JsonDocument.Parse(entry.Payload).RootElement.GetProperty(AuditLogEventTexts.WithheldProperty).GetString());
        // Who did it and when stay.
        Assert.Equal(UserA, entry.UserId);
        Assert.False(entry.RecordRestricted);
    }

    private static void AssertWhole(AuditLogEntryDto entry, params string[] words)
    {
        foreach (var word in words)
            Assert.Contains(word, entry.Payload);
        Assert.DoesNotContain(AuditLogEventTexts.WithheldProperty, entry.Payload);
        Assert.DoesNotContain(AuditLogEventTexts.WithheldMessage, entry.Message);
    }

    [Fact]
    public async Task Why_a_contact_is_on_hold_and_until_when_is_for_who_answers_for_how_long_contacts_are_kept()
    {
        AsEditor();
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, await CreateLocationAsync(), UserA, TestFieldContacts.Unidentified(30, 40));
        await using (var db = CreateDb())
        {
            db.FieldContacts.Add(contact);
            await db.SaveChangesAsync();
        }
        var until = DateOnly.FromDateTime(ContactsJudgedAtUtc).AddDays(60);
        var hold = (await Send(new PlaceFieldContactHoldCommand(contact.Id, $"Quillfeather appeal, call {Phone}", until))).HoldId;
        await Send(new ReleaseFieldContactHoldCommand(contact.Id, hold, $"Dropped, says Larkspur at {Phone}"));

        AsReaderWithout(Permissions.FieldContactManage);
        var placed = await EntryAsync(AuditSubjects.FieldContact, "HoldPlaced");
        AssertLeftOut(placed, "Quillfeather", $"{until:yyyy-MM-dd}", "idt-");
        Assert.Equal($"Field contact put on hold. {AuditLogEventTexts.WithheldMessage}", placed.Message);
        Assert.Equal(contact.RecordNumber, placed.RecordNumber);
        AssertLeftOut(await EntryAsync(AuditSubjects.FieldContact, "HoldReleased"), "Larkspur", "idt-");
        Assert.Equal(0, await FoundAsync(AuditSubjects.FieldContact, $"{until:yyyy-MM-dd}"));
        Assert.Equal(1, await FoundAsync(AuditSubjects.FieldContact, "PUT ON hold"));
        Assert.Equal(0, await FoundByPhoneAsync(AuditSubjects.FieldContact));

        AsCustodian();
        placed = await EntryAsync(AuditSubjects.FieldContact, "HoldPlaced");
        AssertWhole(placed, "Quillfeather", $"{until:yyyy-MM-dd}");
        Assert.Contains($"{until:yyyy-MM-dd}", placed.Message);
        AssertWhole(await EntryAsync(AuditSubjects.FieldContact, "HoldReleased"), "Larkspur");
        Assert.Equal(1, await FoundAsync(AuditSubjects.FieldContact, $"{until:yyyy-MM-dd}"));
        Assert.Equal(2, await FoundByPhoneAsync(AuditSubjects.FieldContact));
    }

    [Fact]
    public async Task What_was_typed_about_a_removed_file_is_for_who_may_see_removed_files()
    {
        AsEditor();
        var incidentId = await CreateIncidentAsync();
        var file = (await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Incident, incidentId, await _uploads.BufferAsync(TestUploads.Jpeg()),
            "ScenePhotograph", "Quillfeather yard", $"Taken from the alley, call {Phone}"))).Id;

        // On the record it is its readers'.
        AsReaderWithout(Permissions.RecordsDelete);
        AssertWhole(await EntryAsync(AuditSubjects.Attachment, "Added"), "Quillfeather yard", "the alley", "ScenePhotograph");
        Assert.Equal(1, await FoundByPhoneAsync(AuditSubjects.Attachment));

        AsEditor();
        await Send(new RemoveAttachmentCommand(file, $"It shows the Larkspur house, call {Phone}"));

        AsReaderWithout(Permissions.RecordsDelete);
        var added = await EntryAsync(AuditSubjects.Attachment, "Added");
        AssertLeftOut(added, "Quillfeather", "the alley", "ScenePhotograph", "TakenAtUtc", "idt-");
        Assert.Equal("Attachment INC-A1 added (Image).", added.Message);
        var removed = await EntryAsync(AuditSubjects.Attachment, "Removed");
        AssertLeftOut(removed, "Larkspur", "idt-");
        Assert.Equal($"Attachment INC-A1 removed as added in error. {AuditLogEventTexts.WithheldMessage}", removed.Message);
        Assert.Equal(0, await FoundAsync(AuditSubjects.Attachment, "larkspur"));
        Assert.Equal(1, await FoundAsync(AuditSubjects.Attachment, "Added in error"));
        Assert.Equal(0, await FoundByPhoneAsync(AuditSubjects.Attachment));

        // Who sees removed files sees them on the records they may open, and no others.
        AsReaderWithout(Permissions.IncidentRead);
        AssertLeftOut(await EntryAsync(AuditSubjects.Attachment, "Added"), "Quillfeather", "the alley", "idt-");
        AssertLeftOut(await EntryAsync(AuditSubjects.Attachment, "Removed"), "Larkspur", "idt-");

        AsCustodian();
        AssertWhole(await EntryAsync(AuditSubjects.Attachment, "Added"), "Quillfeather yard", "the alley");
        removed = await EntryAsync(AuditSubjects.Attachment, "Removed");
        AssertWhole(removed, "Larkspur");
        Assert.Contains("Larkspur", removed.Message);
        Assert.Equal(1, await FoundAsync(AuditSubjects.Attachment, "larkspur"));
        Assert.Equal(2, await FoundByPhoneAsync(AuditSubjects.Attachment));
    }

    /// <summary>
    /// A file on its record is shown by the record's own screen to who may open that record and to no other, so its words are kept from the rest. The Auditor's
    /// default role reads the log and opens no report.
    /// </summary>
    [Fact]
    public async Task What_was_typed_about_a_file_on_its_record_is_for_who_may_open_the_record()
    {
        AsEditor();
        var incidentId = await CreateIncidentAsync();
        await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Incident, incidentId, await _uploads.BufferAsync(TestUploads.Jpeg()),
            "ScenePhotograph", "Quillfeather yard", $"Taken from the alley, call {Phone}"));

        ActAs(Reader, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Auditor).ToHashSet(StringComparer.Ordinal));
        AssertLeftOutOfTheAdded(await EntryAsync(AuditSubjects.Attachment, "Added"));
        Assert.Equal(0, await FoundByPhoneAsync(AuditSubjects.Attachment));

        // Reading files is not opening the record they are on.
        AsReaderWithout(Permissions.IncidentRead);
        AssertLeftOutOfTheAdded(await EntryAsync(AuditSubjects.Attachment, "Added"));
        Assert.Equal(0, await FoundByPhoneAsync(AuditSubjects.Attachment));

        // Nor is opening the record the reading of its files.
        AsReaderWithout(Permissions.RecordsRead);
        AssertLeftOutOfTheAdded(await EntryAsync(AuditSubjects.Attachment, "Added"));
        Assert.Equal(0, await FoundByPhoneAsync(AuditSubjects.Attachment));

        static void AssertLeftOutOfTheAdded(AuditLogEntryDto added)
        {
            AssertLeftOut(added, "Quillfeather", "the alley", "ScenePhotograph", "TakenAtUtc", "idt-");
            Assert.Equal("Attachment INC-A1 added (Image).", added.Message);
        }
    }

    /// <summary>Of every kind of record that takes files, by the permission that opens it: the log shows a file's words where the record's own list of files does.</summary>
    [Fact]
    public async Task A_files_words_are_shown_to_who_is_shown_them_on_the_record_whatever_it_is_on()
    {
        AsEditor();
        var arrest = new Arrest(JurisdictionId, AgencyA, await CreateNameAsync("MARLOW", "OTTO"), new DateTime(2026, 12, 1, 9, 0, 0), NextIncidentNumber("AR-"), null);
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 12, 2), NextIncidentNumber("CT-"));
        await using (var db = CreateDb())
        {
            db.Arrests.Add(arrest);
            db.Citations.Add(citation);
            await db.SaveChangesAsync();
        }
        (string Type, Guid Id, string OpenedBy)[] records =
        [
            (AttachmentOwnerTypes.Incident, await CreateIncidentAsync(), Permissions.IncidentRead),
            (AttachmentOwnerTypes.Arrest, arrest.Id, Permissions.ArrestRead),
            (AttachmentOwnerTypes.Citation, citation.Id, Permissions.CitationRead),
            (AttachmentOwnerTypes.Case, await Send(new OpenCaseCommand(await CreateIncidentAsync())), Permissions.CaseRead),
            (AttachmentOwnerTypes.Name, await CreateNameAsync("DOE", "JOHN"), Permissions.NameRead),
            (AttachmentOwnerTypes.Location, await CreateLocationAsync(), Permissions.LocationRead),
            (AttachmentOwnerTypes.Property, (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
            {
                PropertyDescriptionCode = "07", IsIdentifiable = false, SerialNumberState = PropertySerialStates.None,
            }))).Id, Permissions.PropertyRead),
            (AttachmentOwnerTypes.Vehicle, (await Send(new CreateVehicleCommand(new VehicleDetailsInput
            {
                VinState = VehicleVinStates.Unknown, ModelYear = 2003, MakeCode = "HOND", Model = "Accord", PrimaryColorCode = "SIL",
                VehicleTypeCode = VehicleTypes.Automobile,
            }))).Id, Permissions.VehicleRead),
        ];
        Assert.Equal(AttachmentOwnerTypes.All.Order(), records.Select(r => r.Type).Order());
        foreach (var (type, id, _) in records)
        {
            await Send(new AddAttachmentCommand(type, id, await _uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", $"Quillfeather{type}"));
            var removed = await Send(new AddAttachmentCommand(type, id, await _uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Yard"));
            await Send(new RemoveAttachmentCommand(removed.Id, $"It shows Larkspur{type}"));
        }

        foreach (var (type, id, openedBy) in records)
        {
            AsReaderWithout(openedBy);
            Assert.Equal("", await ShownAsync(type, id));
            AsReaderWithout(Permissions.RecordsDelete);
            Assert.Equal($"Quillfeather{type}", await ShownAsync(type, id));
            AsCustodian();
            Assert.Equal($"Quillfeather{type} Larkspur{type}", await ShownAsync(type, id));
        }

        // What is shown of one record's two files by the log, once the record's own list of them is found to show the same.
        async Task<string> ShownAsync(string type, Guid id)
        {
            string[] words = [$"Quillfeather{type}", $"Larkspur{type}"];
            var rows = await RowsAsync(new(RecordType: AuditSubjects.Attachment));
            var inTheLog = string.Join(' ', words.Where(w => rows.Any(r => r.Message.Contains(w) || r.Payload.Contains(w))));
            var onTheRecord = "";
            try
            {
                onTheRecord = string.Join(' ', (await Send(new GetAttachmentsByOwnerQuery(type, id, IncludeRemoved: true))).Items.Select(f => $"{f.Title} {f.RemovedReason}"));
            }
            catch (InvalidOperationException)
            {
                // The record is not found.
            }
            Assert.Equal(string.Join(' ', words.Where(onTheRecord.Contains)), inTheLog);
            return inTheLog;
        }
    }

    /// <summary>
    /// A case goes with its report: who may not see a deleted report does not find the case either, so neither the words of its files nor the old and new values
    /// of what is in it are theirs to read.
    /// </summary>
    [Fact]
    public async Task What_is_on_a_case_goes_with_its_deleted_report()
    {
        AsEditor();
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        var incidentId = await CreateIncidentAsync();
        var caseId = await Send(new OpenCaseCommand(incidentId));
        await Send(new LogCaseActivityCommand(caseId, "WitnessInterview", TestAgencyTime.Now.AddHours(-1), "Spoke to Marigold"));
        var file = (await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Case, caseId, await _uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Quillfeather yard"))).Id;
        await Send(new RemoveAttachmentCommand(file, "It shows the Larkspur house"));

        AsReaderWithout(Permissions.IncidentDelete);
        await AssertAllIsShownAsync();

        // No screen deletes an opened report; one deleted before that rule is in the table as this.
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(set => set.SetProperty(i => i.IsDeleted, true));
        AssertLeftOut(await EntryAsync(AuditSubjects.Attachment, "Added"), "Quillfeather");
        AssertLeftOut(await EntryAsync(AuditSubjects.Attachment, "Removed"), "Larkspur");
        Assert.Equal(0, await FoundAsync(AuditSubjects.Attachment, "Larkspur"));
        var note = await EntryAsync(AuditSubjects.Case, "ActivityLogged");
        Assert.DoesNotContain("Marigold", note.Payload);
        Assert.Contains(AuditLogValues.WithheldProperty, note.Payload);

        AsCustodian();
        await AssertAllIsShownAsync();

        async Task AssertAllIsShownAsync()
        {
            AssertWhole(await EntryAsync(AuditSubjects.Attachment, "Added"), "Quillfeather yard");
            AssertWhole(await EntryAsync(AuditSubjects.Attachment, "Removed"), "Larkspur");
            Assert.Equal(1, await FoundAsync(AuditSubjects.Attachment, "Larkspur"));
            Assert.Contains("Marigold", (await EntryAsync(AuditSubjects.Case, "ActivityLogged")).Payload);
        }
    }

    /// <summary>What the page says in place of the words is no part of what a search reads: it would find the entries whose hidden words say the same, and no others.</summary>
    [Fact]
    public async Task A_word_of_the_notice_finds_no_entry_by_the_words_left_out_of_it()
    {
        AsEditor();
        var incidentId = await CreateIncidentAsync();
        foreach (var reason in new[] { "It was left here by the Larkspurs", "Wrong report entirely" })
        {
            var file = (await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Incident, incidentId, await _uploads.BufferAsync(TestUploads.Jpeg()),
                "ScenePhotograph", "Yard"))).Id;
            await Send(new RemoveAttachmentCommand(file, reason));
        }

        AsReaderWithout(Permissions.RecordsDelete);
        Assert.Contains("left", AuditLogEventTexts.WithheldMessage);
        Assert.Contains("here", AuditLogEventTexts.WithheldMessage);
        Assert.Equal(0, await FoundAsync(AuditSubjects.Attachment, "left"));
        Assert.Equal(0, await FoundAsync(AuditSubjects.Attachment, "here"));
        Assert.Equal(0, await FoundAsync(AuditSubjects.Attachment, "Reason"));
        Assert.Equal(2, await FoundAsync(AuditSubjects.Attachment, "removed"));
        AsCustodian();
        Assert.Equal(1, await FoundAsync(AuditSubjects.Attachment, "left"));
    }

    /// <summary>The entries whose hidden words alone hold what is searched for use up none of the newest that a search of the text looks at.</summary>
    [Fact]
    public async Task An_older_entry_is_found_past_as_many_hidden_ones_as_a_search_looks_at()
    {
        AsEditor();
        var incidentId = await CreateIncidentAsync();
        var at = DateTime.UtcNow.AddHours(-2);
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange(Enumerable.Range(1, AuditLogQueryExecutor.SearchCheckLimit).Select(i => Entry(
                new AttachmentRemovedDomainEvent(Guid.NewGuid(), AttachmentOwnerTypes.Incident, incidentId, i, "The same as INC-A9000", UserA) { OccurredOnUtc = at.AddSeconds(i) })));
            db.AuditLogReadModels.Add(Entry(new AttachmentRestoredDomainEvent(Guid.NewGuid(), AttachmentOwnerTypes.Incident, incidentId, 9000, UserA) { OccurredOnUtc = at }));
            await db.SaveChangesAsync();
        }

        // A reader some of whose rows may be withheld, whose search looks at the newest alone.
        AsReaderWithout(Permissions.RecordsDelete, Permissions.IncidentDelete);
        Assert.Equal("Attachment INC-A9000 restored.", Assert.Single(await RowsAsync(new(RecordType: AuditSubjects.Attachment, SearchText: "inc-a9000"))).Message);

        AuditLogReadModel Entry(IDomainEvent change) => AuditLogEntryFactory.CreateFromDomainEvent(change, JurisdictionId, UserA, agencyId: AgencyA);
    }

    /// <summary>A file put back is its record's readers' again; why it was taken off, which the record never showed them, stays kept, as an old value too.</summary>
    [Fact]
    public async Task Why_a_file_was_removed_stays_kept_once_it_is_put_back()
    {
        AsEditor();
        var incidentId = await CreateIncidentAsync();
        var file = (await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Incident, incidentId, await _uploads.BufferAsync(TestUploads.Jpeg()),
            "ScenePhotograph", "Quillfeather yard"))).Id;
        await Send(new RemoveAttachmentCommand(file, "It shows the Larkspur house"));
        await Send(new RestoreAttachmentCommand(file));

        AsReaderWithout(Permissions.RecordsDelete);
        AssertWhole(await EntryAsync(AuditSubjects.Attachment, "Added"), "Quillfeather yard");
        AssertLeftOut(await EntryAsync(AuditSubjects.Attachment, "Removed"), "Larkspur");
        Assert.DoesNotContain("Larkspur", (await EntryAsync(AuditSubjects.Attachment, "Restored")).Payload);
        Assert.Equal(0, await FoundAsync(AuditSubjects.Attachment, "Larkspur"));

        AsCustodian();
        AssertWhole(await EntryAsync(AuditSubjects.Attachment, "Removed"), "Larkspur");
        Assert.Contains("Larkspur", (await EntryAsync(AuditSubjects.Attachment, "Restored")).Payload);
    }

    /// <summary>The events about a hold on a contact or a file, told by the id they name it with.</summary>
    public static TheoryData<Type> EventsAboutThem() => new(typeof(DomainEvent).Assembly.GetTypes()
        .Where(t => typeof(IDomainEvent).IsAssignableFrom(t) && t is { IsAbstract: false, IsGenericTypeDefinition: false }
                    && new[] { "HoldId", "AttachmentId" }.Any(id => t.GetProperty(id)?.PropertyType == typeof(Guid))
                    && AuditLogEntryFactory.TypedTextProperties(t).Count > 0)
        .OrderBy(t => t.Name));

    /// <summary>No words typed into such an event are in its entry once the reader is not shown them: a new event, or a new text on one, needs a rule.</summary>
    [Theory]
    [MemberData(nameof(EventsAboutThem))]
    public async Task Nothing_typed_is_left_in_an_entry_whose_words_are_kept_back(Type eventType)
    {
        var typed = AuditLogEntryFactory.TypedTextProperties(eventType);
        var made = eventType.GetConstructors().Single(c => c.GetParameters() is [{ } first, ..] && first.ParameterType != eventType);
        var domainEvent = (IDomainEvent)made.Invoke([.. made.GetParameters().Select(ValueOf)]);
        var row = AuditLogEntryFactory.CreateFromDomainEvent(domainEvent, JurisdictionId, UserA, agencyId: AgencyA);
        Assert.Contains("Quillfeather", row.Payload);

        // To the super-user, who opens no record.
        await using var db = CreateDb();
        var shown = Assert.Single(await AuditLogEventTexts.ShownAsync(db, [row], r => r.Payload, access: null, user: null, CancellationToken.None)).Value;
        Assert.DoesNotContain("Quillfeather", shown.Message + shown.Payload);
        Assert.DoesNotContain("2026-11-05", shown.Message + shown.Payload);

        object? ValueOf(ParameterInfo parameter)
        {
            var type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
            return type == typeof(string) ? typed.Contains(parameter.Name!) ? "Quillfeather" : "Incident"
                : type == typeof(Guid) ? Guid.NewGuid()
                : type == typeof(DateOnly) && eventType.Name.Contains("Hold", StringComparison.Ordinal) ? new DateOnly(2026, 11, 5)
                : type.IsValueType ? Activator.CreateInstance(type) : null;
        }
    }

    /// <summary>An entry emptied for a court order says so, and no more is said of it.</summary>
    [Fact]
    public async Task An_emptied_entry_is_shown_as_it_is()
    {
        var emptied = Logged(AuditKind.Change, "Removed", "AttachmentRemoved");
        await using var db = CreateDb();
        Assert.Empty(await AuditLogEventTexts.ShownAsync(db, [emptied], _ => "{}", access: null, user: null, CancellationToken.None));
    }
}
