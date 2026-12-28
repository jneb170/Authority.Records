using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;

/// <summary>
/// Puts a property item on a report in a role (stolen, recovered, seized, found ...) with what the
/// report says about it (roadmap 1.10). Returns the involvement id; the same item in the same role
/// again returns the existing one, unchanged. A stolen item later recovered is a second link, in
/// the Recovered role, with the recovery date. Like the other report links it needs no lock. An item for a vehicle the
/// report already lists, withheld from the caller, gives way to the item listed (roadmap 1.17, a protected victim's vehicle).
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change)]
public sealed record LinkPropertyInvolvementCommand(
    string OwnerType,
    Guid OwnerId,
    Guid PropertyItemId,
    Guid RoleId,
    DateTime? InvolvedOn,
    ReportPropertyFactsInput? Facts = null) : IRequest<Guid>, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Owner(OwnerType, OwnerId)];

    /// <summary>The record and the property item being linked, so a refused link names both (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId), AuditSubject.ById(AuditSubjects.PropertyItem, PropertyItemId)];

    // The remarks and value stay out of logs.
    public override string ToString() =>
        $"{nameof(LinkPropertyInvolvementCommand)} {{ OwnerType = {OwnerType}, OwnerId = {OwnerId}, PropertyItemId = {PropertyItemId}, RoleId = {RoleId} }}";
}

public sealed class LinkPropertyInvolvementCommandValidator : AbstractValidator<LinkPropertyInvolvementCommand>
{
    public LinkPropertyInvolvementCommandValidator()
    {
        RuleFor(x => x.OwnerType)
            .Must(InvolvementOwnerTypes.IsSupported)
            .WithMessage("Owner type must be Incident, Arrest or Citation.");
        RuleFor(x => x.OwnerId).NotEmpty();
        RuleFor(x => x.PropertyItemId).NotEmpty();
        RuleFor(x => x.RoleId).NotEmpty().WithMessage("Role is required.");
        RuleFor(x => x.Facts!).SetValidator(new ReportPropertyFactsInputValidator()).When(x => x.Facts is not null);
    }
}

