using FluentValidation.Results;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs.Commands;

/// <summary>
/// Adds a victim to an incident (<paramref name="VictimId"/> null) or changes one. When a person
/// from the name index is linked, blank age, sex, race and ethnicity are copied from the name
/// record (age as of the incident date); what the officer entered is kept. Returns the victim id.
/// <paramref name="OpenedNameId"/> is the name the victim was linked to when the form was opened;
/// when given, the save is refused if the link has since moved to someone else (see
/// <see cref="IncidentNibrsSupport.EnsureLinkUnchangedAsync"/>). Linking a name, or moving the link, needs
/// name.read (<see cref="IncidentNibrsSupport.EnsureMayLinkAsync"/>). <paramref name="ExpectedVersion"/> is the incident's
/// version the victim was read with (<c>IncidentVictimDto.IncidentVersion</c>): a change to a victim saved over a newer
/// one is refused as stale, as after a victim's pseudonym is withdrawn (roadmap 1.27 follow-up); null is not checked.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SaveIncidentVictimCommand(
    Guid IncidentId,
    Guid? VictimId,
    IncidentVictimDetails Details,
    Guid? OpenedNameId = null,
    Guid? ExpectedVersion = null) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class SaveIncidentVictimValidator : AbstractValidator<SaveIncidentVictimCommand>
{
    public SaveIncidentVictimValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.Details).NotNull();
        RuleFor(x => x.Details.VictimType)
            .Must(NibrsCodes.VictimType.Contains).WithMessage("Choose the type of victim.")
            .When(x => x.Details is not null);
        When(x => x.Details is not null, () =>
        {
            RuleFor(x => x.Details.OffenseCodes).Must(NibrsListShape.HasNoNull).WithMessage(NibrsListShape.Message);
            RuleFor(x => x.Details.Circumstances).Must(NibrsListShape.HasNoNull).WithMessage(NibrsListShape.Message);
            RuleFor(x => x.Details.Injuries).Must(NibrsListShape.HasNoNull).WithMessage(NibrsListShape.Message);
            RuleFor(x => x.Details.Relationships).Must(NibrsListShape.HasNoNull).WithMessage(NibrsListShape.Message);
            RuleForEach(x => x.Details.Relationships).Must(r => r is null || !string.IsNullOrWhiteSpace(r.Code))
                .WithMessage("Choose the victim's relationship to the offender (DE 35).");
        });
    }
}

public sealed class SaveIncidentVictimHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context,
    ICurrentUserContext currentUser) : IRequestHandler<SaveIncidentVictimCommand, Guid>
{
    public async Task<Guid> Handle(SaveIncidentVictimCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        var details = request.Details.NameId == Guid.Empty ? request.Details with { NameId = null } : request.Details;
        var existing = request.VictimId is { } existingId ? incident.Victims.FirstOrDefault(v => v.Id == existingId) : null;
        // A victim the request names that is not on the incident is refused as the domain refuses it (the lock first,
        // then nibrs.victim.not-found) before any name is checked or read.
        if (request.VictimId is { } named && named != Guid.Empty && existing is null)
            incident.UpdateVictim(named, details, context);
        // A form read before the incident moved on (a victim's pseudonym withdrawn) is refused before anything it sends is
        // weighed: its screened copy and its missing name id would otherwise be saved over the victim (roadmap 1.27 follow-up).
        if (existing is not null)
            incident.EnsureSegmentVersion(request.ExpectedVersion, context);
        var stored = existing?.Details;
        // A victim with a pseudonym the screen hid from this caller came with no name id (roadmap 1.27): none sent back keeps
        // the link, and any other is refused alike, the right one included, so a guess is never confirmed.
        var opened = request.OpenedNameId;
        if (existing?.NameId is { } linked && await ScreenPseudonyms.HidesPersonAsync(db, currentUser, [incident.Id], linked, cancellationToken))
        {
            if (details.NameId is not null)
                throw new ValidationException([new ValidationFailure($"{nameof(request.Details)}.{nameof(IncidentVictimDetails.NameId)}", PseudonymScreens.LinkWithheldMessage)]);
            (details, opened) = (details with { NameId = linked }, linked);
        }
        if (existing is not null)
            await IncidentNibrsSupport.EnsureLinkUnchangedAsync(db, incident, existing.NameId, opened, $"Victim {existing.SequenceLabel}", cancellationToken);
        var fromName = await IncidentNibrsSupport.EnsureMayLinkAsync(db, incident, details.NameId, existing?.NameId, cancellationToken);
        details = await IncidentNibrsSupport.PrefillAsync(db, incident, details, cancellationToken, stored, fromName);

        Guid id;
        if (request.VictimId is { } victimId && victimId != Guid.Empty)
        {
            incident.UpdateVictim(victimId, details, context);
            id = victimId;
        }
        else
        {
            id = incident.AddVictim(details, context).Id;
        }

        await db.SaveChangesAsync(cancellationToken);
        return id;
    }
}

