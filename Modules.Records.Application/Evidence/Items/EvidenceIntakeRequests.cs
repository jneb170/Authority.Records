using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Items;

/// <summary>
/// What was sealed in the bag, as entered (D4): quantity 1 to 999,999; packaging, a value of the agency's
/// <c>EvidencePackaging</c> picklist; a seal number of at most 30 characters; a counted amount, only for currency (0 to
/// 99,999,999.99, in cents); a gross weight, only for drugs (over 0, to a thousandth) with its unit (g, kg, oz or lb).
/// </summary>
public sealed record EvidenceValuesInput(
    int Quantity,
    string? PackagingCode = null,
    string? SealNumber = null,
    decimal? CurrencyAmount = null,
    decimal? GrossWeight = null,
    string? WeightUnit = null)
{
    public EvidencePackage ToPackage() => new(Quantity, PackagingCode, SealNumber, CurrencyAmount, GrossWeight, WeightUnit);
}

/// <summary>
/// Takes an item on one of the agency's reports into evidence (roadmap 1.11, D1 to D5): <paramref name="EntryId"/> is the report's
/// property entry (an incident's, arrest's or citation's, by <paramref name="OwnerType"/>), whose role is not Stolen or Lost, on a
/// report that is not voided. The officer submits it into a temporary location (<paramref name="DropOffLocationId"/>, a drop
/// locker) or to a named custodian (<paramref name="CustodianUserId"/>), with its values and, where the class needs one
/// (<c>EvidenceIntakeWitness</c>), a witness present who confirms in their own session. The tag is the next generated number, or
/// under <c>PrePrinted</c> the number on the bag (<paramref name="PrePrintedTag"/>). The class is the one
/// <c>EvidenceCategoryClasses</c> gives the category, raised by the item's facts (D12). In a state that records them (Texas), a
/// firearm or weapon records its seizure basis and an item the agency recorded as stolen whether it came from a pawnshop; elsewhere
/// neither is taken. <paramref name="OccurredAtUtc"/> is when it happened (null for now); more than 15 minutes before now it is a
/// late entry, and <paramref name="Reason"/> says why (D8). Counted by the demo's create quota.
/// </summary>
[RequiresPermission(Permissions.EvidenceIntake)]
[Audited(AuditKind.Change)]
public sealed record TakeEvidenceInCommand(
    string OwnerType,
    Guid OwnerId,
    Guid EntryId,
    EvidenceCustodyReason CustodyReason,
    string CategoryCode,
    EvidenceValuesInput Values,
    Guid? DropOffLocationId = null,
    Guid? CustodianUserId = null,
    Guid? WitnessUserId = null,
    EvidenceSeizureBasis? SeizureBasis = null,
    bool? IsFromPawnshop = null,
    string? PrePrintedTag = null,
    DateTime? OccurredAtUtc = null,
    string? Reason = null,
    string? Notes = null) : IRequest<EvidenceTakenIn>, IRateLimitedCommand, IAuditSubjectSource
{
    /// <summary>The report the item is taken in from, as the request names it.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByIds((AuditSubjects.FromOwnerType(OwnerType), OwnerId));
}

public sealed class EvidenceValuesInputValidator : AbstractValidator<EvidenceValuesInput>
{
    public EvidenceValuesInputValidator()
    {
        RuleFor(v => v.Quantity).InclusiveBetween(1, EvidencePackage.MaxQuantity);
        RuleFor(v => v.PackagingCode).MaximumLength(EvidenceCustodyEvent.CodeMaxLength);
        RuleFor(v => v.SealNumber).MaximumLength(EvidencePackage.SealNumberMaxLength);
        RuleFor(v => v.CurrencyAmount).InclusiveBetween(0m, EvidencePackage.MaxCurrencyAmount)
            .PrecisionScale(20, EvidencePackage.CurrencyScale, ignoreTrailingZeros: true)
            .When(v => v.CurrencyAmount is not null);
        RuleFor(v => v.GrossWeight).GreaterThan(0m).LessThanOrEqualTo(EvidencePackage.MaxGrossWeight)
            .PrecisionScale(20, EvidencePackage.WeightScale, ignoreTrailingZeros: true)
            .When(v => v.GrossWeight is not null);
        RuleFor(v => v.WeightUnit).NotEmpty().When(v => v.GrossWeight is not null)
            .WithMessage("Give the weight's unit: g, kg, oz or lb.");
        RuleFor(v => v.WeightUnit).Must(u => EvidenceWeightUnits.Find(u) is not null).When(v => v.WeightUnit is not null)
            .WithMessage("The weight's unit is g, kg, oz or lb.");
        RuleFor(v => v.WeightUnit).Null().When(v => v.GrossWeight is null)
            .WithMessage("Give a weight with its unit, or neither.");
    }
}

