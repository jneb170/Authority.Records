using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Charges.Commands.ActivateCharge;
using Modules.Records.Application.Charges.Commands.DeactivateCharge;
using Modules.Records.Application.Charges.Commands.DeleteCharge;
using Modules.Records.Application.Charges.Commands.LinkChargeToArrest;
using Modules.Records.Application.Charges.Commands.LinkChargeToCitation;
using Modules.Records.Application.Charges.Commands.LinkChargeToIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.AgencyIsolation;

/// <summary>
/// Roadmap 1.3, D32: charges are each agency's own catalog (<see cref="Charge.AgencyId"/>), not state-wide reference
/// data. A record links only a charge of its own agency's catalog: another agency's row of the same offense and state
/// is refused as if it did not exist, by every handler that links one. Filings are covered in
/// <c>CaseManagementFlowTests.A_filing_takes_no_charge_of_another_agencys_catalog</c>.
/// </summary>
public sealed class ChargeCatalogAgencyTests : MasterIndexHarness
{
    [Fact]
    public async Task The_link_commands_refuse_another_agencys_charge_and_take_the_agencys_own()
    {
        var (own, other) = await ChargesAsync();
        ActAs(UserA, AgencyA);
        var incidentId = await CreateIncidentAsync(open: false);
        var (arrestId, citationId) = await ArrestAndCitationAsync();

        Assert.Equal("Charge not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LinkChargeToIncidentCommand(incidentId, other)))).Message);
        Assert.Equal("Charge not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LinkChargeToArrestCommand(arrestId, other)))).Message);
        Assert.Equal("Charge not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LinkChargeToCitationCommand(citationId, other)))).Message);

        await Send(new LinkChargeToIncidentCommand(incidentId, own));
        await Send(new LinkChargeToArrestCommand(arrestId, own));
        await Send(new LinkChargeToCitationCommand(citationId, own));

        await using var db = CreateDb();
        Assert.Equal([own], await db.IncidentChargeLinks.Select(l => l.ChargeId).ToListAsync());
        Assert.Equal([own], await db.ArrestChargeLinks.Select(l => l.ChargeId).ToListAsync());
        Assert.Equal([own], await db.CitationChargeLinks.Select(l => l.ChargeId).ToListAsync());
    }

    [Fact]
    public async Task The_page_saves_refuse_another_agencys_charge()
    {
        var (own, other) = await ChargesAsync();
        ActAs(UserA, AgencyA);
        var incidentId = await CreateIncidentAsync(open: false, number: "26-000777");
        var (arrestId, _) = await ArrestAndCitationAsync();

        var details = new IncidentDetails { IncidentNum = "26-000777", Description = "Master index test incident", LocalNum = string.Empty };
        Assert.Equal("One or more charges were not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SaveIncidentPageCommand(incidentId, details, ChargeIdsToAdd: [own, other])))).Message);

        var arrest = (await Send(new GetArrestByIdQuery(arrestId)))!;
        Assert.Equal("One or more charges were not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SaveArrestPageCommand(arrestId, arrest.NameId!.Value, arrest.ArrestedAt, null, arrest.ArrestNum,
                ChargeIdsToAdd: [other])))).Message);

        await using (var db = CreateDb())
        {
            Assert.False(await db.IncidentChargeLinks.AnyAsync());
            Assert.False(await db.ArrestChargeLinks.AnyAsync());
        }

        await Send(new SaveIncidentPageCommand(incidentId, details, ChargeIdsToAdd: [own]));
        await using var check = CreateDb();
        Assert.Equal([own], await check.IncidentChargeLinks.Select(l => l.ChargeId).ToListAsync());
    }

    [Fact]
    public async Task The_catalog_commands_refuse_another_agencys_charge_as_not_found()
    {
        // D32: agency A's administrator activates, deactivates and deletes their own agency's charges only. Agency B's
        // row of the same offense is "Charge not found." and stays as it was.
        var (own, other) = await ChargesAsync();
        ActAs(UserA, AgencyA);

        foreach (var refused in new Func<Task>[]
                 {
                     () => Send(new DeactivateChargeCommand(other)),
                     () => Send(new ActivateChargeCommand(other)),
                     () => Send(new DeleteChargeCommand(other)),
                 })
            Assert.Equal("Charge not found.", (await Assert.ThrowsAsync<InvalidOperationException>(refused)).Message);

        await using (var db = CreateDb())
        {
            var theirs = await db.Charges.IgnoreQueryFilters().SingleAsync(c => c.Id == other);
            Assert.Equal((true, false), (theirs.IsActive, theirs.IsDeleted));
        }

        await Send(new DeactivateChargeCommand(own));
        await using (var db = CreateDb())
            Assert.False((await db.Charges.SingleAsync(c => c.Id == own)).IsActive);
        await Send(new ActivateChargeCommand(own));
        await Send(new DeleteChargeCommand(own));
        await using (var db = CreateDb())
            Assert.False(await db.Charges.AnyAsync(c => c.Id == own));

        // Agency B's own administrator still manages it.
        ActAs(UserB, AgencyB);
        await Send(new DeactivateChargeCommand(other));
        await using var check = CreateDb();
        Assert.False((await check.Charges.SingleAsync(c => c.Id == other)).IsActive);
    }

    /// <summary>The same Texas offense in each agency's catalog: agency A's row, then agency B's.</summary>
    private async Task<(Guid Own, Guid Other)> ChargesAsync()
    {
        await using var db = CreateDb();
        // A Class C offense, so a citation may carry it too.
        Charge DisorderlyConduct(Guid agencyId) => new(JurisdictionId, agencyId, UsStates.Texas, "DISORDERLY CONDUCT", "Disorderly Conduct",
            "B", "Society", "90C", OffenseLevel.ClassCMisdemeanor, isCitationEligible: true, "PC", "42.01");
        var own = DisorderlyConduct(AgencyA);
        var other = DisorderlyConduct(AgencyB);
        db.Charges.AddRange(own, other);
        await db.SaveChangesAsync();
        return (own.Id, other.Id);
    }

    /// <summary>A draft arrest and citation of agency A, naming a person.</summary>
    private async Task<(Guid ArrestId, Guid CitationId)> ArrestAndCitationAsync()
    {
        var nameId = await CreateNameAsync("CATALOG", "PAT", new DateTime(1980, 1, 1));
        await using var db = CreateDb();
        var arrest = new Arrest(JurisdictionId, AgencyA, nameId,
            DateTime.SpecifyKind(DateTime.UtcNow.AddDays(-1), DateTimeKind.Unspecified), "A26-0700", null);
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-0700");
        db.Arrests.Add(arrest);
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        return (arrest.Id, citation.Id);
    }
}
