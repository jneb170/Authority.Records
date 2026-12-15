using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Projections;

/// <summary>
/// "Correct incident number" (the owner's ruling of 14 December 2026) through the real pipeline: the validator, the
/// handler's check that no other incident of the agency has the number, the projections, a rebuild and the audit trail
/// with the reason. The review side is in <c>IncidentNumberCorrectionReviewTests</c>, restricted records and other agencies
/// in <c>IncidentNumberCorrectionVisibilityTests</c>.
/// </summary>
public sealed class IncidentNumberCorrectionTests : ProjectionHarness
{
    [Fact]
    public async Task The_number_is_corrected_on_the_record_and_its_read_model_and_audited_with_the_reason()
    {
        var id = await CreateIncidentAsync("26-00I07");

        await Send(new CorrectIncidentNumberCommand(id, " 26-00107 ", "  Letter I typed for the digit 1.  "));

        using (var scope = Provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var incident = await db.Incidents.SingleAsync(i => i.Id == id);
            Assert.Equal("26-00107", incident.IncidentNum);
            Assert.Equal("26-00I07", incident.PreviousIncidentNum);
            Assert.Equal("Letter I typed for the digit 1.", incident.NumberCorrectionReason);
            Assert.Equal(UserId, incident.NumberCorrectedByUserId);
            Assert.NotNull(incident.NumberCorrectedAtUtc);

            var audit = await db.AuditLogReadModels.SingleAsync(a => a.AggregateId == id && a.ActionType == "NumberCorrected");
            Assert.Equal(UserId, audit.UserId);
            Assert.Equal("Warning", audit.Severity);
            Assert.Contains("from 26-00I07 to 26-00107", audit.Message);
            Assert.Contains("Letter I typed for the digit 1.", audit.Message);
        }

        var dto = await Send(new GetIncidentByIdQuery(id));
        Assert.NotNull(dto);
        Assert.Equal("26-00107", dto!.Details.IncidentNum);
        Assert.Equal("26-00I07", dto.PreviousIncidentNum);
        Assert.Equal("Letter I typed for the digit 1.", dto.NumberCorrectionReason);
        Assert.Equal(UserId, dto.NumberCorrectedByUserId);
        Assert.NotNull(dto.NumberCorrectedAtUtc);
    }

    [Fact]
    public async Task The_correction_survives_a_read_model_rebuild()
    {
        var id = await CreateIncidentAsync("26-BAD 1");
        await Send(new CorrectIncidentNumberCommand(id, "26-00201", "A blank in the number."));

        await Send(new RebuildReadModelsCommand());

        var dto = await Send(new GetIncidentByIdQuery(id));
        Assert.Equal("26-00201", dto!.Details.IncidentNum);
        Assert.Equal("26-BAD 1", dto.PreviousIncidentNum);
        Assert.Equal("A blank in the number.", dto.NumberCorrectionReason);
        Assert.Equal(UserId, dto.NumberCorrectedByUserId);
    }