public sealed class LinkPropertyInvolvementHandler : IRequestHandler<LinkPropertyInvolvementCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public LinkPropertyInvolvementHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<Guid> Handle(LinkPropertyInvolvementCommand request, CancellationToken cancellationToken)
    {
        PropertyReportRules.EnsureCanReadProperty(_currentUser);
        var agencyId = await InvolvementRules.ResolveWritableOwnerAgencyAsync(
            _dbContext, request.OwnerType, request.OwnerId, cancellationToken);

        // Through the filters: another agency's item that cannot be told apart is not found (D6).
        var item = await _dbContext.PropertyItems.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == request.PropertyItemId, cancellationToken)
            ?? throw new InvalidOperationException("Property item not found.");

        await InvolvementRules.EnsureRoleAsync(_dbContext, MasterIndexTypes.Property, agencyId, request.RoleId, cancellationToken);
        var roleValue = await PropertyReportRules.RoleValueAsync(_dbContext, agencyId, request.RoleId, cancellationToken);
        PropertyReportRules.EnsureItemRole(roleValue);
        await PropertyReportRules.EnsureReportMayChangeAsync(
            _dbContext, request.OwnerType, request.OwnerId, roleValue, refreshingCopy: false, cancellationToken);
        await PropertyReportRules.EnsureDateAsync(
            _dbContext, agencyId, request.OwnerType, request.OwnerId, roleValue, request.InvolvedOn, cancellationToken);

        item = await AlreadyListedAsync(request.OwnerType, request.OwnerId, item, cancellationToken) ?? item;
        if (!item.IsIdentifiable)
        {
            var elsewhere = await _dbContext.PropertyInvolvements.AsNoTracking()
                .AnyAsync(x => x.PropertyItemId == item.Id && !(x.OwnerType == request.OwnerType && x.OwnerId == request.OwnerId),
                    cancellationToken);
            if (elsewhere)
                throw new InvalidOperationException(
                    "This item cannot be told apart from others like it, so it belongs to one report. Enter it again on this report.");
        }

        var existing = await InvolvementRules.FindLinkedIdAsync(
            _dbContext, MasterIndexTypes.Property, request.OwnerType, request.OwnerId, item.Id, request.RoleId, cancellationToken);
        if (existing is { } existingId)
            return existingId;

        var facts = await PropertyReportRules.ResolveFactsAsync(_dbContext, agencyId, request.Facts ?? new(), cancellationToken);
        PropertyInvolvement.Validate(facts, item.PropertyDescriptionCode);

        var sequenceNumber = await InvolvementRules.NextSequenceNumberAsync(
            _dbContext, MasterIndexTypes.Property, request.OwnerType, request.OwnerId, request.RoleId, cancellationToken);
        var itemNumber = await ItemNumberAsync(request.OwnerType, request.OwnerId, item.Id, cancellationToken);

        var userId = _tenantProvider.GetUserId();
        // An item that names a vehicle is copied with the vehicle's identity, as the report's agency sees it (roadmap 1.9 D24).
        var vehicle = await PropertyItemRules.VehicleForCopyAsync(_dbContext, item, cancellationToken);
        var involvement = new PropertyInvolvement(
            _tenantProvider.GetJurisdictionId(), agencyId, request.OwnerType, request.OwnerId, item,
            request.RoleId, request.InvolvedOn, sequenceNumber, itemNumber, userId, vehicle);
        involvement.UpdatePropertyDetails(facts, item.PropertyDescriptionCode, userId);

        return await InvolvementRules.SaveNewLinkAsync(_dbContext, involvement, cancellationToken);
    }

    /// <summary>
    /// The item the report already lists for the vehicle that <paramref name="item"/> names (roadmap 1.9 D24), when the vehicle leads
    /// back to a victim whose name the caller may not see (the owner's ruling of 23 December 2026). They were shown that item without
    /// its record or the vehicle's, so whoever records the recovery of a vehicle stolen on this report cannot tell that it is listed
    /// and sends another item for it: the vehicle would then be stolen as one item and recovered as a second. Null for everyone else,
    /// who is shown the item and chooses it, and when the item sent is itself on the report.
    /// </summary>
    private async Task<PropertyItem?> AlreadyListedAsync(string ownerType, Guid ownerId, PropertyItem item, CancellationToken cancellationToken)
    {
        if (item.VehicleId is not { } vehicleId)
            return null;
        var listed = await _dbContext.PropertyInvolvements.AsNoTracking()
            .Where(x => x.OwnerType == ownerType && x.OwnerId == ownerId)
            .Join(_dbContext.PropertyItems.AsNoTracking().Where(p => p.VehicleId == vehicleId), x => x.PropertyItemId, p => p.Id,
                (x, p) => new { x.ItemNumber, Item = p, Serial = x.Snapshot!.SerialNumberAsMarked })
            .OrderBy(x => x.ItemNumber).ToListAsync(cancellationToken);
        if (listed.Count == 0 || listed.Any(x => x.Item.Id == item.Id))
            return null;
        var incidents = await ScreenPseudonyms.IncidentsOfAsync(_dbContext, ownerType, ownerId, cancellationToken);
        var screen = (await ScreenPseudonyms.LoadAsync(_dbContext, _currentUser, incidents, cancellationToken)).For(incidents);
        return screen.SeesTrueName ? null : listed.FirstOrDefault(x => screen.MatchesVehicle(vehicleId, vin: x.Serial))?.Item;
    }

    /// <summary>
    /// D13: the item's number on the report, kept from the register for an item the report has
    /// listed before (unlinked too, so a number printed on paper stays the item's), else the next
    /// one, registered with the link so the register's unique indexes settle a race between two
    /// people adding different items at once.
    /// </summary>
    private async Task<int> ItemNumberAsync(string ownerType, Guid ownerId, Guid itemId, CancellationToken cancellationToken)
    {
        var onReport = _dbContext.PropertyReportItemNumbers.Where(x => x.OwnerType == ownerType && x.OwnerId == ownerId);

        var own = await onReport.Where(x => x.PropertyItemId == itemId)
            .Select(x => (int?)x.ItemNumber).FirstOrDefaultAsync(cancellationToken);
        if (own is { } number)
            return number;

        var next = (await onReport.MaxAsync(x => (int?)x.ItemNumber, cancellationToken) ?? 0) + 1;
        _dbContext.PropertyReportItemNumbers.Add(new PropertyReportItemNumber(ownerType, ownerId, itemId, next));
        return next;
    }
}

/// <summary>The field rules of what a report says about property; the aggregate checks the rest.</summary>
public sealed class ReportPropertyFactsInputValidator : AbstractValidator<ReportPropertyFactsInput>
{
    public ReportPropertyFactsInputValidator()
    {
        RuleFor(x => x.Quantity).InclusiveBetween(1, PropertyInvolvement.QuantityMax).When(x => x.Quantity is not null);
        RuleFor(x => x.Value).InclusiveBetween(0, PropertyInvolvement.ValueMax).When(x => x.Value is not null);
        RuleFor(x => x.Value).Null().When(x => x.IsValueUnknown).WithMessage("Give a value or say it is unknown, not both.");
        RuleFor(x => x.Remarks).MaximumLength(PropertyInvolvement.RemarksMaxLength);
        RuleFor(x => x.DrugLines!.Count).LessThanOrEqualTo(PropertyInvolvement.MaxDrugLines)
            .When(x => x.DrugLines is not null).WithName(nameof(ReportPropertyFactsInput.DrugLines));
        RuleForEach(x => x.DrugLines).ChildRules(line =>
        {
            line.RuleFor(l => l.DrugTypeId).NotEmpty();
            line.RuleFor(l => l.MeasurementId).NotEmpty();
            line.RuleFor(l => l.Quantity).GreaterThan(0).LessThanOrEqualTo(PropertyInvolvement.DrugQuantityMax)
                .When(l => l.Quantity is not null);
        });
    }
}
