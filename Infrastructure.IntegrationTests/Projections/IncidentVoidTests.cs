using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Queries.GetDeletedIncidents;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentsByJurisdiction;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Projections;

/// <summary>
/// Issue #122: voiding an opened incident, and listing deleted drafts so they can be restored.
/// Runs the real MediatR pipeline so validators, projections and the audit trail all take part.
/// </summary>
public sealed class IncidentVoidTests : ProjectionHarness
{
    [Fact]
    public async Task Void_marks_the_incident_and_read_model_voided_with_the_reason()
    {
        var id = await CreateIncidentAsync(open: true);

        await Send(new VoidIncidentCommand(id, "  Duplicate of another report  "));

        using (var scope = Provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var incident = await db.Incidents.SingleAsync(i => i.Id == id);
            Assert.Equal(RecordStatus.Voided, incident.Status);
            Assert.Equal("Duplicate of another report", incident.VoidReason);
            Assert.Equal(UserId, incident.VoidedByUserId);
            Assert.NotNull(incident.VoidedAtUtc);
            Assert.False(incident.IsDeleted);

            // The audit trail records the void, its actor and its reason.
            var audit = await db.AuditLogReadModels.SingleAsync(a => a.AggregateId == id && a.ActionType == "Voided");
            Assert.Equal(UserId, audit.UserId);
            Assert.Contains("Duplicate of another report", audit.Message);
            Assert.Contains("was Open", audit.Message);
        }

        var dto = await Send(new GetIncidentByIdQuery(id));
        Assert.NotNull(dto);
        Assert.True(dto!.IsVoided);
        Assert.Equal("Voided", dto.Status);
        Assert.Equal("Duplicate of another report", dto.VoidReason);
        Assert.Equal(UserId, dto.VoidedByUserId);

        // A voided incident stays in the list, labelled by its status.
        var listed = await Send(new GetIncidentsByJurisdictionQuery(JurisdictionId));
        Assert.Contains(listed, i => i.Id == id && i.IsVoided);
    }

    [Fact]
    public async Task Void_survives_a_read_model_rebuild()
    {
        var id = await CreateIncidentAsync(open: true);
        await Send(new VoidIncidentCommand(id, "Opened for the wrong call"));

        await Send(new RebuildReadModelsCommand());

        var dto = await Send(new GetIncidentByIdQuery(id));
        Assert.NotNull(dto);
        Assert.True(dto!.IsVoided);
        Assert.Equal("Opened for the wrong call", dto.VoidReason);
        Assert.Equal(UserId, dto.VoidedByUserId);
        Assert.NotNull(dto.VoidedAtUtc);
    }

    [Fact]
    public async Task Void_without_a_reason_is_refused_by_validation()
    {
        var id = await CreateIncidentAsync(open: true);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new VoidIncidentCommand(id, "   ")));

        var dto = await Send(new GetIncidentByIdQuery(id));
        Assert.Equal("Open", dto!.Status);
    }

    [Fact]
    public async Task Draft_cannot_be_voided_and_voided_incident_cannot_be_locked()
    {
        var draftId = await CreateIncidentAsync(open: false);
        var draftError = await Assert.ThrowsAsync<DomainException>(() => Send(new VoidIncidentCommand(draftId, "Duplicate")));
        Assert.Equal("incident.void.draft", draftError.Code);

        var openId = await CreateIncidentAsync(open: true);
        await Send(new VoidIncidentCommand(openId, "Duplicate"));
        var lockError = await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireIncidentLockCommand(openId)));
        Assert.Equal("record.voided", lockError.Code);
    }

    [Fact]
    public async Task Deleted_drafts_are_listed_for_restore_and_left_out_of_the_main_list()
    {
        var deletedId = await CreateIncidentAsync(open: false);
        var liveId = await CreateIncidentAsync(open: false);

        await Send(new SoftDeleteIncidentCommand(deletedId));

        IReadOnlyList<IncidentDto> deleted = await Send(new GetDeletedIncidentsQuery(JurisdictionId));
        var row = Assert.Single(deleted);
        Assert.Equal(deletedId, row.Id);
        Assert.True(row.IsDeleted);

        var listed = await Send(new GetIncidentsByJurisdictionQuery(JurisdictionId));
        Assert.DoesNotContain(listed, i => i.Id == deletedId);
        Assert.Contains(listed, i => i.Id == liveId);
    }

    private async Task<Guid> CreateIncidentAsync(bool open)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyId,
            Details = new IncidentDetails
            {
                IncidentNum = "26-" + Random.Shared.Next(100000, 999999),
                Description = "Void test incident",
                LocalNum = string.Empty
            }
        });

        if (open)
        {
            incident.Open(
                new UserModificationContext(UserId),
                new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        }

        using (var scope = Provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Incidents.Add(incident);
            await db.SaveChangesAsync();
        }

        return incident.Id;
    }
}
