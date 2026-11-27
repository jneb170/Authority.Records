using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// The Texas DPS NIBRS addendum end to end (roadmap 1.2, specification section 3): the server gate
/// on the agency's state, the family violence override, Segment 9 lines with prefill, the view and
/// the audit trail, through the MediatR pipeline on SQLite.
/// </summary>
public sealed class TexasNibrsFlowTests : MasterIndexHarness
{
    /// <summary>A forcible fondling (11D) of a 15-year-old by a 30-year-old acquaintance.</summary>
    private async Task<Guid> FondlingAsync()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "11D", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "20", Weapons = [new NibrsWeapon("40")],
        }));
        await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = "30", Sex = "M", Race = "W" }));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["11D"], Age = "15", Sex = "F", Race = "W", Injuries = ["N"], Relationships = [new NibrsRelationship(1, "AQ")],
        }));
        return incidentId;
    }

    [Fact]
    public async Task A_texas_agency_adds_a_sexual_assault_line_and_the_view_shows_it()
    {
        var incidentId = await FondlingAsync();

        var before = await Send(new GetIncidentNibrsQuery(incidentId));
        Assert.True(before.Texas!.OffersSexualAssault);
        Assert.Contains(before.Findings, f => f.ErrorNumber == "T-981");

        var lineId = await Send(new AddTexasSexOffenseCommand(incidentId, new TexasSexOffenseLine(1, 1, ["02"], null)));

        var after = await Send(new GetIncidentNibrsQuery(incidentId));
        var line = Assert.Single(after.Texas!.SexualAssault);
        Assert.Equal((lineId, "02"), (line.Id, line.Line.Codes.Single()));
        Assert.DoesNotContain(after.Findings, f => f.ErrorNumber.StartsWith("T-", StringComparison.Ordinal));

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "NibrsTexasSexualAssaultAdded");
        Assert.DoesNotContain("15", audit.Message);
    }

    [Fact]
    public async Task An_extended_line_takes_blank_fields_from_the_nibrs_segments()
    {
        var incidentId = await FondlingAsync();

        await Send(new AddTexasSexOffenseCommand(incidentId, new TexasSexOffenseLine(1, 1, ["03"], new TexasSexOffenseDetails { VictimRace = "B" })));

        await using var db = CreateDb();
        var line = (await db.Incidents.SingleAsync(i => i.Id == incidentId)).TexasSexOffenses.Single();
        Assert.Equal(("15", "F", "B", "30", "AQ"), (line.VictimAge, line.VictimSex, line.VictimRace, line.OffenderAge, line.Relationship));
    }

    [Fact]
    public async Task The_family_violence_override_is_saved_and_read_back()
    {
        var incidentId = await FondlingAsync();

        await Send(new SetTexasFamilyViolenceCommand(incidentId, true));

        var dto = await Send(new GetIncidentNibrsQuery(incidentId));
        Assert.True(dto.Texas!.FamilyViolence.Effective);
        Assert.Contains(dto.Findings, f => f.ErrorNumber == "T-844");
    }

    [Fact]
    public async Task The_texas_segments_leave_the_incidents_version_as_it_was()
    {
        var incidentId = await FondlingAsync();
        var original = await ContentVersionAsync(incidentId);

        await Send(new SetTexasFamilyViolenceCommand(incidentId, true));
        var lineId = await Send(new AddTexasSexOffenseCommand(incidentId, new TexasSexOffenseLine(1, 1, ["02"], null)));
        await Send(new RemoveTexasSexOffenseCommand(incidentId, lineId));

        Assert.Equal(original, await ContentVersionAsync(incidentId));
    }

    private async Task<Guid> ContentVersionAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.ContentVersion).SingleAsync();
    }

    [Fact]
    public async Task An_agency_outside_texas_is_refused_and_sees_no_texas_data()
    {
        var incidentId = await FondlingAsync();
        var lineId = await Send(new AddTexasSexOffenseCommand(incidentId, new TexasSexOffenseLine(1, 1, ["02"], null)));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "OK0000000"));

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new SetTexasFamilyViolenceCommand(incidentId, true)));
        Assert.Equal("nibrs.texas.unavailable", ex.Code);
        foreach (var refused in new Func<Task>[]
                 {
                     () => Send(new AddTexasSexOffenseCommand(incidentId, new TexasSexOffenseLine(2, 1, ["02"], null))),
                     () => Send(new UpdateTexasSexOffenseCommand(incidentId, lineId, new TexasSexOffenseLine(1, 1, ["04"], null))),
                     () => Send(new RemoveTexasSexOffenseCommand(incidentId, lineId)),
                 })
            Assert.Equal("nibrs.texas.unavailable", (await Assert.ThrowsAsync<DomainException>(refused)).Code);

        var dto = await Send(new GetIncidentNibrsQuery(incidentId));
        Assert.Null(dto.Texas);
        Assert.DoesNotContain(dto.Findings, f => f.ErrorNumber.StartsWith("T-", StringComparison.Ordinal));

        // The stored line is kept.
        await using var db = CreateDb();
        Assert.Single((await db.Incidents.SingleAsync(i => i.Id == incidentId)).TexasSexOffenses);
    }

    [Fact]
    public async Task Another_agency_finds_no_incident_to_read_or_change()
    {
        var incidentId = await FondlingAsync();
        var lineId = await Send(new AddTexasSexOffenseCommand(incidentId, new TexasSexOffenseLine(1, 1, ["02"], null)));

        ActAs(UserB, AgencyB);
        foreach (var refused in new Func<Task>[]
                 {
                     () => Send(new GetIncidentNibrsQuery(incidentId)),
                     () => Send(new SetTexasFamilyViolenceCommand(incidentId, true)),
                     () => Send(new AddTexasSexOffenseCommand(incidentId, new TexasSexOffenseLine(2, 1, ["02"], null))),
                     () => Send(new UpdateTexasSexOffenseCommand(incidentId, lineId, new TexasSexOffenseLine(1, 1, ["04"], null))),
                     () => Send(new RemoveTexasSexOffenseCommand(incidentId, lineId)),
                 })
            await Assert.ThrowsAsync<InvalidOperationException>(refused);

        await using var db = CreateDb();
        var incident = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Null(incident.TexasFamilyViolenceOverride);
        Assert.Equal("02", Assert.Single(Assert.Single(incident.TexasSexOffenses).CodeList));
    }
}
