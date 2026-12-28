using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Letters;

/// <summary>
/// The agency's wording of each letter its state offers (roadmap 3.4): the opening and closing it may write for itself,
/// the supplied text an empty one falls back to, the statements the system prints between them (never edited), and
/// whether the agency's attorney is recorded as having reviewed the wording as it reads now.
/// </summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Reference)]
public sealed record GetReleaseLetterWordingsQuery : IRequest<IReadOnlyList<ReleaseLetterWordingDto>>;

/// <param name="Opening">The agency's own opening; null means the supplied one.</param>
/// <param name="RequiredStatements">What the system prints between the opening and the closing, with the facts left open.</param>
/// <param name="Fingerprint">Of the whole wording as it reads here (<see cref="ReleaseLetters.WordingFingerprint"/>): what a review of it is recorded against.</param>
public sealed record ReleaseLetterWordingDto(
    string Kind,
    string Label,
    string? Citation,
    string SuppliedOpening,
    string SuppliedClosing,
    string? Opening,
    string? Closing,
    IReadOnlyList<string> RequiredStatements,
    string Fingerprint,
    bool Reviewed,
    string? ReviewedBy,
    DateTime? ReviewedAtUtc);

/// <summary>
/// Sets the agency's own opening and closing for a kind of letter; blank goes back to the supplied text. A change takes
/// the attorney's review mark off. The statements between them are the law's and are not set here.
/// </summary>
/// <param name="Fingerprint">
/// The <see cref="ReleaseLetterWordingDto.Fingerprint"/> of the wording as it was read. Refused as stale when somebody changed it since, so a
/// save never writes over an opening or a closing its writer did not see.
/// </param>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record SetReleaseLetterWordingCommand(string Kind, string? Opening, string? Closing, string? Fingerprint) : IRequest;

/// <summary>
/// Records that the agency's attorney reviewed a kind's wording, or takes the mark off. The mark stands only while the
/// opening, the closing and the system's statements stay as they were when it was set.
/// </summary>
/// <param name="Fingerprint">
/// The <see cref="ReleaseLetterWordingDto.Fingerprint"/> of the wording that was reviewed, as it was read. Refused as stale when
/// the wording has changed since, by anybody: a review is never recorded of a text its reader did not see.
/// </param>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record MarkReleaseLetterWordingReviewedCommand(string Kind, bool Reviewed, string? Fingerprint = null) : IRequest;

public sealed class SetReleaseLetterWordingValidator : AbstractValidator<SetReleaseLetterWordingCommand>
{
    public SetReleaseLetterWordingValidator()
    {
        RuleFor(x => x.Kind).Must(k => ReleaseLetters.Kinds.Contains(k)).WithMessage($"Use one of: {string.Join(", ", ReleaseLetters.Kinds)}.");
        RuleFor(x => x.Opening).MaximumLength(ReleaseLetters.WordingMaxLength);
        RuleFor(x => x.Closing).MaximumLength(ReleaseLetters.WordingMaxLength);
        RuleFor(x => x.Fingerprint).NotEmpty().WithMessage("Send the fingerprint of the wording as you read it.");
    }
}

public sealed class MarkReleaseLetterWordingReviewedValidator : AbstractValidator<MarkReleaseLetterWordingReviewedCommand>
{
    public MarkReleaseLetterWordingReviewedValidator()
    {
        RuleFor(x => x.Kind).Must(k => ReleaseLetters.Kinds.Contains(k)).WithMessage($"Use one of: {string.Join(", ", ReleaseLetters.Kinds)}.");
        RuleFor(x => x.Fingerprint).NotEmpty().When(x => x.Reviewed).WithMessage("Send the fingerprint of the wording that was reviewed.");
    }
}

internal static class WordingRules
{
    /// <summary>The kind's row for the agency, tracked; a new one, added to the context, when the agency has none yet.</summary>
    public static async Task<ReleaseLetterWording> FindOrAddAsync(
        IApplicationDbContext db, ITenantProvider tenant, Guid agencyId, string kind, StateProfile state, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (!ReleaseLetters.KindsFor(state).Contains(kind))
            throw new Domain.Common.Exceptions.DomainException("release.letter.kind", "This letter is not offered in the agency's state.");
        var row = await db.ReleaseLetterWordings.FirstOrDefaultAsync(w => w.AgencyId == agencyId && w.Kind == kind, cancellationToken);
        if (row is not null)
            return row;
        row = ReleaseLetterWording.For(tenant.GetJurisdictionId(), agencyId, kind, tenant.GetUserId(), nowUtc);
        db.ReleaseLetterWordings.Add(row);
        return row;
    }

