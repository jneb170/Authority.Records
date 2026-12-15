using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.PropertyItems.Commands.UpdatePropertyItemDetails;

/// <summary>
/// Saves a property item's details: a correction, since what an item is does not change. A save
/// replaces every field, so a field left out is cleared. Needs the lock while someone else may hold
/// it, as names and locations do. When the serial, owner-applied number, make or description changed,
/// the item is matched again and the candidates are returned; a match never refuses the save.
/// </summary>
[RequiresPermission(Permissions.PropertyWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.PropertyItem, SubjectKey = nameof(PropertyItemId))]
public sealed record UpdatePropertyItemDetailsCommand(
    Guid PropertyItemId,
    PropertyItemDetailsInput Details,
    // 1.25 PR 5: the version of the item the screen read; a save over a newer one is refused. Required by the validator
    // (RecordVersionRules, 1.25 cleanup B).
    Guid? ExpectedVersion = null)
    : IRequest<UpdatePropertyItemDetailsResult>
{
    public override string ToString() =>
        $"{nameof(UpdatePropertyItemDetailsCommand)} {{ PropertyItemId = {PropertyItemId} }}";
}

/// <summary>The fields that changed and, when matching fields changed, the item's candidates.</summary>
public sealed record UpdatePropertyItemDetailsResult(
    IReadOnlyList<string> ChangedFields,
    IReadOnlyList<PropertyMatchCandidateDto> CrossReferences) : IAuditSubjects
{
    /// <summary>The other agencies' items the save showed, for its audit row (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => CrossReferences.Select(c => c.GetAuditSubject());
}

public sealed class UpdatePropertyItemDetailsCommandValidator : AbstractValidator<UpdatePropertyItemDetailsCommand>
{
    public UpdatePropertyItemDetailsCommandValidator()
    {
        RuleFor(x => x.PropertyItemId).NotEmpty();
        RuleFor(x => x.ExpectedVersion).RequiredRecordVersion();
        RuleFor(x => x.Details).NotNull().SetValidator(new PropertyItemDetailsValidator());
    }
}

public sealed class UpdatePropertyItemDetailsHandler
    : IRequestHandler<UpdatePropertyItemDetailsCommand, UpdatePropertyItemDetailsResult>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICaseAssigneeDirectory _directory;
    private readonly ICurrentUserContext _currentUser;

    public UpdatePropertyItemDetailsHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IModificationContext modificationContext,
        ICaseAssigneeDirectory directory, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _directory = directory;
        _currentUser = currentUser;
    }

    public async Task<UpdatePropertyItemDetailsResult> Handle(
        UpdatePropertyItemDetailsCommand request, CancellationToken cancellationToken)
    {
        var item = await PropertyItemRules.FindAsync(_dbContext, _tenantProvider, request.PropertyItemId, cancellationToken);
        // 1.25 PR 5: a save made against an older version is refused once the lock has been checked, before the body is
        // checked against the stored item, so a stale save gets the version conflict, not a refusal about a field it did not change.
        item.EnsureCanEdit(_modificationContext);
        item.EnsureVersion(request.ExpectedVersion, "property item");
        var details = request.Details.ToDetails();
        await PropertyItemRules.EnsureNcicCodesAsync(_dbContext, _tenantProvider, details, item, cancellationToken);
        details = await PropertyItemRules.ResolveVehicleAsync(_dbContext, _tenantProvider, _currentUser, details, item, cancellationToken);

        // An item that cannot be told apart is the entering agency's only (D6), so only that agency
        // may make a shared item one: another agency would hide the item from itself and its neighbours.
        if (item.IsIdentifiable && !details.IsIdentifiable && item.AgencyId != _tenantProvider.GetAgencyId())
            throw new InvalidOperationException(
                "Only the agency that entered this item can record it as one that cannot be told apart from others.");
        await PropertyItemRules.EnsureCorrectionFitsReportsAsync(_dbContext, item, details, _tenantProvider.GetAgencyId(), cancellationToken);

        var changed = item.UpdateDetails(details, _modificationContext);
        await PropertyItemRules.EnsureVehicleKeepsItemConsistentAsync(
            _dbContext, _tenantProvider, _currentUser, item.VehicleId, item.IsIdentifiable, item.AgencyId,
            linkOrSharingChanges: changed.Contains(nameof(PropertyItem.VehicleId)) || changed.Contains(nameof(PropertyItem.IsIdentifiable)),
            cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);

        if (!changed.Any(PropertyItem.MatchFields.Contains))
            return new UpdatePropertyItemDetailsResult(changed, []);

        var scored = await new PropertyMatchFinder(_dbContext).FindForItemAsync(item, item.Id, cancellationToken);
        return new UpdatePropertyItemDetailsResult(
            changed,
            await PropertyStolenNotices.WithNoticesAsync(_dbContext, _directory,
                scored.Take(PropertyMatchFinder.MaxCandidatesReturned).Select(PropertyMatchFinder.ToDto),
                _tenantProvider.GetAgencyId(), cancellationToken));
    }
}
