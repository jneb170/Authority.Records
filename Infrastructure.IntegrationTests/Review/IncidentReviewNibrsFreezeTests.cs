using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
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
/// incident or its links is frozen with the rest of the report, while the arrest's own arrestee
/// fields, which are not the report under review, stay editable (specification, "Report review").
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    /// <summary>A draft robbery with an arrest linked to it, submitted for review by its author.</summary>
    private async Task<(Guid IncidentId, Guid ArrestId)> SubmittedRobberyWithArrestAsync()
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
