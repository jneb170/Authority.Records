using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations.PremiseNotes;

/// <summary>
/// Writes a hazard note on a place for the caller's agency: a dog, a gate code, a history of weapons (roadmap 1.12, D17). Its own record,
/// owned by the agency, so it needs no lock on the shared location. Returns the note's id.
/// </summary>
/// <param name="CategoryCode">The value of an active item of the agency's <see cref="PicklistTypes.PremiseHazard"/> list.</param>
/// <param name="SourceType">Where it was learned, one of <see cref="PremiseNoteSources"/>; one learned from a report names it, and only such a one.</param>
[RequiresPermission(Permissions.LocationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Location, SubjectKey = nameof(LocationId))]
public sealed record WritePremiseNoteCommand(
    Guid LocationId,
    string CategoryCode,
    // Free text, a gate code included: only that it was given is recorded.
    [property: AuditRedact(AuditMask.Omit)] string? Remarks,
    string SourceType,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null) : IRequest<Guid>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(WritePremiseNoteCommand)} {{ LocationId = {LocationId}, CategoryCode = {CategoryCode} }}";
}

public sealed class WritePremiseNoteCommandValidator : AbstractValidator<WritePremiseNoteCommand>
{
    public WritePremiseNoteCommandValidator()
    {
        RuleFor(x => x.LocationId).NotEmpty();
        RuleFor(x => x.CategoryCode).NotEmpty().MaximumLength(PremiseNote.CategoryCodeMaxLength);
        RuleFor(x => x.Remarks).MaximumLength(PremiseNote.RemarksMaxLength);
        RuleFor(x => x.SourceType)
            .Must(source => PremiseNoteSources.Find(source) is not null)
            .WithMessage($"Where the note was learned must be one of: {string.Join(", ", PremiseNoteSources.All)}.");
        VehicleSourceRules.Apply(this, x => x.SourceOwnerType, x => x.SourceOwnerId);
        RuleFor(x => x.SourceOwnerId)
            .Null()
            .When(x => PremiseNoteSources.Find(x.SourceType) != PremiseNoteSources.Report)
            .WithMessage("Only a note learned from a report names one.");
        // So a note from a report that names none is one whose report a court order removed (PremiseNoteSeals).
        RuleFor(x => x.SourceOwnerId)
            .NotNull()
            .When(x => PremiseNoteSources.Find(x.SourceType) == PremiseNoteSources.Report)
            .WithMessage("Name the report the note was learned from.");
    }
}

/// <summary>
/// Says what a hazard note says now, by somebody who has looked at it (roadmap 1.12, D17): sent back as it was, it is reviewed; otherwise it is
/// changed, which reviews it too. Either way its next review is due <see cref="ConfigurationKeys.PremiseNoteReviewMonths"/> from today, and
/// one that had gone out of view is shown again. Where it was learned stays as it was written.
/// </summary>
/// <param name="ExpectedVersion">The version of the note as the caller was shown it.</param>
[RequiresPermission(Permissions.LocationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Location, SubjectKey = nameof(LocationId))]
public sealed record ChangePremiseNoteCommand(
    Guid LocationId,
    Guid NoteId,
    string CategoryCode,
    [property: AuditRedact(AuditMask.Omit)] string? Remarks,
    Guid? ExpectedVersion) : IRequest
{
    public override string ToString() => $"{nameof(ChangePremiseNoteCommand)} {{ LocationId = {LocationId}, NoteId = {NoteId}, CategoryCode = {CategoryCode} }}";
}

public sealed class ChangePremiseNoteCommandValidator : AbstractValidator<ChangePremiseNoteCommand>
{
    public ChangePremiseNoteCommandValidator()
    {
        RuleFor(x => x.LocationId).NotEmpty();
        RuleFor(x => x.NoteId).NotEmpty();
        RuleFor(x => x.CategoryCode).NotEmpty().MaximumLength(PremiseNote.CategoryCodeMaxLength);
        // One that hides a name was shown with a mark in its place, which can make it longer than what is stored.
        RuleFor(x => x.Remarks)
            .Must(remarks => LocationFieldRules.LengthSent(remarks) <= PremiseNote.RemarksMaxLength)
            .WithMessage($"The remarks cannot be longer than {PremiseNote.RemarksMaxLength} characters.");
        RuleFor(x => x.ExpectedVersion).NotEmpty().WithMessage("Send the version of the note you were shown.");
    }
}

/// <summary>
/// Takes a hazard note that no longer holds out of view, with a reason (roadmap 1.12, D17). It is kept: what officers were told of a place can matter later.
/// </summary>
/// <param name="ExpectedVersion">The version of the note as the caller was shown it: nobody takes a warning out of view that they have not read.</param>
[RequiresPermission(Permissions.LocationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Location, SubjectKey = nameof(LocationId))]
public sealed record RemovePremiseNoteCommand(
    Guid LocationId,
    Guid NoteId,
    [property: AuditRedact(AuditMask.Omit)] string Reason,
    Guid? ExpectedVersion) : IRequest
{
    public override string ToString() => $"{nameof(RemovePremiseNoteCommand)} {{ LocationId = {LocationId}, NoteId = {NoteId} }}";
}