[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record RemoveIncidentVictimCommand(Guid IncidentId, Guid VictimId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class RemoveIncidentVictimValidator : AbstractValidator<RemoveIncidentVictimCommand>
{
    public RemoveIncidentVictimValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.VictimId).NotEmpty();
    }
}

public sealed class RemoveIncidentVictimHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<RemoveIncidentVictimCommand>
{
    public async Task Handle(RemoveIncidentVictimCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        incident.RemoveVictim(request.VictimId, context);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Adds a numbered offender (<paramref name="OffenderId"/> null) or changes one. A linked name's
/// age, sex, race and ethnicity fill blank fields, as for victims. Returns the offender id.
/// <paramref name="OpenedNameId"/> and <paramref name="ExpectedVersion"/> work as for <see cref="SaveIncidentVictimCommand"/>.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SaveIncidentOffenderCommand(
    Guid IncidentId,
    Guid? OffenderId,
    IncidentOffenderDetails Details,
    Guid? OpenedNameId = null,
    Guid? ExpectedVersion = null) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class SaveIncidentOffenderValidator : AbstractValidator<SaveIncidentOffenderCommand>
{
    public SaveIncidentOffenderValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.Details).NotNull();
    }
}

public sealed class SaveIncidentOffenderHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context,
    ICurrentUserContext currentUser) : IRequestHandler<SaveIncidentOffenderCommand, Guid>
{
    public async Task<Guid> Handle(SaveIncidentOffenderCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        var details = request.Details.NameId == Guid.Empty ? request.Details with { NameId = null } : request.Details;
        var existing = request.OffenderId is { } existingId ? incident.Offenders.FirstOrDefault(o => o.Id == existingId) : null;
        // As for a victim: an offender not on the incident is refused before any name is checked or read.
        if (request.OffenderId is { } named && named != Guid.Empty && existing is null)
            incident.UpdateOffender(named, details, context);
        // As for a victim: a form read before the incident moved on is refused first (roadmap 1.27 follow-up).
        if (existing is not null)
            incident.EnsureSegmentVersion(request.ExpectedVersion, context);
        var stored = existing?.Details;
        // As for a victim (roadmap 1.27): no name id sent back for a person the screen hid keeps the link; any other is refused.
        var opened = request.OpenedNameId;
        if (existing?.NameId is { } linked && await ScreenPseudonyms.HidesPersonAsync(db, currentUser, [incident.Id], linked, cancellationToken))
        {
            if (details.NameId is not null)
                throw new ValidationException([new ValidationFailure($"{nameof(request.Details)}.{nameof(IncidentOffenderDetails.NameId)}", PseudonymScreens.LinkWithheldMessage)]);
            (details, opened) = (details with { NameId = linked }, linked);
        }
        if (existing is not null)
            await IncidentNibrsSupport.EnsureLinkUnchangedAsync(db, incident, existing.NameId, opened, $"Offender {existing.SequenceLabel}", cancellationToken);
        var fromName = await IncidentNibrsSupport.EnsureMayLinkAsync(db, incident, details.NameId, existing?.NameId, cancellationToken);
        details = await IncidentNibrsSupport.PrefillAsync(db, incident, details, cancellationToken, stored, fromName);

        Guid id;
        if (request.OffenderId is { } offenderId && offenderId != Guid.Empty)
        {
            incident.UpdateOffender(offenderId, details, context);
            id = offenderId;
        }
        else
        {
            id = incident.AddOffender(details, context).Id;
        }

        await db.SaveChangesAsync(cancellationToken);
        return id;
    }
}

/// <summary>Records that nothing is known about the offenders: the single offender 00.</summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record AddUnknownOffenderCommand(Guid IncidentId) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class AddUnknownOffenderValidator : AbstractValidator<AddUnknownOffenderCommand>
{
    public AddUnknownOffenderValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

public sealed class AddUnknownOffenderHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<AddUnknownOffenderCommand, Guid>
{
    public async Task<Guid> Handle(AddUnknownOffenderCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        var offender = incident.AddUnknownOffender(context);
        await db.SaveChangesAsync(cancellationToken);
        return offender.Id;
    }
}

/// <summary>Removes an offender and every victim's relationship to them.</summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record RemoveIncidentOffenderCommand(Guid IncidentId, Guid OffenderId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class RemoveIncidentOffenderValidator : AbstractValidator<RemoveIncidentOffenderCommand>
{
    public RemoveIncidentOffenderValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.OffenderId).NotEmpty();
    }
}

public sealed class RemoveIncidentOffenderHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<RemoveIncidentOffenderCommand>
{
    public async Task Handle(RemoveIncidentOffenderCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        incident.RemoveOffender(request.OffenderId, context);
        await db.SaveChangesAsync(cancellationToken);
    }
}
