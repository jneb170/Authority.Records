using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Letters;

/// <summary>
/// One letter of a request as its page shows it (roadmap 3.4): what the clerk typed, the letter as it would print now, what
/// it still needs, and whether its text names a victim who has a pseudonym. A letter of another request, or one the caller may
/// not read, is not found.
/// </summary>
[RequiresPermission(Permissions.ReleaseRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record GetReleaseLetterQuery(Guid RequestId, Guid Id) : IRequest<ReleaseLetterDto?>;

/// <summary>
/// The stored file of a final letter, exactly as it was drawn, audited as an export of its request. Handed over only once
/// its making final is confirmed in the audit trail. A letter that a court order's text review took words out of has no file.
/// </summary>
[RequiresPermission(Permissions.ReleaseRead)]
[Audited(AuditKind.Export, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record GetReleaseLetterFileQuery(Guid RequestId, Guid Id) : IRequest<ReleaseLetterFileDto>;

public sealed record ReleaseLetterFileDto(
    Guid LetterId, Guid RequestId, string FileName, [property: AuditRedact(AuditMask.Omit)] byte[] Content, string Sha256) : IAuditSubjects
{
    /// <summary>The request the letter is about: a letter holds no word of a record, so it names no report.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.ReleaseRequest, RequestId)];
}

/// <summary>A letter as the request page lists it. Nothing the clerk typed is in it.</summary>
/// <param name="NotSent">Final and not marked sent: nothing says it left the agency.</param>
public sealed record ReleaseLetterSummaryDto(
    Guid Id, int Sequence, string Number, string Kind, string KindLabel, string Status, bool NotSent,
    DateTime CreatedAtUtc, DateTime? FinalAtUtc, DateOnly? SentOn, string? SentMethod, string? OutputNumber);

/// <summary>A kind of letter the agency's state offers, for the request page's "Write a letter".</summary>
public sealed record ReleaseLetterKindDto(string Kind, string Label, string? Citation);

/// <summary>A paragraph of a letter.</summary>
/// <param name="Source">
/// <c>Opening</c> or <c>Closing</c> (the agency's wording), <c>Required</c> (a statement the system prints, with its facts
/// filled in; never edited) or <c>Typed</c> (the clerk's own).
/// </param>
public sealed record ReleaseLetterParagraphDto(string Text, string Source);

/// <summary>What a draft still needs before it can be made final.</summary>
public sealed record ReleaseLetterMissingDto(string Code, string Message);

/// <summary>Somebody who can sign a letter.</summary>
public sealed record ReleaseLetterSignerDto(Guid UserId, string Name);

/// <summary>The letter as it prints: every line in order, as the stored file has them once it is final.</summary>
public sealed record ReleaseLetterPreviewDto(
    string AgencyHeading,
    string? AgencyAddressLine,
    string Date,
    string RecipientName,
    IReadOnlyList<string> AddressLines,
    IReadOnlyList<string> ReferenceLines,
    IReadOnlyList<ReleaseLetterParagraphDto> Paragraphs,
    string? SignerName,
    string? SignerTitle,
    IReadOnlyList<string> Enclosures,
    string Footer,
    ReleaseLetterFeeTable? Fees = null);

/// <param name="TextFingerprint">Of the letter as it prints here. Making it final names it, so a letter that would now print something else is read again first.</param>
/// <param name="Missing">What the draft still needs; empty when it can be made final, and for a letter that is not a draft.</param>
/// <param name="NameWarnings">
/// Where the typed text holds a name or a detail of a victim who has a pseudonym on a linked report: only for reports the
/// reader can open and whose protected names they may see, and never the word itself (<see cref="ReleaseLetterTextCheck"/>).
/// </param>
/// <param name="WordingReviewed">Whether the agency's attorney is recorded as having reviewed this kind's wording as it reads now.</param>
/// <param name="Delivery">How this letter has to go out for what it says to hold, where the state's law sets a way; null otherwise.</param>
/// <param name="PromisePassed">Final and not marked sent, and the day and hour it promises have passed: what it says is no longer so.</param>
/// <param name="CannotSend">
/// Final, and why marking it sent would be refused as things stand: an earlier clarification waits for its answer, or the agency's state
/// changed. Null when it can be, and for a letter that is not final.
/// </param>
/// <param name="FileReady">A final letter whose file can be opened.</param>
/// <param name="Unconfirmed">
/// Made final, but the audit row that confirms it was never written: it is neither opened nor marked sent until it is made final
/// again, which confirms it (#330).
/// </param>
public sealed record ReleaseLetterDto(
    Guid Id,
    Guid RequestId,
    string RequestNumber,
    bool RequestClosed,
    int Sequence,
    string Number,
    string Kind,
    string KindLabel,
    string? Citation,
    string Status,
    string RecipientName,
    string? Address,
    string? About,
    string? Body,
    DateOnly? AvailableOn,
    TimeOnly? AvailableAt,
    string? Unavailability,
    string? Determination,
    bool EnclosureConfirmed,
    Guid? SignerUserId,
    IReadOnlyList<ReleaseLetterSignerDto> Signers,
    ReleaseLetterPreviewDto Preview,
    string TextFingerprint,
    IReadOnlyList<ReleaseLetterMissingDto> Missing,
    IReadOnlyList<string> NameWarnings,
    bool WordingReviewed,
    string? WordingReviewedBy,
    DateTime? WordingReviewedAtUtc,
    string? Delivery,
    bool PromisePassed,
    string? CannotSend,
    string? OutputNumber,
    string? Sha256,
    DateTime? FinalAtUtc,
    string? FinalByName,
    bool FileReady,
    bool Unconfirmed,
    DateOnly? SentOn,
    string? SentMethod,
    string? CertifiedMailNumber,
    string? SentByName,
    DateTime? DiscardedAtUtc,
    string? DiscardReason,
    DateOnly EarliestSentOn,
    string Version);

public sealed class GetReleaseLetterValidator : AbstractValidator<GetReleaseLetterQuery>
{
    public GetReleaseLetterValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
    }
}

public sealed class GetReleaseLetterFileValidator : AbstractValidator<GetReleaseLetterFileQuery>
{
    public GetReleaseLetterFileValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
    }
}

/// <summary>The letters of a request for its page and the queue.</summary>
internal static class ReleaseLetterLists
{
    public static async Task<IReadOnlyList<ReleaseLetterSummaryDto>> OfRequestAsync(
        IApplicationDbContext db, ReleaseRequest request, CancellationToken cancellationToken)
    {
        var rows = await LetterRules.Visible(db).AsNoTracking().Where(l => l.RequestId == request.Id)
            .OrderBy(l => l.Sequence)
            .Select(l => new { l.Id, l.Sequence, l.Kind, l.Status, l.CreatedAtUtc, l.FinalAtUtc, l.SentOn, l.SentMethod, l.OutputNumber })
            .ToListAsync(cancellationToken);
        return rows.Select(l => new ReleaseLetterSummaryDto(
            l.Id, l.Sequence, ReleaseLetters.FormatNumber(request.DisplayNumber, l.Sequence), l.Kind, ReleaseLetters.Label(l.Kind), l.Status,
            l.Status == ReleaseLetters.Final, l.CreatedAtUtc, l.FinalAtUtc, l.SentOn, l.SentMethod, l.OutputNumber)).ToList();
    }

    /// <summary>How many final letters of each of <paramref name="requestIds"/> are not marked sent.</summary>
    public static async Task<IReadOnlyDictionary<Guid, int>> NotSentAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> requestIds, CancellationToken cancellationToken)
    {
        if (requestIds.Count == 0)
            return new Dictionary<Guid, int>();
        return await LetterRules.Visible(db).AsNoTracking()
            .Where(l => requestIds.Contains(l.RequestId) && l.Status == ReleaseLetters.Final)
            .GroupBy(l => l.RequestId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
    }

    public static IReadOnlyList<ReleaseLetterKindDto> Kinds(StateProfile state) =>
        ReleaseLetters.KindsFor(state).Select(k => new ReleaseLetterKindDto(k, ReleaseLetters.Label(k), ReleaseLetters.Citation(k, state))).ToList();
}

/// <summary>
/// Looks in what the clerk typed on a letter for a victim with a pseudonym in force on a report linked to the request, by the
/// rule every internal output and screen has for free text (<see cref="PrintPseudonyms"/>, <see cref="PseudonymText"/>): each
/// name the victim is known by, a surname alone too, and their recorded phones, street lines, dates of birth and vehicle
/// numbers. It says no more than the reader may see: only reports they can open are read, only where they may read names and
/// their permission to see protected names covers the report, and a warning names the part of the letter, never the word found.
/// </summary>
/// <remarks>
/// The reader chooses the text, so a warning answers a question for whoever typed a name. It therefore depends on the victims
/// alone: somebody else on the report who shares a surname takes no warning away, and neither does an order of nondisclosure
/// that covers the victim too, since either would tell of a person or an order the reader may not know of. For the same reason
/// the other names a release copy withholds (a child, somebody whose arrest is held for a court order or under an order of
/// nondisclosure) are not looked for: the page says so.
/// </remarks>
internal static class ReleaseLetterTextCheck
{
    public static async Task<IReadOnlyList<string>> WarningsAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, ReleaseRequest request, ReleaseLetter letter, CancellationToken cancellationToken,
        ReleaseLetterFees? fees = null)
    {
        var access = db.Access;
        (string Part, string? Text)[] parts =
        [
            ("The line about the request", letter.About),
            (letter.Kind == ReleaseLetters.Clarification ? "Your question" : "Your paragraph", letter.Body),
            ("The previous determination", letter.Determination),
            // What was typed on the estimate prints in its statement letter too.
            ("The less costly way on the estimate", fees?.Estimate.LessCostlyWay),
            ("A line's note on the estimate", fees is null ? null : string.Join("\n", fees.Estimate.Lines.Select(l => l.Note).Where(n => !string.IsNullOrWhiteSpace(n)))),
        ];
        // Who is on a report is records.read data, and what else tells who they are is the name index's.
        if (!access.CanReadIncidents || !access.CanReadNames || !currentUser.HasPermission(Permissions.RecordsRead)
            || !currentUser.HasPermission(Permissions.RecordsPseudonym) || parts.All(p => string.IsNullOrWhiteSpace(p.Text)))
            return [];
        var linked = request.RecordLinks.Where(l => l.RecordType == ReleaseCopies.IncidentRecord).Select(l => l.RecordId).ToList();
        if (linked.Count == 0)
            return [];
        var visible = await db.Incidents.AsNoTracking().WhereVisibleTo(access).Where(i => linked.Contains(i.Id)).Select(i => i.Id)
            .ToListAsync(cancellationToken);
        if (visible.Count == 0)
            return [];
        // Most reports have no pseudonym in force: one read decides that before the reader's permission is asked for each.
        var protecting = await db.VictimPseudonyms.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && visible.Contains(x.OwnerId) && x.WithdrawnAtUtc == null)
            .Select(x => x.OwnerId).Distinct().ToListAsync(cancellationToken);
        var covered = new List<Guid?>();
        foreach (var incidentId in protecting)
            if (await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.RecordsPseudonym, RecordTarget.Incident(incidentId), cancellationToken))
                covered.Add(incidentId);
        if (covered.Count == 0)
            return [];

        // Each victim's own terms, with nobody else's names kept: a shared surname is warned of, as the clerk may mean either.
        var terms = (await PrintPseudonyms.LoadAsync(db, covered, cancellationToken)).For(covered).Victims
            .SelectMany(v => v.Terms).Where(t => !t.IsVehicleNumber || access.CanReadVehicles).ToList();
        return parts.Where(p => !string.IsNullOrWhiteSpace(p.Text) && PseudonymText.Substitute(p.Text!, terms) != p.Text)
            .Select(p => $"{p.Part} holds a name, or a detail such as an address, a phone number, a date of birth or a plate, of a victim who has a "
                + "pseudonym on a report linked to this request. Take it out unless the agency means to give it.")
            .ToList();
    }
}

