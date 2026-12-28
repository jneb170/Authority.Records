using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Organizations.People;

/// <summary>
/// The people of an organization (roadmap 1.13, D15): its contacts, current and past, by role, then, for the types that list
/// them (D12), the names whose employer row links it, current first. The only way an organization's contacts are read (A3).
/// Every name shown passes the name index's filter (a name the reader may not see is left out with its row, and one merged
/// into another record shows as that record), each row's source report is screened by the row's own person, who recorded a
/// contact is shown only to the agency that recorded it, and the list's audit row names every name it showed. Null when the
/// organization is not there for the reader; an empty page for a person.
/// </summary>
[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.List, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record GetOrganizationPeopleQuery(Guid NameId, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<OrganizationPersonDto>?>;

public sealed class GetOrganizationPeopleQueryValidator : AbstractValidator<GetOrganizationPeopleQuery>
{
    public GetOrganizationPeopleQueryValidator()
    {
        RuleFor(x => x.NameId).NotEmpty();
        RuleFor(x => x.PageNumber).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, ListPaging.MaxPageSize);
    }
}

public sealed class GetOrganizationPeopleHandler : IRequestHandler<GetOrganizationPeopleQuery, PagedResult<OrganizationPersonDto>?>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyWallClock _clock;

    public GetOrganizationPeopleHandler(
        IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IAgencyWallClock clock)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<PagedResult<OrganizationPersonDto>?> Handle(GetOrganizationPeopleQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var organization = await _db.NameReadModels.AsNoTracking()
            .WhereVisibleTo(_db.Access)
            .Where(n => n.Id == request.NameId && n.JurisdictionId == jurisdictionId)
            .Select(n => new { n.Id, n.NameType, n.OrganizationTypeCode })
            .FirstOrDefaultAsync(cancellationToken);
        if (organization is null)
            return null;
        if (organization.NameType != NameTypes.Business)
            return new PagedResult<OrganizationPersonDto>([], 0, 1, request.PageSize);

        // Through the name aggregate, whose filters (deleted, and D15's) apply to the organization and to each employee's record.
        var contacts = await _db.Names.AsNoTracking()
            .Where(n => n.Id == organization.Id && n.JurisdictionId == jurisdictionId)
            .SelectMany(n => n.OrganizationContacts)
            .Where(c => c.RemovedAtUtc == null)
            // Not a row learned from a report closed to the reader (3.3 D18), here or on the person's own page.
            .WhereSourceAllows(_db.Access, c => c.SourceOwnerId)
            .ToListAsync(cancellationToken);
        var employees = OrganizationContactRoles.ListsEmployees(organization.OrganizationTypeCode)
            ? await _db.Names.AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null)
                .SelectMany(n => n.Employers)
                .Where(e => e.EmployerNameId == organization.Id && e.RemovedAtUtc == null)
                .WhereSourceAllows(_db.Access, e => e.SourceOwnerId)
                .ToListAsync(cancellationToken)
            : [];

        var names = await OrganizationPeopleRules.NamesNowAsync(_db, jurisdictionId,
            contacts.Select(c => c.ContactNameId).Concat(employees.Select(e => e.NameId)), cancellationToken);
        var review = await OrganizationPeopleRules.ReviewRuleAsync(_db, _tenantProvider, _clock, cancellationToken);
        var today = review.Today;
        var agencyId = _tenantProvider.GetAgencyId();
        // Held today: started by today (or no start recorded) and not ended before it, as a contact row's IsCurrentOn.
        bool Current(DateTime? fromDate, DateTime? toDate) =>
            (toDate is not { } to || DateOnly.FromDateTime(to) >= today) && (fromDate is not { } from || DateOnly.FromDateTime(from) <= today);

        var rows = new List<Row>();
        var contactsShown = new HashSet<(Guid, string)>();
        // A name holds a role once (D11), but a person merge can leave a row naming a record merged into a name the
        // organization already lists in that role (D14): the name then shows once, by the row held today, else the one naming
        // them directly, else the one that ended last.
        var byPreference = contacts
            .OrderByDescending(c => c.IsCurrentOn(today))
            .ThenByDescending(c => names.TryGetValue(c.ContactNameId, out var n) && n.Id == c.ContactNameId)
            .ThenByDescending(c => c.ToDate ?? DateTime.MaxValue)
            .ThenBy(c => c.Id);
        foreach (var contact in byPreference)
        {
            if (!names.TryGetValue(contact.ContactNameId, out var name) || name.Id == organization.Id
                || !contactsShown.Add((name.Id, contact.RoleCode)))
                continue;
            rows.Add(new Row(OrganizationPersonKinds.Contact, contact, name, contact.RoleCode, null,
                contact.FromDate, contact.ToDate, Current(contact.FromDate, contact.ToDate)));
        }

        // The same person with the same occupation and dates shows once (two employer rows a person merge left on one record).
        var employeesShown = new HashSet<(Guid, string?, DateTime?, DateTime?)>();
        foreach (var employee in employees.OrderBy(e => e.RecordedAtUtc).ThenBy(e => e.Id))
        {
            if (!names.TryGetValue(employee.NameId, out var name) || name.Id == organization.Id
                || !employeesShown.Add((name.Id, employee.Occupation?.Trim().ToUpperInvariant(), employee.FromDate, employee.ToDate)))
                continue;
            rows.Add(new Row(OrganizationPersonKinds.Employee, employee, name, null, employee.Occupation,
                employee.FromDate, employee.ToDate, Current(employee.FromDate, employee.ToDate)));
        }

        var roleOrder = OrganizationContactRoles.All.ToList();
        var ordered = rows
            .OrderBy(r => r.Kind == OrganizationPersonKinds.Contact ? 0 : 1)
            .ThenBy(r => r.Role is null ? int.MaxValue : roleOrder.IndexOf(r.Role))
            .ThenByDescending(r => r.IsCurrent)
            .ThenByDescending(r => r.FromDate ?? DateTime.MinValue)
            .ThenBy(r => r.Name.LastOrBusinessName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Name.FirstName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Name.RecordNumber)
            .ThenBy(r => r.Item.Id) // a stable order, so no row shows on two pages or none
            .ToList();

        var lastPage = Math.Max(1, (int)Math.Ceiling(ordered.Count / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var shown = ordered.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();

        // Only the page's sources are screened.
        var sources = await OrganizationPeopleRules.SourceScreen.LoadAsync(_db, _currentUser,
            shown.Select(r => (r.Item.SourceOwnerType, r.Item.SourceOwnerId)),
            shown.SelectMany(r => new Guid?[] { r.Item is NameOrganizationContact contact ? contact.ContactNameId : r.Item.NameId, r.Name.Id }), cancellationToken);
        var items = shown.Select(r =>
        {
            var name = r.Name;
            if (r.Item is NameOrganizationContact contact)
                return new OrganizationPersonDto(
                    OrganizationPersonKinds.Contact, contact.Id,
                    name.Id, name.RecordNumber, name.NameType, name.LastOrBusinessName, name.FirstName, name.MiddleName,
                    contact.RoleCode, OrganizationContactRoles.Label(contact.RoleCode), null,
                    contact.FromDate, contact.ToDate, r.IsCurrent,
                    contact.Phone, contact.ReviewedOn,
                    review.DueSince(contact),
                    sources.Provenance(contact.RecordedAtUtc, contact.RecordedByAgencyId == agencyId ? contact.RecordedByUserId : null,
                        contact.SourceOwnerType, contact.SourceOwnerId, contact.ContactNameId, name.Id));
            // An employer row records no agency, so who recorded it is not shown here; the person's own page shows it.
            var employee = (NameEmployer)r.Item;
            return new OrganizationPersonDto(
                OrganizationPersonKinds.Employee, null,
                name.Id, name.RecordNumber, name.NameType, name.LastOrBusinessName, name.FirstName, name.MiddleName,
                null, null, employee.Occupation,
                employee.FromDate, employee.ToDate, r.IsCurrent,
                null, null, null,
                sources.Provenance(employee.RecordedAtUtc, null, employee.SourceOwnerType, employee.SourceOwnerId, employee.NameId, name.Id));
        }).ToList();

        return new PagedResult<OrganizationPersonDto>(
            items, ordered.Count, page, request.PageSize);
    }

    private sealed record Row(
        string Kind, NameProfileItem Item, OrganizationPeopleRules.ShownName Name, string? Role, string? Occupation,
        DateTime? FromDate, DateTime? ToDate, bool IsCurrent);
}
