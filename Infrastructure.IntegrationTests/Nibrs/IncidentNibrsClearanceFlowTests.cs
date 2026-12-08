using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// The NIBRS Administrative Segment end to end (roadmap 1.2): the ORI and cargo theft settings,
/// cargo theft and exceptional clearance through the MediatR pipeline, the SQLite columns, the
/// query, the check, and the audit trail.
/// </summary>
public sealed class IncidentNibrsClearanceFlowTests : MasterIndexHarness
{
    private static IncidentOffenseDetails Robbery => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "13",
        Weapons = [new NibrsWeapon("12")],
    };

    private async Task<Guid> RobberyAsync(bool knownOffender = true)
    {
        var incidentId = await CreateIncidentAsync(open: false);
        await SetOccurredOnAsync(incidentId, new DateTime(2026, 6, 15, 22, 30, 0));
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "120", Robbery));
        await LinkStolenCashAsync(incidentId);
        if (knownOffender)
            await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = "30", Sex = "M", Race = "W" }));
        else
            await Send(new AddUnknownOffenderCommand(incidentId));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I",
            OffenseCodes = ["120"],
            Age = "40",
            Sex = "F",
            Race = "W",
            Injuries = ["N"],
            Relationships = knownOffender ? [new NibrsRelationship(1, "ST")] : [],
        }));
        return incidentId;
    }

    private Task<IncidentNibrsDto> NibrsAsync(Guid incidentId) => Send(new GetIncidentNibrsQuery(incidentId));

    [Fact]
    public async Task The_ori_setting_is_stored_in_capitals_and_clears_error_101()
    {
        var incidentId = await RobberyAsync();
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));

        var before = await NibrsAsync(incidentId);
        Assert.Equal(["101"], before.Findings.Select(f => f.ErrorNumber));
        Assert.Null(before.Administrative.Ori);

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "tx0000000"));

        var after = await NibrsAsync(incidentId);
        Assert.Empty(after.Findings);
        Assert.Equal(("TX0000000", "TX"), (after.Administrative.Ori, after.Administrative.StateCode));
    }

    [Fact]
    public async Task An_ori_that_is_not_nine_letters_and_digits_is_refused()
    {
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX-12345")));
    }

    [Fact]
    public async Task Cargo_theft_is_asked_for_a_robbery_and_saved()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var incidentId = await RobberyAsync();

        var dto = await NibrsAsync(incidentId);
        Assert.True(dto.Administrative.UsesCargoTheft);
        Assert.Equal(["122"], dto.Findings.Select(f => f.ErrorNumber));

        await Send(new SetIncidentCargoTheftCommand(incidentId, true));

        dto = await NibrsAsync(incidentId);
        Assert.True(dto.Administrative.CargoTheft);
        Assert.Empty(dto.Findings);
    }

    [Fact]
    public async Task An_agency_that_does_not_report_cargo_theft_is_not_asked()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsReportsCargoTheft, "no"));
        var incidentId = await RobberyAsync();

        var dto = await NibrsAsync(incidentId);
        Assert.False(dto.Administrative.ReportsCargoTheft);
        Assert.False(dto.Administrative.UsesCargoTheft);
        Assert.Empty(dto.Findings);
    }

    [Fact]
    public async Task An_exceptional_clearance_is_saved_reported_and_audited()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var incidentId = await RobberyAsync();
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));

        await Send(new SetExceptionalClearanceCommand(incidentId, "d", new DateOnly(2026, 7, 1), ConditionsConfirmed: true, Reason: "The victim declined to testify."));

        var dto = await NibrsAsync(incidentId);
        Assert.Equal(("D", new DateOnly(2026, 7, 1)), (dto.Administrative.ExceptionalClearance, dto.Administrative.ExceptionalClearanceDate));
        Assert.StartsWith("D = Victim Refused to Cooperate", dto.Administrative.ExceptionalClearanceLabel);
        Assert.Empty(dto.Findings);

        await Send(new RemoveExceptionalClearanceCommand(incidentId, "The victim agreed to testify."));

        dto = await NibrsAsync(incidentId);
        Assert.Null(dto.Administrative.ExceptionalClearance);

        await using var db = CreateDb();
        var audits = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == incidentId && a.ActionType.StartsWith("ExceptionalClearance"))
            .OrderBy(a => a.OccurredOnUtc)
            .Select(a => new { a.ActionType, a.Message, a.UserId })
            .ToListAsync();
        Assert.Equal(["ExceptionalClearanceSet", "ExceptionalClearanceRemoved"], audits.Select(a => a.ActionType));
        Assert.Contains("D = Victim Refused to Cooperate", audits[0].Message);
        Assert.Contains("The victim agreed to testify.", audits[1].Message);
        Assert.All(audits, a => Assert.Equal(UserA, a.UserId));
    }

    [Fact]
    public async Task The_clearance_date_is_compared_with_the_agency_local_incident_date()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var incidentId = await RobberyAsync();
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));
        // 22:30 on 15 June in Austin (the default agency zone) is already 16 June in UTC.
        await SetOccurredOnAsync(incidentId, new DateTime(2026, 6, 16, 3, 30, 0, DateTimeKind.Utc));

        await Send(new SetExceptionalClearanceCommand(incidentId, "D", new DateOnly(2026, 6, 15), true, "The victim declined to testify."));
        Assert.Empty((await NibrsAsync(incidentId)).Findings);

        await Send(new SetExceptionalClearanceCommand(incidentId, "D", new DateOnly(2026, 6, 14), true, "Corrected the date."));
        Assert.Equal(["155"], (await NibrsAsync(incidentId)).Findings.Select(f => f.ErrorNumber));
    }

    [Fact]
    public async Task Error_557_reports_an_exceptional_clearance_with_only_the_unknown_offender()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var incidentId = await RobberyAsync(knownOffender: false);
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));

        await Send(new SetExceptionalClearanceCommand(incidentId, "A", new DateOnly(2026, 7, 1), ConditionsConfirmed: true, Reason: "The victim declined to testify."));

        var dto = await NibrsAsync(incidentId);
        Assert.Equal(["557"], dto.Findings.Select(f => f.ErrorNumber));
    }

    [Fact]
    public async Task A_clearance_without_the_four_conditions_confirmed_is_refused()
    {
        var incidentId = await RobberyAsync();

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new SetExceptionalClearanceCommand(incidentId, "D", new DateOnly(2026, 7, 1), ConditionsConfirmed: false, Reason: "The victim declined to testify.")));
    }

    [Fact]
    public async Task A_clearance_is_refused_while_another_user_has_the_incident_open()
    {
        var incidentId = await CreateIncidentAsync(open: true);
        await Send(new AcquireIncidentLockCommand(incidentId));

        ActAs(UserB, AgencyA);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetExceptionalClearanceCommand(incidentId, "D", new DateOnly(2026, 7, 1), ConditionsConfirmed: true, Reason: "The victim declined to testify.")));
        Assert.Equal("record.locked", ex.Code);
    }

    [Fact]
    public async Task Another_agencys_incident_is_not_found()
    {
        var incidentId = await RobberyAsync();

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SetExceptionalClearanceCommand(incidentId, "D", new DateOnly(2026, 7, 1), ConditionsConfirmed: true, Reason: "The victim declined to testify.")));
    }

    /// <summary>
    /// 1.25 PR 5: the Administrative Segment is saved by its own commands from the NIBRS section, never by the
    /// incident's save, so it leaves the incident's version as it was: a user who answers cargo theft while
    /// modifying the incident is not refused on their own next save. A change to the incident's details does move it.
    /// </summary>
    [Fact]
    public async Task The_administrative_segment_leaves_the_incidents_version_as_it_was()
    {
        var incidentId = await RobberyAsync();
        var original = await ContentVersionAsync(incidentId);

        await Send(new SetIncidentCargoTheftCommand(incidentId, true));
        await Send(new SetExceptionalClearanceCommand(incidentId, "D", new DateOnly(2026, 6, 16), true, "The victim declined to testify."));
        await Send(new RemoveExceptionalClearanceCommand(incidentId, "The victim agreed to testify."));
        Assert.Equal(original, await ContentVersionAsync(incidentId));

        await SetOccurredOnAsync(incidentId, new DateTime(2026, 6, 15, 21, 30, 0));
        Assert.NotEqual(original, await ContentVersionAsync(incidentId));
    }

    private async Task<Guid> ContentVersionAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.ContentVersion).SingleAsync();
    }

    private async Task SetOccurredOnAsync(Guid incidentId, DateTime occurredOn)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        incident.UpdateDetails(incident.Details, occurredOn, new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA));
        await db.SaveChangesAsync();
    }
}
