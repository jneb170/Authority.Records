using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Locations.Queries.GetLocationReviewQueue;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.Warrants;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Application.Common.Locks;

/// <summary>
/// Works out, at read time, whether the locks on a set of record DTOs are still held (issue #127).
/// </summary>
/// <remarks>
/// <para>
/// A read model's <c>IsLocked</c> flag is set when a lock is acquired and cleared when it is
/// released or the cleanup sweep clears it. It never learns that a lock has timed out, and it does
/// not see renewals (they raise no event). So for every DTO that reports a lock, this reads the
/// lock columns from the record itself and applies the timeout: an expired lock is reported as not
/// held, and a live one names the user who holds it now.
/// </para>
/// <para>
/// The timeout is the viewer's agency setting (<see cref="ConfigurationKeys.LockTimeoutSeconds"/>,
/// or <see cref="ConfigurationKeys.NarrativeLockTimeoutSeconds"/> for narratives), because that is
/// the timeout the Acquire*Lock handlers pass to <c>AcquireLock</c> when this viewer presses
/// Modify. What is shown therefore matches what pressing Modify will do.
/// </para>
/// <para>
/// Only DTOs that already report a lock cost anything: one small query per record type, plus one
/// configuration read per request.
/// </para>
/// </remarks>
internal sealed class RecordLockStateResolver(IApplicationDbContextFactory dbFactory, ITenantProvider tenantProvider)
{
    private TimeSpan? _recordTimeout;
    private TimeSpan? _narrativeTimeout;

    private static readonly HashSet<Type> HandledTypes =
    [
        typeof(IncidentDto), typeof(ArrestDto), typeof(CitationDto),
        typeof(NameDto), typeof(LocationDto), typeof(NarrativeDto),
        typeof(IReadOnlyList<IncidentDto>), typeof(IReadOnlyList<ArrestDto>), typeof(IReadOnlyList<CitationDto>),
        typeof(IReadOnlyList<NameDto>), typeof(IReadOnlyList<LocationDto>), typeof(IReadOnlyList<NarrativeDto>),
        // The paged list queries (issue #130): only the rows on the page are checked.
        typeof(PagedResult<IncidentDto>), typeof(PagedResult<ArrestDto>), typeof(PagedResult<CitationDto>),
        typeof(PagedResult<NameDto>), typeof(PagedResult<LocationDto>), typeof(PagedResult<NarrativeDto>),
        // The locations to review (roadmap 1.12), each with why.
        typeof(PagedResult<LocationReviewQueueItemDto>),
        // The property index's list and serial search (roadmap 1.10).
        typeof(PagedResult<PropertyItemListItemDto>),
        // The vehicle index's list (roadmap 1.9).
        typeof(PagedResult<VehicleListItemDto>),
        // The agency's protection orders (1.18) and warrants (1.16): the record reads, which the lock routes read too.
        typeof(ProtectionOrderDto), typeof(WarrantDto),
        // The agency's field contacts (1.17): one, a page, those linked to a report, those a name is on, and the retention queue.
        typeof(FieldContactDto), typeof(PagedResult<FieldContactListItemDto>), typeof(IReadOnlyList<FieldContactListItemDto>),
        typeof(FieldContactsOnNameDto), typeof(FieldContactRetentionQueueDto),
    ];

    /// <summary>True when a query response of this declared type carries record lock state.</summary>
    public static bool Handles(Type responseType) => HandledTypes.Contains(responseType);

    public Task<IReadOnlyList<IncidentDto>> ApplyAsync(IReadOnlyList<IncidentDto> dtos, CancellationToken ct) =>
        ApplyAsync(dtos, d => d.Id, d => d.IsLocked,
            (d, holder, _) => d with { IsLocked = holder.HasValue, LockedByUserId = holder },
            db => db.Incidents, narrative: false, ct);

    public Task<IReadOnlyList<ArrestDto>> ApplyAsync(IReadOnlyList<ArrestDto> dtos, CancellationToken ct) =>
        ApplyAsync(dtos, d => d.Id, d => d.IsLocked,
            (d, holder, expiresAtUtc) => d with { IsLocked = holder.HasValue, LockedByUserId = holder, LockExpiresAtUtc = expiresAtUtc },
            db => db.Arrests, narrative: false, ct);

