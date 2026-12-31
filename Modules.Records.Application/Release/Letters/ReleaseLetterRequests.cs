using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Letters;

/// <summary>
/// Starts a draft letter to the requester under an open request (roadmap 3.4, post-MVP item 17,
/// <c>Documents/specs/3.4-letters-and-fees.md</c>), addressed from what the request says. Entries recorded by hand stay: an
/// agency may keep writing its letters elsewhere.
/// </summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record StartReleaseLetterCommand(Guid RequestId, string Kind) : IRequest<Guid>, IRateLimitedCommand;

/// <summary>
/// Saves what the clerk typed on a draft. The address, the line about the request and the paragraphs are the requester's
/// or about them, so the audit trail omits them. <paramref name="SaveAddressToRequest"/> also writes the address into the
/// request's contact field, as a correction of the request; the line of the requester's organization above it is left out,
/// because the request holds that in a field of its own.
/// </summary>
/// <param name="AvailableAt">The hour the information will be available: a wall-clock time in the agency's zone.</param>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record SaveReleaseLetterCommand(
    Guid RequestId,
    Guid Id,
    Guid? ExpectedVersion,
    [property: AuditRedact(AuditMask.Omit)] string RecipientName,
    [property: AuditRedact(AuditMask.Omit)] string? Address,
    [property: AuditRedact(AuditMask.Omit)] string? About,
    [property: AuditRedact(AuditMask.Omit)] string? Body,
    DateOnly? AvailableOn,
    TimeOnly? AvailableAt,
    string? Unavailability,
    [property: AuditRedact(AuditMask.Omit)] string? Determination,
    bool EnclosureConfirmed,
    Guid? SignerUserId,
    bool SaveAddressToRequest = false) : IRequest<string>;

/// <summary>
/// Makes a draft final: the letter is drawn, numbered in the output log and stored with its SHA-256, and never changes
/// again. Refused while a fact its required statements need is missing, and until the clerk says they read it
/// (<paramref name="TextChecked"/>): the letter leaves the agency. Nothing is recorded as sent.
/// </summary>
/// <param name="TextFingerprint">
/// The <see cref="ReleaseLetterDto.TextFingerprint"/> of the letter as it was read. Refused as stale when it would now print something else,
/// as after a change of the agency's wording: the letter's version covers only what is typed on it.
/// </param>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Print, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record FinalizeReleaseLetterCommand(Guid RequestId, Guid Id, Guid? ExpectedVersion, bool TextChecked, string? TextFingerprint)
    : IRequest<FinalReleaseLetterDto>;

/// <summary>A final letter: its output number and the SHA-256 of the stored file.</summary>
public sealed record FinalReleaseLetterDto(Guid Id, string Number, string OutputNumber, string Sha256, string Version);

/// <summary>
/// Records that a final letter went out, and writes the request's entry for that step with the letter's number in its
/// note, by the request's own methods: its dates and status move as they do for a step recorded by hand.
/// </summary>
/// <param name="SentOn">The day it was sent, on the agency's calendar.</param>
/// <param name="Method">One of <see cref="ReleaseLetters.SentMethods"/>.</param>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record MarkReleaseLetterSentCommand(
    Guid RequestId, Guid Id, Guid? ExpectedVersion, DateOnly SentOn, string Method,
    [property: AuditRedact(AuditMask.Omit)] string? CertifiedMailNumber = null) : IRequest<string>;

/// <summary>Throws away a draft, or a final letter that was never sent, with the reason. The row stays.</summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record DiscardReleaseLetterCommand(
    Guid RequestId, Guid Id, Guid? ExpectedVersion, [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest<string>;

public sealed class StartReleaseLetterValidator : AbstractValidator<StartReleaseLetterCommand>
{
    public StartReleaseLetterValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Kind).Must(k => ReleaseLetters.Kinds.Contains(k)).WithMessage($"Use one of: {string.Join(", ", ReleaseLetters.Kinds)}.");
    }
}

