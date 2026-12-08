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
/// NIBRS check lists them. Returns the offense id.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SaveIncidentOffenseCommand(
    Guid IncidentId,
    Guid? OffenseId,
    string OffenseCode,
    IncidentOffenseDetails Details) : IRequest<Guid>, ITargetsRecords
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
/// Sets an offense's property answer (roadmap 1.10N, D8 and D16): <paramref name="PropertyLoss"/> 1 = None (nothing was
/// taken, damaged or seized), 8 = Unknown, or null to clear it. Its own command rather than a field of the offense save,
/// so an editor that does not know the answer cannot clear it by saving the offense. Under the incident's lock and
/// lifecycle rules, and the review freeze, as every segment edit.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SetOffensePropertyLossCommand(Guid IncidentId, Guid OffenseId, string? PropertyLoss) : IRequest, ITargetsRecords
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
    }
}

public sealed class SetOffensePropertyLossHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<SetOffensePropertyLossCommand>
{
    public async Task Handle(SetOffensePropertyLossCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        incident.SetOffensePropertyLoss(request.OffenseId, request.PropertyLoss, context);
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
