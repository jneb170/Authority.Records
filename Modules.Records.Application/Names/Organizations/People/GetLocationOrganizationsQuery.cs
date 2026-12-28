using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Organizations.People;

/// <summary>
/// Who to call about a place (roadmap 1.13, D16): the open organizations whose current premises (D7: the primary or secondary
/// location, or an address row of the premises type in force today) is the location, each with its current key holders and
/// emergency contacts, due-for-review marked. Every organization and person passes the name index's filter, as on the
/// organization's people view (D15), so a reader without <c>name.read</c> sees an empty list; the list's audit row names
/// every one of them. Null when the location is not there for the reader.
/// </summary>
[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.List, Subject = AuditSubjects.Location, SubjectKey = nameof(LocationId))]
public sealed record GetLocationOrganizationsQuery(Guid LocationId, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<LocationOrganizationsPage?>;

public sealed class GetLocationOrganizationsQueryValidator : AbstractValidator<GetLocationOrganizationsQuery>
{
    public GetLocationOrganizationsQueryValidator()
    {
        RuleFor(x => x.LocationId).NotEmpty();
        RuleFor(x => x.PageNumber).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, ListPaging.MaxPageSize);
    }
}

public sealed class GetLocationOrganizationsHandler : IRequestHandler<GetLocationOrganizationsQuery, LocationOrganizationsPage?>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyWallClock _clock;

    public GetLocationOrganizationsHandler(IApplicationDbContext db, ITenantProvider tenantProvider, IAgencyWallClock clock)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _clock = clock;
    }

    public async Task<LocationOrganizationsPage?> Handle(GetLocationOrganizationsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var locationId = request.LocationId;
        if (!await _db.LocationReadModels.AsNoTracking()
                .AnyAsync(l => l.Id == locationId && l.JurisdictionId == jurisdictionId, cancellationToken))
            return null;

        var review = await OrganizationPeopleRules.ReviewRuleAsync(_db, _tenantProvider, _clock, cancellationToken);
        var today = review.Today;
        var todayDate = today.ToDateTime(TimeOnly.MinValue);

        // Premises rows at the location in force today, through the name aggregate (its filters apply to the organization).
        var premisesTypeIds = await NameMatchKeyLoader.PremisesTypeIdsAsync(_db, jurisdictionId, cancellationToken);
        var byPremisesRow = premisesTypeIds.Count == 0
            ? []
            : await _db.Names.AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && n.NameType == NameTypes.Business && n.MergedIntoNameId == null)
                .SelectMany(n => n.Addresses)
                .WhereSourceAllows(_db.Access, a => a.SourceOwnerId) // not one learned from a report closed to the reader (3.3 D18)
                .Where(a => a.LocationId == locationId && a.RemovedAtUtc == null && a.AddressTypeId != null
                            && premisesTypeIds.Contains(a.AddressTypeId.Value)
                            && (a.FromDate == null || a.FromDate <= todayDate)
                            && (a.ToDate == null || a.ToDate >= todayDate))
                .Select(a => a.NameId)
                .Distinct()
                .ToListAsync(cancellationToken);

        var organizations = await _db.NameReadModels.AsNoTracking()
            .WhereVisibleTo(_db.Access)
            .Where(n => n.JurisdictionId == jurisdictionId && n.NameType == NameTypes.Business && n.MergedIntoNameId == null
                        && (n.ClosedOn == null || n.ClosedOn > today)
                        && (n.PrimaryLocationId == locationId || n.SecondaryLocationId == locationId || byPremisesRow.Contains(n.Id)))
            .Select(n => new { n.Id, n.RecordNumber, n.LastOrBusinessName, n.OrganizationTypeCode, n.PrimaryPhone })
            .ToListAsync(cancellationToken);

        var ordered = organizations
            .OrderBy(o => o.LastOrBusinessName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(o => o.RecordNumber)
            .ToList();
        var lastPage = Math.Max(1, (int)Math.Ceiling(ordered.Count / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var pageOrganizations = ordered.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();

        var organizationIds = pageOrganizations.Select(o => o.Id).ToList();
        var afterHours = OrganizationContactRoles.AfterHours.ToList();
        var contacts = organizationIds.Count == 0
            ? []
            : await _db.Names.AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && organizationIds.Contains(n.Id))
                .SelectMany(n => n.OrganizationContacts)
                .WhereSourceAllows(_db.Access, c => c.SourceOwnerId)
                .Where(c => c.RemovedAtUtc == null && afterHours.Contains(c.RoleCode))
                .ToListAsync(cancellationToken);
        contacts = contacts.Where(c => c.IsCurrentOn(today)).ToList();

        var names = await OrganizationPeopleRules.NamesNowAsync(_db, jurisdictionId, contacts.Select(c => c.ContactNameId), cancellationToken);
        var items = pageOrganizations.Select(o =>
        {
            var shown = new HashSet<(Guid, string)>();
            var rows = new List<LocationOrganizationContactDto>();
            // A row naming the contact directly before one a merge left naming a record merged into them, which then shows once.
            foreach (var contact in contacts
                         .Where(c => c.NameId == o.Id)
                         .OrderByDescending(c => names.TryGetValue(c.ContactNameId, out var n) && n.Id == c.ContactNameId))
            {
                if (!names.TryGetValue(contact.ContactNameId, out var name) || name.Id == o.Id || !shown.Add((name.Id, contact.RoleCode)))
                    continue;
                rows.Add(new LocationOrganizationContactDto(
                    contact.Id, name.Id, name.RecordNumber, name.NameType, name.LastOrBusinessName, name.FirstName, name.MiddleName,
                    contact.RoleCode, OrganizationContactRoles.Label(contact.RoleCode),
                    contact.Phone, name.PrimaryPhone, contact.ReviewedOn,
                    review.DueSince(contact)));
            }

            return new LocationOrganizationDto(
                o.Id, o.RecordNumber, o.LastOrBusinessName, o.OrganizationTypeCode,
                o.OrganizationTypeCode is { } code ? OrganizationTypes.Label(code) : null,
                o.PrimaryPhone,
                rows
                    .OrderBy(r => afterHours.IndexOf(r.Role))
                    .ThenBy(r => r.LastOrBusinessName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.FirstName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.RecordNumber)
                    .ToList());
        }).ToList();

        return new LocationOrganizationsPage(new PagedResult<LocationOrganizationDto>(items, ordered.Count, page, request.PageSize));
    }
}