public sealed class SaveReleaseLetterValidator : AbstractValidator<SaveReleaseLetterCommand>
{
    public SaveReleaseLetterValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the letter's version as you read it.");
        RuleFor(x => x.RecipientName).NotEmpty().MaximumLength(ReleaseLetters.RecipientMaxLength);
        RuleFor(x => x.Address).MaximumLength(ReleaseLetters.AddressMaxLength);
        // As long as the request's contact field, so an address that fits the letter fits the request.
        RuleFor(x => x.Address).NotEmpty().When(x => x.SaveAddressToRequest).WithMessage("Give the address to save on the request.");
        RuleFor(x => x.About).MaximumLength(ReleaseLetters.AboutMaxLength);
        RuleFor(x => x.Body).MaximumLength(ReleaseLetters.BodyMaxLength);
        RuleFor(x => x.Determination).MaximumLength(ReleaseLetters.DeterminationMaxLength);
        RuleFor(x => x.Unavailability).Must(u => u is null || ReleaseLetters.Unavailabilities.Contains(u))
            .WithMessage($"Use one of: {string.Join(", ", ReleaseLetters.Unavailabilities)}.");
        RuleFor(x => x.SignerUserId).NotEqual(Guid.Empty);
    }
}

public sealed class FinalizeReleaseLetterValidator : AbstractValidator<FinalizeReleaseLetterCommand>
{
    public FinalizeReleaseLetterValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        // A final letter never changes, so it is made from the draft the clerk read, not one changed since (#278).
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the letter's version as you read it.");
        RuleFor(x => x.TextFingerprint).NotEmpty().WithMessage("Send the fingerprint of the letter as you read it.");
    }
}

public sealed class MarkReleaseLetterSentValidator : AbstractValidator<MarkReleaseLetterSentCommand>
{
    public MarkReleaseLetterSentValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the letter's version as you read it.");
        RuleFor(x => x.Method).Must(m => ReleaseLetters.SentMethods.Contains(m))
            .WithMessage($"Say how the letter was sent: {string.Join(", ", ReleaseLetters.SentMethods)}.");
        RuleFor(x => x.CertifiedMailNumber).NotEmpty().When(x => x.Method == ReleaseLetters.CertifiedMail)
            .WithMessage("Give the certified mail number.");
        RuleFor(x => x.CertifiedMailNumber).MaximumLength(ReleaseLetters.CertifiedNumberMaxLength);
    }
}

public sealed class DiscardReleaseLetterValidator : AbstractValidator<DiscardReleaseLetterCommand>
{
    public DiscardReleaseLetterValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(ReleaseLetters.ReasonMaxLength);
    }
}

internal static class LetterRules
{
    public const string NotFound = "Letter record not found.";

    /// <summary>The caller's agency's letters, for users who can read the request log.</summary>
    public static IQueryable<ReleaseLetter> Visible(IApplicationDbContext db)
    {
        var access = db.Access;
        var agencyId = access.AgencyId;
        return access.CanReadRelease && agencyId != Guid.Empty
            ? db.ReleaseLetters.Where(l => l.AgencyId == agencyId)
            : db.ReleaseLetters.Where(_ => false);
    }

    /// <summary>A letter of the request, tracked for a change; one of another request is not found.</summary>
    public static async Task<ReleaseLetter> FindAsync(IApplicationDbContext db, Guid requestId, Guid id, CancellationToken cancellationToken) =>
        await Visible(db).FirstOrDefaultAsync(l => l.Id == id && l.RequestId == requestId, cancellationToken)
        ?? throw new InvalidOperationException(NotFound);

    /// <summary>What the agency prints at the top of a letter: its print heading and logo, and the address line of its settings.</summary>
    public static async Task<ReleaseLetterHead> HeadAsync(
        IApplicationDbContext db, ICaseAssigneeDirectory directory, IMugshotStorageService storage, Guid agencyId, ReleaseSettings settings,
        CancellationToken cancellationToken)
    {
        var print = await Printing.PrintSettings.ReadAsync(db, directory, agencyId, cancellationToken);
        var logo = await Printing.Commands.GetAgencyPrintLogoHandler.ReadAsync(db, storage, agencyId, cancellationToken);
        return new ReleaseLetterHead(print.HeaderText, logo?.Content, settings.LetterAddressLine);
    }

    public const string SignerNeeded = "Choose a signer who is an active user of the agency with a name on their account.";
    public const string TitleNeeded = "The agency's title for whoever answers records requests is empty. Set it in the records release settings.";

