using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Charges.Commands.LinkChargeToIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// A charge newly linked to an incident is in effect on the incident's date (roadmap 1.2,
/// specification section 2A); a charge already linked keeps its link and the NIBRS view warns.
/// </summary>
public sealed class ChargeInEffectFlowTests : MasterIndexHarness
{
    private static readonly DateTime OccurredOn = new(2026, 6, 15, 22, 30, 0);

    /// <summary>A Texas DPS row that took effect on <paramref name="from"/> (and was closed the day before <paramref name="nextListFrom"/>).</summary>
    private async Task<Guid> ChargeAsync(DateOnly from, DateOnly? nextListFrom = null)
    {
        var charge = Charge.FromDpsList(JurisdictionId, AgencyA, "13990043", "ASSAULT CAUSES BODILY INJ", "PC", "22.01(a)(1)",
            OffenseLevel.ClassAMisdemeanor, 1, from);
        if (nextListFrom is { } next)
            charge.EndEffectivePeriod(next);
        await using var db = CreateDb();
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    private async Task<Guid> IncidentOnAsync(DateTime? occurredOn)
    {
        var incidentId = await CreateIncidentAsync(open: false);
        if (occurredOn is { } on)
            await SaveAsync(incidentId, on);
        return incidentId;
    }

    private async Task SaveAsync(Guid incidentId, DateTime? occurredOn, params Guid[] add)
    {
        IncidentDetails details;
        await using (var db = CreateDb())
            details = (await db.Incidents.SingleAsync(i => i.Id == incidentId)).Details;
        await Send(new SaveIncidentPageCommand(incidentId, details, OccurredOn: occurredOn, ChargeIdsToAdd: add));
    }

    [Fact]
    public async Task A_charge_not_yet_in_effect_on_the_incident_date_is_refused()
    {
        var incidentId = await IncidentOnAsync(OccurredOn);
        var chargeId = await ChargeAsync(from: new DateOnly(2026, 9, 1));

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new LinkChargeToIncidentCommand(incidentId, chargeId)));
        Assert.Equal("charge.not-in-effect", ex.Code);
        Assert.Contains("2026-06-15", ex.Message);

        ex = await Assert.ThrowsAsync<DomainException>(() => SaveAsync(incidentId, OccurredOn, chargeId));
        Assert.Equal("charge.not-in-effect", ex.Code);

        await using var db = CreateDb();
        Assert.False(await db.IncidentChargeLinks.AnyAsync(l => l.IncidentId == incidentId));
    }

    [Fact]
    public async Task A_charge_closed_before_the_incident_date_is_refused()
    {
        var incidentId = await IncidentOnAsync(OccurredOn);
        var chargeId = await ChargeAsync(from: new DateOnly(2019, 9, 1), nextListFrom: new DateOnly(2025, 9, 1));

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new LinkChargeToIncidentCommand(incidentId, chargeId)));
        Assert.Contains("to 2025-08-31", ex.Message);
    }

    [Fact]
    public async Task The_date_this_save_sets_is_the_one_checked()
    {
        var incidentId = await IncidentOnAsync(OccurredOn);
        var chargeId = await ChargeAsync(from: new DateOnly(2026, 9, 1));

        await SaveAsync(incidentId, new DateTime(2026, 10, 1, 9, 0, 0), chargeId);

        await using var db = CreateDb();
        Assert.True(await db.IncidentChargeLinks.AnyAsync(l => l.IncidentId == incidentId && l.ChargeId == chargeId));
    }

    [Fact]
    public async Task An_incident_with_no_date_yet_takes_any_charge()
    {
        var incidentId = await IncidentOnAsync(null);
        var chargeId = await ChargeAsync(from: new DateOnly(2026, 9, 1));

        await Send(new LinkChargeToIncidentCommand(incidentId, chargeId));
    }

    [Fact]
    public async Task A_linked_charge_keeps_its_link_when_the_date_moves_and_the_nibrs_view_warns()
    {
        var incidentId = await IncidentOnAsync(null);
        var chargeId = await ChargeAsync(from: new DateOnly(2026, 9, 1));
        await Send(new LinkChargeToIncidentCommand(incidentId, chargeId));

        await SaveAsync(incidentId, OccurredOn);

        var dto = await Send(new GetIncidentNibrsQuery(incidentId));
        var warning = Assert.Single(dto.Findings, f => f.ErrorNumber == "RMS-008");
        Assert.Equal(NibrsFindingSeverity.Warning, warning.Severity);
        Assert.Contains("from 2026-09-01", warning.Message);
    }
}
