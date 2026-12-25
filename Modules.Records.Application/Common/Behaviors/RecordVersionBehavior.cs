using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Locations.Queries.GetLocationReviewQueue;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Application.Common.Behaviors;

/// <summary>
/// Settles the content version of every record in an answer (1.25 PR 5): an incident, arrest, citation, name,
/// location, narrative, property item or vehicle, alone, in a list or in a page. The rule: <b>a version in an answer
/// is one at which the record and the content shown agreed when the answer was made</b>, so that a save sent back
/// with it writes over nothing the client has not seen, and a client that finds the version it began with knows
/// the record has not moved. Each item's version is compared with its record's own, read now:
/// <list type="bullet">
/// <item>An answer built from a record read model (the first six types) carries the version its row was copied
/// with. Where that is the record's version, it stands: the content is current.</item>
/// <item>Where it is not, a projection has left the row behind its record. The item is given a version that matches
/// nothing, so a save made from its older content is refused (409 <c>concurrency</c>) rather than written over the
/// newer save, and no comparison takes the record for unchanged. Every save that moves a record's version has its
/// row written again (<c>RecordContentChangedDomainEvent</c>), so this lasts only until that projection has run.</item>
/// <item>An item with no version (a row from before its read model stored one, or a type whose read model does
/// not: property items and vehicles) is given the record's own, as before.</item>
/// </list>
/// One query per record type in the answer.
/// </summary>
public sealed class RecordVersionBehavior<TRequest, TResponse>(IServiceProvider services)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly Type[] RecordAnswerTypes =
    [
        typeof(IncidentDto), typeof(IReadOnlyList<IncidentDto>), typeof(PagedResult<IncidentDto>), typeof(IncidentsPage),
        typeof(ArrestDto), typeof(IReadOnlyList<ArrestDto>), typeof(PagedResult<ArrestDto>),
        typeof(CitationDto), typeof(IReadOnlyList<CitationDto>), typeof(PagedResult<CitationDto>),
        typeof(NameDto), typeof(IReadOnlyList<NameDto>), typeof(PagedResult<NameDto>),
        typeof(LocationDto), typeof(IReadOnlyList<LocationDto>), typeof(PagedResult<LocationDto>),
        typeof(PagedResult<LocationReviewQueueItemDto>),
        typeof(NarrativeDto), typeof(IReadOnlyList<NarrativeDto>),
        typeof(PropertyItemDto),
        typeof(VehicleDto), typeof(IReadOnlyList<VehicleDto>),
    ];

    /// <summary>
    /// Whether an answer of this type can hold a record. Most requests (commands, lookups) cannot: for them the behavior
    /// does nothing, not even create a database context.
    /// A response declared more broadly (an <c>IEnumerable</c>, an <c>object</c>) may still hold one, so it is
    /// stamped too. Declared after <see cref="RecordAnswerTypes"/>, which it reads.
    /// </summary>
    private static readonly bool Applies = RecordAnswerTypes.Any(type =>
        type.IsAssignableFrom(typeof(TResponse)) || typeof(TResponse).IsAssignableFrom(type));

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var response = await next();
        if (!Applies || response is null)
            return response;

        // A leased context, disposed with this answer: a transient one resolved from the request's scope would live as
        // long as a Blazor circuit (as RecordLockStateResolver leases its own).
        await using var lease = services.GetRequiredService<IApplicationDbContextFactory>().Create();
        var db = lease.Context;
        object? stamped = response switch
        {
            IncidentDto one => (await StampAsync(db.Incidents, [one], i => i.Id, i => i.Version, (i, v) => i with { Version = v }, cancellationToken))[0],
            IReadOnlyList<IncidentDto> many => await StampAsync(db.Incidents, many, i => i.Id, i => i.Version, (i, v) => i with { Version = v }, cancellationToken),
            PagedResult<IncidentDto> page => page with { Items = await StampAsync(db.Incidents, page.Items, i => i.Id, i => i.Version, (i, v) => i with { Version = v }, cancellationToken) },
            IncidentsPage incidents => incidents with
            {
                Page = incidents.Page with { Items = await StampAsync(db.Incidents, incidents.Page.Items, i => i.Id, i => i.Version, (i, v) => i with { Version = v }, cancellationToken) },
            },

            ArrestDto one => (await StampAsync(db.Arrests, [one], a => a.Id, a => a.Version, (a, v) => a with { Version = v }, cancellationToken, VersionShown))[0],
            IReadOnlyList<ArrestDto> many => await StampAsync(db.Arrests, many, a => a.Id, a => a.Version, (a, v) => a with { Version = v }, cancellationToken, VersionShown),
            PagedResult<ArrestDto> page => page with { Items = await StampAsync(db.Arrests, page.Items, a => a.Id, a => a.Version, (a, v) => a with { Version = v }, cancellationToken, VersionShown) },

            CitationDto one => (await StampAsync(db.Citations, [one], c => c.Id, c => c.Version, (c, v) => c with { Version = v }, cancellationToken, VersionShown))[0],
            IReadOnlyList<CitationDto> many => await StampAsync(db.Citations, many, c => c.Id, c => c.Version, (c, v) => c with { Version = v }, cancellationToken, VersionShown),
            PagedResult<CitationDto> page => page with { Items = await StampAsync(db.Citations, page.Items, c => c.Id, c => c.Version, (c, v) => c with { Version = v }, cancellationToken, VersionShown) },

            NameDto one => (await StampAsync(db.Names, [one], n => n.Id, n => n.Version, (n, v) => n with { Version = v }, cancellationToken))[0],
            IReadOnlyList<NameDto> many => await StampAsync(db.Names, many, n => n.Id, n => n.Version, (n, v) => n with { Version = v }, cancellationToken),
            PagedResult<NameDto> page => page with { Items = await StampAsync(db.Names, page.Items, n => n.Id, n => n.Version, (n, v) => n with { Version = v }, cancellationToken) },

            LocationDto one => (await StampAsync(db.Locations, [one], l => l.Id, l => l.Version, (l, v) => l with { Version = v }, cancellationToken, VersionShown))[0],
            IReadOnlyList<LocationDto> many => await StampAsync(db.Locations, many, l => l.Id, l => l.Version, (l, v) => l with { Version = v }, cancellationToken, VersionShown),
            PagedResult<LocationDto> page => page with { Items = await StampAsync(db.Locations, page.Items, l => l.Id, l => l.Version, (l, v) => l with { Version = v }, cancellationToken, VersionShown) },

            PagedResult<LocationReviewQueueItemDto> queue => queue with
            {
                Items = await StampAsync(db.Locations, queue.Items, i => i.Location.Id, i => i.Location.Version,
                    (i, v) => i with { Location = i.Location with { Version = v } }, cancellationToken, (i, v) => VersionShown(i.Location, v)),
            },

            PropertyItemDto one => (await StampAsync(db.PropertyItems, [one], p => p.Id, p => p.Version, (p, v) => p with { Version = v }, cancellationToken))[0],

            NarrativeDto one => (await StampAsync(db.Narratives, [one], n => n.Id, n => n.Version, (n, v) => n with { Version = v }, cancellationToken))[0],
            IReadOnlyList<NarrativeDto> many => await StampAsync(db.Narratives, many, n => n.Id, n => n.Version, (n, v) => n with { Version = v }, cancellationToken),

            VehicleDto one => (await StampAsync(db.Vehicles, [one], v => v.Id, v => v.Version, (v, version) => v with { Version = version }, cancellationToken))[0],
            IReadOnlyList<VehicleDto> many => await StampAsync(db.Vehicles, many, v => v.Id, v => v.Version, (v, version) => v with { Version = version }, cancellationToken),
            _ => null,
        };

        return stamped is null ? response : (TResponse)stamped;
    }

    /// <summary>A location shown without the words that name a protected person carries a version that says so (roadmap 1.12, 1.27).</summary>
    private static Guid VersionShown(LocationDto location, Guid contentVersion) =>
        location.HidesWords ? PlaceWords.VersionShown(contentVersion, location) : contentVersion;

    /// <summary>So does an arrest or a citation whose copy of an address was shown without them.</summary>
    private static Guid VersionShown(ArrestDto arrest, Guid contentVersion) => VersionShown(arrest.AddressesShown, contentVersion);

    private static Guid VersionShown(CitationDto citation, Guid contentVersion) => VersionShown(citation.AddressesShown, contentVersion);

    private static Guid VersionShown(string? shown, Guid contentVersion) =>
        shown is null ? contentVersion : PlaceWords.VersionShown(contentVersion, shown);

    /// <summary>
    /// Settles each item's version against its record's own, read now with the tenant filters (a deleted incident
    /// still reads, so deleted records count): kept where they agree, the record's where the item carries none, and
    /// one that matches nothing where the item's content is behind its record. An item whose record this context
    /// cannot read is left as it came.
    /// </summary>
    /// <param name="versionShown">The version that stands for the record's in an item that does not show all of it; null where every item does.</param>
    private static async Task<IReadOnlyList<TDto>> StampAsync<TRecord, TDto>(
        IQueryable<TRecord> records, IReadOnlyList<TDto> items, Func<TDto, Guid> id, Func<TDto, Guid> version,
        Func<TDto, Guid, TDto> stamp, CancellationToken cancellationToken, Func<TDto, Guid, Guid>? versionShown = null)
        where TRecord : LockableAggregateRoot<TRecord>
    {
        if (items.Count == 0)
            return items;

        var ids = items.Select(id).Distinct().ToList();
        var versions = await records
            .AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.ContentVersion })
            .ToDictionaryAsync(r => r.Id, r => r.ContentVersion, cancellationToken);

        return items.Select(item =>
        {
            var carried = version(item);
            if (!versions.TryGetValue(id(item), out var current))
                return item;
            current = versionShown?.Invoke(item, current) ?? current;
            if (carried == current)
                return item;
            return stamp(item, carried == Guid.Empty ? current : Guid.NewGuid());
        }).ToList();
    }
}