    /// <summary>Saves the kind's row. Two administrators who write an agency's first wording of a kind at once: the second is told, as of any other change.</summary>
    public static async Task SaveAsync(IApplicationDbContext db, ReleaseLetterWording row, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // One row per agency and kind (the unique index).
            if (await db.ReleaseLetterWordings.AsNoTracking()
                    .AnyAsync(w => w.AgencyId == row.AgencyId && w.Kind == row.Kind && w.Id != row.Id, cancellationToken))
                throw new DbUpdateConcurrencyException("Somebody else changed this wording at the same time.", ex);
            throw;
        }
    }

    /// <summary>The statements the system prints for a kind, with the facts left open, as the wording page shows them.</summary>
    public static IReadOnlyList<string> RequiredStatements(string kind, StateProfile state)
    {
        var open = new ReleaseLetterFacts(null, null, null, null, true, true, null);
        var texts = ReleaseLetters.Statements(kind, state, open, null).Select(p => p.Text).ToList();
        if (kind is ReleaseLetters.MoreTime or ReleaseLetters.InUseOrStorage)
            texts.Add(state.HasPublicInformationAct
                ? "The information will be available for inspection or duplication on (the date) at (the hour)."
                : "The records will be available on (the date).");
        if (kind == ReleaseLetters.InUseOrStorage && state.HasPublicInformationAct)
            texts.Insert(0, "This office certifies that the requested information is unavailable at this time because it is " +
                            "(in active use, or in storage) (Government Code section 552.221(c)).");
        if (kind == ReleaseLetters.PreviousDetermination && state.HasPublicInformationAct)
            texts.Add("The previous determination this office is relying on is: (the determination).");
        return texts;
    }
}

public sealed class GetReleaseLetterWordingsHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users)
    : IRequestHandler<GetReleaseLetterWordingsQuery, IReadOnlyList<ReleaseLetterWordingDto>>
{
    public async Task<IReadOnlyList<ReleaseLetterWordingDto>> Handle(GetReleaseLetterWordingsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var state = (await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken)).State;
        var rows = await db.ReleaseLetterWordings.AsNoTracking().Where(w => w.AgencyId == agencyId).ToListAsync(cancellationToken);
        var reviewers = rows.Where(w => w.IsReviewed(state)).Select(w => w.ReviewedByUserId).OfType<Guid>().Distinct().ToList();
        IReadOnlyDictionary<Guid, string> names = reviewers.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetNamesInJurisdictionAsync(reviewers, tenant.GetJurisdictionId(), cancellationToken);

        return ReleaseLetters.KindsFor(state).Select(kind =>
        {
            var row = rows.FirstOrDefault(w => w.Kind == kind);
            var supplied = ReleaseLetters.Supplied(kind, state);
            var reviewed = row?.IsReviewed(state) == true;
            var (opening, closing) = ReleaseLetterWording.Effective(row, kind, state);
            return new ReleaseLetterWordingDto(
                kind, ReleaseLetters.Label(kind), ReleaseLetters.Citation(kind, state), supplied.Opening, supplied.Closing,
                row?.Opening, row?.Closing, WordingRules.RequiredStatements(kind, state),
                ReleaseLetters.WordingFingerprint(kind, state, opening, closing), reviewed,
                reviewed && row!.ReviewedByUserId is { } by ? names.GetValueOrDefault(by) : null,
                reviewed ? row!.ReviewedAtUtc : null);
        }).ToList();
    }
}

public sealed class SetReleaseLetterWordingHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<SetReleaseLetterWordingCommand>
{
    public async Task Handle(SetReleaseLetterWordingCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var state = (await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken)).State;
        var now = DateTime.UtcNow;
        var row = await WordingRules.FindOrAddAsync(db, tenant, agencyId, request.Kind, state, now, cancellationToken);
        row.EnsureIs(state, request.Fingerprint!);
        // The supplied text typed back in is the supplied text: nothing of the agency's own is stored for it.
        var supplied = ReleaseLetters.Supplied(request.Kind, state);
        row.SetText(
            request.Opening?.Trim() == supplied.Opening ? null : request.Opening,
            request.Closing?.Trim() == supplied.Closing ? null : request.Closing,
            tenant.GetUserId(), now);
        await WordingRules.SaveAsync(db, row, cancellationToken);
    }
}

public sealed class MarkReleaseLetterWordingReviewedHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<MarkReleaseLetterWordingReviewedCommand>
{
    public async Task Handle(MarkReleaseLetterWordingReviewedCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var state = (await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken)).State;
        var now = DateTime.UtcNow;
        var row = await WordingRules.FindOrAddAsync(db, tenant, agencyId, request.Kind, state, now, cancellationToken);
        if (request.Reviewed)
            row.MarkReviewed(state, request.Fingerprint!, tenant.GetUserId(), now);
        else
            row.ClearReview(tenant.GetUserId(), now);
        await WordingRules.SaveAsync(db, row, cancellationToken);
    }
}
