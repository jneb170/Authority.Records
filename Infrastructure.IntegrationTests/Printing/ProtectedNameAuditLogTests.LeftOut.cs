using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.SetAuditSettings;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Commands.UpdateCitationDetails;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.TakeOverLocationLock;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>Rows of records that are listed as they are, but for those that only something of a protected person's gets.</summary>
public sealed partial class ProtectedNameAuditLogTests
{
    /// <summary>A person's home, with their name in its one-line address.</summary>
    private async Task<Guid> BarnAsync(Guid nameId, string surname, string street)
    {
        var home = await PlaceIdAsync(await Send(new CreateLocationCommand(street, "Plano", "9", Kind: LocationKinds.Address,
            Address: $"9 {street}, behind the {surname} barn, Plano")));
        await using var db = CreateDb();
        await db.Names.Where(n => n.Id == nameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, home));
        return home;
    }

    /// <summary>
    /// The arrest of, or a citation to, somebody else who lives there, saved by a user who may not see a protected victim's name: an address too long and one
    /// too long with its marks are refused, and one that comes back as shown is saved. Where the address shown hides a name, a change of it is refused too.
    /// </summary>
    private async Task<Guid> WorkOnLodgersRecordAsync(string type, bool olderSave, Guid home, string street)
    {
        ActAs(UserA, AgencyA);
        ActWith(Holder);
        var lodger = await CreateNameAsync("Marblewick", "Rhea", Adult);
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == lodger).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, home));
        var at = DateTime.UtcNow.Date.AddDays(-2).AddHours(9);
        var number = type == AuditSubjects.Arrest
            ? await Send(new CreateArrestCommand(lodger, at, [], NextIncidentNumber("AR-"), null))
            : await Send(new CreateCitationCommand("Speeding", at, [], NextIncidentNumber("CT-"), DefendantNameId: lodger));
        Guid id;
        await using (var db = CreateDb())
            id = type == AuditSubjects.Arrest
                ? await db.Arrests.Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync()
                : await db.Citations.Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();

        ActWith(NonHolder);
        var (copy, _) = await OpenAsync();
        var shown = copy.PrimaryAddress!.Address!;
        Assert.StartsWith($"9 {street}, behind the ", shown);
        await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(new string('x', LocationFieldRules.TextMaxLength + 1), copy.PrimaryAddress.LocationId));
        // Of no location, so another address, whatever it hid before.
        await Assert.ThrowsAsync<ValidationException>(() => SaveAsync("77 Oak St, " + string.Join(' ', Enumerable.Repeat(PseudonymText.Withheld, 60)), null));
        if (shown.Contains(PseudonymText.Withheld))
            await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(shown.Replace("behind", "beside"), copy.PrimaryAddress.LocationId));
        await SaveAsync(shown, copy.PrimaryAddress.LocationId);
        return id;

        async Task<(NameSnapshotDto Copy, Func<NameSnapshotInput, Task> Save)> OpenAsync()
        {
            if (type == AuditSubjects.Arrest)
            {
                var a = (await Send(new GetArrestByIdQuery(id)))!;
                return (a.AtTimeOfName!, sent => Send(new SaveArrestPageCommand(id, lodger, a.ArrestedAt, null, a.ArrestNum!, AtTimeOfName: sent, ExpectedVersion: a.Version)));
            }
            var c = (await Send(new GetCitationByIdQuery(id)))!;
            return (c.AtTimeOfName!, sent => olderSave
                ? Send(new UpdateCitationDetailsCommand(id, lodger, "Speeding", c.IssueDate, null, c.CitationNum, AtTimeOfName: sent))
                : Send(new SaveCitationPageCommand(id, lodger, "Speeding", c.IssueDate, null, c.CitationNum, AtTimeOfName: sent, ExpectedVersion: c.Version)));
        }

        async Task SaveAsync(string address, Guid? location)
        {
            var (now, save) = await OpenAsync();
            await save(new(now.NameType, now.LastOrBusinessName, now.FirstName, now.MiddleName, DateOfBirth: now.DateOfBirth,
                PrimaryAddress: now.PrimaryAddress! with { LocationId = location, Address = address }));
        }
    }

    [Theory]
    [InlineData(AuditSubjects.Arrest, false)]
    [InlineData(AuditSubjects.Citation, false)]
    [InlineData(AuditSubjects.Citation, true)]
    public async Task No_refused_save_says_that_a_copied_address_hides_a_name(string type, bool olderSave)
    {
        var (victim, _, _) = await VictimAsync();
        var bystander = await CreateNameAsync("Bystanderson", "Lee", Adult);
        var atHers = await WorkOnLodgersRecordAsync(type, olderSave, await BarnAsync(victim, Surname, "Harborview Ln"), "Harborview Ln");
        var atTheirs = await WorkOnLodgersRecordAsync(type, olderSave, await BarnAsync(bystander, "Bystanderson", "Lakeside Dr"), "Lakeside Dr");

        // As stored they differ by the one refusal, which a holder reads.
        var stored = await InFullAsync();
        var telling = Assert.Single(stored.Values, r => r.Payload.Contains(PseudonymScreens.TextWithheldCode));
        Assert.Equal((atHers, type, AuditOutcomes.Rejected), (telling.AggregateId, telling.RecordType, telling.Outcome));
        Assert.Equal(1, stored.Values.Count(r => r.AggregateId == atHers) - stored.Values.Count(r => r.AggregateId == atTheirs));

        AsCommand();
        var shown = await RowsAsync();
        Assert.DoesNotContain(telling.Id, shown.Keys);
        Assert.Equal(4, (await Send(new GetJurisdictionAuditLogsQuery(Search() with { RecordType = type, Outcome = AuditOutcomes.Rejected }))).TotalCount);
        // The refusals that any address gets are listed with why, and say the same of both.
        List<string> Of(Guid id) => Shapes(shown.Values.Where(r => r.AggregateId == id)
            .Select(r => r with { CorrelationId = null, Payload = r.Category == AuditCategories.Command ? r.Payload : "", Message = "" }));
        Assert.Equal(Of(atTheirs), Of(atHers));
        Assert.All(shown.Values.Where(r => r.AggregateId == atHers && r.Category == AuditCategories.Command), r =>
            Assert.Contains("AtTimeOfName.PrimaryAddress.Address", r.Payload));
    }

    /// <summary>
    /// Whoever lost a lock is told why right after a refusal whose row names the location, so a row that only a protected name gets would say of which.
    /// </summary>
    [Fact]
    public async Task No_row_says_that_the_reason_of_a_lost_lock_named_a_protected_person()
    {
        var (victim, _, _) = await VictimAsync();
        var bystander = await CreateNameAsync("Bystanderson", "Lee", Adult);
        var homes = new[] { (Surname, Id: await BarnAsync(victim, Surname, "Harborview Ln")), ("Bystanderson", Id: await BarnAsync(bystander, "Bystanderson", "Lakeside Dr")) };
        foreach (var (surname, id) in homes)
        {
            ActAs(UserB, AgencyA);
            ActWith(Holder);
            await Send(new AcquireLocationLockCommand(id));
            ActAs(UserA, AgencyA);
            ActInRole(RoleNames.Admin, Holder);
            await Send(new TakeOverLocationLockCommand(id, $"{surname} is on the phone about it"));
        }

        await BothToldAsync();
        Assert.Single(Notices(await InFullAsync()));
        AsCommand();
        Assert.Empty(Notices(await RowsAsync()));

        // An agency that records every read has a row for each: a missing one would tell as well.
        ActAs(UserA, AgencyA);
        ActInRole(RoleNames.Admin, Holder);
        await Send(new SetAuditSettingsCommand(RecordReferenceReads: true));
        await BothToldAsync();
        Assert.Equal(2, Notices(await InFullAsync()).Count);
        AsCommand();
        Assert.Empty(Notices(await RowsAsync()));

        async Task BothToldAsync()
        {
            ActAs(UserB, AgencyA);
            ActWith(Holder);
            foreach (var (surname, id) in homes)
                Assert.StartsWith(surname, (await Send(new GetLockTakeoverNoticeQuery(id)))!.Reason);
        }

        static List<AuditLogEntryDto> Notices(IReadOnlyDictionary<Guid, AuditLogEntryDto> rows) =>
            [.. rows.Values.Where(r => r.EventType == nameof(GetLockTakeoverNoticeQuery))];
    }
}
