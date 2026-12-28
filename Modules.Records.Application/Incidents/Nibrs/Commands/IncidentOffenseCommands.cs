using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs.Commands;

/// <summary>
/// Adds a NIBRS offense to an incident (<paramref name="OffenseId"/> null) or changes one,
/// reclassifying it when the code differs. Required fields may be left blank; the incident's
/// NIBRS check lists them. Returns the offense id. <paramref name="ExpectedVersion"/> is the incident's version the offense was
/// read with (<c>IncidentOffenseDto.IncidentVersion</c>), as for a victim: a change saved over a newer one is refused as stale,
/// as after an untouched answer on it followed a later entry (roadmap 4.13, entry by type, E13); null is not checked.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SaveIncidentOffenseCommand(
    Guid IncidentId,
    Guid? OffenseId,
    string OffenseCode,
    IncidentOffenseDetails Details,
    Guid? ExpectedVersion = null) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class SaveIncidentOffenseValidator : AbstractValidator<SaveIncidentOffenseCommand>
{
    public SaveIncidentOffenseValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.OffenseCode).NotEmpty().WithMessage("Choose the NIBRS offense.")
            .Must(NibrsOffenses.IsKnown).WithMessage("Choose a current NIBRS offense code.");
        RuleFor(x => x.Details).NotNull();
        // The page's controls send no empty entry; a client of the HTTP API could, and the domain reads every one.
        When(x => x.Details is not null, () =>
        {
            RuleFor(x => x.Details.OffenderSuspectedOfUsing).Must(NibrsListShape.HasNoNull).WithMessage(NibrsListShape.Message);
            RuleFor(x => x.Details.BiasMotivations).Must(NibrsListShape.HasNoNull).WithMessage(NibrsListShape.Message);
            RuleFor(x => x.Details.CriminalActivities).Must(NibrsListShape.HasNoNull).WithMessage(NibrsListShape.Message);
            RuleFor(x => x.Details.Weapons).Must(NibrsListShape.HasNoNull).WithMessage(NibrsListShape.Message);
        });
    }
}

/// <summary>
/// A list a NIBRS request carries is there (left out, it is empty) and holds no null entry: the domain reads each one.
/// </summary>
internal static class NibrsListShape
{
    public const string Message = "Leave out an empty list entry.";

    public static bool HasNoNull<T>(IReadOnlyList<T>? list) where T : class => list is not null && list.All(item => item is not null);

    /// <summary>A list of codes that may be left out (null clears it), but whose entries are each a code.</summary>
    public static bool NoBlankEntry(IReadOnlyList<string>? codes) => codes is null || codes.All(c => !string.IsNullOrWhiteSpace(c));
}

public sealed class SaveIncidentOffenseHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<SaveIncidentOffenseCommand, Guid>
{
    public async Task<Guid> Handle(SaveIncidentOffenseCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);

        Guid id;
        if (request.OffenseId is { } offenseId && offenseId != Guid.Empty)
        {
            // One the incident does not have is refused below, as without a version.
            if (incident.Offenses.Any(o => o.Id == offenseId))
                incident.EnsureSegmentVersion(request.ExpectedVersion, context);
            incident.UpdateOffense(offenseId, request.OffenseCode, request.Details, context);
            id = offenseId;
        }
        else
        {
            id = incident.AddOffense(request.OffenseCode, request.Details, context).Id;
        }

        await db.SaveChangesAsync(cancellationToken);
        return id;
    }
}

/// <summary>Removes a NIBRS offense from an incident and disconnects its victims.</summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record RemoveIncidentOffenseCommand(Guid IncidentId, Guid OffenseId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class RemoveIncidentOffenseValidator : AbstractValidator<RemoveIncidentOffenseCommand>
{
    public RemoveIncidentOffenseValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.OffenseId).NotEmpty();
    }
}

public sealed class RemoveIncidentOffenseHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<RemoveIncidentOffenseCommand>
{
    public async Task Handle(RemoveIncidentOffenseCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        incident.RemoveOffense(request.OffenseId, context);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Sets an offense's property answer (roadmap 1.10N, D8, D10 and D16): <paramref name="PropertyLoss"/> 1 = None (nothing
/// was taken, damaged or seized), 8 = Unknown, or null to clear it; for a 35A answered None,
/// <paramref name="DrugTypesNotSeized"/>, the drug types that were not seized (up to three DE 20 codes), replacing both:
/// null or none clears them, so every caller states them (there is no default). Its own command rather than a field of
/// the offense save, so an editor that does not know the answer cannot clear it by saving the offense. Under the
/// incident's lock and lifecycle rules, and the review freeze, as every segment edit.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SetOffensePropertyLossCommand(
    Guid IncidentId, Guid OffenseId, string? PropertyLoss, IReadOnlyList<string>? DrugTypesNotSeized,
    // The version of the report the answer was read with (4.13 PR 9b), as for the offense's own save: a drug type entered beside an
    // answer of None sends the None again, which an untouched filled-in answer may have followed away from since.
    Guid? ExpectedVersion = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class SetOffensePropertyLossValidator : AbstractValidator<SetOffensePropertyLossCommand>
{
    public SetOffensePropertyLossValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.OffenseId).NotEmpty();
        RuleFor(x => x.PropertyLoss)
            .Must(loss => string.IsNullOrWhiteSpace(loss) || loss.Trim() is NibrsCodes.LossNone or NibrsCodes.LossUnknown)
            .WithMessage("Answer 1 = None or 8 = Unknown, or clear the answer.");

        // D10: the shape of the drug types not seized. Whether the offense is a 35A is the incident's to say.
        RuleFor(x => x.DrugTypesNotSeized)
            .Must(NibrsListShape.NoBlankEntry).WithMessage(NibrsListShape.Message)
            .Must(drugs => Codes(drugs).Count <= NibrsPropertyDrugs.MaxReported)
            .WithMessage($"Give at most {NibrsPropertyDrugs.MaxReported} drug types that were not seized.")
            .Must(drugs => Codes(drugs).All(c => NibrsCodes.DrugType.Contains(c)))
            .WithMessage("Each drug type is a NIBRS code, A to P, U or X (DE 20).")
            .Must(drugs => Codes(drugs).Distinct(StringComparer.Ordinal).Count() == Codes(drugs).Count)
            .WithMessage("Give each drug type once (error 306).")
            .Must(drugs => !Codes(drugs).Contains(NibrsCodes.DrugOverThreeTypes) || Codes(drugs).Count == NibrsPropertyDrugs.MaxReported)
            .WithMessage("X = Over 3 Drug Types goes with the two most important drug types (error 362).");
        RuleFor(x => x.DrugTypesNotSeized)
            .Must((command, drugs) => Codes(drugs).Count == 0 || command.PropertyLoss?.Trim() == NibrsCodes.LossNone)
            .WithMessage("Drug types that were not seized go with the answer 1 = None.");
    }