    /// <summary>
    /// Who signs: an active user of the agency with a name of their own (never the e-mail address a user without one falls
    /// back to, nor a name that is one), under the agency's title for whoever answers records requests.
    /// </summary>
    public static async Task<ReleaseLetterSigner> SignerAsync(
        IUserDirectory users, Guid agencyId, Guid? signerUserId, ReleaseSettings settings, CancellationToken cancellationToken)
    {
        var title = string.IsNullOrWhiteSpace(settings.OfficerTitle) ? null : settings.OfficerTitle.Trim();
        if (signerUserId is not { } id)
            return new ReleaseLetterSigner(null, title);
        var user = (await users.GetAgencyUsersAsync(agencyId, cancellationToken)).FirstOrDefault(u => u.UserId == id && u.IsActive && u.HasName);
        return new ReleaseLetterSigner(user?.DisplayName, title);
    }

    /// <summary>The agency's wording for a kind of letter: its own opening and closing, else the supplied text.</summary>
    public static async Task<(string Opening, string Closing, ReleaseLetterWording? Row)> WordingAsync(
        IApplicationDbContext db, Guid agencyId, string kind, StateProfile state, CancellationToken cancellationToken)
    {
        var row = await db.ReleaseLetterWordings.AsNoTracking().FirstOrDefaultAsync(w => w.AgencyId == agencyId && w.Kind == kind, cancellationToken);
        var (opening, closing) = ReleaseLetterWording.Effective(row, kind, state);
        return (opening, closing, row);
    }
}

public sealed class StartReleaseLetterHandler(IApplicationDbContext db, ITenantProvider tenant, IUserDirectory users)
    : IRequestHandler<StartReleaseLetterCommand, Guid>
{
    public async Task<Guid> Handle(StartReleaseLetterCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var found = await RequestRules.FindAsync(db, request.RequestId, cancellationToken);
        var state = (await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken)).State;

        var sequence = (await db.ReleaseLetters.Where(l => l.RequestId == found.Id).MaxAsync(l => (int?)l.Sequence, cancellationToken) ?? 0) + 1;
        if (sequence > ReleaseLetters.MaxPerRequest)
            throw new DomainException("release.letter.limit", $"A request holds at most {ReleaseLetters.MaxPerRequest} letters, thrown away ones included.");
        // Whoever starts the letter signs it unless another is chosen, where they can sign at all: a user of the agency with a
        // name on the account. Anybody else (a demo visitor, an account without a name) starts a letter that still needs its signer.
        var userId = tenant.GetUserId();
        var signs = (await users.GetAgencyUsersAsync(agencyId, cancellationToken)).Any(u => u.UserId == userId && u.IsActive && u.HasName);
        var letter = ReleaseLetter.Start(found, sequence, request.Kind, state, userId, DateTime.UtcNow, signs);
        db.ReleaseLetters.Add(letter);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Two letters started under one request at once took the same number (the unique request and sequence).
            if (await db.ReleaseLetters.AsNoTracking()
                    .AnyAsync(l => l.RequestId == found.Id && l.Sequence == sequence && l.Id != letter.Id, cancellationToken))
                throw new DbUpdateConcurrencyException("Another letter was started under this request at the same time. Try again.", ex);
            throw;
        }
        return letter.Id;
    }
}

public sealed class SaveReleaseLetterHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, IUserDirectory users)
    : IRequestHandler<SaveReleaseLetterCommand, string>
{
    public async Task<string> Handle(SaveReleaseLetterCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var letter = await LetterRules.FindAsync(db, request.RequestId, request.Id, cancellationToken);
        letter.EnsureVersion(request.ExpectedVersion);
        var found = await RequestRules.FindAsync(db, letter.RequestId, cancellationToken);
        if (request.SignerUserId is { } signer && signer != letter.SignerUserId && !await users.BelongsToAgencyAsync(signer, agencyId, cancellationToken))
            throw new InvalidOperationException("User record not found.");

        var now = DateTime.UtcNow;
        letter.Edit(found, new ReleaseLetterEdit(
            request.RecipientName, request.Address, request.About, request.Body, request.AvailableOn, request.AvailableAt,
            request.Unavailability, request.Determination, request.EnclosureConfirmed, request.SignerUserId),
            RequestRules.Today(zones, agencyId, now), now);
        if (request.SaveAddressToRequest)
            found.CorrectRequesterContact(letter.AddressAsContact(found)
                ?? throw new DomainException("release.letter.address", "Give the address under the organization's name to save it on the request."),
                tenant.GetUserId(), now);
        await db.SaveChangesAsync(cancellationToken);
        return letter.ContentVersion.ToString();
    }
}

public sealed class FinalizeReleaseLetterHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyTimeZoneProvider zones,
    ICaseAssigneeDirectory directory,
    IUserDirectory users,
    IMugshotStorageService storage,
    IReleaseLetterRenderer renderer)
    : IRequestHandler<FinalizeReleaseLetterCommand, FinalReleaseLetterDto>
{
    public async Task<FinalReleaseLetterDto> Handle(FinalizeReleaseLetterCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var letter = await LetterRules.FindAsync(db, request.RequestId, request.Id, cancellationToken);
        letter.EnsureVersion(request.ExpectedVersion);
        var found = await RequestRules.FindAsync(db, letter.RequestId, cancellationToken);
        var number = ReleaseLetters.FormatNumber(found.DisplayNumber, letter.Sequence);

        // Made final and saved, but the request's audit row was never written, so its output was not confirmed (#330):
        // making it final again confirms the stored letter with this request's row. Nothing is drawn or stored again.
        if ((letter.IsFinal || letter.IsSent) && letter.OutputId is { } finalOutputId
            && await db.RecordOutputs.FirstOrDefaultAsync(o => o.Id == finalOutputId, cancellationToken) is { Outcome: RecordOutputs.Prepared } unconfirmed)
        {
            AuditScope.Current?.ConfirmOutput(unconfirmed.Id);
            return new FinalReleaseLetterDto(letter.Id, number, unconfirmed.DisplayNumber, letter.ContentSha256 ?? "", letter.ContentVersion.ToString());
        }

        if (!request.TextChecked)
            throw new Domain.Common.Exceptions.DomainException("release.letter.unchecked",
                "Read the letter first, and confirm that it holds nothing the agency withholds.");
        var settings = await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken);
        var state = settings.State;
        if (found.IsClosed)
            throw new Domain.Common.Exceptions.DomainException("release.closed", "The request is closed. Reopen it first.");
        // Before a number is taken: a draft that cannot be made final takes none.
        var fees = await ReleaseLetterFees.ReadAsync(db, letter, tracked: false, cancellationToken);
        letter.EnsureReady(found, state, LocalNow(agencyId, DateTime.UtcNow), fees?.Facts(found));
        if (fees?.WhyOld(found) is { } old)
            throw new Domain.Common.Exceptions.DomainException(old.Code, old.Message);
        var signer = await LetterRules.SignerAsync(users, agencyId, letter.SignerUserId, settings, cancellationToken);
        if (signer.Name is null || signer.Title is null)
            throw new Domain.Common.Exceptions.DomainException("release.letter.signer", signer.Name is null ? LetterRules.SignerNeeded : LetterRules.TitleNeeded);
        var head = await LetterRules.HeadAsync(db, directory, storage, agencyId, settings, cancellationToken);
        var (opening, closing, _) = await LetterRules.WordingAsync(db, agencyId, letter.Kind, state, cancellationToken);
        var read = ReleaseLetterComposer.Compose(letter, found, state, head, (opening, closing), signer, default, null, fees).TextFingerprint();
        if (!string.Equals(read, request.TextFingerprint, StringComparison.Ordinal))
            throw new Domain.Common.Exceptions.RecordVersionConflictException("letter",
                "This letter no longer prints as you read it: the agency's wording, heading or signer changed. Read it again before making it final.");

        // The number first, in its own save (nothing else has changed on the context yet).
        var log = new Printing.RecordOutputLog(db, tenant, zones);
        var reservation = await log.ReserveAsync(cancellationToken);
        var now = reservation.AtUtc;
        var letterDate = RequestRules.Today(zones, agencyId, now);

        // Drawn before the save: a letter that cannot be drawn is never recorded as final.
        var document = ReleaseLetterComposer.Compose(letter, found, state, head, (opening, closing), signer, letterDate, reservation.DisplayNumber, fees);
        var file = ReleaseLetterFile.For(letter, renderer.Render(document), now);
        // The output log names the request, never the requester.
        var output = log.AddPrint(reservation, RecordOutputs.ReleaseLetter, RecordOutputs.Pdf, AuditSubjects.ReleaseRequest, found.Id, null,
            [letter.Kind], $"Requester of {found.DisplayNumber}");
        letter.MakeFinal(found, state,
            new ReleaseLetterFinal(opening, closing, signer.Name, signer.Title, letterDate, output.Id, reservation.DisplayNumber, file.Sha256),
            LocalNow(agencyId, now), tenant.GetUserId(), now, fees?.Facts(found));
        db.ReleaseLetterFiles.Add(file);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Somebody else made the letter final while this one was drawn: its one file is stored already (the unique letter).
            if (await db.ReleaseLetterFiles.AsNoTracking().AnyAsync(f => f.LetterId == letter.Id && f.Id != file.Id, cancellationToken))
                throw new DbUpdateConcurrencyException("This letter was made final by somebody else at the same time.", ex);
            throw;
        }

        return new FinalReleaseLetterDto(letter.Id, number, reservation.DisplayNumber, file.Sha256, letter.ContentVersion.ToString());
    }

    private DateTime LocalNow(Guid agencyId, DateTime nowUtc) => TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zones.GetTimeZone(agencyId));
}

public sealed class MarkReleaseLetterSentHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<MarkReleaseLetterSentCommand, string>
{
    public async Task<string> Handle(MarkReleaseLetterSentCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var letter = await LetterRules.FindAsync(db, request.RequestId, request.Id, cancellationToken);
        letter.EnsureVersion(request.ExpectedVersion);
        var found = await RequestRules.FindAsync(db, letter.RequestId, cancellationToken);
        // Sent only once its making final is in the audit trail (#330), as a copy is handed over only then.
        var outcome = await db.RecordOutputs.AsNoTracking().Where(o => o.Id == letter.OutputId).Select(o => o.Outcome).FirstOrDefaultAsync(cancellationToken);
        if (letter.IsFinal && outcome != RecordOutputs.Completed)
            throw new Domain.Common.Exceptions.DomainException("release.unconfirmed",
                "This letter's making final was not confirmed in the audit trail. Make it final again to confirm it before sending it.");
        var policy = (await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken)).Policy;
        var now = DateTime.UtcNow;
        // A statement of estimated charges sends its estimate with it: the estimate writes the request's entry and gets its last day.
        var fees = await ReleaseLetterFees.ReadAsync(db, letter, tracked: true, cancellationToken);
        letter.MarkSent(found, policy, request.SentOn, request.Method, request.CertifiedMailNumber,
            RequestRules.Today(zones, agencyId, now), tenant.GetUserId(), now, fees?.Estimate, fees?.OfRequest);
        await db.SaveChangesAsync(cancellationToken);
        return letter.ContentVersion.ToString();
    }
}

public sealed class DiscardReleaseLetterHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<DiscardReleaseLetterCommand, string>
{
    public async Task<string> Handle(DiscardReleaseLetterCommand request, CancellationToken cancellationToken)
    {
        RequestRules.RequireAgency(tenant);
        var letter = await LetterRules.FindAsync(db, request.RequestId, request.Id, cancellationToken);
        letter.EnsureVersion(request.ExpectedVersion);
        var found = await RequestRules.FindAsync(db, letter.RequestId, cancellationToken);
        var fees = await ReleaseLetterFees.ReadAsync(db, letter, tracked: true, cancellationToken);
        letter.Discard(found, request.Reason, tenant.GetUserId(), DateTime.UtcNow, fees?.Estimate);
        // A statement letter prints words typed on its estimate, which can change again now. The file as drawn would keep the old ones
        // where no court order's review of typed text could find them (1.20), so it goes; every other letter keeps its own words.
        if (letter.Kind == ReleaseLetters.CostStatement)
            db.ReleaseLetterFiles.RemoveRange(await db.ReleaseLetterFiles.Where(f => f.LetterId == letter.Id).ToListAsync(cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
        return letter.ContentVersion.ToString();
    }
}
