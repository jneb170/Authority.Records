using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts.Queries;

/// <summary>What a field contact form offers (D24): the kinds, the agency's reasons and actions, and its labels for the roles.</summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.Reference)]
public sealed record GetFieldContactOptionsQuery : IRequest<FieldContactOptionsDto>;

/// <summary>
/// Who holds a contact's edit lock, for the refusal of a change another user's lock stops and for the lock's own routes; null
/// for a contact the caller cannot see, which the trail records as not found. The contact's view (roadmap 1.17 PR 4b) carries
/// it with the rest.
/// </summary>
[RequiresPermission(Permissions.FieldContactRead)]
[Audited(AuditKind.Reference, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId))]
public sealed record GetFieldContactLockQuery(Guid FieldContactId) : IRequest<FieldContactLockDto?>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.FieldContact(FieldContactId)];
}

public sealed class GetFieldContactOptionsHandler(IApplicationDbContext db, ITenantProvider tenant, ISender sender)
    : IRequestHandler<GetFieldContactOptionsQuery, FieldContactOptionsDto>
{
    public async Task<FieldContactOptionsDto> Handle(GetFieldContactOptionsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        string[] types = [PicklistTypes.FieldContactReason, PicklistTypes.FieldContactPersonRole, PicklistTypes.FieldContactAction];

        // A list the agency has never used is seeded with its defaults, as every picklist is on first use.
        var held = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && types.Contains(p.PicklistType))
            .Select(p => p.PicklistType)
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var type in types.Except(held))
            await sender.Send(new SeedDefaultPicklistItemsCommand(type), cancellationToken);

        var items = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.IsActive && types.Contains(p.PicklistType))
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Label)
            .Select(p => new { p.Id, p.PicklistType, p.Value, p.Label })
            .ToListAsync(cancellationToken);
        var labels = items.Where(i => i.PicklistType == PicklistTypes.FieldContactPersonRole)
            .GroupBy(i => i.Value, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Label, StringComparer.Ordinal);

        var rules = await FieldContactRules.SubmitRulesAsync(db, agencyId, settings, cancellationToken);
        var review = FieldContactSettings.Review(settings.Effective(ConfigurationKeys.FieldContactReview));
        return new FieldContactOptionsDto(
            Enum.GetValues<FieldContactKind>().Select(k => new FieldContactKindOptionDto(
                k, rules.BasisRequiredKinds.Contains(k), FieldContactReviewModes.GoesToReview(review, k))).ToList(),
            items.Where(i => i.PicklistType == PicklistTypes.FieldContactReason)
                .Select(i => new FieldContactOptionDto(i.Id, i.Value, i.Label)).ToList(),
            Enum.GetValues<FieldContactPersonRole>().Select(r => new FieldContactRoleOptionDto(
                r, labels.GetValueOrDefault(r.ToString(), r.ToString()))).ToList(),
            items.Where(i => i.PicklistType == PicklistTypes.FieldContactAction)
                .Select(i => new FieldContactActionOptionDto(i.Id, i.Value, i.Label, rules.ActionsNeedingBasis.Contains(i.Id))).ToList());
    }
}

public sealed class GetFieldContactLockHandler(IApplicationDbContext db) : IRequestHandler<GetFieldContactLockQuery, FieldContactLockDto?>
{
    public async Task<FieldContactLockDto?> Handle(GetFieldContactLockQuery request, CancellationToken cancellationToken)
    {
        var contact = await db.FieldContacts.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(c => c.Id == request.FieldContactId)
            .Select(c => new { c.LockedByUserId, c.LockedAtUtc, c.AgencyId })
            .FirstOrDefaultAsync(cancellationToken);
        if (contact is null)
            return null;
        var timeout = await Common.LockTimeoutResolver.ResolveAsync(db, contact.AgencyId, cancellationToken);
        var live = contact.LockedByUserId is not null && contact.LockedAtUtc is { } at && at + timeout > DateTime.UtcNow;
        return new FieldContactLockDto(live, live ? contact.LockedByUserId : null);
    }
}
