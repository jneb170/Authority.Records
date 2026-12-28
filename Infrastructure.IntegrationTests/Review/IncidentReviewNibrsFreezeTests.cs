using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.EntryTypes;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// NIBRS data and a report waiting for review (roadmap 1.2 with 1.1): whatever NIBRS writes on the
/// incident or its links, the Texas addendum included, is frozen with the rest of the report, while
/// the arrest's own arrestee fields, which are not the report under review, stay editable
/// (specification, "Report review").
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    /// <summary>A draft robbery with an arrest linked to it, submitted for review by its author.</summary>
    private async Task<(Guid IncidentId, Guid ArrestId)> SubmittedRobberyWithArrestAsync(Func<Guid, Task>? beforeSubmit = null)
    {
        var incident = await CreateDraftAsync(Officer);
        ActAsOfficer();
        await Send(new SaveIncidentOffenseCommand(incident.Id, null, "120", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C",
            OffenderSuspectedOfUsing = ["N"],
            BiasMotivations = ["88"],
            LocationType = "13",
            Weapons = [new NibrsWeapon("12")],
        }));

        Guid arrestId;
        await using (var db = CreateDb())
        {
            var arrest = new Arrest(JurisdictionId, AgencyA, null, new DateTime(2026, 6, 16, 10, 0, 0), "AR-26-REVIEW", incident.Id);
            db.Arrests.Add(arrest);
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident.Id, arrest.Id, Officer));
            await db.SaveChangesAsync();
            arrestId = arrest.Id;
        }

        if (beforeSubmit is not null)
            await beforeSubmit(incident.Id);
        await Send(new SubmitIncidentForReviewCommand(incident.Id));
        return (incident.Id, arrestId);
    }

    [Fact]
    public async Task A_pending_reports_nibrs_data_and_arrest_links_are_frozen()
    {
        var (incidentId, arrestId) = await SubmittedRobberyWithArrestAsync();

        ActAsOfficer();
        var cargo = await Assert.ThrowsAsync<DomainException>(() => Send(new SetIncidentCargoTheftCommand(incidentId, true)));
        Assert.Equal("incident.review.pending", cargo.Code);
        var flag = await Assert.ThrowsAsync<DomainException>(() => Send(new SetArrestLinkReportingCommand(arrestId, incidentId, false)));
        Assert.Equal("incident.review.pending", flag.Code);

        ActAsSergeant();
        var clearance = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetExceptionalClearanceCommand(incidentId, "B", new DateOnly(2026, 6, 15), true, "The DA declined.")));
        Assert.Equal("incident.review.pending", clearance.Code);

        await using var db = CreateDb();
        var unchanged = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Null(unchanged.ExceptionalClearance);
        Assert.True((await db.IncidentArrestLinks.AsNoTracking().SingleAsync(l => l.ArrestId == arrestId)).ReportAsArrestee);
    }

    [Fact]
    public async Task A_pending_reports_entry_type_is_frozen()
    {
        // Roadmap 4.13, entry by type, E10: a report waiting for review is still a draft, and changing its type changes its offenses.
        var type = ReportEntryType.Create(JurisdictionId, AgencyA, "own-tagging",
            EntryTypeContent.Of("Tagging", null, null, EntryPatterns.Vandalism, null, null, true), 0, []);
        await using (var db = CreateDb())
        {
            db.ReportEntryTypes.Add(type);
            await db.SaveChangesAsync();
        }
        var (incidentId, _) = await SubmittedRobberyWithArrestAsync();
        await using var check = CreateDb();
        var version = (await check.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).ContentVersion;

        ActAsOfficer();
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ChangeIncidentEntryTypeCommand(incidentId, type.Id, version, AddOffenseCodes: ["290"])));
        Assert.Equal("incident.review.pending", refused.Code);

        var unchanged = await check.Incidents.IgnoreQueryFilters().AsNoTracking().Include(i => i.Offenses).SingleAsync(i => i.Id == incidentId);
        Assert.Null(unchanged.EntryTypeId);
        Assert.Equal("120", Assert.Single(unchanged.Offenses).OffenseCode);
    }

    /// <summary>The id of the robbery offense on <paramref name="incidentId"/>.</summary>
    private async Task<Guid> RobberyOffenseIdAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return (await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).Offenses.Single().Id;
    }

    [Fact]
    public async Task A_pending_reports_property_answers_are_frozen()
    {
        // Roadmap 1.10N, D16: the offense's property answer is what the report says, frozen like the rest of it.
        var (incidentId, _) = await SubmittedRobberyWithArrestAsync();
        var offenseId = await RobberyOffenseIdAsync(incidentId);

        ActAsOfficer();
        var answer = await Assert.ThrowsAsync<DomainException>(() => Send(new SetOffensePropertyLossCommand(incidentId, offenseId, "1", null)));
        Assert.Equal("incident.review.pending", answer.Code);
        // The drug types reported first (1.10N PR 2b) are frozen as well.
        var choice = await Assert.ThrowsAsync<DomainException>(() => Send(new SetIncidentDrugPriorityCommand(incidentId, ["E"])));
        Assert.Equal("incident.review.pending", choice.Code);

        await using var db = CreateDb();
        var unchanged = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Null(unchanged.Offenses.Single().PropertyLoss);
        Assert.Null(unchanged.NibrsDrugPriority);
    }

    [Fact]
    public async Task A_pending_reports_texas_addendum_is_frozen()
    {
        var (incidentId, _) = await SubmittedRobberyWithArrestAsync();

        ActAsOfficer();
        var flag = await Assert.ThrowsAsync<DomainException>(() => Send(new SetTexasFamilyViolenceCommand(incidentId, true)));
        Assert.Equal("incident.review.pending", flag.Code);
        var section = await Assert.ThrowsAsync<DomainException>(() => Send(new SaveFamilyViolenceCommand(incidentId, null, new("Yes", Victims: []))));
        Assert.Equal("incident.review.pending", section.Code);
        var line = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AddTexasSexOffenseCommand(incidentId, new TexasSexOffenseLine(1, 1, ["02"], null))));
        Assert.Equal("incident.review.pending", line.Code);

        await using var db = CreateDb();
        var unchanged = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Null(unchanged.TexasFamilyViolenceOverride);
        Assert.Null(unchanged.FamilyViolenceAnswer);
        Assert.False(await db.IncidentFamilyViolences.IgnoreQueryFilters().AnyAsync(s => s.IncidentId == incidentId));
        Assert.Empty(unchanged.TexasSexOffenses);
    }

    [Fact]
    public async Task A_pending_reports_texas_drug_seizure_is_frozen_down_to_a_precursors_quantity()
    {
        // Roadmap 1.10N, D16: the drug seizure is what the report says, down to a change of a precursor's quantity alone,
        // which changes no incident column (the save's event still moves the incident's version, so the incident's own case
        // sees it; the precursor rows' case covers a row changed without one).
        var seizure = new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(500, "GM")] };
        var (incidentId, _) = await SubmittedRobberyWithArrestAsync(id => Send(new SetTexasDrugSeizureCommand(id, seizure)));

        ActAsOfficer();
        var quantity = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetTexasDrugSeizureCommand(incidentId, seizure with { Precursors = [new TexasPrecursorChemical(750, "GM")] })));
        Assert.Equal("incident.review.pending", quantity.Code);
        var fields = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetTexasDrugSeizureCommand(incidentId, seizure with { MarijuanaFieldType = 1, MarijuanaFieldCount = 1 })));
        Assert.Equal("incident.review.pending", fields.Code);
        var cleared = await Assert.ThrowsAsync<DomainException>(() => Send(new SetTexasDrugSeizureCommand(incidentId, null)));
        Assert.Equal("incident.review.pending", cleared.Code);

        await using var db = CreateDb();
        var unchanged = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Null(unchanged.TexasMarijuanaFieldType);
        Assert.Equal(new TexasPrecursorChemical(500, "GM"), Assert.Single(unchanged.TexasPrecursors).Chemical);
    }

    [Fact]
    public async Task A_pending_reports_texas_lines_cannot_be_changed_or_removed()
    {
        var lineId = Guid.Empty;
        var (incidentId, _) = await SubmittedRobberyWithArrestAsync(async id =>
            lineId = await Send(new AddTexasSexOffenseCommand(id, new TexasSexOffenseLine(1, 1, ["02"], null))));

        ActAsOfficer();
        var update = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new UpdateTexasSexOffenseCommand(incidentId, lineId, new TexasSexOffenseLine(1, 1, ["04"], null))));
        Assert.Equal("incident.review.pending", update.Code);
        var remove = await Assert.ThrowsAsync<DomainException>(() => Send(new RemoveTexasSexOffenseCommand(incidentId, lineId)));
        Assert.Equal("incident.review.pending", remove.Code);

        await using var db = CreateDb();
        var line = Assert.Single((await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).TexasSexOffenses);
        Assert.Equal("02", Assert.Single(line.CodeList));
    }

    [Fact]
    public async Task The_arrests_own_arrestee_fields_stay_editable_while_the_report_waits()
    {
        var (_, arrestId) = await SubmittedRobberyWithArrestAsync();

        ActAsOfficer();
        await Send(new UpdateArrestNibrsCommand(arrestId, new NibrsArresteeDetails
        {
            TypeOfArrest = "O", ArrestOffenseCode = "120", ArmedWith = [new NibrsWeapon("01")], Age = "36", Sex = "M", Race = "W",
        }));

        await using var db = CreateDb();
        Assert.Equal("120", (await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrestId)).NibrsArrestOffenseCode);
    }
}
