using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UpdatePropertyInvolvement;

/// <summary>
/// Saves what a report says about a property item: quantity, total value or unknown, whose estimate,
/// where, the owner, remarks and drug lines. A save replaces every fact, drug lines included: a fact
/// left out is cleared, so a save without the owner removes the owner. The role and date change
/// through <c>UpdateInvolvementCommand</c>. <paramref name="ExpectedIncidentVersion"/> is the incident's version the entry
/// was read with (<c>ReportPropertyDto.IncidentVersion</c>): a save over a newer one is refused as stale, as after a victim's
/// pseudonym is withdrawn (roadmap 1.27 follow-up, <see cref="IncidentEntryVersions"/>); null is not checked.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Involvement, SubjectKey = nameof(InvolvementId))]
public sealed record UpdatePropertyInvolvementCommand(Guid InvolvementId, ReportPropertyFactsInput Facts, Guid? ExpectedIncidentVersion = null)
    : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Involvement(InvolvementId)];
    // The remarks and value stay out of logs.
    public override string ToString() => $"{nameof(UpdatePropertyInvolvementCommand)} {{ InvolvementId = {InvolvementId} }}";
}

public sealed class UpdatePropertyInvolvementCommandValidator : AbstractValidator<UpdatePropertyInvolvementCommand>
{
    public UpdatePropertyInvolvementCommandValidator()
    {
        RuleFor(x => x.InvolvementId).NotEmpty();
        RuleFor(x => x.Facts).NotNull().SetValidator(new ReportPropertyFactsInputValidator());
    }
}

public sealed class UpdatePropertyInvolvementHandler : IRequestHandler<UpdatePropertyInvolvementCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public UpdatePropertyInvolvementHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task Handle(UpdatePropertyInvolvementCommand request, CancellationToken cancellationToken)
    {
        PropertyReportRules.EnsureCanReadProperty(_currentUser);
        // Through the agency filter: another agency's involvement is not found.
        var involvement = await _dbContext.PropertyInvolvements
            .Include(x => x.DrugLines)
            .FirstOrDefaultAsync(x => x.Id == request.InvolvementId, cancellationToken)
            ?? throw new InvalidOperationException("The property is not on this report.");

        var roleValue = await PropertyReportRules.RoleValueAsync(_dbContext, involvement.AgencyId, involvement.RoleId, cancellationToken);
        await PropertyReportRules.EnsureReportMayChangeAsync(
            _dbContext, involvement.OwnerType, involvement.OwnerId, roleValue, refreshingCopy: false, cancellationToken);
        // A form read before the incident moved on (a victim's pseudonym withdrawn) is refused before anything it sends is
        // weighed: its screened remarks and its missing owner would otherwise be saved (roadmap 1.27 follow-up).
        await IncidentEntryVersions.EnsureAsync(_dbContext, involvement.OwnerType, involvement.OwnerId, request.ExpectedIncidentVersion,
            nameof(request.ExpectedIncidentVersion), cancellationToken);

        // Only the description code, which the report's copy already holds: the agency filter is
        // lifted too, so the report stays saveable if the item was made one that cannot be told
        // apart by its agency in the moment this report linked it.
        var descriptionCode = await _dbContext.PropertyItems
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
            .Where(p => p.Id == involvement.PropertyItemId)
            .Select(p => p.PropertyDescriptionCode)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("The property item is not in the index.");

        // Victim pseudonyms (roadmap 1.27): an owner the screen hid came with no id, so none sent back keeps them and any
        // other is refused alike (a guess is never confirmed); remarks shown with a victim's details replaced are kept as
        // stored, or refused if changed.
        var submitted = request.Facts;
        var incidents = await ScreenPseudonyms.IncidentsOfAsync(_dbContext, involvement.OwnerType, involvement.OwnerId, cancellationToken);
        if (involvement.OwnerNameId is { } owner && await ScreenPseudonyms.HidesPersonAsync(_dbContext, _currentUser, incidents, owner, cancellationToken))
        {
            if (submitted.OwnerNameId is not null)
                throw new FluentValidation.ValidationException([new FluentValidation.Results.ValidationFailure(
                    $"{nameof(request.Facts)}.{nameof(submitted.OwnerNameId)}", PseudonymScreens.LinkWithheldMessage)]);
            submitted = submitted with { OwnerNameId = owner };
        }
        submitted = submitted with
        {
            Remarks = await ScreenPseudonyms.TextToSaveAsync(_dbContext, _currentUser, incidents, involvement.Remarks, submitted.Remarks,
                $"{nameof(request.Facts)}.{nameof(submitted.Remarks)}", cancellationToken),
        };

        var facts = await PropertyReportRules.ResolveFactsAsync(
            _dbContext, involvement.AgencyId, submitted, cancellationToken, current: involvement);
        involvement.UpdatePropertyDetails(facts, descriptionCode, _tenantProvider.GetUserId());
        await InvolvementRules.SaveAsync(_dbContext, cancellationToken);
    }
}