/// <summary>
/// The rules every act's time and reason share (D8): not in the future (beyond the clock skew allowed), a reason of at most 500
/// characters, required for a late entry.
/// </summary>
internal static class EvidenceActRules
{
    public static void AddActRules<T>(this AbstractValidator<T> validator, Func<T, DateTime?> occurred, Func<T, string?> reason)
    {
        validator.RuleFor(x => reason(x)).MaximumLength(EvidenceCustodyEvent.ReasonMaxLength).OverridePropertyName("Reason");
        // Refused here, before an intake reserves a tag number, as the aggregate refuses it too.
        validator.RuleFor(x => occurred(x)).Must(at => EvidenceItemRules.OccurredUtc(at) is not { } utc || utc <= DateTime.UtcNow + EvidenceItem.AllowedClockSkew)
            .OverridePropertyName("OccurredAtUtc").WithMessage("It cannot have happened in the future.");
        validator.RuleFor(x => reason(x)).NotEmpty().OverridePropertyName("Reason")
            .When(x => EvidenceItemRules.OccurredUtc(occurred(x)) is { } at && DateTime.UtcNow - at > EvidenceItem.LateEntryAfter)
            .WithMessage("It is recorded more than 15 minutes after it happened: say why.");
    }
}

public sealed class TakeEvidenceInValidator : AbstractValidator<TakeEvidenceInCommand>
{
    public TakeEvidenceInValidator()
    {
        RuleFor(c => c.OwnerType).Must(InvolvementOwnerTypes.IsSupported).WithMessage("Take the item in from an incident, arrest or citation.");
        RuleFor(c => c.OwnerId).NotEmpty();
        RuleFor(c => c.EntryId).NotEmpty();
        RuleFor(c => c.CustodyReason).IsInEnum();
        RuleFor(c => c.CategoryCode).NotEmpty().MaximumLength(EvidenceCustodyEvent.CodeMaxLength);
        RuleFor(c => c.SeizureBasis).IsInEnum().When(c => c.SeizureBasis is not null);
        RuleFor(c => c.Values).NotNull().SetValidator(new EvidenceValuesInputValidator());
        RuleFor(c => c.PrePrintedTag).Must(t => EvidenceTags.NormalizePrePrinted(t) is not null).When(c => c.PrePrintedTag is not null)
            .WithMessage($"A tag is {EvidenceTags.MinLength} to {EvidenceTags.MaxLength} letters, digits and dashes.");
        RuleFor(c => c).Must(c => (c.DropOffLocationId is not null) != (c.CustodianUserId is not null))
            .OverridePropertyName(nameof(TakeEvidenceInCommand.DropOffLocationId))
            .WithMessage("Submit it into a temporary location or to a custodian: one of them.");
        RuleFor(c => c.Notes).MaximumLength(EvidenceItem.NotesMaxLength);
        this.AddActRules(c => c.OccurredAtUtc, c => c.Reason);
    }
}