    public Task<IReadOnlyList<CitationDto>> ApplyAsync(IReadOnlyList<CitationDto> dtos, CancellationToken ct) =>
        ApplyAsync(dtos, d => d.Id, d => d.IsLocked,
            (d, holder, _) => d with { IsLocked = holder.HasValue, LockedByUserId = holder },
            db => db.Citations, narrative: false, ct);

    public Task<IReadOnlyList<NameDto>> ApplyAsync(IReadOnlyList<NameDto> dtos, CancellationToken ct) =>
        ApplyAsync(dtos, d => d.Id, d => d.IsLocked,
            (d, holder, _) => d with { IsLocked = holder.HasValue, LockedByUserId = holder },
            db => db.Names, narrative: false, ct);

    public Task<IReadOnlyList<LocationDto>> ApplyAsync(IReadOnlyList<LocationDto> dtos, CancellationToken ct) =>
        ApplyAsync(dtos, d => d.Id, d => d.IsLocked,
            (d, holder, _) => d with { IsLocked = holder.HasValue, LockedByUserId = holder },
            db => db.Locations, narrative: false, ct);

    public Task<IReadOnlyList<NarrativeDto>> ApplyAsync(IReadOnlyList<NarrativeDto> dtos, CancellationToken ct) =>
        ApplyAsync(dtos, d => d.Id, d => d.IsLocked,
            (d, holder, _) => d with { IsLocked = holder.HasValue, LockedByUserId = holder },
            db => db.Narratives, narrative: true, ct);

    public Task<IReadOnlyList<ProtectionOrderDto>> ApplyAsync(IReadOnlyList<ProtectionOrderDto> dtos, CancellationToken ct) =>
        ApplyAsync(dtos, d => d.Id, d => d.IsLocked,
            (d, holder, _) => d with { IsLocked = holder.HasValue, LockedByUserId = holder },
            db => db.ProtectionOrders, narrative: false, ct);

    public Task<IReadOnlyList<WarrantDto>> ApplyAsync(IReadOnlyList<WarrantDto> dtos, CancellationToken ct) =>
        ApplyAsync(dtos, d => d.Id, d => d.IsLocked,
            (d, holder, _) => d with { IsLocked = holder.HasValue, LockedByUserId = holder },
            db => db.Warrants, narrative: false, ct);

    public Task<IReadOnlyList<FieldContactDto>> ApplyAsync(IReadOnlyList<FieldContactDto> dtos, CancellationToken ct) =>
        ApplyAsync(dtos, d => d.Id, d => d.IsLocked,
            (d, holder, _) => d with { IsLocked = holder.HasValue, LockedByUserId = holder },
            db => db.FieldContacts, narrative: false, ct);

    public Task<IReadOnlyList<FieldContactListItemDto>> ApplyAsync(IReadOnlyList<FieldContactListItemDto> dtos, CancellationToken ct) =>
        ApplyAsync(dtos, d => d.Id, d => d.IsLocked,
            (d, holder, _) => d with { IsLocked = holder.HasValue, LockedByUserId = holder },
            db => db.FieldContacts, narrative: false, ct);

    public async Task<PagedResult<FieldContactListItemDto>> ApplyAsync(PagedResult<FieldContactListItemDto> page, CancellationToken ct) =>
        page with { Items = await ApplyAsync(page.Items, ct) };

    public async Task<FieldContactsOnNameDto> ApplyAsync(FieldContactsOnNameDto section, CancellationToken ct) =>
        section with { Contacts = await ApplyAsync(section.Contacts, ct) };

    public async Task<FieldContactRetentionQueueDto> ApplyAsync(FieldContactRetentionQueueDto queue, CancellationToken ct)
    {
        var rows = queue.Contacts.Items;
        var contacts = await ApplyAsync(rows.Select(r => r.Contact).ToList(), ct);
        return queue with { Contacts = queue.Contacts with { Items = rows.Zip(contacts, (row, contact) => row with { Contact = contact }).ToList() } };
    }

