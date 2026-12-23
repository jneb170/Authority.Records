using Infrastructure.IntegrationTests.Nibrs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// Orders that reach what was reported to the state (roadmap 1.20 PR 4b, D24 as A1 changed it), over reports the preparation
/// itself made: a removed arrest leaves an incident's report able to be sent again, and one the state holds is not removed.
/// </summary>
public sealed class CourtOrderExecutorStateReportTests : NibrsSubmissionHarness
{
    private static readonly Guid Second = Guid.NewGuid();
    private readonly CourtOrderExecutorServices _executor = new();

    public CourtOrderExecutorStateReportTests() => ActWith(new HashSet<string>(Permissions.Agency));

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        _executor.Register(services);
    }

    public override void Dispose()
    {
        base.Dispose();
        _executor.Dispose();
    }

    private Task<Guid> ConfirmedAsync(string type, Guid id) => ConfirmedAsync(orderId =>
        Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Remove, Instruction: "Adviser: remove it.")));

    private async Task<Guid> ConfirmedAsync(Func<Guid, Task> scope)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
        var orderId = (await Send(new LogCourtOrderCommand(CourtOrderKinds.TexasExpunction, "County Court", "CR-1", "Example", today.AddDays(-40), today.AddDays(-5),
            "Rosa Diaz", new DateOnly(1990, 1, 1), ReceivedOn: today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Disorderly conduct", null, null, null, null, null)]))).Id;
        await scope(orderId);
        var undecided = (await Send(new GetCourtOrderCandidatesQuery(orderId)))!.Candidates.Where(c => c.Decision == GetCourtOrderCandidatesHandler.Undecided)
            .Select(c => new CourtOrderCandidateRef(c.RecordType, c.RecordId)).ToList();
        if (undecided.Count > 0)
            await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, undecided, CourtOrders.DifferentPerson));
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
        var clerk = Acting;
        ActAs(Second, AgencyA);
        await Send(new ConfirmCourtOrderScopeCommand(orderId, await VersionAsync(orderId)));
        ActAs(clerk.UserId, clerk.AgencyId);
        return orderId;
    }

    private async Task<Guid> VersionAsync(Guid orderId) => Guid.Parse((await Send(new GetCourtOrderQuery(orderId)))!.ScopeVersion);

    private async Task CarryOutAsync(Guid orderId) => await Send(new CarryOutCourtOrderCommand(orderId, await VersionAsync(orderId)));

    /// <summary>A robbery with an arrest on it, dated in the month prepared, and nothing in prose on the report.</summary>
    private async Task<(Guid Incident, Guid Arrest)> RobberyWithArrestAsync()
    {
        await SetUpAgencyAsync(Month);
        var incident = await RobberyAsync(At(Day(3)));
        var arrest = await DisorderlyConductArrestAsync(At(Day(4)), "AR-26-NIB");
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrest).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, "AR-26-NIB"));
        await Send(new LinkArrestToIncidentCommand(arrest, incident));
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.Description, string.Empty));
        return (incident, arrest);
    }

    [Fact]
    public async Task An_incidents_accepted_report_is_cut_to_its_shape_and_the_next_month_replaces_it()
    {
        var (incident, arrest) = await RobberyWithArrestAsync();
        await AcceptIncidentAsync(incident);
        Assert.Contains("\"Offenders\"", (await StoredAsync(NibrsReportSourceKind.Incident, incident))!.AcceptedProjection, StringComparison.OrdinalIgnoreCase);

        await CarryOutAsync(await ConfirmedAsync(CourtOrders.ArrestRecord, arrest));

        var state = (await StoredAsync(NibrsReportSourceKind.Incident, incident))!;
        var shape = Assert.IsType<NibrsIncidentReport>(NibrsReportJson.TryReadAnyVersion(state.AcceptedProjection));
        Assert.Empty(shape.Offenders);
        Assert.Empty(shape.Victims);
        Assert.Empty(shape.Arrestees);
        Assert.NotEmpty(shape.Administrative.IncidentNumber);
        Assert.Null(state.ChangeSummary);

        // The keys are what a replacement needs: the report is not held as one whose shape is unknown (056).
        var item = ItemOf(await PrepareAsync(), incident);
        Assert.Equal(NibrsSubmissionAction.Replace, item.Action);
        Assert.False(item.Held, item.HoldReasons);
        Assert.NotNull(item.DeleteLine);
    }

    /// <summary>
    /// A person taken out of a report that stays: the state's copy says who they were until the report is sent again, and the next month does
    /// that without them.
    /// </summary>
    [Fact]
    public async Task An_accepted_report_a_person_is_taken_out_of_is_cut_and_replaced_without_them()
    {
        var (incident, arrest) = await RobberyWithArrestAsync();
        await Send(new SaveIncidentOffenderCommand(incident, null, new IncidentOffenderDetails { Age = "51", Sex = "F", Race = "B" }));
        await using (var db = CreateDb()) // a stranger to both
            await db.Database.ExecuteSqlAsync($"UPDATE \"IncidentVictims\" SET \"Relationships\" = '01ST,02ST' WHERE \"IncidentId\" = {incident}");
        Guid person;
        await using (var db = CreateDb())
        {
            person = await db.Arrests.Where(a => a.Id == arrest).Select(a => a.NameId!.Value).SingleAsync();
            await db.Database.ExecuteSqlAsync($"UPDATE \"IncidentOffenders\" SET \"NameId\" = {person} WHERE \"IncidentId\" = {incident} AND \"SequenceNumber\" = 1");
        }
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, person, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await AcceptIncidentAsync(incident);

        await CarryOutAsync(await ConfirmedAsync(async orderId =>
        {
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove, Instruction: "Adviser: remove it."));
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, incident, CourtOrders.Obliterate, person,
                "The report is the victim's too.", Instruction: "Adviser: take them out of it."));
        }));

        var shape = Assert.IsType<NibrsIncidentReport>(NibrsReportJson.TryReadAnyVersion((await StoredAsync(NibrsReportSourceKind.Incident, incident))!.AcceptedProjection));
        Assert.Empty(shape.Offenders);
        Assert.Empty(shape.Arrestees);
        var item = ItemOf(await PrepareAsync(), incident);
        Assert.Equal(NibrsSubmissionAction.Replace, item.Action);
        Assert.False(item.Held, item.HoldReasons);
        var sent = Assert.IsType<NibrsIncidentReport>(NibrsReportJson.TryReadAnyVersion(item.Projection));
        Assert.Equal(2, Assert.Single(sent.Offenders).SequenceNumber);
        Assert.Empty(sent.Arrestees);
    }

    [Fact]
    public async Task A_report_keyed_in_by_hand_of_an_incident_the_arrest_was_taken_off_since_is_cut_too()
    {
        var (incident, arrest) = await RobberyWithArrestAsync();
        await AcceptIncidentAsync(incident);
        Assert.Contains("\"Arrestees\"", (await StoredAsync(NibrsReportSourceKind.Incident, incident))!.AcceptedProjection, StringComparison.OrdinalIgnoreCase);
        await Send(new UnlinkArrestFromIncidentCommand(arrest, incident));

        await CarryOutAsync(await ConfirmedAsync(CourtOrders.ArrestRecord, arrest));

        var shape = Assert.IsType<NibrsIncidentReport>(NibrsReportJson.TryReadAnyVersion((await StoredAsync(NibrsReportSourceKind.Incident, incident))!.AcceptedProjection));
        Assert.Empty(shape.Arrestees);
        Assert.Empty(shape.Offenders);
        // What the state gets next is made from the report as it is now.
        var item = ItemOf(await PrepareAsync(), incident);
        Assert.Equal(NibrsSubmissionAction.Replace, item.Action);
        Assert.False(item.Held, item.HoldReasons);
    }

    [Fact]
    public async Task A_report_of_the_arrest_that_was_never_accepted_is_emptied_and_one_waiting_for_its_answer_refuses()
    {
        await SetUpAgencyAsync(Month);
        var arrest = await DisorderlyConductArrestAsync(At(Day(4)), "AR-26-NIB");
        var submission = await PrepareAsync();
        Assert.True(Carries(submission, arrest));
        await RecordSentAsync(submission.Id);
        var orderId = await ConfirmedAsync(CourtOrders.ArrestRecord, arrest);

        var waiting = await Assert.ThrowsAsync<DomainException>(() => CarryOutAsync(orderId));
        Assert.Contains("which has not answered", waiting.Message, StringComparison.Ordinal);

        await RecordOutcomeAsync(submission.Id, arrest, NibrsSubmissionOutcome.Rejected);
        await CarryOutAsync(orderId);

        var item = Assert.Single((await LoadAsync(submission.Id)).Items);
        Assert.Equal((null, null, null, null, null), (item.SourceId, item.SourceRecordNumber, item.Projection, item.ReportNumber, item.ContributingRecords));
        // The file as it was sent is the state's copy of what it got: kept, and said not to be cleared (A1, D27).
        await using var db = CreateDb();
        var counts = await db.CourtOrderStoreCounts.Where(c => c.OrderId == orderId).ToListAsync();
        Assert.Equal((1, 0), counts.Where(c => c.Store == "NibrsSubmissionFiles").Select(c => (c.Found, c.Cleared)).Single());
        Assert.False(Carries(await PrepareAsync(), arrest));
    }

    [Fact]
    public async Task A_report_of_the_arrest_the_state_accepted_refuses_the_order_and_keeps_its_keys()
    {
        await SetUpAgencyAsync(Month);
        var arrest = await DisorderlyConductArrestAsync(At(Day(4)), "AR-26-NIB");
        await AcceptArrestAsync(arrest);
        var before = (await StoredAsync(NibrsReportSourceKind.Arrest, arrest))!.AcceptedProjection;
        var orderId = await ConfirmedAsync(CourtOrders.ArrestRecord, arrest);

        var refused = await Assert.ThrowsAsync<DomainException>(() => CarryOutAsync(orderId));

        Assert.Contains("The state holds its crime report", refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, (await StoredAsync(NibrsReportSourceKind.Arrest, arrest))!.AcceptedProjection);
    }
}