public sealed class TakeEvidenceInHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserLookupService userNames,
    IUserDirectory directory,
    IAgencyRolePermissions roles,
    IUserRecordAccess userAccess,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<TakeEvidenceInCommand, EvidenceTakenIn>
{
    public async Task<EvidenceTakenIn> Handle(TakeEvidenceInCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, userNames, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);

        await EnsureReportAsync(request.OwnerType, request.OwnerId, cancellationToken);
        var entry = await db.PropertyInvolvements.AsNoTracking()
            .Include(x => x.DrugLines)
            .FirstOrDefaultAsync(x => x.Id == request.EntryId && x.OwnerType == request.OwnerType && x.OwnerId == request.OwnerId, cancellationToken)
            ?? throw new DomainException("evidence.entry.unknown", "That property entry is not on the report.");
        // D26: an unlink of the item's entries, or the delete of a report recording it, at the same moment conflicts with this
        // intake: both write the property item's token. Held first, then the report and the entry are checked again, so one that
        // saved before this read finds them gone here, and one after meets a changed token at its save.
        await EvidenceReportGuard.HoldPropertyItemsAsync(db, [entry.PropertyItemId], cancellationToken);
        await EnsureReportAsync(request.OwnerType, request.OwnerId, cancellationToken);
        if (!await db.PropertyInvolvements.AnyAsync(x => x.Id == entry.Id, cancellationToken))
            throw new DomainException("evidence.entry.unknown", "That property entry is not on the report.");
        var role = await PropertyReportRules.RoleValueAsync(db, entry.AgencyId, entry.RoleId, cancellationToken);
        if (PropertyInvolvementRoles.DescribesItemNotHeld(role))
            throw new DomainException("evidence.entry.role",
                "A stolen or lost entry describes an item the agency does not have: take it in through the entry that recovered, seized or found it.");
        if (await db.EvidenceItems.AnyAsync(i => i.AgencyId == agencyId && i.PropertyItemId == entry.PropertyItemId && i.Status != EvidenceStatus.Disposed,
                cancellationToken))
            throw new DomainException("evidence.already-held", "The agency already holds this item in evidence.");

        var copy = entry.Snapshot?.Copy() ?? await CurrentCopyAsync(entry.PropertyItemId, actor.UserId, cancellationToken);
        var category = await EvidenceItemRules.PicklistCodeAsync(db, agencyId, PicklistTypes.EvidenceCategory, request.CategoryCode,
            "evidence.category", "Choose the item's category from the agency's evidence categories.", cancellationToken);
        var mapping = EvidenceCategoryClasses.FromSetting(settings.Effective(ConfigurationKeys.EvidenceCategoryClasses));
        var retentionClass = EvidenceRetentionClasses.AtIntake(EvidenceCategoryClasses.ClassOf(mapping, category), copy.PropertyDescriptionCode,
            hasFirearmFields: copy.GunTypeCode is not null || copy.GunMakeCode is not null || copy.Caliber is not null || copy.BarrelLength is not null,
            hasDrugLines: entry.DrugLines.Count > 0);
        var stateRules = EvidenceStateRules.For(settings.State, await RecordedStolenAsync(agencyId, entry.PropertyItemId, cancellationToken));
        var classification = new EvidenceClassification(request.CustodyReason, category, retentionClass, request.SeizureBasis, request.IsFromPawnshop);
        var values = request.Values.ToPackage();
        if (values.PackagingCode is not null)
            values = values with
            {
                PackagingCode = await EvidenceItemRules.PicklistCodeAsync(db, agencyId, PicklistTypes.EvidencePackaging, values.PackagingCode,
                    "evidence.packaging", "Choose the packaging from the agency's list.", cancellationToken),
            };

        var people = new EvidencePeople(db, directory, roles, userAccess, agencyId);
        EvidenceStorageLocation? dropLocker = null;
        EvidenceDropOff dropOff;
        if (request.DropOffLocationId is { } lockerId)
        {
            (dropLocker, var place) = await EvidenceItemRules.PlaceAsync(db, agencyId, lockerId, cancellationToken);
            dropOff = EvidenceDropOff.IntoLocation(place);
        }
        else
        {
            var custodian = await people.NamedAsync(request.CustodianUserId!.Value, EvidenceNamedRole.Custodian, actor.UserId, cancellationToken);
            await people.EnsureCanSeeAsync(custodian, EvidenceNamedRole.Custodian, request.OwnerId, cancellationToken);
            dropOff = EvidenceDropOff.ToCustodian(custodian);
        }

        var witnessClasses = EvidenceIntakeWitness.FromSetting(settings.Effective(ConfigurationKeys.EvidenceIntakeWitness));
        if (request.WitnessUserId is null && witnessClasses.Contains(retentionClass))
            throw new DomainException("evidence.witness.required",
                $"The agency has {EvidenceRetentionClasses.Label(retentionClass).ToLowerInvariant()} submitted before a witness: name the second person present.");
        var witness = request.WitnessUserId is { } witnessId
            ? await people.NamedAsync(witnessId, EvidenceNamedRole.Witness, actor.UserId, cancellationToken)
            : null;
        if (witness is not null)
            await people.EnsureCanSeeAsync(witness, EvidenceNamedRole.Witness, request.OwnerId, cancellationToken);

        var now = DateTime.UtcNow;
        var act = new EvidenceAct(actor, now, EvidenceItemRules.OccurredUtc(request.OccurredAtUtc), request.Reason);
        // Checked before a tag number is reserved: a refusal then spends none.
        EvidenceClassification.Checked(classification, stateRules);
        EvidencePackage.Checked(values, retentionClass);
        EvidenceItem.CheckDropOff(dropOff);

        var source = EvidenceTagSources.FromSetting(settings.Effective(ConfigurationKeys.EvidenceTagSource));
        string tag;
        if (source == EvidenceTagSources.PrePrinted)
            tag = request.PrePrintedTag is null
                ? throw new DomainException("evidence.tag.required", "Scan or type the number on the bag: the agency uses pre-numbered bags.")
                : await EvidenceTagNumbers.CheckPrePrintedAsync(db, agencyId, request.PrePrintedTag, cancellationToken);
        else if (request.PrePrintedTag is not null)
            throw new DomainException("evidence.tag.generated", "The agency numbers its evidence tags: leave the tag out and the next number is given.");
        else
            tag = await EvidenceTagNumbers.NextGeneratedAsync(db, tenant, timeZones, settings.Effective(ConfigurationKeys.EvidenceTagFormat),
                now, cancellationToken);

        var (item, submitted) = EvidenceItem.TakeIn(
            new EvidenceIntake(tenant.GetJurisdictionId(), agencyId, tag, entry.PropertyItemId, request.OwnerType, request.OwnerId, entry.ItemNumber,
                copy, classification, stateRules, values, request.Notes),
            dropOff, witness, act);
        db.EvidenceItems.Add(item);
        db.EvidenceCustodyEvents.Add(submitted);
        if (dropLocker is not null)
            db.TouchConcurrencyToken(dropLocker);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Another intake took the tag, or the item, at the same moment (the unique indexes on tag and active item).
            db.DetachAllTracked();
            if (await EvidenceTagNumbers.IsUsedAsync(db, agencyId, tag, cancellationToken))
                throw new DomainException("evidence.tag-used", "That tag was used by another item at the same moment. Submit it again.", ex);
            if (await db.EvidenceItems.AnyAsync(i => i.AgencyId == agencyId && i.PropertyItemId == entry.PropertyItemId && i.Status != EvidenceStatus.Disposed,
                    cancellationToken))
                throw new DomainException("evidence.already-held", "The agency already holds this item in evidence.", ex);
            throw;
        }
        return new EvidenceTakenIn(item.Id, item.TagNumber, submitted.Id, item.Version);
    }

    /// <summary>
    /// The report: one the caller may read (its type and the visibility filters, restrictions included), of the agency, not voided
    /// (D2). A restricted report takes items in like any other (PR 3c): its items are seen by those who qualify for it and by
    /// custodians, the submitter among the first (D24).
    /// </summary>
    private async Task EnsureReportAsync(string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        RecordStatus? status = null;
        if (db.Access.CanReadOwner(ownerType))
            status = ownerType switch
            {
                InvolvementOwnerTypes.Incident => await db.Incidents.AsNoTracking().Where(x => x.Id == ownerId).Select(x => (RecordStatus?)x.Status)
                    .FirstOrDefaultAsync(cancellationToken),
                InvolvementOwnerTypes.Arrest => await db.Arrests.AsNoTracking().Where(x => x.Id == ownerId).Select(x => (RecordStatus?)x.Status)
                    .FirstOrDefaultAsync(cancellationToken),
                InvolvementOwnerTypes.Citation => await db.Citations.AsNoTracking().Where(x => x.Id == ownerId).Select(x => (RecordStatus?)x.Status)
                    .FirstOrDefaultAsync(cancellationToken),
                _ => null,
            };
        if (status is null)
            throw new InvalidOperationException($"{ownerType} record not found.");
        if (status == RecordStatus.Voided)
            throw new DomainException("evidence.report.voided", "The report is voided: it takes no item into evidence.");
    }

    /// <summary>The item as it is now, for a report entry that keeps no copy of its own.</summary>
    private async Task<ReportPropertySnapshot> CurrentCopyAsync(Guid propertyItemId, Guid userId, CancellationToken cancellationToken)
    {
        var item = await db.PropertyItems.AsNoTracking().FirstOrDefaultAsync(p => p.Id == propertyItemId, cancellationToken)
            ?? throw new InvalidOperationException("Property item not found.");
        return ReportPropertySnapshot.Of(item, userId);
    }

    /// <summary>Whether any of the agency's reports records the property item as stolen (D2, D18's pawnshop flag).</summary>
    private Task<bool> RecordedStolenAsync(Guid agencyId, Guid propertyItemId, CancellationToken cancellationToken)
    {
        var stolenRoles = db.PicklistItems
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.PropertyInvolvementRole && p.Value == NibrsCodes.LossStolen)
            .Select(p => p.Id);
        return db.PropertyInvolvements.AnyAsync(x => x.AgencyId == agencyId && x.PropertyItemId == propertyItemId && stolenRoles.Contains(x.RoleId),
            cancellationToken);
    }
}
