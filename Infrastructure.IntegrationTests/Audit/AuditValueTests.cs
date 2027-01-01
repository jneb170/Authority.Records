using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Infrastructure.IntegrationTests.Restrictions;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Audit.Values;
using Modules.Records.Application.Names.Commands.RemoveNameProfileItem;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// The old and new values an audit entry holds of what was changed, and who is shown them (the 1.4 specification, "Old and new values"). That every kind of
/// record is decided, field by field, is <see cref="AuditValueCoverageTests"/>'s.
/// </summary>
public sealed class AuditValueTests : AuditLogOfRecordsHarness
{
    private static readonly DateTime Born = new(1984, 5, 17);

    /// <summary>A code for each number, as the host's key ring makes one: no part of the number in it, and the same number the same code.</summary>
    internal sealed class Codes : IAuditIdentifierTokenizer, IAuditIdentifierTokenLookup
    {
        public string? Tokenize(AuditIdentifier identifier, string value) =>
            "idt-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{identifier}:{value}"))).ToLowerInvariant();

        public Task<IReadOnlyList<string>> TokensForAsync(AuditIdentifier identifier, string value, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([Tokenize(identifier, value)!]);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        var codes = new Codes();
        services.Replace(ServiceDescriptor.Singleton<IAuditIdentifierTokenizer>(codes));
        services.AddSingleton<IAuditIdentifierTokenLookup>(codes);
        services.AddSingleton<AuditIdentifierLookupLimiter>();
    }

    private static UpdateNameDetailsCommand Details(Guid nameId, string last = "ORTEGA", string first = "LENA", DateTime? born = null, string? ssn = null,
        string? license = null, Guid? location = null, string? phone = null) =>
        new(nameId, "Person", last, first, null, null, null, born ?? Born, license, null, null, null, null, null, null, null, null, null, ssn, false, null,
            PrimaryLocationId: location, PrimaryPhone: phone);

    /// <summary>The changes the log's entries hold, as the reader of the moment is shown them, the newest entry first.</summary>
    private async Task<List<JsonElement>> ShownAsync(string? recordType = null) =>
        [.. (await RowsAsync(new() { RecordType = recordType })).SelectMany(r => ChangesIn(r.Payload))];

    private static IEnumerable<JsonElement> ChangesIn(string payload) =>
        payload.Length > 0 && JsonDocument.Parse(payload).RootElement.TryGetProperty(AuditLogReadModel.ValuesProperty, out var changes) ? changes.EnumerateArray() : [];

    /// <summary>The changes the entries of <paramref name="recordId"/> hold, as they are stored.</summary>
    private async Task<List<JsonElement>> StoredAsync(Guid recordId)
    {
        await using var db = CreateDb();
        var payloads = await db.AuditLogReadModels.AsNoTracking().Where(r => r.AggregateId == recordId).OrderByDescending(r => r.OccurredOnUtc).Select(r => r.Payload).ToListAsync();
        return [.. payloads.SelectMany(ChangesIn)];
    }

    private static (string? Old, string? New) Field(JsonElement change, string name)
    {
        var field = change.GetProperty("Fields").EnumerateArray().Single(f => f.GetProperty("Field").GetString() == name);
        return (Of("Old"), Of("New"));
        string? Of(string side) => field.TryGetProperty(side, out var value) ? value.ToString() is { Length: > 0 } text ? text : null : "(not given)";
    }

    private static string[] Fields(JsonElement change) => [.. change.GetProperty("Fields").EnumerateArray().Select(f => f.GetProperty("Field").GetString()!)];

    private static JsonElement The(IEnumerable<JsonElement> changes, string entity, string act = "Changed") =>
        Assert.Single(changes, c => c.GetProperty("Entity").GetString() == entity && c.GetProperty("Act").GetString() == act);

    private void AsEditor()
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
    }

    [Fact]
    public async Task A_changed_field_is_kept_with_what_it_was_and_what_it_became()
    {
        AsEditor();
        var nameId = await CreateNameAsync("ORTEGA", "LENA", Born);
        // What the record was first entered with is on it, and in the first change of each field.
        Assert.Empty(await StoredAsync(nameId));

        await Send(Versioned(Details(nameId, last: "ORTEGA-RUIZ")));

        var change = The(await StoredAsync(nameId), nameof(Name));
        Assert.Equal(("ORTEGA", "ORTEGA-RUIZ"), Field(change, nameof(Name.LastOrBusinessName)));
        Assert.DoesNotContain(nameof(Name.FirstName), Fields(change));
        Assert.Equal((nameId.ToString(), $"Name:{nameId}"), (change.GetProperty("Id").GetString(), Assert.Single(change.GetProperty("Of").EnumerateArray()).GetString()));

        AsCustodian();
        Assert.Equal(("ORTEGA", "ORTEGA-RUIZ"), Field(The(await ShownAsync(AuditSubjects.Name), nameof(Name)), nameof(Name.LastOrBusinessName)));
    }

    [Fact]
    public async Task A_number_or_a_birth_date_is_kept_as_a_code_on_both_sides_and_found_by_the_number()
    {
        AsEditor();
        var nameId = await CreateNameAsync("ORTEGA", "LENA", Born, ssn: "512-44-8126", phone: "214-555-0143");
        await Send(Versioned(Details(nameId, born: new DateTime(1984, 5, 18), ssn: "512-44-8127", license: "28841907", phone: "214-555-0144")));

        await using var db = CreateDb();
        var stored = await db.AuditLogReadModels.AsNoTracking().Where(r => r.AggregateId == nameId).ToListAsync();
        foreach (var row in stored)
            foreach (var number in new[] { "512-44", "5124481", "28841907", "555-01", "5550143", "1984-05-1" })
                Assert.DoesNotContain(number, row.Payload);
        var change = The(stored.SelectMany(r => ChangesIn(r.Payload)), nameof(Name));
        foreach (var field in new[] { nameof(Name.DateOfBirth), nameof(Name.PrimaryPhone) })
        {
            var (old, now) = Field(change, field);
            Assert.StartsWith("idt-", old);
            Assert.StartsWith("idt-", now);
            Assert.NotEqual(old, now);
        }

        // The number that was taken away finds the change that took it away.
        AsCustodian();
        var found = await RowsAsync(new() { IdentifierKind = AuditIdentifier.Phone.ToString(), Identifier = "214-555-0143" });
        Assert.Contains(found, r => r.AggregateId == nameId && ChangesIn(r.Payload).Any());
    }

    [Fact]
    public async Task A_link_to_another_record_is_kept_as_the_keys()
    {
        AsEditor();
        var nameId = await CreateNameAsync("ORTEGA", "LENA", Born);
        var (first, second) = (await CreateLocationAsync("1410 Quorum Dr"), await CreateLocationAsync("77 Larkspur Ln"));
        await Send(Versioned(Details(nameId, location: first)));
        await Send(Versioned(Details(nameId, location: second)));

        var changes = await StoredAsync(nameId);
        Assert.Contains((null, first.ToString()), changes.Select(c => Field(c, nameof(Name.PrimaryLocationId))));
        Assert.Contains((first.ToString(), second.ToString()), changes.Select(c => Field(c, nameof(Name.PrimaryLocationId))));
    }

    [Fact]
    public async Task Of_a_long_text_the_passage_that_changed_is_kept()
    {
        AsEditor();
        var incidentId = await CreateIncidentAsync();
        var before = string.Join(' ', Enumerable.Repeat("The officer walked the length of the fence line.", 40));
        var text = $"{before} The gate was open. {before}";
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, incidentId, "Fence", text));
        await using var db = CreateDb();
        var narrativeId = await db.Narratives.Select(n => n.Id).SingleAsync();
        await Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, "Fence", text.Replace("The gate was open.", "The gate was shut."))));

        var change = The(await StoredAsync(narrativeId), nameof(Narrative));
        var (old, now) = Field(change, nameof(Narrative.Content));
        Assert.Contains("The gate was open.", old);
        Assert.Contains("The gate was shut.", now);
        Assert.InRange(old!.Length, 20, 400);
        var field = change.GetProperty("Fields").EnumerateArray().Single(f => f.GetProperty("Field").GetString() == nameof(Narrative.Content));
        Assert.Equal((text.Length, text.Length), (field.GetProperty("OldLength").GetInt32(), field.GetProperty("NewLength").GetInt32()));
    }

    [Fact]
    public async Task What_is_added_to_a_record_or_taken_off_it_is_kept_whole()
    {
        AsEditor();
        var nameId = await CreateNameAsync("ORTEGA", "LENA", Born);
        var aliasId = await Send(new SaveNameAliasCommand(nameId, null, null, "VOSS", "LENKA", null));
        await Send(new RemoveNameProfileItemCommand(nameId, NameProfileItemKinds.Alias, aliasId));

        var changes = await StoredAsync(nameId);
        var added = The(changes, nameof(NameAlias), "Added");
        Assert.Equal(("(not given)", "VOSS"), Field(added, nameof(NameAlias.LastOrBusinessName)));
        Assert.Equal(("VOSS", "(not given)"), Field(The(changes, nameof(NameAlias), "Removed"), nameof(NameAlias.LastOrBusinessName)));
        Assert.Equal($"Name:{nameId}", Assert.Single(added.GetProperty("Of").EnumerateArray()).GetString());
    }

    /// <summary>
    /// A value is content of the record: whoever reads the log and may not open the record, or everything of it, is told that values were left out. Not why, and
    /// not of what.
    /// </summary>
    [Fact]
    public async Task Values_are_shown_only_to_who_may_open_the_record()
    {
        AsEditor();
        var nameId = await CreateNameAsync("ORTEGA", "LENA", Born);
        await Send(Versioned(Details(nameId, last: "ORTEGA-RUIZ")));
        var incidentId = await CreateIncidentAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, incidentId, "Fence", "The gate was open."));
        await using (var db = CreateDb())
        {
            var narrativeId = await db.Narratives.Select(n => n.Id).SingleAsync();
            await Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, "Fence", "The gate was shut.")));
        }

        AsCustodian();
        var all = await ShownAsync();
        The(all, nameof(Name));
        The(all, nameof(Narrative));

        AsReaderWithout(Permissions.NameRead);
        var withoutNames = await ShownAsync();
        Assert.DoesNotContain(withoutNames, c => c.GetProperty("Entity").GetString() == nameof(Name));
        The(withoutNames, nameof(Narrative));
        var told = Assert.Single(await RowsAsync(new() { RecordType = AuditSubjects.Name }), r => r.Payload.Contains(AuditLogValues.WithheldProperty, StringComparison.Ordinal));
        Assert.DoesNotContain("\"Old\"", told.Payload);
        Assert.Contains(AuditLogValues.WithheldMessage, told.Payload);

        AsReaderWithout(Permissions.IncidentRead);
        Assert.DoesNotContain(await ShownAsync(), c => c.GetProperty("Entity").GetString() == nameof(Narrative));
    }

    /// <summary>A detail learned from a report is closed with the report, on the record that everybody opens; and the page says it is there, as the log does.</summary>
    [Fact]
    public async Task A_value_learned_from_a_closed_report_is_not_shown_and_not_found()
    {
        AsEditor();
        var nameId = await CreateNameAsync("ORTEGA", "LENA", Born);
        var incidentId = await CreateIncidentAsync();
        var aliasId = await Send(new SaveNameAliasCommand(nameId, null, null, "VOSS", "LENKA", null, InvolvementOwnerTypes.Incident, incidentId));
        // Corrected by hand: from then on it is learned from nobody's report, and what it was still is from this one.
        await Send(new SaveNameAliasCommand(nameId, aliasId, null, "VOSSBERG", "LENKA", null));

        AsReaderWithout(Permissions.RestrictedSealed);
        Assert.Contains(await ShownAsync(AuditSubjects.Name), c => Text(c).Contains("VOSS", StringComparison.Ordinal));

        await SealAsync(InvolvementOwnerTypes.Incident, incidentId);

        AsReaderWithout(Permissions.RestrictedSealed);
        var rows = await RowsAsync(new() { RecordType = AuditSubjects.Name });
        Assert.DoesNotContain(rows, r => r.Payload.Contains("VOSS", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, r => r.Payload.Contains(incidentId.ToString(), StringComparison.OrdinalIgnoreCase));
        // Nor does the correction say on the name's own entry that something there is closed: it reads as a sealed record's, which names nothing.
        Assert.DoesNotContain(rows, r => r.Payload.Contains(AuditLogValues.WithheldProperty, StringComparison.Ordinal));
        await using (var db = CreateDb())
        {
            var ofTheAlias = await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == nameId && a.EventType.StartsWith("NameProfileItem")).Select(a => a.Id).ToListAsync();
            Assert.Equal(2, ofTheAlias.Count);
            Assert.All((await RowsAsync()).Where(r => ofTheAlias.Contains(r.Id)), r => Assert.Equal(AuditLogQueryExecutor.SealedRecordType, r.RecordType));
        }

        AsCustodian();
        Assert.Contains(await ShownAsync(AuditSubjects.Name), c => Text(c).Contains("VOSS", StringComparison.Ordinal));
        // Where a detail was learned is for the record's own page to say, to those who may open that report.
        Assert.DoesNotContain(await RowsAsync(new() { RecordType = AuditSubjects.Name }), r => r.Payload.Contains("\"From\"", StringComparison.Ordinal));

        static string Text(JsonElement change) => change.GetRawText();
    }

    /// <summary>While a victim's name is protected from the reader, no record's values are shown to them: those of one alone would say whose it is.</summary>
    [Fact]
    public async Task No_record_shows_values_to_who_may_not_see_a_protected_name()
    {
        AsEditor();
        var incidentId = await CreateIncidentAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, incidentId, "Fence", "The gate was open."));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.Narratives.Select(n => n.Id).SingleAsync();
        await Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, "Fence", "The gate was shut.")));

        AsReaderWithout(Permissions.RecordsPseudonym);
        The(await ShownAsync(), nameof(Narrative));

        await PseudonymInForceAsync();

        AsReaderWithout(Permissions.RecordsPseudonym);
        Assert.Empty(await ShownAsync());
        AsCustodian();
        The(await ShownAsync(), nameof(Narrative));
    }

    /// <summary>A number in a value the reader is not shown finds nothing for them: to be found by it would say what the value is.</summary>
    [Fact]
    public async Task A_number_in_a_withheld_value_finds_nothing()
    {
        AsEditor();
        var nameId = await CreateNameAsync("ORTEGA", "LENA", Born, phone: "214-555-0143");
        await Send(Versioned(Details(nameId, phone: "214-555-0144")));
        var asked = new AuditLogSearchRequest { IdentifierKind = AuditIdentifier.Phone.ToString(), Identifier = "214-555-0143" };

        AsCustodian();
        Assert.Contains(await RowsAsync(asked), r => r.AggregateId == nameId && r.Category == AuditCategories.Change);
        AsReaderWithout(Permissions.NameRead);
        Assert.DoesNotContain(await RowsAsync(asked), r => r.AggregateId == nameId && r.Category == AuditCategories.Change);
    }

    /// <summary>The page of an entry from before values were kept reads as it did.</summary>
    [Fact]
    public async Task An_entry_with_no_values_is_shown_as_it_is()
    {
        AsEditor();
        var nameId = await CreateNameAsync("ORTEGA", "LENA", Born);
        AsCustodian();
        await using var db = CreateDb();
        var stored = await db.AuditLogReadModels.AsNoTracking().SingleAsync(r => r.AggregateId == nameId && r.EventType == "NameCreated");
        Assert.Equal(stored.Payload, Assert.Single(await RowsAsync(new() { RecordType = AuditSubjects.Name }), r => r.EventType == "NameCreated").Payload);
    }
}
