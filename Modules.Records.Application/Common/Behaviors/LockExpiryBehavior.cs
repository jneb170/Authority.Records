using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Locations.Queries.GetLocationReviewQueue;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.Warrants;

namespace Modules.Records.Application.Common.Behaviors;

/// <summary>
/// Makes every record query report the lock as it stands now rather than as the read model last
/// recorded it (issue #127). The read model's lock flag is only cleared when the owner releases
/// the lock or the background cleanup sweep runs, so on its own it kept showing an expired lock
/// as held, and nobody got a Modify button, until the sweep came round.
/// </summary>
/// <remarks>
/// Applies to queries that return one of the lockable record DTOs, a list of them, or a
/// <see cref="PagedResult{T}"/> page of them. Every other request passes straight through; the
/// check is decided once per closed generic type.
/// The work itself is in <see cref="RecordLockStateResolver"/>.
/// </remarks>
public sealed class LockExpiryBehavior<TRequest, TResponse>(IServiceProvider services)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly bool Applies = RecordLockStateResolver.Handles(typeof(TResponse));

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var response = await next();

        if (!Applies || response is null)
            return response;

        // Resolved here, not in the constructor, so the many requests this does not apply to
        // don't each create a database context.
        var resolver = services.GetRequiredService<RecordLockStateResolver>();

        object adjusted = response switch
        {
            IncidentDto d => (await resolver.ApplyAsync([d], cancellationToken))[0],
            ArrestDto d => (await resolver.ApplyAsync([d], cancellationToken))[0],
            CitationDto d => (await resolver.ApplyAsync([d], cancellationToken))[0],
            NameDto d => (await resolver.ApplyAsync([d], cancellationToken))[0],
            LocationDto d => (await resolver.ApplyAsync([d], cancellationToken))[0],
            NarrativeDto d => (await resolver.ApplyAsync([d], cancellationToken))[0],
            ProtectionOrderDto d => (await resolver.ApplyAsync([d], cancellationToken))[0],
            WarrantDto d => (await resolver.ApplyAsync([d], cancellationToken))[0],
            FieldContactDto d => (await resolver.ApplyAsync([d], cancellationToken))[0],
            IReadOnlyList<FieldContactListItemDto> l => await resolver.ApplyAsync(l, cancellationToken),
            PagedResult<FieldContactListItemDto> p => await resolver.ApplyAsync(p, cancellationToken),
            FieldContactsOnNameDto n => await resolver.ApplyAsync(n, cancellationToken),
            FieldContactRetentionQueueDto q => await resolver.ApplyAsync(q, cancellationToken),
            IReadOnlyList<IncidentDto> l => await resolver.ApplyAsync(l, cancellationToken),
            IReadOnlyList<ArrestDto> l => await resolver.ApplyAsync(l, cancellationToken),
            IReadOnlyList<CitationDto> l => await resolver.ApplyAsync(l, cancellationToken),
            IReadOnlyList<NameDto> l => await resolver.ApplyAsync(l, cancellationToken),
            IReadOnlyList<LocationDto> l => await resolver.ApplyAsync(l, cancellationToken),
            IReadOnlyList<NarrativeDto> l => await resolver.ApplyAsync(l, cancellationToken),
            PagedResult<IncidentDto> p => await resolver.ApplyAsync(p, cancellationToken),
            PagedResult<ArrestDto> p => await resolver.ApplyAsync(p, cancellationToken),
            PagedResult<CitationDto> p => await resolver.ApplyAsync(p, cancellationToken),
            PagedResult<NameDto> p => await resolver.ApplyAsync(p, cancellationToken),
            PagedResult<LocationDto> p => await resolver.ApplyAsync(p, cancellationToken),
            PagedResult<LocationReviewQueueItemDto> p => await resolver.ApplyAsync(p, cancellationToken),
            PagedResult<NarrativeDto> p => await resolver.ApplyAsync(p, cancellationToken),
            PagedResult<PropertyItemListItemDto> p => await resolver.ApplyAsync(p, cancellationToken),
            PagedResult<VehicleListItemDto> v => await resolver.ApplyAsync(v, cancellationToken),
            _ => response,
        };

        return (TResponse)adjusted;
    }
}