    [Fact]
    public async Task A_number_another_incident_of_the_agency_has_is_refused_in_any_case_with_blanks_around_it_and_even_if_that_incident_is_deleted()
    {
        var other = await CreateIncidentAsync("26-00301", open: false);
        var deleted = await CreateIncidentAsync("26-00302", open: false);
        await Send(new SoftDeleteIncidentCommand(deleted));
        var id = await CreateIncidentAsync("26-0030X");

        var live = await Assert.ThrowsAsync<DomainException>(() => Send(new CorrectIncidentNumberCommand(id, "26-00301", "Typed wrong.")));
        Assert.Equal("incident.number.taken", live.Code);
        var gone = await Assert.ThrowsAsync<DomainException>(() => Send(new CorrectIncidentNumberCommand(id, "26-00302", "Typed wrong.")));
        Assert.Equal("incident.number.taken", gone.Code);

        // Another incident's number in lower case is still its number.
        await CreateIncidentAsync("26-abc", open: false);
        var cased = await Assert.ThrowsAsync<DomainException>(() => Send(new CorrectIncidentNumberCommand(id, "26-ABC", "Typed wrong.")));
        Assert.Equal("incident.number.taken", cased.Code);

        // Nor do blanks a client stored around another incident's number make it free: NIBRS sends both as 26-00303.
        await CreateIncidentAsync(" 26-00303 ", open: false);
        var blanks = await Assert.ThrowsAsync<DomainException>(() => Send(new CorrectIncidentNumberCommand(id, "26-00303", "Typed wrong.")));
        Assert.Equal("incident.number.taken", blanks.Code);

        var dto = await Send(new GetIncidentByIdQuery(id));
        Assert.Equal("26-0030X", dto!.Details.IncidentNum);
        Assert.Null(dto.PreviousIncidentNum);
        Assert.Equal("26-00301", (await Send(new GetIncidentByIdQuery(other)))!.Details.IncidentNum);
    }

    [Theory]
    [InlineData("", "Typed wrong.")]
    [InlineData("26 001", "Typed wrong.")]
    [InlineData("26_001", "Typed wrong.")]
    [InlineData("26-0000000001", "Typed wrong.")]
    [InlineData("26-00401", "   ")]
    public async Task A_number_nibrs_would_reject_or_a_missing_reason_is_refused_by_validation(string number, string reason)
    {
        var id = await CreateIncidentAsync("26-00400");

        await Assert.ThrowsAsync<ValidationException>(() => Send(new CorrectIncidentNumberCommand(id, number, reason)));

        Assert.Equal("26-00400", (await Send(new GetIncidentByIdQuery(id)))!.Details.IncidentNum);
    }

    [Fact]
    public async Task A_save_that_changes_the_number_is_refused_and_one_that_keeps_it_is_not()
    {
        // A draft, which saves without the lock: the number is the only refusal.
        var id = await CreateIncidentAsync("26-00501", open: false);

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateIncidentDetailsCommand(id,
            new IncidentDetails { IncidentNum = "26-00599", Description = "Changed", LocalNum = string.Empty }, null, null, null)));
        Assert.Equal("incident.number.read-only", refused.Code);

        await Send(new UpdateIncidentDetailsCommand(id,
            new IncidentDetails { IncidentNum = "26-00501", Description = "Changed", LocalNum = string.Empty }, null, null, null));
        var dto = await Send(new GetIncidentByIdQuery(id));
        Assert.Equal("26-00501", dto!.Details.IncidentNum);
        Assert.Equal("Changed", dto.Details.Description);
    }

    [Fact]
    public async Task A_voided_or_deleted_reports_number_is_not_corrected()
    {
        var voided = await CreateIncidentAsync("26-00601");
        await Send(new VoidIncidentCommand(voided, "Duplicate of another report"));
        var deleted = await CreateIncidentAsync("26-00602", open: false);
        await Send(new SoftDeleteIncidentCommand(deleted));

        var error = await Assert.ThrowsAsync<DomainException>(() => Send(new CorrectIncidentNumberCommand(voided, "26-00699", "Typed wrong.")));
        Assert.Equal("incident.number.voided", error.Code);
        // A deleted report is not found by the command, as by every incident command.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CorrectIncidentNumberCommand(deleted, "26-00698", "Typed wrong.")));
        await using var db = CreateDb();
        Assert.Equal("26-00602", (await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == deleted)).IncidentNum);
    }

    private AppDbContext CreateDb() => Provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private async Task<Guid> CreateIncidentAsync(string number, bool open = true)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyId,
            Details = new IncidentDetails
            {
                IncidentNum = number,
                Description = "Number correction test incident",
                LocalNum = string.Empty
            }
        });

        if (open)
        {
            incident.Open(
                new UserModificationContext(UserId),
                new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        }

        await using var db = CreateDb();
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    }
}