    public async Task<PagedResult<IncidentDto>> ApplyAsync(PagedResult<IncidentDto> page, CancellationToken ct) =>
        page with { Items = await ApplyAsync(page.Items, ct) };

    public async Task<PagedResult<ArrestDto>> ApplyAsync(PagedResult<ArrestDto> page, CancellationToken ct) =>
        page with { Items = await ApplyAsync(page.Items, ct) };

    public async Task<PagedResult<CitationDto>> ApplyAsync(PagedResult<CitationDto> page, CancellationToken ct) =>
        page with { Items = await ApplyAsync(page.Items, ct) };

    public async Task<PagedResult<NameDto>> ApplyAsync(PagedResult<NameDto> page, CancellationToken ct) =>
        page with { Items = await ApplyAsync(page.Items, ct) };

    public async Task<PagedResult<LocationDto>> ApplyAsync(PagedResult<LocationDto> page, CancellationToken ct) =>
        page with { Items = await ApplyAsync(page.Items, ct) };

    public async Task<PagedResult<LocationReviewQueueItemDto>> ApplyAsync(PagedResult<LocationReviewQueueItemDto> page, CancellationToken ct)
    {
        var locations = await ApplyAsync(page.Items.Select(i => i.Location).ToList(), ct);
        return page with { Items = page.Items.Zip(locations, (item, location) => item with { Location = location }).ToList() };
    }

    public async Task<PagedResult<NarrativeDto>> ApplyAsync(PagedResult<NarrativeDto> page, CancellationToken ct) =>
        page with { Items = await ApplyAsync(page.Items, ct) };

    /// <summary>
    /// Property items are shared by the jurisdiction's agencies, so each lock is judged by its holder's
    /// agency's timeout (<c>LockedByAgencyId</c>), as the property lock commands judge it, not the viewer's.
    /// </summary>
    public async Task<PagedResult<PropertyItemListItemDto>> ApplyAsync(PagedResult<PropertyItemListItemDto> page, CancellationToken ct)
    {
        var lockedIds = page.Items.Where(d => d.IsLocked).Select(d => d.Id).Distinct().ToList();
        if (lockedIds.Count == 0)
            return page;

        await using var lease = dbFactory.Create();
        var db = lease.Context;
        var locks = await db.PropertyItems
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => lockedIds.Contains(p.Id))
            .Select(p => new { p.Id, p.LockedByUserId, p.LockedAtUtc, p.LockedByAgencyId })
            .ToDictionaryAsync(p => p.Id, ct);

        var viewer = ViewerAgencyId();
        var timeouts = new Dictionary<Guid, TimeSpan>();
        var now = DateTime.UtcNow;
        var items = new List<PropertyItemListItemDto>(page.Items.Count);
        foreach (var dto in page.Items)
        {
            if (!dto.IsLocked || !locks.TryGetValue(dto.Id, out var row))
            {
                items.Add(dto);
                continue;
            }

            var agency = row.LockedByAgencyId ?? viewer;
            if (!timeouts.TryGetValue(agency, out var timeout))
                timeouts[agency] = timeout = await LockTimeoutResolver.ResolveAsync(db, agency, ct);
            var live = row.LockedByUserId.HasValue && LockTimeout.IsActive(row.LockedAtUtc, timeout, now);
            items.Add(dto with { IsLocked = live });
        }