public sealed class RemovePremiseNoteCommandValidator : AbstractValidator<RemovePremiseNoteCommand>
{
    public RemovePremiseNoteCommandValidator()
    {
        RuleFor(x => x.LocationId).NotEmpty();
        RuleFor(x => x.NoteId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(PremiseNote.RemovedReasonMaxLength);
        RuleFor(x => x.ExpectedVersion).NotEmpty().WithMessage("Send the version of the note you were shown.");
    }
}

public sealed class PremiseNoteHandlers :
    IRequestHandler<WritePremiseNoteCommand, Guid>,
    IRequestHandler<ChangePremiseNoteCommand>,
    IRequestHandler<RemovePremiseNoteCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyWallClock _clock;

    public PremiseNoteHandlers(IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IAgencyWallClock clock)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<Guid> Handle(WritePremiseNoteCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        await EnsureLocationAsync(request.LocationId, cancellationToken);
        var category = await CategoryAsync(request.CategoryCode, cancellationToken);
        var source = VehicleCommandSupport.Source(request.SourceOwnerType, request.SourceOwnerId);
        await VehicleRules.EnsureSourceAsync(_db, source, cancellationToken);

        var note = new PremiseNote(
            jurisdictionId, _tenantProvider.GetAgencyId(), request.LocationId, category, request.Remarks, request.SourceType, source,
            await NextReviewAsync(cancellationToken), _tenantProvider.GetUserId());
        _db.PremiseNotes.Add(note);
        await _db.SaveChangesAsync(cancellationToken);
        return note.Id;
    }

    public async Task Handle(ChangePremiseNoteCommand request, CancellationToken cancellationToken)
    {
        var (note, words) = await NoteReadAsync(request.LocationId, request.NoteId, request.ExpectedVersion, cancellationToken);

        // A kind the agency has since taken off its list stays on a note that is reviewed as it is.
        var category = string.Equals(request.CategoryCode.Trim(), note.CategoryCode, StringComparison.Ordinal)
            ? note.CategoryCode
            : await CategoryAsync(request.CategoryCode, cancellationToken);
        var remarks = words.TextToSave(note.LocationId, note.Remarks, request.Remarks, nameof(request.Remarks));

        note.Review(category, remarks, await NextReviewAsync(cancellationToken), _tenantProvider.GetUserId());
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(RemovePremiseNoteCommand request, CancellationToken cancellationToken)
    {
        var (note, _) = await NoteReadAsync(request.LocationId, request.NoteId, request.ExpectedVersion, cancellationToken);
        note.Remove(request.Reason, _tenantProvider.GetUserId());
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The caller's agency's note, by the agency filter, on a location that is there, as long as it still says what they were shown; with what hides a
    /// protected person's name in it from them (roadmap 1.27), since they were shown it, and send it back, without that name. One learned from a
    /// report that a court closed to the caller is not on the list they are given, so it is not found either (3.3 D25).
    /// </summary>
    private async Task<(PremiseNote Note, PlaceWords Words)> NoteReadAsync(
        Guid locationId, Guid noteId, Guid? expectedVersion, CancellationToken cancellationToken)
    {
        await EnsureLocationAsync(locationId, cancellationToken);
        var note = await _db.PremiseNotes
            .WhereReportNotClosedTo(_db)
            .FirstOrDefaultAsync(n => n.Id == noteId && n.LocationId == locationId, cancellationToken)
            ?? throw new InvalidOperationException("Hazard note not found.");
        var words = await ScreenPseudonyms.ForPlacesAsync(_db, _currentUser, [PlaceTyped.Saying(locationId, note.Remarks ?? "")], cancellationToken);
        PremiseNote.EnsureVersion(words.VersionOf(locationId, note.ContentVersion, note.Remarks), expectedVersion);
        return (note, words);
    }

    private async Task EnsureLocationAsync(Guid locationId, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        if (!await _db.Locations.AsNoTracking().AnyAsync(l => l.Id == locationId && l.JurisdictionId == jurisdictionId, cancellationToken))
            throw new InvalidOperationException("Location record not found.");
    }

    /// <summary>An active kind of hazard of the caller's agency's own list.</summary>
    private async Task<string> CategoryAsync(string code, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        var value = code.Trim();
        return await _db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.PremiseHazard && p.IsActive && p.Value == value)
            .Select(p => p.Value)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new DomainException("premise-note.category", "Choose the kind of hazard from this agency's list.");
    }

    private async Task<DateOnly> NextReviewAsync(CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(_db, _tenantProvider.GetAgencyId(), cancellationToken);
        return DateOnly.FromDateTime(_clock.Now).AddMonths(settings.EffectiveInt(ConfigurationKeys.PremiseNoteReviewMonths));
    }
}
