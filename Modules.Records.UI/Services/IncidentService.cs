using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.ArchiveIncident;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.ReopenIncident;
using Modules.Records.Application.Incidents.Commands.RenewIncidentLock;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Queries.GetDeletedIncidents;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Incidents.Queries.GetIncidentReadiness;
using Modules.Records.Application.Incidents.Queries.GetIncidentsByJurisdiction;
using Modules.Records.Application.Incidents.Queries.SearchIncidents;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.UI.Services;

public sealed class IncidentService : IIncidentService
{
    private readonly ISender _sender;
    private readonly ITenantProvider _tenantProvider;

    public IncidentService(ISender sender, ITenantProvider tenantProvider)
    {
        _sender = sender;
        _tenantProvider = tenantProvider;
    }

    public Task<IReadOnlyList<IncidentDto>> GetByJurisdictionAsync() =>
        _sender.Send(new GetIncidentsByJurisdictionQuery(_tenantProvider.GetJurisdictionId()));

    public Task<IncidentsPage> GetPageAsync(GetIncidentsPageQuery query, CancellationToken cancellationToken = default) =>
        _sender.Send(query, cancellationToken);

    public Task<IncidentsPage> GetDeletedPageAsync(GetDeletedIncidentsPageQuery query, CancellationToken cancellationToken = default) =>
        _sender.Send(query, cancellationToken);

    public Task<IncidentDto?> GetByIdAsync(Guid id) =>
        _sender.Send(new GetIncidentByIdQuery(id));

    public Task<IncidentDto?> GetByRecordNumberAsync(long recordNumber) =>
        _sender.Send(new GetIncidentByRecordNumberQuery(recordNumber));

    public Task<long> CreateAsync(IncidentDetails details) =>
        _sender.Send(new CreateIncidentCommand(details));

    public async Task<bool> OpenAsync(Guid id)
    {
        // Until the review screens (1.1, PR 5), Open is how a self-approving author approves their report.
        var review = await _sender.Send(new GetIncidentReviewQuery(id));
        if (review.Actions.CanApproveNow)
        {
            await _sender.Send(new SubmitIncidentForReviewCommand(id, ApproveNow: true));
            return true;
        }

        // The open command would refuse with "Submit the report for review", which this page can't do yet.
        if (review.Actions.OpenNeedsApproval)
        {
            throw new Domain.Common.Exceptions.DomainException(
                "incident.review.required",
                "This agency has incident reports approved before they open, and the screens to submit a report for review are still to come. " +
                "Until then you can open a report here only if you wrote or changed it, you may approve reports, and the agency lets authors approve their own.");
        }

        await _sender.Send(new OpenIncidentCommand(id));
        return false;
    }

    public Task CloseAsync(Guid id) =>
        _sender.Send(new CloseIncidentCommand(id));

    public Task ArchiveAsync(Guid id) =>
        _sender.Send(new ArchiveIncidentCommand(id));

    public Task UpdateDetailsAsync(Guid id, IncidentDetails details, Guid? locationId = null, DateTime? occurredOn = null, string? occurredOnTimeZoneId = null) =>
        _sender.Send(new UpdateIncidentDetailsCommand(id, details, locationId, occurredOn, occurredOnTimeZoneId));

    public Task SavePageAsync(
        Guid id,
        IncidentDetails details,
        Guid? locationId = null,
        DateTime? occurredOn = null,
        IReadOnlyCollection<Guid>? chargeIdsToAdd = null,
        IReadOnlyCollection<Guid>? chargeIdsToRemove = null,
        string? occurredOnTimeZoneId = null,
        // 1.25 PR 5: the version the page loaded the record with; a save over a newer one is refused.
        Guid? expectedVersion = null) =>
        _sender.Send(new SaveIncidentPageCommand(id, details, locationId, occurredOn, chargeIdsToAdd, chargeIdsToRemove, occurredOnTimeZoneId, expectedVersion));

    public Task AcquireLockAsync(Guid id) =>
        _sender.Send(new AcquireIncidentLockCommand(id));

    public Task RenewLockAsync(Guid id) =>
        _sender.Send(new RenewIncidentLockCommand(id));

    public Task ReleaseLockAsync(Guid id) =>
        _sender.Send(new ReleaseIncidentLockCommand(id));

    public Task<IncidentsPage> SearchAsync(string? term, int pageNumber = 1, int pageSize = ListPaging.DefaultPageSize, CancellationToken cancellationToken = default,
        bool excludeVoidedAndArchived = false) =>
        _sender.Send(new SearchIncidentsQuery(term, pageNumber, pageSize, excludeVoidedAndArchived), cancellationToken);

    public Task SoftDeleteAsync(Guid id) =>
        _sender.Send(new SoftDeleteIncidentCommand(id));

    public Task RestoreAsync(Guid id) =>
        _sender.Send(new RestoreIncidentCommand(id));

    public Task VoidAsync(Guid id, string reason) =>
        _sender.Send(new VoidIncidentCommand(id, reason));

    public Task ReopenAsync(Guid id, string reason) =>
        _sender.Send(new ReopenIncidentCommand(id, reason));

    public Task<IncidentReadinessDto> GetReadinessAsync(Guid id) =>
        _sender.Send(new GetIncidentReadinessQuery(id));

    public Task<IReadOnlyList<IncidentDto>> GetDeletedAsync() =>
        _sender.Send(new GetDeletedIncidentsQuery(_tenantProvider.GetJurisdictionId()));
}