    private static List<string> Codes(IReadOnlyList<string>? drugs) =>
        (drugs ?? []).Select(c => c?.Trim().ToUpperInvariant()).Where(c => !string.IsNullOrEmpty(c)).Select(c => c!).ToList();
}

public sealed class SetOffensePropertyLossHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<SetOffensePropertyLossCommand>
{
    public async Task Handle(SetOffensePropertyLossCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        // One the incident does not have is refused below, as without a version.
        if (incident.Offenses.Any(o => o.Id == request.OffenseId))
            incident.EnsureSegmentVersion(request.ExpectedVersion, context);
        incident.SetOffensePropertyLoss(request.OffenseId, request.PropertyLoss, request.DrugTypesNotSeized, context);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Chooses the drug types an incident reports first when more than three drug entries were seized (roadmap 1.10N, D7 and
/// D16): up to two DE 20 codes, A to P or U, in the order they are reported, or none to follow the agency's order
/// (<see cref="ConfigurationKeys.NibrsDrugPriority"/>). The FBI leaves "the two most important" to the agency, by
/// quantity, value and deadliness, which no fixed order can weigh, so the records clerk decides for the incident at hand.
/// Under the incident's lock and lifecycle rules, and the review freeze, as every segment edit.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SetIncidentDrugPriorityCommand(Guid IncidentId, IReadOnlyList<string>? DrugTypes) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class SetIncidentDrugPriorityValidator : AbstractValidator<SetIncidentDrugPriorityCommand>
{
    public SetIncidentDrugPriorityValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.DrugTypes)
            .Must(NibrsListShape.NoBlankEntry).WithMessage(NibrsListShape.Message)
            .Must(drugs => Codes(drugs).Count <= NibrsDrugPriorities.MaxIncidentChoice)
            .WithMessage($"Choose at most {NibrsDrugPriorities.MaxIncidentChoice} drug types to report first.")
            .Must(drugs => Codes(drugs).All(c => NibrsDrugPriorities.ReportableCodes.Contains(c)))
            .WithMessage("Each drug type is a NIBRS code, A to P or U (DE 20). X = Over 3 Drug Types is reported by itself.")
            .Must(drugs => Codes(drugs).Distinct(StringComparer.Ordinal).Count() == Codes(drugs).Count)
            .WithMessage("Choose two different drug types.");
    }

    private static List<string> Codes(IReadOnlyList<string>? drugs) =>
        (drugs ?? []).Select(c => c?.Trim().ToUpperInvariant()).Where(c => !string.IsNullOrEmpty(c)).Select(c => c!).ToList();
}

public sealed class SetIncidentDrugPriorityHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<SetIncidentDrugPriorityCommand>
{
    public async Task Handle(SetIncidentDrugPriorityCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        incident.SetNibrsDrugPriority(request.DrugTypes, context);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Adds an offense for each charge linked to the incident whose Texas UCR mapping names exactly
/// one Group A code that is not reported yet, with every other field blank for the officer to
/// complete. Charges with several candidate codes, a conditional mapping or no Group A code are
/// left for the officer to classify. Returns the codes added.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record AddOffensesFromChargesCommand(Guid IncidentId) : IRequest<IReadOnlyList<string>>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class AddOffensesFromChargesValidator : AbstractValidator<AddOffensesFromChargesCommand>
{
    public AddOffensesFromChargesValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

public sealed class AddOffensesFromChargesHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<AddOffensesFromChargesCommand, IReadOnlyList<string>>
{
    public async Task<IReadOnlyList<string>> Handle(AddOffensesFromChargesCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        var charges = await IncidentNibrsCharges.LinkedAsync(db, incident.Id, cancellationToken);

        var reported = incident.Offenses.Select(o => o.OffenseCode).ToHashSet();
        var added = new List<string>();

        foreach (var code in charges.Select(c => c.SingleGroupACode).OfType<string>().Distinct())
        {
            if (reported.Contains(code) || incident.Offenses.Count >= IncidentOffense.MaxPerIncident)
                continue;

            incident.AddOffense(code, new IncidentOffenseDetails(), context);
            reported.Add(code);
            added.Add(code);
        }

        if (added.Count > 0)
            await db.SaveChangesAsync(cancellationToken);

        return added;
    }
}
