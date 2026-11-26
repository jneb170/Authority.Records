using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Locations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;

public sealed class FindPossibleDuplicateIncidentsHandler
    : IRequestHandler<FindPossibleDuplicateIncidentsQuery, IReadOnlyList<PossibleDuplicateIncidentDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public FindPossibleDuplicateIncidentsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<PossibleDuplicateIncidentDto>> Handle(
        FindPossibleDuplicateIncidentsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        if (agencyId == Guid.Empty)
            return [];

        var cfs = request.CfsNumber?.Trim().ToUpperInvariant() ?? string.Empty;
        var hasCfs = cfs.Length > 0;

        var window = await GetWindowMinutesAsync(_dbContext, agencyId, cancellationToken);
        // A time at the very ends of the calendar can't have a window around it; it is a typing slip anyway.
        var checkPlace = window > 0 && request.LocationId is not null
                         && request.OccurredOnUtc is { } when && when > DateTime.MinValue.AddDays(2) && when < DateTime.MaxValue.AddDays(-2);
        if (!hasCfs && !checkPlace)
            return [];

        var locationId = request.LocationId;
        var occurred = request.OccurredOnUtc ?? default;
        var from = checkPlace ? occurred.AddMinutes(-window) : DateTime.MinValue;
        var to = checkPlace ? occurred.AddMinutes(window) : DateTime.MinValue;
        var excludeId = request.ExcludeIncidentId;

        // Tenant, agency and soft delete come from the global filters; they are also named here so
        // the check never reaches another agency's or a deleted report, whatever the filter state.
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var matches = await _dbContext.Incidents
            .AsNoTracking()
            .Where(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId && !i.IsDeleted)
            .Where(i => i.Status != RecordStatus.Voided)
            .Where(i => excludeId == null || i.Id != excludeId)
            .Where(i =>
                (hasCfs && i.CFSNum.Trim().ToUpper() == cfs) ||
                (checkPlace && i.LocationId == locationId && i.OccurredOn != null && i.OccurredOn >= from && i.OccurredOn <= to))
            .OrderByDescending(i => i.RecordNumber)
            .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum, i.CFSNum, i.Status, i.OccurredOn, i.LocationId })
            .Take(FindPossibleDuplicateIncidentsQuery.MaxResults * 5)
            .ToListAsync(cancellationToken);
        if (matches.Count == 0)
            return [];

        var locationIds = matches.Where(m => m.LocationId is not null).Select(m => m.LocationId!.Value).Distinct().ToList();
        var addresses = new Dictionary<Guid, string>();
        if (locationIds.Count > 0)
        {
            var readModels = await _dbContext.LocationReadModels
                .AsNoTracking()
                .Where(l => locationIds.Contains(l.Id))
                .ToListAsync(cancellationToken);
            foreach (var dto in await LocationAddressFormatter.ToDtosAsync(_dbContext, jurisdictionId, readModels, cancellationToken))
                addresses[dto.Id] = LocationAddressFormatter.ShortAddress(dto);
        }

        return matches
            .Select(m =>
            {
                var sameCfs = hasCfs && string.Equals(m.CFSNum.Trim(), cfs, StringComparison.OrdinalIgnoreCase);
                int? minutesApart = checkPlace && m.LocationId == locationId && m.OccurredOn is { } t
                    ? (int)Math.Round(Math.Abs((t - occurred).TotalMinutes))
                    : null;
                var samePlace = minutesApart is { } apart && apart <= window;
                return new PossibleDuplicateIncidentDto(
                    m.Id, m.RecordNumber, m.IncidentNum, m.CFSNum, m.Status.ToString(), m.OccurredOn,
                    m.LocationId is { } l && addresses.TryGetValue(l, out var a) ? a : null,
                    sameCfs, samePlace, samePlace ? minutesApart : null);
            })
            .Where(d => d.SameCfsNumber || d.SameLocationNearTime)
            .OrderByDescending(d => d.SameCfsNumber && d.SameLocationNearTime)
            .ThenByDescending(d => d.SameCfsNumber)
            .ThenBy(d => d.MinutesApart ?? int.MaxValue)
            .ThenByDescending(d => d.RecordNumber)
            .Take(FindPossibleDuplicateIncidentsQuery.MaxResults)
            .ToList();
    }

    /// <summary>The agency's <see cref="ConfigurationKeys.IncidentDuplicateWindowMinutes"/> (0 to 1440), or the default.</summary>
    internal static async Task<int> GetWindowMinutesAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var value = await db.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.IncidentDuplicateWindowMinutes)
            .Select(c => c.Value)
            .FirstOrDefaultAsync(cancellationToken);

        return int.TryParse(value?.Trim(), out var minutes) && minutes is >= 0 and <= ConfigurationKeys.MaxIncidentDuplicateWindowMinutes
            ? minutes
            : ConfigurationKeys.DefaultIncidentDuplicateWindowMinutes;
    }
}
