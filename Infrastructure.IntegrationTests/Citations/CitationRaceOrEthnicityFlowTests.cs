using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Picklists.Queries.GetPicklistItemCodesByIds;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Citations;

/// <summary>
/// The citation's defendant and the arrest's person hold an ethnicity beside the race (citation-race-or-ethnicity.md,
/// decision 1), end to end on SQLite: copied from the name, saved and read back, held to the Ethnicity picklist, and
/// absent (null) on a row saved before the column existed.
/// </summary>
public sealed class CitationRaceOrEthnicityFlowTests : MasterIndexHarness
{
    private static DateTime Yesterday => DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-1).AddHours(14), DateTimeKind.Unspecified);

    private async Task<(Guid White, Guid Hispanic, Guid NotHispanic)> ChoicesAsync() =>
        (await RoleAsync(PicklistTypes.Race, "W"), await RoleAsync(PicklistTypes.Ethnicity, "H"), await RoleAsync(PicklistTypes.Ethnicity, "N"));

    private async Task<Guid> NameAsync(Guid? race, Guid? ethnicity)
    {
        var recordNumber = (await CreateNamePastDuplicateCheckAsync(new CreateNameCommand(
            NameTypes.Person, "REYES", "ANTHONY", null, null, race, new DateTime(1998, 12, 4), null, null, null, null, null, null,
            null, null, null, null, null, false, null, EthnicityId: ethnicity))).RecordNumber;
        await using var db = CreateDb();
        return await db.Names.Where(n => n.RecordNumber == recordNumber).Select(n => n.Id).SingleAsync();
    }

    private async Task<Guid> CitationOfAsync(Guid nameId)
    {
        var recordNumber = await Send(new CreateCitationCommand("Speeding", Yesterday, [], DefendantNameId: nameId));
        await using var db = CreateDb();
        var id = await db.Citations.Where(c => c.RecordNumber == recordNumber).Select(c => c.Id).SingleAsync();
        await Send(new AcquireCitationLockCommand(id));
        return id;
    }

    private async Task<Guid> ArrestOfAsync(Guid nameId)
    {
        var recordNumber = await Send(new CreateArrestCommand(nameId, Yesterday, [], NextIncidentNumber("AR-")));
        await using var db = CreateDb();
        var id = await db.Arrests.Where(a => a.RecordNumber == recordNumber).Select(a => a.Id).SingleAsync();
        await Send(new AcquireArrestLockCommand(id));
        return id;
    }

    private async Task<NameSnapshotDto> DefendantAsync(Guid citationId) =>
        (await Send(new GetCitationByIdQuery(citationId)))!.AtTimeOfName!;

    private async Task<NameSnapshotDto> ArresteeAsync(Guid arrestId) =>
        (await Send(new GetArrestByIdQuery(arrestId)))!.AtTimeOfName!;

    private static NameSnapshotInput Typed(NameSnapshotDto s, Guid? ethnicity) =>
        new(s.NameType, s.LastOrBusinessName, s.FirstName, s.MiddleName, s.SexId, s.RaceId, s.DateOfBirth, EthnicityId: ethnicity);

    private Task SaveCitationAsync(Guid citationId, Guid nameId, NameSnapshotInput defendant) =>
        Send(Versioned(new SaveCitationPageCommand(citationId, nameId, "Speeding", Yesterday, null, string.Empty, null,
            AtTimeOfName: defendant)));

    private async Task SaveArrestAsync(Guid arrestId, Guid nameId, NameSnapshotInput person)
    {
        await using var db = CreateDb();
        var arrest = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrestId);
        await Send(Versioned(new SaveArrestPageCommand(arrestId, nameId, arrest.ArrestedAt, arrest.ArrestTypeId,
            arrest.ArrestNum ?? string.Empty, AtTimeOfName: person)));
    }

    [Fact]
    public async Task ACitation_CopiesTheNamesEthnicity_AndASaveChangesAndClearsIt()
    {
        var (white, hispanic, notHispanic) = await ChoicesAsync();
        var nameId = await NameAsync(white, hispanic);

        var citationId = await CitationOfAsync(nameId);
        var copied = await DefendantAsync(citationId);
        Assert.Equal((white, hispanic), (copied.RaceId, copied.EthnicityId));

        await SaveCitationAsync(citationId, nameId, Typed(copied, notHispanic));
        Assert.Equal((white, notHispanic), ((await DefendantAsync(citationId)).RaceId, (await DefendantAsync(citationId)).EthnicityId));

        // A field left out is cleared, as every other field of the snapshot is.
        await SaveCitationAsync(citationId, nameId, Typed(copied, null));
        Assert.Null((await DefendantAsync(citationId)).EthnicityId);
        Assert.Equal(white, (await DefendantAsync(citationId)).RaceId);
    }

    [Fact]
    public async Task AnArrest_CopiesTheNamesEthnicity_AndASaveChangesIt()
    {
        var (white, hispanic, notHispanic) = await ChoicesAsync();
        var nameId = await NameAsync(white, hispanic);

        var arrestId = await ArrestOfAsync(nameId);
        var copied = await ArresteeAsync(arrestId);
        Assert.Equal((white, hispanic), (copied.RaceId, copied.EthnicityId));

        await SaveArrestAsync(arrestId, nameId, Typed(copied, notHispanic));
        Assert.Equal(notHispanic, (await ArresteeAsync(arrestId)).EthnicityId);
    }

    [Fact]
    public async Task TheSave_HoldsTheEthnicityToTheEthnicityList()
    {
        var (white, _, _) = await ChoicesAsync();
        var nameId = await NameAsync(white, null);
        var citationId = await CitationOfAsync(nameId);
        var arrestId = await ArrestOfAsync(nameId);
        var copied = await DefendantAsync(citationId);

        // A race item sent as the ethnicity is not one of the agency's ethnicities.
        var citationError = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveCitationAsync(citationId, nameId, Typed(copied, white)));
        var arrestError = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveArrestAsync(arrestId, nameId, Typed(copied, white)));
        Assert.Contains("ethnicity", citationError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ethnicity", arrestError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null((await DefendantAsync(citationId)).EthnicityId);
    }

    [Fact]
    public async Task ThePrintReadsEachItemsCode_NotItsLabel()
    {
        var (white, hispanic, _) = await ChoicesAsync();
        await using (var db = CreateDb())
        {
            // An agency may relabel an item; the RACE box's category follows the code.
            var item = await db.PicklistItems.SingleAsync(p => p.Id == white);
            Assert.NotEqual("W", item.Label);
        }

        var codes = await Send(new GetPicklistItemCodesByIdsQuery([white, hispanic, Guid.NewGuid()]));

        Assert.Equal(new Dictionary<Guid, string> { [white] = "W", [hispanic] = "H" }, codes);
        Assert.Empty(await Send(new GetPicklistItemCodesByIdsQuery([])));
    }

    [Fact]
    public async Task ARowSavedBeforeTheColumn_ReadsWithNoEthnicity()
    {
        var (white, hispanic, _) = await ChoicesAsync();
        var nameId = await NameAsync(white, hispanic);
        var citationId = await CitationOfAsync(nameId);
        var arrestId = await ArrestOfAsync(nameId);

        // As the migration leaves an existing row: the column added, null.
        await using (var db = CreateDb())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE \"CitationNameSnapshots\" SET \"EthnicityId\" = NULL");
            await db.Database.ExecuteSqlRawAsync("UPDATE \"ArrestNameSnapshots\" SET \"EthnicityId\" = NULL");
        }

        Assert.Equal((white, (Guid?)null), ((await DefendantAsync(citationId)).RaceId, (await DefendantAsync(citationId)).EthnicityId));
        Assert.Null((await ArresteeAsync(arrestId)).EthnicityId);
    }
}