        return page with { Items = items };
    }

    /// <summary>
    /// Vehicles are shared by the jurisdiction's agencies, so each lock is judged by its holder's agency's timeout
    /// (<c>LockedByAgencyId</c>), as the vehicle lock commands judge it, not the viewer's.
    /// </summary>
    public async Task<PagedResult<VehicleListItemDto>> ApplyAsync(PagedResult<VehicleListItemDto> page, CancellationToken ct)
    {
        var lockedIds = page.Items.Where(d => d.IsLocked).Select(d => d.Id).Distinct().ToList();
        if (lockedIds.Count == 0)
            return page;

        await using var lease = dbFactory.Create();
        var db = lease.Context;
        var locks = await db.Vehicles
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => lockedIds.Contains(p.Id))
            .Select(p => new { p.Id, p.LockedByUserId, p.LockedAtUtc, p.LockedByAgencyId })
            .ToDictionaryAsync(p => p.Id, ct);

        var viewer = ViewerAgencyId();
        var timeouts = new Dictionary<Guid, TimeSpan>();
        var now = DateTime.UtcNow;
        var items = new List<VehicleListItemDto>(page.Items.Count);
        foreach (var dto in page.Items)
        {
            if (!dto.IsLocked || !locks.TryGetValue(dto.Id, out var row))
            {
                items.Add(dto);
                continue;
            }

            var agency = row.LockedByAgencyId ?? viewer;
            if (!timeouts.TryGetValue(agency, out var timeout))
                timeouts[agency] = timeout = await LockTimeoutResolver.ResolveAsync(db, agency, ct);
            var live = row.LockedByUserId.HasValue && LockTimeout.IsActive(row.LockedAtUtc, timeout, now);
            items.Add(dto with { IsLocked = live });
        }

        return page with { Items = items };
    }

    private async Task<IReadOnlyList<TDto>> ApplyAsync<TDto, TEntity>(
        IReadOnlyList<TDto> dtos,
        Func<TDto, Guid> idOf,
        Func<TDto, bool> isLocked,
        Func<TDto, Guid?, DateTime?, TDto> withHolder,
        Func<IApplicationDbContext, IQueryable<TEntity>> records,
        bool narrative,
        CancellationToken ct)
        where TEntity : LockableAggregateRoot<TEntity>
    {
        var lockedIds = dtos.Where(isLocked).Select(idOf).Distinct().ToList();
        if (lockedIds.Count == 0)
            return dtos;

        // The DTOs came from a query that already applied tenant and visibility rules; this only
        // reads the lock columns of those same rows. IgnoreQueryFilters so a soft-deleted record
        // (the deleted-incidents list) is still found.
        await using var lease = dbFactory.Create();
        var db = lease.Context;

        var locks = await records(db)
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => lockedIds.Contains(r.Id))
            .Select(r => new LockRow(r.Id, r.LockedByUserId, r.LockedAtUtc))
            .ToDictionaryAsync(r => r.Id, ct);

        var timeout = await TimeoutAsync(db, narrative, ct);
        var now = DateTime.UtcNow;

        var result = new List<TDto>(dtos.Count);
        foreach (var dto in dtos)
        {
            if (isLocked(dto) && locks.TryGetValue(idOf(dto), out var row))
            {
                var holder = row.LockedByUserId.HasValue && LockTimeout.IsActive(row.LockedAtUtc, timeout, now)
                    ? row.LockedByUserId
                    : null;
                // When the live lock lapses unless renewed, by this viewer's timeout (1.25 PR 8).
                DateTime? expiresAtUtc = holder.HasValue && row.LockedAtUtc is { } lockedAt ? lockedAt + timeout : null;
                result.Add(withHolder(dto, holder, expiresAtUtc));
            }
            else
            {
                result.Add(dto);
            }
        }

        return result;
    }

    private async Task<TimeSpan> TimeoutAsync(IApplicationDbContext db, bool narrative, CancellationToken ct)
    {
        if (narrative)
            return _narrativeTimeout ??= await LockTimeoutResolver.ResolveAsync(
                db, ViewerAgencyId(), ConfigurationKeys.NarrativeLockTimeoutSeconds,
                ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds, ct);

        return _recordTimeout ??= await LockTimeoutResolver.ResolveAsync(db, ViewerAgencyId(), ct);
    }

    private Guid ViewerAgencyId()
    {
        try
        {
            return tenantProvider.GetAgencyId();
        }
        catch (InvalidOperationException)
        {
            // No agency on the current principal (a background or system read). Guid.Empty has no
            // configuration row, so the system default timeout applies.
            return Guid.Empty;
        }
    }

    private sealed record LockRow(Guid Id, Guid? LockedByUserId, DateTime? LockedAtUtc);
}
