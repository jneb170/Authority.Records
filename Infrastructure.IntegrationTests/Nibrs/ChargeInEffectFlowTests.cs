using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Charges.Commands.LinkChargeToIncident;
using Modules.Records.Application.Charges.Queries.GetChargesInEffect;
using Modules.Records.Application.Charges.Queries.SearchCharges;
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

    /// <summary>
    /// A row of an earlier list, so the rows <see cref="ChargeAsync"/> adds after it were added by a
    /// later list and their start is known (specification section 2A).
    /// </summary>
    private async Task FirstListAsync(DateOnly listDate)
    {
        await using var db = CreateDb();
        db.Charges.Add(Charge.FromDpsList(JurisdictionId, AgencyA, "13990001", "ASSAULT BY THREAT", "PC", "22.01(a)(2)",
            OffenseLevel.ClassCMisdemeanor, 1, listDate));
        await db.SaveChangesAsync();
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
        await FirstListAsync(new DateOnly(2023, 9, 1));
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
    public async Task A_seed_rows_statute_date_is_checked_too()
    {
        // PC 38.02(b-1), the detained driver's refusal, was added by S.B. 1551 effective 2023-09-01.
        var seed = Path.Combine(RepositoryRoot(), "Documents", "charges.tx.json");
        await Send(new Modules.Records.Application.Charges.Commands.SeedCharges.SeedChargesCommand(await File.ReadAllTextAsync(seed)));
        Guid chargeId;
        await using (var db = CreateDb())
            chargeId = await db.Charges.Where(c => c.StatuteCitation == "38.02(b-1)").Select(c => c.Id).SingleAsync();

        var before = await IncidentOnAsync(new DateTime(2023, 8, 31, 20, 0, 0));
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new LinkChargeToIncidentCommand(before, chargeId)));
        Assert.Equal("charge.not-in-effect", ex.Code);
        Assert.Contains("from 2023-09-01", ex.Message);

        var on = await IncidentOnAsync(new DateTime(2023, 9, 1, 20, 0, 0));
        await Send(new LinkChargeToIncidentCommand(on, chargeId));
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Documents", "charges.tx.json")))
                return dir.FullName;
        throw new InvalidOperationException("Documents/charges.tx.json not found above the test output.");
    }

    [Fact]
    public async Task A_charge_closed_before_the_incident_date_is_refused()
    {
        // The only list here, so its start is not known; its end, set by the newer list, is.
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
        await FirstListAsync(new DateOnly(2023, 9, 1));
        var incidentId = await IncidentOnAsync(null);
        var chargeId = await ChargeAsync(from: new DateOnly(2026, 9, 1));
        await Send(new LinkChargeToIncidentCommand(incidentId, chargeId));

        await SaveAsync(incidentId, OccurredOn);

        var dto = await Send(new GetIncidentNibrsQuery(incidentId));
        var warning = Assert.Single(dto.Findings, f => f.ErrorNumber == "RMS-008");
        Assert.Equal(NibrsFindingSeverity.Warning, warning.Severity);
        Assert.Contains("from 2026-09-01", warning.Message);
    }

    [Fact]
    public async Task A_row_of_the_first_list_imported_is_in_effect_before_that_lists_date()
    {
        // The agency's catalog starts with this list: it says the code is in force from 2025-09-01 on,
        // not that the offense began then, so a 2024 incident takes the charge and the view is quiet.
        var occurredOn = new DateTime(2024, 6, 15, 22, 30, 0);
        var incidentId = await IncidentOnAsync(occurredOn);
        var chargeId = await ChargeAsync(from: new DateOnly(2025, 9, 1));

        await Send(new LinkChargeToIncidentCommand(incidentId, chargeId));

        var dto = await Send(new GetIncidentNibrsQuery(incidentId));
        Assert.DoesNotContain(dto.Findings, f => f.ErrorNumber == "RMS-008");
    }

    [Fact]
    public async Task A_picker_on_an_older_date_offers_the_first_lists_rows_and_a_dated_row_only_from_its_date()
    {
        var firstList = await ChargeAsync(from: new DateOnly(2025, 9, 1));
        Guid dated;
        await using (var db = CreateDb())
        {
            var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "FAIL TO ID DETAINED DRIVER", "All Other Offenses", "B",
                "Society", "90Z", OffenseLevel.ClassCMisdemeanor, true, "PC", "38.02(b-1)");
            charge.SetEffectivePeriod(new DateOnly(2023, 9, 1), null);
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            dated = charge.Id;
        }

        // The dated row is not the catalog's first list: it does not push the list's rows out of 2024.
        var in2024 = await Send(new SearchChargesQuery(EffectiveOn: new DateOnly(2024, 6, 15)));
        Assert.Contains(in2024, c => c.Id == firstList);
        Assert.Contains(in2024, c => c.Id == dated);

        var in2022 = await Send(new SearchChargesQuery(EffectiveOn: new DateOnly(2022, 6, 15)));
        Assert.Contains(in2022, c => c.Id == firstList);
        Assert.DoesNotContain(in2022, c => c.Id == dated);
    }

    [Fact]
    public async Task The_picker_and_the_link_agree_on_an_agency_row_dated_before_the_first_list()
    {
        // Specification 1.2, section 2A: an agency row dated before the first list (2023-09-01, the
        // first list 2025-09-01) is offered and linked only from its date; the first list's row both
        // ways on any older date.
        var firstList = await ChargeAsync(from: new DateOnly(2025, 9, 1));
        Guid dated;
        await using (var db = CreateDb())
        {
            var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "FAIL TO ID DETAINED DRIVER", "All Other Offenses", "B",
                "Society", "90Z", OffenseLevel.ClassCMisdemeanor, true, "PC", "38.02(b-1)");
            charge.SetEffectivePeriod(new DateOnly(2023, 9, 1), null);
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            dated = charge.Id;
        }

        foreach (var (occurred, datedInEffect) in new[] { (new DateTime(2022, 6, 15, 18, 0, 0), false), (new DateTime(2024, 6, 15, 18, 0, 0), true) })
        {
            var offered = await Send(new SearchChargesQuery(EffectiveOn: DateOnly.FromDateTime(occurred)));
            Assert.Contains(offered, c => c.Id == firstList);
            Assert.Equal(datedInEffect, offered.Any(c => c.Id == dated));

            var incidentId = await IncidentOnAsync(occurred);
            await Send(new LinkChargeToIncidentCommand(incidentId, firstList));
            if (datedInEffect)
                await Send(new LinkChargeToIncidentCommand(incidentId, dated));
            else
                Assert.Equal("charge.not-in-effect",
                    (await Assert.ThrowsAsync<DomainException>(() => Send(new LinkChargeToIncidentCommand(incidentId, dated)))).Code);
        }
    }

    [Fact]
    public async Task A_screen_asks_which_charges_were_in_effect_and_gets_the_rules_answer()
    {
        var firstList = await ChargeAsync(from: new DateOnly(2025, 9, 1));
        Guid addedLater;
        await using (var db = CreateDb())
        {
            var charge = Charge.FromDpsList(JurisdictionId, AgencyA, "73990999", "NEW OFFENSE", "PC", "1.01",
                OffenseLevel.ClassBMisdemeanor, 2, new DateOnly(2026, 9, 1));
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            addedLater = charge.Id;
        }

        var answers = await Send(new GetChargesInEffectQuery(new DateOnly(2024, 6, 15), [addedLater, firstList, Guid.NewGuid()]));

        Assert.Equal([(addedLater, false), (firstList, true)], answers.Select(a => (a.ChargeId, a.InEffect)).ToArray());
    }
}