public sealed class GetReleaseLetterHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider zones,
    ICaseAssigneeDirectory directory,
    IUserLookupService lookup,
    IUserDirectory users,
    IMugshotStorageService storage)
    : IRequestHandler<GetReleaseLetterQuery, ReleaseLetterDto?>
{
    public async Task<ReleaseLetterDto?> Handle(GetReleaseLetterQuery request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var letter = await LetterRules.Visible(db).AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == request.Id && l.RequestId == request.RequestId, cancellationToken);
        var found = letter is null ? null : await db.ReleaseRequests.AsNoTracking().WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(r => r.Id == letter.RequestId, cancellationToken);
        if (letter is null || found is null)
            return null;

        var settings = await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken);
        var state = settings.State;
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zones.GetTimeZone(agencyId));
        var today = DateOnly.FromDateTime(localNow);
        var head = await LetterRules.HeadAsync(db, directory, storage, agencyId, settings, cancellationToken);
        var (opening, closing, wording) = await LetterRules.WordingAsync(db, agencyId, letter.Kind, state, cancellationToken);

        var agencyUsers = await users.GetAgencyUsersAsync(agencyId, cancellationToken);
        var signers = agencyUsers.Where(u => u.IsActive && u.HasName).Select(u => new ReleaseLetterSignerDto(u.UserId, u.DisplayName)).ToList();

        // A final letter prints what was kept when it was made final; a draft prints the agency's wording and signer as they are now.
        var isFinal = letter.IsFinal || letter.IsSent || (letter.Opening is not null && letter.LetterDate is not null);
        var signer = isFinal
            ? new ReleaseLetterSigner(letter.SignerName, letter.SignerTitle)
            : await LetterRules.SignerAsync(users, agencyId, letter.SignerUserId, settings, cancellationToken);
        // Its statements too: the state's it was drawn for, whatever the agency's setting says now.
        var fees = await ReleaseLetterFees.ReadAsync(db, letter, tracked: false, cancellationToken);
        var document = ReleaseLetterComposer.Compose(letter, found, letter.PrintsFor(state), head,
            isFinal ? (letter.Opening ?? opening, letter.Closing ?? closing) : (opening, closing),
            signer, isFinal ? letter.LetterDate ?? today : today, isFinal ? letter.OutputNumber : null, fees);
        var last = document.Paragraphs.Count - 1;
        var preview = new ReleaseLetterPreviewDto(
            document.AgencyHeading, document.AgencyAddressLine, document.Date, document.RecipientName, document.AddressLines,
            document.ReferenceLines,
            document.Paragraphs.Select((p, i) => new ReleaseLetterParagraphDto(p.Text,
                i == 0 ? "Opening" : i == last ? "Closing" : p.Fixed ? "Required" : "Typed")).ToList(),
            document.SignerName, document.SignerTitle, document.Enclosures, document.Footer, document.Fees);

        var warnings = letter.IsDraft
            ? await ReleaseLetterTextCheck.WarningsAsync(db, currentUser, found, letter, cancellationToken, fees)
            : [];

        var ids = new[] { letter.FinalByUserId, letter.SentByUserId, wording?.ReviewedByUserId }.OfType<Guid>().Distinct().ToList();
        IReadOnlyDictionary<Guid, string> names = ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await lookup.GetNamesInJurisdictionAsync(ids, tenant.GetJurisdictionId(), cancellationToken);
        var outcome = letter.OutputId is { } outputId
            ? await db.RecordOutputs.AsNoTracking().Where(o => o.Id == outputId).Select(o => o.Outcome).FirstOrDefaultAsync(cancellationToken)
            : null;
        // A court order's text review that takes words out of a letter takes its file too (CourtOrderRemoval): there is nothing to open then.
        var hasFile = (letter.IsFinal || letter.IsSent) && await db.ReleaseLetterFiles.AsNoTracking().AnyAsync(f => f.LetterId == letter.Id, cancellationToken);
        var reviewed = wording?.IsReviewed(state) == true;

        return new ReleaseLetterDto(
            letter.Id, found.Id, found.DisplayNumber, found.IsClosed, letter.Sequence,
            ReleaseLetters.FormatNumber(found.DisplayNumber, letter.Sequence), letter.Kind, ReleaseLetters.Label(letter.Kind),
            ReleaseLetters.Citation(letter.Kind, state), letter.Status,
            letter.RecipientName, letter.Address, letter.About, letter.Body, letter.AvailableOn, letter.AvailableAt, letter.Unavailability,
            letter.Determination, letter.EnclosureConfirmed, letter.SignerUserId, signers, preview, document.TextFingerprint(),
            letter.IsDraft ? Missing(letter, found, state, signer, localNow, fees) : [],
            warnings,
            reviewed,
            reviewed && wording!.ReviewedByUserId is { } by ? names.GetValueOrDefault(by) : null,
            reviewed ? wording!.ReviewedAtUtc : null,
            (letter.IsDraft || letter.IsFinal) && letter.PrintsFor(state) == state ? ReleaseLetters.Delivery(letter.Kind, state, found.ReceivedVia) : null,
            letter.IsFinal && letter.PromisePassed(localNow) is not null,
            letter.IsFinal ? (letter.WhyNotSent(found, state) ?? fees?.WhyOld(found))?.Message : null,
            letter.OutputNumber, letter.ContentSha256, letter.FinalAtUtc,
            letter.FinalByUserId is { } finalBy ? names.GetValueOrDefault(finalBy) : null,
            hasFile && outcome == RecordOutputs.Completed,
            (letter.IsFinal || letter.IsSent) && outcome == RecordOutputs.Prepared,
            letter.SentOn, letter.SentMethod, letter.CertifiedMailNumber,
            letter.SentByUserId is { } sentBy ? names.GetValueOrDefault(sentBy) : null,
            letter.DiscardedAtUtc, letter.DiscardReason,
            letter.LetterDate ?? today,
            letter.ContentVersion.ToString());
    }

    /// <summary>Everything the final step would refuse the draft for, so the page never offers a step the server refuses.</summary>
    private static List<ReleaseLetterMissingDto> Missing(
        ReleaseLetter letter, ReleaseRequest request, StateProfile state, ReleaseLetterSigner signer, DateTime localNow,
        ReleaseLetterFees? fees)
    {
        var missing = letter.Gaps(request, state, fees?.Facts(request)).Select(g => new ReleaseLetterMissingDto(g.Code, g.Message)).ToList();
        if (fees?.WhyOld(request) is { } old)
            missing.Add(new(old.Code, old.Message));
        if (letter.PromisePassed(localNow) is { } passed)
            missing.Add(new(passed.Code, passed.Message));
        if (letter.SignerUserId is not null && signer.Name is null)
            missing.Add(new("signer", LetterRules.SignerNeeded));
        if (signer.Title is null)
            missing.Add(new("signerTitle", LetterRules.TitleNeeded));
        return missing;
    }
}

