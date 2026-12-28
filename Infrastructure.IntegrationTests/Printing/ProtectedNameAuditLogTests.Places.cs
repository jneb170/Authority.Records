using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations.Commands;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.ReleaseLocationLock;
using Modules.Records.Application.Locations.Commands.RestoreLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Commands.SoftDeleteLocation;
using Modules.Records.Application.Locations.Commands.TakeOverLocationLock;
using Modules.Records.Application.Locations.Commands.UpdateLocationDetails;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Locations.Queries.GetLocationByRecordNumber;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// The changes to a location (the owner's ruling of 24 December 2026): a home can be named for who lives there, so what they say is withheld
/// as a name's rows are, for every location alike.
/// </summary>
public sealed partial class ProtectedNameAuditLogTests
{
    /// <summary>A person's home and a second record of its address, each with its number.</summary>
    private sealed record Homes(Guid Id, long Number, Guid Twin, long TwinNumber)
    {
        public bool Have(AuditLogEntryDto row) => row.AggregateId == Id || row.AggregateId == Twin;
    }

    private async Task<Guid> PlaceIdAsync(long number)
    {
        await using var db = CreateDb();
        return await db.Locations.Where(l => l.RecordNumber == number).Select(l => l.Id).SingleAsync();
    }

    /// <summary>
    /// What records staff do with a person's home, the same for each: recorded under their name, recorded again (asked about, then confirmed as
    /// another place), locked, saved by both forms and by one who read an older copy, taken over, deleted and restored, read; and then by a user
    /// who may not see a protected victim's name, whose first save is refused. At a protected person's home they also change the text that hides
    /// the name, and send as many names as a location can have, which no other home refuses.
    /// </summary>
    private async Task<Homes> WorkOnHomeAsync(Guid nameId, string surname, string street)
    {
        ActAs(UserA, AgencyA);
        ActWith(Holder);
        var home = new CreateLocationCommand(street, "Plano", "9", Kind: LocationKinds.Address, PlaceNames: [$"{surname} residence"],
            Comments: $"The mother of {surname} lives next door.");
        var number = await Send(home);
        var id = await PlaceIdAsync(number);
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == nameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, id));
        await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(home with { CheckMatches = true }));
        var twinNumber = await Send(home with { CheckMatches = true, ConfirmedDifferentFrom = [id] });
        var twin = await PlaceIdAsync(twinNumber);

        var save = new SaveLocationCommand(id, LocationKinds.Address, street, "Plano", "9",
            PlaceNames: [$"{surname} residence", $"{surname} farm"], Comments: home.Comments);
        await Send(new AcquireLocationLockCommand(id));
        await Send(Versioned(save));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(save with { ExpectedVersion = Guid.NewGuid() }));
        await Send(Versioned(new UpdateLocationDetailsCommand(id, street, "Plano", "9", CommonPlaceName: $"{surname} home", Comments: home.Comments)));
        await Send(new ReleaseLocationLockCommand(id));
        ActAs(UserB, AgencyA);
        await Send(new AcquireLocationLockCommand(id));
        ActAs(UserA, AgencyA);
        ActInRole(RoleNames.Admin, Holder);
        await Send(new TakeOverLocationLockCommand(id, $"{surname} is on the phone about it"));
        await Send(new ReleaseLocationLockCommand(id));
        await Send(new SoftDeleteLocationCommand(twin));
        await Send(new RestoreLocationCommand(twin));
        await Send(new GetLocationByIdQuery(id));
        await Send(new GetLocationByRecordNumberQuery(number));

        ActAs(UserB, AgencyA);
        ActWith(NonHolder);
        await Send(new AcquireLocationLockCommand(id));
        var shown = (await Send(new GetLocationByIdQuery(id)))!;
        var theirs = new SaveLocationCommand(id, shown.Kind, shown.StreetAddress, shown.City, shown.StreetNumber,
            PlaceNames: shown.PlaceNames, Comments: shown.Comments, Address: shown.Address, Floors: 2, ExpectedVersion: shown.Version);
        await Assert.ThrowsAsync<ValidationException>(() => Send(theirs with { Comments = new string('x', 5000) }));
        if (shown.Comments!.Contains(PseudonymText.Withheld))
        {
            await Assert.ThrowsAsync<ValidationException>(() => Send(theirs with { Comments = $"{shown.Comments} Dog in yard." }));
            await Assert.ThrowsAsync<ValidationException>(() => Send(new UpdateLocationDetailsCommand(id, shown.StreetAddress, shown.City, shown.StreetNumber,
                Comments: "Dog in yard.", ExpectedVersion: shown.Version)));
            await Assert.ThrowsAsync<HiddenPlaceNamesException>(() => Send(theirs with
            {
                PlaceNames = [.. Enumerable.Range(1, LocationPlaceName.MaxPerLocation).Select(i => $"Unit {i} of the row")],
            }));
        }
        await Send(theirs);
        await Send(new ReleaseLocationLockCommand(id));
        return new Homes(id, number, twin, twinNumber);
    }

    /// <summary>The changes to a location, refused ones included, among <paramref name="rows"/>.</summary>
    private static List<AuditLogEntryDto> ChangesToPlaces(IReadOnlyDictionary<Guid, AuditLogEntryDto> rows) =>
        [.. rows.Values.Where(r => r.RecordType == AuditSubjects.Location && r.Category is AuditCategories.Change or AuditCategories.Command)];

    [Fact]
    public async Task Every_change_to_a_location_says_who_did_what_to_which_and_not_what_it_says()
    {
        var (victim, _, pseudonym) = await VictimAsync();
        var homes = await WorkOnHomeAsync(victim, Surname, "Harborview Ln");

        var changes = ChangesToPlaces(await InFullAsync());
        // What the rows are, as they are stored: the names and texts, the reason of a takeover, and the location confirmed as another place.
        Assert.Superset(
            new HashSet<string> { "Created", "Updated", "LockAcquired", "LockReleased", "LockOverridden", "SoftDeleted", "Restored", nameof(AuditKind.Change) },
            changes.Select(r => r.ActionType).ToHashSet());
        Assert.Contains(changes, r => r.ActionType == "Updated" && r.Payload.Contains($"{Surname} farm") && r.Payload.Contains($"mother of {Surname}"));
        Assert.Contains(changes, r => r.ActionType == "LockOverridden" && r.Message.Contains($"{Surname} is on the phone"));
        Assert.Contains(changes, r => r.AggregateId == homes.Twin && r.ActionType == "Created" && r.Payload.Contains(homes.Id.ToString()));
        Assert.Equal(Enumerable.Repeat(AuditOutcomes.Rejected, 6), changes.Where(r => r.Category == AuditCategories.Command).Select(r => r.Outcome));
        // Refused because a name is hidden in the text, or beside the names that were sent: rows that no other home gets.
        var telling = changes.Where(r => r.Payload.Contains(PseudonymScreens.TextWithheldCode) || r.Payload.Contains(nameof(HiddenPlaceNamesException)))
            .Select(r => r.Id).ToHashSet();
        Assert.Equal(3, telling.Count);

        AsCommand();
        var shown = await RowsAsync();
        Assert.DoesNotContain(shown.Keys, telling.Contains);
        Assert.Equal(3, (await Send(new GetJurisdictionAuditLogsQuery(
            Search() with { RecordType = AuditSubjects.Location, Outcome = AuditOutcomes.Rejected }))).TotalCount);
        var all = changes;
        changes = [.. changes.Where(r => !telling.Contains(r.Id))];
        Assert.All(changes, r => AssertDetailsWithheld(r, shown[r.Id]));
        // Which location, who and when stay, and its number finds them.
        var found = await RowsAsync(Search(number: homes.Number, type: AuditSubjects.Location));
        Assert.All(changes.Where(r => r.AggregateId == homes.Id && r.EventType != nameof(CreateLocationCommand)), r =>
        {
            // A refused change is stored by its location's id alone.
            Assert.Equal((r.Category == AuditCategories.Change ? homes.Number : null, r.UserId, r.OccurredOnUtc),
                (shown[r.Id].RecordNumber, shown[r.Id].UserId, shown[r.Id].OccurredOnUtc));
            Assert.Contains(r.Id, found.Keys);
        });
        Assert.DoesNotContain(Surname, JsonSerializer.Serialize(shown.Values), StringComparison.OrdinalIgnoreCase);
        // The home's number says nothing of the second record that was confirmed as another place, nor does anything its rows say find one.
        Assert.DoesNotContain(found.Values, r => r.AggregateId == homes.Twin);
        await AssertNotFoundByWhatTheySayAsync(changes);
        // A view says which location was read and nothing that it holds.
        Assert.Contains(shown.Values, r => r.EventType == nameof(GetLocationByIdQuery) && r is { NameDetailsWithheld: false, CorrelationId: not null });

        // Another agency's screens show them the name, and so does everyone's once no pseudonym is in force.
        ActAs(UserB, AgencyB);
        ActWith(NonHolder);
        var elsewhere = (await RowsAsync()).Values.Where(r => r.Category == AuditCategories.Change && homes.Have(r)).ToList();
        Assert.NotEmpty(elsewhere);
        Assert.All(elsewhere, r => Assert.Equal((r.Id, false), (changes.Single(c => c.Id == r.Id && c.Payload == r.Payload).Id, r.NameDetailsWithheld)));
        ActAs(UserA, AgencyA);
        ActWith(Holder);
        await Send(new WithdrawVictimPseudonymCommand(pseudonym, null, "Recorded in error."));
        AsCommand();
        shown = await RowsAsync();
        Assert.All(all, r => Assert.Equal(r, shown[r.Id]));
    }

    [Fact]
    public async Task Nothing_the_log_shows_or_finds_says_which_location_is_a_protected_persons()
    {
        // The homes of two people, the same work on each; one of them is a victim with a pseudonym in force.
        var (victim, _, _) = await VictimAsync();
        var bystander = await CreateNameAsync("Bystanderson", "Lee", Adult);
        var victims = await WorkOnHomeAsync(victim, Surname, "Harborview Ln");
        var bystanders = await WorkOnHomeAsync(bystander, "Bystanderson", "Lakeside Dr");

        // As stored they do differ: only at the victim's was a text, and a name, hidden from whoever changed them.
        var stored = ChangesToPlaces(await InFullAsync());
        Assert.Equal(3, stored.Count(victims.Have) - stored.Count(bystanders.Have));

        AsCommand();
        var shown = await RowsAsync();
        async Task<List<string>> AboutAsync(Homes homes)
        {
            var found = shown.Values.Where(homes.Have).ToList();
            foreach (var number in new[] { homes.Number, homes.TwinNumber })
            {
                found.AddRange((await RowsAsync(Search(number: number, type: AuditSubjects.Location))).Values);
                // Without the type, records of others that have the same number are found too.
                found.AddRange((await RowsAsync(Search(number: number))).Values.Where(r => r.RecordType == AuditSubjects.Location));
            }
            // Each view is a request of its own.
            return Shapes(found.Select(r => r with { CorrelationId = r.CorrelationId is null ? null : Guid.Empty, Message = r.Message.Replace($"{homes.Number}", "N") }));
        }
        var ofVictim = await AboutAsync(victims);
        Assert.True(ofVictim.Count > 40, $"{ofVictim.Count} rows");
        Assert.Equal(await AboutAsync(bystanders), ofVictim);

        // No number is missing among the locations the log says were created.
        Assert.Equal(new[] { victims.Number, victims.TwinNumber, bystanders.Number, bystanders.TwinNumber }.Order(),
            shown.Values.Where(r => r is { RecordType: AuditSubjects.Location, ActionType: "Created" }).Select(r => r.RecordNumber!.Value).Order());
    }
}