public sealed class GetReleaseLetterFileHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetReleaseLetterFileQuery, ReleaseLetterFileDto>
{
    public async Task<ReleaseLetterFileDto> Handle(GetReleaseLetterFileQuery request, CancellationToken cancellationToken)
    {
        RequestRules.RequireAgency(tenant);
        // Thrown, so the audit row says NotFound and names the request asked for, as a refusal's does.
        var letter = await LetterRules.Visible(db).AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == request.Id && l.RequestId == request.RequestId
                && (l.Status == ReleaseLetters.Final || l.Status == ReleaseLetters.Sent), cancellationToken)
            ?? throw new InvalidOperationException(LetterRules.NotFound);
        var number = await db.ReleaseRequests.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(r => r.Id == letter.RequestId).Select(r => new { r.Year, r.Number }).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException(LetterRules.NotFound);
        // Handed over only once its making final is confirmed by that request's audit row (#330).
        var outcome = await db.RecordOutputs.AsNoTracking().Where(o => o.Id == letter.OutputId).Select(o => o.Outcome).FirstOrDefaultAsync(cancellationToken);
        if (outcome != RecordOutputs.Completed)
            throw new DomainException("release.unconfirmed",
                "This letter's making final was not confirmed in the audit trail. Make it final again to confirm it before handing it over.");
        var file = await db.ReleaseLetterFiles.AsNoTracking().FirstOrDefaultAsync(f => f.LetterId == letter.Id, cancellationToken)
            ?? throw new InvalidOperationException(LetterRules.NotFound);
        // The stored bytes are the ones the letter was made final with, or nothing is handed over.
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file.Content));
        if (!string.Equals(sha, file.Sha256, StringComparison.OrdinalIgnoreCase) || !string.Equals(sha, letter.ContentSha256, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("release.letter.file-changed",
                "The stored letter is not the one that was made final. It is not handed over; tell an administrator.");
        return new ReleaseLetterFileDto(letter.Id, letter.RequestId,
            $"{ReleaseLetters.FormatNumber(ReleaseRequests.FormatNumber(number.Year, number.Number), letter.Sequence)}.pdf", file.Content, file.Sha256);
    }
}
