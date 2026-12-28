using Modules.Records.Application.Release.Pseudonyms;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.RecordsChecks;
using Modules.Records.Application.Release.Fees;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Copies;

/// <summary>
/// Starts a release copy of an incident the request names (roadmap 1.19, D11): <c>BasicInformation</c> with its basic
/// elements included except the complainant's name and the description, <c>Report</c> with everything undecided, or
/// from an issued copy of the same incident (<paramref name="FromCopyId"/>), whose changed content starts undecided.
/// Refused while a juvenile is in an offender role, arrested or cited (D12(a)).
/// </summary>
[RequiresPermission(Permissions.ReleasePrepare)]
[Audited(AuditKind.Change)]
public sealed record CreateReleaseCopyCommand(Guid RequestId, Guid IncidentId, string Kind, Guid? FromCopyId = null)
    : IRequest<Guid>, IRateLimitedCommand, IAuditSubjectSource
{
    /// <summary>The incident the copy would be of, then the request it would be under, as sent (roadmap 1.4, #500).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        AuditSubjects.ByIds((AuditSubjects.Incident, IncidentId), (AuditSubjects.ReleaseRequest, RequestId));
}

/// <summary>A part of a free text the clerk withholds: its start and length in the text as shown, and the reason.</summary>
public sealed record ReleaseSpanInput(int Start, int Length, string ReasonCode);

/// <summary>The clerk's decision on one element (D10, D15).</summary>
/// <param name="Reviewed">For free text: "I have read this text and withheld what the law requires".</param>
public sealed record ReleaseDecisionEntry(
    string Key, string Decision, string? ReasonCode, [property: AuditRedact(AuditMask.Omit)] string? Note, bool Reviewed,
    IReadOnlyList<ReleaseSpanInput>? Spans);

/// <summary>A confirmation the clerk makes: <c>Age</c> for a person (<c>person.{id}</c>, <c>arrest.{id}</c>, <c>citation.{id}</c>) or <c>Location</c>.</summary>
public sealed record ReleaseConfirmationEntry(string Kind, string Key);

/// <summary>Records the clerk's decisions and confirmations on a draft copy; returns its new version.</summary>
[RequiresPermission(Permissions.ReleasePrepare)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseCopy, SubjectKey = nameof(Id))]
public sealed record SetReleaseCopyDecisionsCommand(
    Guid Id, Guid? ExpectedVersion, IReadOnlyList<ReleaseDecisionEntry> Decisions, IReadOnlyList<ReleaseConfirmationEntry>? Confirmations = null)
    : IRequest<string>;

/// <summary>Discards a draft copy with a reason. An issued copy is never discarded.</summary>
[RequiresPermission(Permissions.ReleasePrepare)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseCopy, SubjectKey = nameof(Id))]
public sealed record DiscardReleaseCopyCommand(Guid Id, Guid? ExpectedVersion, [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest;

/// <summary>
/// The workbench (D10 to D17): a copy's elements as they stand today, read through the section queries with the caller's
/// permissions, each with its protection and the clerk's decision. An element withheld by law, or one the caller cannot
/// read, has no value. Free text is returned as the caller can already read it, for review, with the mandatory spans the
/// copy will withhold marked on it (and the pseudonym that replaces a name); a client shows it as the record, never as
/// the copy.
/// </summary>
[RequiresPermission(Permissions.ReleaseRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.ReleaseCopy, SubjectKey = nameof(Id), OpensRecord = true)]
public sealed record GetReleaseCopyQuery(Guid Id) : IRequest<ReleaseCopyDto?>;

/// <param name="Replacement">The pseudonym that replaces a victim's name, printed in brackets; null for a withheld part.</param>
/// <param name="PrintedCitation">What the copy prints for a withheld part (<c>[Withheld: …]</c>), as the issue prints it.</param>
/// <param name="ReasonLabel">Why the system withholds it, for the clerk.</param>
public sealed record ReleaseMandatorySpanDto(
    int Start, int Length, string ReasonCode, string? Replacement, string PrintedCitation = "", string? ReasonLabel = null);

public sealed record ReleaseClerkSpanDto(int Start, int Length, string ReasonCode);

/// <param name="Value">The value as it would be included; null where the law withholds it or the caller cannot read it.</param>
/// <param name="Protection"><c>None</c>, <c>Withheld</c>, <c>Pseudonym</c>, <c>NeedsAgeConfirmation</c>, <c>NeedsLocationConfirmation</c> or <c>Unreadable</c>.</param>
/// <param name="Decision"><c>Included</c>, <c>Withheld</c>, or null while undecided.</param>
/// <param name="ChangedSinceDecided">
/// Included, and the element no longer allows it (its content changed, it is now protected, or it now waits for a review
/// or a confirmation not made): it counts as undecided and is undecided again on the next save.
/// </param>
/// <param name="PrintedCitation">For a withheld element, the citation the copy prints, as stored with the decision.</param>
/// <param name="ProtectionPending">
/// The law withholds the element and the copy's decision does not say so yet (undecided, or withheld under another reason): the next
/// save of it records that, and the issue refuses until then.
/// </param>
public sealed record ReleaseCopyElementDto(
    string Key,
    string Label,
    string? Value,
    bool IsFreeText,
    bool IsBasic,
    string Protection,
    string? ProtectionNote,
    string? ConfirmationKey,
    bool Confirmed,
    string? Decision,
    string? ReasonCode,
    string? ReasonLabel,
    string? Note,
    bool Reviewed,
    IReadOnlyList<ReleaseClerkSpanDto> ClerkSpans,
    IReadOnlyList<ReleaseMandatorySpanDto> MandatorySpans,
    bool ChangedSinceDecided,
    string? PrintedCitation = null,
    bool ProtectionPending = false);

public sealed record ReleaseCopySectionDto(string Title, IReadOnlyList<ReleaseCopyElementDto> Elements);

public sealed record ReleaseReasonDto(string Code, string Label, string PrintedCitation, bool NeedsRuling, bool NeedsNote);

public sealed record ReleaseRequiredConfirmationDto(string Key, string Label, bool Confirmed);

/// <summary>A law a victim's pseudonym may rest on in the agency's state (D13), for the workbench's "Record a pseudonym".</summary>
public sealed record ReleasePseudonymBasisDto(string Code, string Label);

/// <param name="Refusal">Why no copy of this incident can be issued (one of <see cref="ReleaseRefusals"/>), or null.</param>
/// <param name="Undecided">How many elements still wait for a decision; issue needs none.</param>
/// <param name="Warnings">Notes for the clerk, such as Texas's 552.108(c-1) where a person on the report is deceased.</param>
/// <param name="ProtectedReasonCode">
/// The code everything withheld for a protected person carries in the agency's state: the copy does not list those items,
/// it prints <paramref name="ProtectedLine"/> once instead (D17). While the agency prints an order of nondisclosure's items on
/// that line too (3.3 D26), they carry it here as well.
/// </param>
/// <param name="ProtectedLine">The one line the copy prints when anything was withheld for a protected person.</param>
/// <param name="PseudonymBases">The laws a pseudonym may rest on in the agency's state (Texas: CCP ch. 58's subchapters).</param>
/// <param name="HasRulingStep">
/// The agency's state has a ruling step (Texas: an Attorney General decision, Gov't Code 552.301): only then does
/// withholding under a reason that <c>needsRuling</c> call for one (D8).
/// </param>
/// <param name="AttachmentCount">
/// How many files the incident holds that the preparer may see listed (roadmap 1.8, D28): a withheld one counts, a removed one
/// does not. None of them is ever in a copy; when there are any, <paramref name="Warnings"/> says so (unless the copy is
/// refused, <paramref name="Refusal"/>, which already says to answer without it). Null when the preparer
/// may not list the incident's files (no <c>records.read</c>, or an incident they may not access), so nothing is said of
/// how many it holds.
/// </param>
/// <param name="RefusalText">What <paramref name="Refusal"/> means, for the preparer.</param>
/// <param name="WithholdsUnseen">
/// The law withholds something that the preparer cannot open, so no element is of it: the copy prints
/// <paramref name="ProtectedLine"/> all the same, and <paramref name="Warnings"/> says so.
/// </param>
/// <param name="RecordsCheckState">
/// For a report Records has not checked as it stands, while the agency has Records check approved reports (post-MVP item
/// 14): <c>Due</c> ("Not yet checked by Records") or <c>WithOfficer</c> (sent back for a correction). Null otherwise. It is
/// for the page that prepares the copy only: nothing waits for the check, and the copy itself never carries it.
/// </param>
/// <param name="RecordsSentBackAtUtc">When Records sent the report back, for one that is with the officer.</param>
public sealed record ReleaseCopyDto(
    Guid Id,
    Guid RequestId,
    string RequestNumber,
    int Sequence,
    string Kind,
    string Status,
    Guid IncidentId,
    long RecordNumber,
    string IncidentNumber,
    string? Refusal,
    IReadOnlyList<ReleaseCopySectionDto> Sections,
    IReadOnlyList<ReleaseRequiredConfirmationDto> RequiredConfirmations,
    IReadOnlyList<ReleaseReasonDto> Reasons,
    int Undecided,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> PreparedBy,
    DateTime CreatedAtUtc,
    DateTime? IssuedAtUtc,
    DateTime? DiscardedAtUtc,
    string Version,
    string ProtectedReasonCode = "",
    string ProtectedLine = "",
    IReadOnlyList<ReleasePseudonymBasisDto>? PseudonymBases = null,
    bool HasRulingStep = false,
    int? AttachmentCount = null,
    string? RefusalText = null,
    bool WithholdsUnseen = false,
    string? RecordsCheckState = null,
    DateTime? RecordsSentBackAtUtc = null) : IAuditSubjects
{
    /// <summary>The workbench shows the incident's content: the audit names it beside the copy.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.Incident, IncidentId)];
}

/// <summary>A copy as the request page lists it.</summary>
public sealed record ReleaseCopySummaryDto(
    Guid Id, int Sequence, string Kind, string Status, Guid IncidentId, long RecordNumber, DateTime CreatedAtUtc, DateTime? IssuedAtUtc);

public sealed class CreateReleaseCopyValidator : AbstractValidator<CreateReleaseCopyCommand>
{
    public CreateReleaseCopyValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.Kind).Must(k => ReleaseCopies.Kinds.Contains(k)).WithMessage($"Use one of: {string.Join(", ", ReleaseCopies.Kinds)}.");
        RuleFor(x => x.FromCopyId).NotEqual(Guid.Empty);
    }
}

public sealed class SetReleaseCopyDecisionsValidator : AbstractValidator<SetReleaseCopyDecisionsCommand>
{
    /// <summary>More than a report's elements, fewer than would let one request do real harm.</summary>
    public const int MaxDecisions = 2000;

    public SetReleaseCopyDecisionsValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Decisions).Cascade(CascadeMode.Stop)
            .NotNull().Must(d => d.Count <= MaxDecisions).WithMessage($"At most {MaxDecisions} decisions at once.");
        RuleForEach(x => x.Decisions).NotNull().ChildRules(d =>
        {
            d.RuleFor(x => x.Key).NotEmpty().MaximumLength(ReleaseCopies.ElementKeyMaxLength);
            d.RuleFor(x => x.Decision).Must(v => v is ReleaseCopies.Included or ReleaseCopies.Withheld)
                .WithMessage($"Use {ReleaseCopies.Included} or {ReleaseCopies.Withheld}.");
            d.RuleFor(x => x.ReasonCode).MaximumLength(40);
            d.RuleFor(x => x.Note).MaximumLength(ReleaseCopies.NoteMaxLength);
            d.RuleFor(x => x.Spans).Must(s => s is null || s.Count <= ReleaseCopies.MaxSpansPerElement)
                .WithMessage($"At most {ReleaseCopies.MaxSpansPerElement} withheld parts in one item.");
            d.RuleForEach(x => x.Spans).NotNull();
        });
        RuleFor(x => x.Confirmations).Must(c => c is null || c.Count <= MaxDecisions);
        RuleForEach(x => x.Confirmations).NotNull().ChildRules(c =>
        {
            c.RuleFor(x => x.Kind).Must(k => k is ReleaseCopies.AgeConfirmation or ReleaseCopies.LocationConfirmation)
                .WithMessage($"Use {ReleaseCopies.AgeConfirmation} or {ReleaseCopies.LocationConfirmation}.");
            c.RuleFor(x => x.Key).NotEmpty().MaximumLength(ReleaseCopies.ElementKeyMaxLength);
        });
    }
}

public sealed class DiscardReleaseCopyValidator : AbstractValidator<DiscardReleaseCopyCommand>
{
    public DiscardReleaseCopyValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(ReleaseCopies.NoteMaxLength);
    }
}

public sealed class GetReleaseCopyValidator : AbstractValidator<GetReleaseCopyQuery>
{
    public GetReleaseCopyValidator() => RuleFor(x => x.Id).NotEmpty();
}

internal static class CopyRules
{
    public const string NotFound = "Copy record not found.";

    /// <summary>
    /// The workbench's notice of the incident's files (roadmap 1.8, D28), from how many the preparer may see listed: none when
    /// it has none, and a notice that they may not see them when they may not list them at all, so the files a request covers
    /// are never forgotten because the copy cannot carry them.
    /// </summary>
    public static string? AttachmentNotice(int? count) => count switch
    {
        null => "Files attached to this incident are never in a release copy, and you may not see whether it has any. Ask someone " +
                "who can: a request that covers them is answered outside this copy.",
        0 => null,
        1 => "This incident has 1 attachment; it is not in the copy. A request that covers it is answered outside this copy.",
        _ => $"This incident has {count} attachments; they are not in the copy. A request that covers them is answered outside this copy.",
    };

    /// <summary>A copy is the incident's content: every read and write of one needs <c>incident.read</c> (D23).</summary>
    public static void RequireIncidentRead(ICurrentUserContext currentUser)
    {
        if (!currentUser.HasPermission(Permissions.IncidentRead))
            throw new UnauthorizedAccessException("A release copy needs permission to read incidents.");
    }

    /// <summary>The caller's agency's copies of incidents they can see.</summary>
    public static IQueryable<ReleaseCopy> Visible(IApplicationDbContext db)
    {
        var access = db.Access;
        var incidents = db.Incidents.WhereVisibleTo(access).Select(i => i.Id);
        return db.ReleaseCopies.WhereVisibleTo(access).Where(c => incidents.Contains(c.RecordId));
    }

    /// <summary>One of them, but not an issued one that tells of a sealed arrest (<see cref="ClosedBySealsAsync"/>).</summary>
    public static async Task<ReleaseCopy> FindAsync(IApplicationDbContext db, Guid id, CancellationToken cancellationToken) =>
        await Visible(db).FirstOrDefaultAsync(c => c.Id == id, cancellationToken) is { } copy && !await IsClosedBySealAsync(db, id, cancellationToken)
            ? copy
            : throw new InvalidOperationException(NotFound);

    /// <summary>
    /// Of <paramref name="copies"/>, the issued ones that tell of a report or an arrest whose seal is closed to the caller (roadmap 1.20; 3.3
    /// D25): whoever issued it decided on the arrest, printed or withheld, and it was sealed since. To them such a copy is one that does not
    /// exist; the custodian of records still has it. An arrest that the issuer could not open left no decision and is not named on the copy, which
    /// says only that something was withheld: such a copy stays. A draft is not among them either: it shows the report as the caller sees it now,
    /// with no word of a sealed arrest, and none can be issued of a report that has one (D26).
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> ClosedBySealsAsync(
        IApplicationDbContext db, IQueryable<ReleaseCopy> copies, CancellationToken cancellationToken)
    {
        var issued = copies.AsNoTracking().Where(c => c.Status == ReleaseCopies.Issued);
        var reports = await issued.Select(c => new { c.Id, c.RecordId }).ToListAsync(cancellationToken);
        if (reports.Count == 0)
            return new HashSet<Guid>();
        // The keys are read and taken apart here: how a database writes an id as text is its own.
        var arrests = await issued
            .SelectMany(c => c.Decisions.Where(d => d.ElementKey.StartsWith(ArrestKeyPrefix)), (c, d) => new { c.Id, d.ElementKey })
            .ToListAsync(cancellationToken);
        var told = arrests.Select(d => (CopyId: d.Id, RecordId: ArrestOf(d.ElementKey)))
            .Concat(reports.Select(r => (CopyId: r.Id, RecordId: (Guid?)r.RecordId)))
            .Distinct().ToList();
        var records = told.Select(t => t.RecordId).OfType<Guid>().Distinct().ToList();
        var closed = await db.RestrictedRecords.SealsClosedTo(db.Access).Where(id => records.Contains(id)).ToHashSetAsync(cancellationToken);
        return told.Where(t => t.RecordId is { } id && closed.Contains(id)).Select(t => t.CopyId).ToHashSet();
    }

    /// <summary><see cref="ClosedBySealsAsync"/>, of one copy.</summary>
    public static async Task<bool> IsClosedBySealAsync(IApplicationDbContext db, Guid id, CancellationToken cancellationToken) =>
        (await ClosedBySealsAsync(db, Visible(db).Where(c => c.Id == id), cancellationToken)).Count > 0;

    private const string ArrestKeyPrefix = "arrest.";

    /// <summary>The arrest an arrest's element is about: its key is <c>arrest.{id}</c> and what of the arrest it is.</summary>
    private static Guid? ArrestOf(string key)
    {
        var id = key.AsSpan(ArrestKeyPrefix.Length);
        var end = id.IndexOf('.');
        return Guid.TryParse(end < 0 ? id : id[..end], out var arrest) ? arrest : null;
    }

    /// <summary>A closed request's copies are not changed until it is reopened with a reason (D7).</summary>
    public static async Task EnsureRequestOpenAsync(IApplicationDbContext db, ReleaseCopy copy, CancellationToken cancellationToken)
    {
        var status = await db.ReleaseRequests.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(r => r.Id == copy.RequestId).Select(r => r.Status).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException(NotFound);
        if (status == ReleaseRequests.Closed)
            throw new DomainException("release.closed", "The request is closed. Reopen it first.");
    }

    /// <summary>
    /// The age confirmations the caller sees and may make: a person on the report's only with <c>records.read</c>, a
    /// linked arrest's or citation's only with that record type's read permission and while its module is on, so nobody
    /// attests to the age of a person they cannot see (D22); one on a linked record that is sealed or under an order of nondisclosure only
    /// when the caller may see such records (3.3 D25). Without it the copy still needs the confirmation (issue
    /// checks it), but the caller is told only that a person they cannot read needs one, never which.
    /// </summary>
    public static IReadOnlyList<ReleaseAgeConfirmation> ConfirmationsShown(ReleaseBuild build, ICurrentUserContext currentUser) =>
        build.RequiredAgeConfirmations.Where(c => c.SwitchedOffModule is null && !c.IsHidden
                && (!c.Key.StartsWith("person.", StringComparison.Ordinal) || currentUser.HasPermission(Permissions.RecordsRead))
                // A person listed on a linked arrest or citation: that record's reader who can also read people.
                && (!c.Key.Contains(".involvement.", StringComparison.Ordinal) || currentUser.HasPermission(Permissions.RecordsRead))
                && (!c.Key.StartsWith("arrest.", StringComparison.Ordinal) || currentUser.HasPermission(Permissions.ArrestRead))
                && (!c.Key.StartsWith("citation.", StringComparison.Ordinal) || currentUser.HasPermission(Permissions.CitationRead)))
            .ToList();

    /// <summary>
    /// The read permissions the included elements' sections need in the record itself (D23): the people and the
    /// narratives <c>records.read</c>, an arrest <c>arrest.read</c>, the offenses and charges <c>charge.read</c>, the
    /// location <c>location.read</c>.
    /// </summary>
    public static IReadOnlyCollection<string> SectionPermissions(IEnumerable<string> includedKeys)
    {
        var needed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var key in includedKeys)
        {
            if (key.StartsWith("person.", StringComparison.Ordinal) || key.StartsWith("narrative.", StringComparison.Ordinal))
                needed.Add(Permissions.RecordsRead);
            if (key.StartsWith("arrest.", StringComparison.Ordinal))
                needed.Add(Permissions.ArrestRead);
            if (key == "incident.offenses" || key.EndsWith(".charges", StringComparison.Ordinal))
                needed.Add(Permissions.ChargeRead);
            if (key == "incident.location")
                needed.Add(Permissions.LocationRead);
        }
        return needed;
    }

    /// <summary>
    /// D12(a): a law enforcement record concerning a child is not disclosed to the public (Texas: Family Code 58.008(b)).
    /// A deleted arrest or citation of a juvenile still refuses the copy (fails closed): a deletion is not a finding that
    /// the record was wrong, and it can be undone.
    /// </summary>
    public static void EnsureReleasable(ReleaseBuild build)
    {
        if (build.Refusal is { } code)
            throw new DomainException(code, ReleaseRefusals.Message(code));
    }
}

public sealed class CreateReleaseCopyHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IncidentReleaseBuilder builder)
    : IRequestHandler<CreateReleaseCopyCommand, Guid>
{
    public async Task<Guid> Handle(CreateReleaseCopyCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        CopyRules.RequireIncidentRead(currentUser);
        var found = await RequestRules.FindAsync(db, request.RequestId, cancellationToken);
        // An incident the caller cannot see is not found, whether or not the request names it: the request's view lists only
        // the incidents the caller can see, so a different answer would tell them that it names a hidden one.
        if (!await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access).AnyAsync(i => i.Id == request.IncidentId, cancellationToken))
            throw new InvalidOperationException("Incident record not found.");
        if (found.RecordLinks.All(l => l.RecordType != ReleaseCopies.IncidentRecord || l.RecordId != request.IncidentId))
            throw new InvalidOperationException("The request does not name that incident. Add it to the request first.");

        var build = await builder.BuildAsync(request.IncidentId, cancellationToken);
        CopyRules.EnsureReleasable(build);
        var state = (await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken)).State;

        IReadOnlyCollection<(string Key, ReleaseReason? Reason, string? Fingerprint, bool Included)> initial;
        if (request.FromCopyId is { } fromId)
        {
            var from = await CopyRules.Visible(db).AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == fromId && c.RecordId == request.IncidentId && c.Status == ReleaseCopies.Issued, cancellationToken)
                ?? throw new InvalidOperationException(CopyRules.NotFound);
            if (await CopyRules.IsClosedBySealAsync(db, from.Id, cancellationToken))
                throw new InvalidOperationException(CopyRules.NotFound);
            initial = from.Decisions
                .Select(d => (d.ElementKey, ReleaseReasons.Find(state, d.ReasonCode), d.Fingerprint, d.IsIncluded))
                .ToList();
        }
        else if (request.Kind == ReleaseCopies.BasicInformation)
            initial = build.For(request.Kind)
                .Where(e => !e.StartsUndecidedInBasic && !e.IsFreeText && e.Protection == ReleaseProtection.None)
                .Select(e => (e.Key, (ReleaseReason?)null, (string?)null, true))
                .ToList();
        else
            initial = [];

        var sequence = (await db.ReleaseCopies.Where(c => c.RequestId == found.Id).MaxAsync(c => (int?)c.Sequence, cancellationToken) ?? 0) + 1;
        var copy = ReleaseCopy.Create(found, sequence, request.Kind, build.IncidentId, build.RecordNumber, initial,
            build.FactsFor(request.Kind), state, tenant.GetUserId(), DateTime.UtcNow);
        db.ReleaseCopies.Add(copy);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Two copies started under one request at once took the same number (the unique request and sequence).
            if (await db.ReleaseCopies.AsNoTracking()
                    .AnyAsync(c => c.RequestId == found.Id && c.Sequence == sequence && c.Id != copy.Id, cancellationToken))
                throw new DbUpdateConcurrencyException("Another copy was started under this request at the same time. Try again.", ex);
            throw;
        }
        return copy.Id;
    }
}

public sealed class SetReleaseCopyDecisionsHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IncidentReleaseBuilder builder)
    : IRequestHandler<SetReleaseCopyDecisionsCommand, string>
{
    public async Task<string> Handle(SetReleaseCopyDecisionsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        CopyRules.RequireIncidentRead(currentUser);
        var copy = await CopyRules.FindAsync(db, request.Id, cancellationToken);
        copy.EnsureVersion(request.ExpectedVersion);
        await CopyRules.EnsureRequestOpenAsync(db, copy, cancellationToken);

        // The elements as they stand now, with this preparer's permissions; protections read to decide.
        var build = await builder.BuildAsync(copy.RecordId, cancellationToken);
        CopyRules.EnsureReleasable(build);
        var state = (await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken)).State;

        // Victim pseudonyms (roadmap 1.27): a preparer who was shown a victim's details masked does not include them on
        // the copy, which prints the record.
        var elements = build.For(copy.Kind).ToDictionary(e => e.Key);
        var included = request.Decisions.Where(d => d.Decision == ReleaseCopies.Included && elements.ContainsKey(d.Key)).ToList();
        if (included.Count > 0)
        {
            var workbench = await WorkbenchScreen.LoadAsync(db, currentUser, build, included.Select(d => elements[d.Key]), cancellationToken);
            var refused = included.Where(d => workbench.IncludesMasked(elements[d.Key],
                    (d.Spans ?? []).Select(s => (s.Start, s.Length)).ToList()))
                .Select(d => new FluentValidation.Results.ValidationFailure(nameof(request.Decisions), WorkbenchScreen.IncludesMaskedMessage)
                {
                    CustomState = d.Key,
                })
                .ToList();
            if (refused.Count > 0)
                throw new FluentValidation.ValidationException(refused);
        }

        copy.Decide(
            request.Decisions.Select(d => new ReleaseDecisionInput(d.Key, d.Decision, d.ReasonCode, d.Note, d.Reviewed,
                d.Spans?.Select(s => new ReleaseClerkSpan(s.Start, s.Length, s.ReasonCode)).ToList())).ToList(),
            (request.Confirmations ?? []).Select(c => (c.Kind, c.Key)).ToList(),
            build.FactsFor(copy.Kind), state, tenant.GetUserId(), DateTime.UtcNow,
            CopyRules.ConfirmationsShown(build, currentUser).Select(c => c.Key).ToList());
        await db.SaveChangesAsync(cancellationToken);
        return copy.ContentVersion.ToString();
    }
}

public sealed class DiscardReleaseCopyHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<DiscardReleaseCopyCommand>
{
    public async Task Handle(DiscardReleaseCopyCommand request, CancellationToken cancellationToken)
    {
        RequestRules.RequireAgency(tenant);
        CopyRules.RequireIncidentRead(currentUser);
        var copy = await CopyRules.FindAsync(db, request.Id, cancellationToken);
        copy.EnsureVersion(request.ExpectedVersion);
        await CopyRules.EnsureRequestOpenAsync(db, copy, cancellationToken);
        copy.Discard(request.Reason, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class GetReleaseCopyHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IUserLookupService users, IncidentReleaseBuilder builder,
    TimeProvider? clock = null)
    : IRequestHandler<GetReleaseCopyQuery, ReleaseCopyDto?>
{
    private static readonly string[] SectionOrder =
        [IncidentReleaseBuilder.OffenseReport, IncidentReleaseBuilder.Persons, IncidentReleaseBuilder.Arrests, IncidentReleaseBuilder.Narratives];

    /// <summary>For a preparer who cannot open an arrest that an order withholds: what the copy will say, and nothing of what it is (3.3 D25).</summary>
    public const string UnseenNotice =
        "The law protects something on this report that you cannot open. It is withheld, and the copy says that information confidential by law was withheld.";

    public async Task<ReleaseCopyDto?> Handle(GetReleaseCopyQuery request, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        CopyRules.RequireIncidentRead(currentUser);
        var copy = await CopyRules.Visible(db).AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.Id, cancellationToken);
        if (copy is null || await CopyRules.IsClosedBySealAsync(db, copy.Id, cancellationToken))
            return null;
        var number = await db.ReleaseRequests.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(r => r.Id == copy.RequestId).Select(r => new { r.Year, r.Number }).FirstOrDefaultAsync(cancellationToken);
        if (number is null)
            return null;

        var build = await builder.BuildAsync(copy.RecordId, cancellationToken);
        var settings = await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken);
        var state = settings.State;
        // An order of nondisclosure's reason is shown as the one the copy prints (3.3 D26), and named only to a preparer who can open
        // the records under such an order (D25); to anybody else it is a protected person's.
        var orderCode = ReleaseReasons.NondisclosureFor(state).Code;
        var namesOrders = build.NamesOrders;
        ReleaseReason Printed(string code) =>
            ReleaseCopyReport.PrintedReason(state, code, namesOrders ? settings.NondisclosureCitation : NondisclosureReleaseCitations.Shared);
        string? LabelOf(string? code, string? label) => code == orderCode && !namesOrders ? Printed(code).Label : label;
        var elements = build.For(copy);
        var factsOf = elements.ToDictionary(e => e.Key, e => e.Facts);
        var decisions = copy.Decisions.Where(d => !factsOf.TryGetValue(d.ElementKey, out var f) || !ReleaseCopy.WithholdingLapsed(d, f, state))
            .ToDictionary(d => d.ElementKey);

        // Victim pseudonyms (roadmap 1.27): what a preparer who may not see a victim's details is shown (WorkbenchScreen).
        var workbench = await WorkbenchScreen.LoadAsync(db, currentUser, build, elements, cancellationToken);

        ReleaseCopyElementDto ToDto(ReleaseElement e)
        {
            var decision = decisions.GetValueOrDefault(e.Key);
            var facts = e.Facts;
            return new ReleaseCopyElementDto(
                e.Key, e.Label,
                e.Protection is ReleaseProtection.Withheld or ReleaseProtection.Unreadable ? null : workbench.Shown(e),
                e.IsFreeText, e.IsBasic, e.Protection.ToString(), e.ProtectionNote, e.ConfirmationKey, copy.IsConfirmed(facts),
                decision?.Decision, decision?.ReasonCode == orderCode ? Printed(orderCode).Code : decision?.ReasonCode,
                LabelOf(decision?.ReasonCode, decision?.ReasonLabel), decision?.Note, decision?.Reviewed ?? false,
                decision?.ClerkSpans().Select(s => new ReleaseClerkSpanDto(s.Start, s.Length, s.ReasonCode)).ToList() ?? [],
                e.MandatorySpans.Select(s => new ReleaseMandatorySpanDto(s.Start, s.Length, Printed(s.ReasonCode).Code, s.Replacement,
                    Printed(s.ReasonCode).PrintedCitation, LabelOf(s.ReasonCode, ReleaseReasons.Find(state, s.ReasonCode)?.Label))).ToList(),
                decision is not null && copy.InclusionLapsed(decision, facts),
                decision is not { IsIncluded: false } ? null
                    : decision.ReasonCode == orderCode ? Printed(orderCode).PrintedCitation : decision.PrintedCitation,
                e.Protection == ReleaseProtection.Withheld
                    && decision?.ReasonCode != ReleaseReasons.SystemFor(state, e.WithheldUnder).Code);
        }

        var sections = elements.GroupBy(e => e.Section)
            .OrderBy(g => Array.IndexOf(SectionOrder, g.Key))
            .Select(g => new ReleaseCopySectionDto(g.Key, g.Select(ToDto).ToList()))
            .ToList();

        var warnings = new List<string>();
        if (build.HasDeceasedPerson && state.HasPublicInformationAct && currentUser.HasPermission(Permissions.RecordsRead))
            warnings.Add("A person on this report is deceased: the exception in Gov't Code 552.108(a)(2) does not apply to information " +
                         "that describes or depicts a deceased or incapacitated person other than a peace officer (552.108(c-1)).");

        if (build.WithholdsUnseen)
            warnings.Add(UnseenNotice);

        // Roadmap 1.8, D28: a copy never carries an attachment (images need face, plate and screen redaction that 1.19 does not
        // have), yet a request may cover the files, so the preparer is told how many there are of those they may see.
        // A report that cannot be released at all (a juvenile offender, say) already tells the preparer to answer without a copy.
        var attachmentCount = await AttachmentIndex.CountVisibleAsync(db, currentUser, AttachmentOwnerTypes.Incident, build.IncidentId, cancellationToken);
        if (build.Refusal is null && CopyRules.AttachmentNotice(attachmentCount) is { } attachmentNotice)
            warnings.Add(attachmentNotice);

        // Fees (3.4): the copy can go out all the same. Whether to hold it back until the money came is the agency's to decide.
        if (copy.IsDraft && await ReleaseFeeLists.StillDueAsync(db, copy.RequestId, cancellationToken) is { } due)
            warnings.Add($"{ReleaseFees.Money(due)} of the final charge on this request is not paid. The copy can be issued now or held back until it is paid.");

        var shown = CopyRules.ConfirmationsShown(build, currentUser);
        var confirmations = shown.Select(c => new ReleaseRequiredConfirmationDto(
            c.Key, c.Label, copy.Confirmations.Any(x => x.Kind == ReleaseCopies.AgeConfirmation && x.Key == c.Key))).ToList();
        var switchedOff = build.RequiredAgeConfirmations.Where(c => c.SwitchedOffModule is not null && !c.IsHidden).ToList();
        if (shown.Count + switchedOff.Count < build.RequiredAgeConfirmations.Count)
            confirmations.Add(new ReleaseRequiredConfirmationDto("unreadable", "A person you cannot read about", false));
        foreach (var module in switchedOff.Select(c => c.SwitchedOffModule!).DistinctBy(m => m.Key))
            confirmations.Add(new ReleaseRequiredConfirmationDto($"module.{module.Key}",
                $"{module.Name} is switched off for this agency. A person on a linked record needs their age confirmed, " +
                "which can be done once it is switched on again.", false));
        // Names only, never the e-mail address a user with no name set would fall back to.
        var preparers = await users.GetNamesInJurisdictionAsync(copy.Preparers.Select(p => p.UserId), tenant.GetJurisdictionId(), cancellationToken);

        // Records' check after approval (post-MVP item 14): a plain mark for the preparer, never part of the copy, and
        // only while the copy is a draft: an issued or discarded copy tells nothing of where the report stands now.
        var recordsCheck = copy.Status == ReleaseCopies.Draft
            ? (await RecordsCheckMarks.ForAsync(db, agencyId, [copy.RecordId], clock ?? TimeProvider.System, cancellationToken))
                .GetValueOrDefault(copy.RecordId)
            : default;

        return new ReleaseCopyDto(
            copy.Id, copy.RequestId, ReleaseRequests.FormatNumber(number.Year, number.Number), copy.Sequence, copy.Kind, copy.Status,
            build.IncidentId, build.RecordNumber, build.IncidentNumber, build.Refusal, sections, confirmations,
            ReleaseReasons.For(state).Where(r => !r.IsSystem)
                .Select(r => new ReleaseReasonDto(r.Code, r.Label, r.PrintedCitation, r.NeedsRuling, r.NeedsNote)).ToList(),
            elements.Count(e => !decisions.TryGetValue(e.Key, out var d) || copy.InclusionLapsed(d, e.Facts)),
            warnings,
            copy.Preparers.Select(p => preparers.GetValueOrDefault(p.UserId, "Unknown user")).ToList(),
            copy.CreatedAtUtc, copy.IssuedAtUtc, copy.DiscardedAtUtc, copy.ContentVersion.ToString(),
            ReleaseReasons.ProtectedFor(state).Code, ReleaseCopyReport.ProtectedLine(state),
            VictimPseudonyms.For(state).Select(b => new ReleasePseudonymBasisDto(b, VictimPseudonyms.Label(b))).ToList(),
            state.HasPublicInformationAct,
            attachmentCount,
            build.Refusal is { } refusal ? ReleaseRefusals.Message(refusal) : null,
            build.WithholdsUnseen,
            recordsCheck?.State,
            recordsCheck?.SentBackAtUtc);
    }

}

/// <summary>
/// The workbench's values as a preparer is shown them (roadmap 1.27). Every value is shown to a preparer who may not see a
/// victim's details with them masked character for character (<see cref="ScreenSubstitution.Masked"/>), so every span in
/// free text stays an offset into the record's text, and another person's copy of the victim's address or phone is masked
/// as their row on the report is withheld; the incident's own location is kept, as on every screen (the owner's ruling of
/// 7 December 2026), unless it is words somebody typed about a place with no street (roadmap 1.12), which can name the
/// victim. A narrative is masked under every record it is on, as its own screen is. The copy itself is built, fingerprinted
/// and issued from the record, whoever prepares it, so a preparer may not include what they were shown masked unless the
/// copy withholds it (<see cref="IncludesMasked"/>).
/// </summary>
internal sealed class WorkbenchScreen
{
    private readonly ScreenPseudonyms _screens;
    private readonly IReadOnlyDictionary<Guid, IReadOnlyList<Guid?>> _incidentsOf;
    private readonly Guid _incidentId;

    private WorkbenchScreen(ScreenPseudonyms screens, IReadOnlyDictionary<Guid, IReadOnlyList<Guid?>> incidentsOf, Guid incidentId)
    {
        _screens = screens;
        _incidentsOf = incidentsOf;
        _incidentId = incidentId;
    }

    public static async Task<WorkbenchScreen> LoadAsync(
        IApplicationDbContext db, ICurrentUserContext user, ReleaseBuild build, IEnumerable<ReleaseElement> elements,
        CancellationToken cancellationToken)
    {
        var narrativeIds = elements.Select(e => NarrativeOf(e.Key)).OfType<Guid>().Distinct().ToList();
        var incidentsOf = await ScreenPseudonyms.IncidentsOfNarrativesAsync(db, narrativeIds, cancellationToken);
        var screens = await ScreenPseudonyms.LoadAsync(db, user, incidentsOf.Values.SelectMany(x => x).Append(build.IncidentId), cancellationToken);
        return new WorkbenchScreen(screens, incidentsOf, build.IncidentId);
    }

    /// <summary>The element's value as this preparer is shown it (a holder's view of a victim's details is audited).</summary>
    public string? Shown(ReleaseElement e) =>
        _screens.IsEmpty || IsStreetOfIncident(e) ? e.Value : ScreenFor(e).Masked(e.Value);

    private static bool IsStreetOfIncident(ReleaseElement e) => e is { Key: "incident.location", IsFreeText: false } or { IsIncidentStreet: true };

    /// <summary>
    /// Including the element, withholding <paramref name="clerkSpans"/> as well, would put on the copy something this
    /// preparer was shown masked: a masked value that is not free text, or a masked character of free text outside every
    /// span the copy withholds. Nothing is recorded: it reveals nothing.
    /// </summary>
    public bool IncludesMasked(ReleaseElement e, IReadOnlyCollection<(int Start, int Length)> clerkSpans)
    {
        if (_screens.IsEmpty || IsStreetOfIncident(e) || e.Value is null)
            return false;
        var screen = ScreenFor(e);
        if (screen.SeesTrueName)
            return false;
        var masked = screen.Masked(e.Value);
        if (masked is null || masked.IndexOf(PseudonymText.MaskCharacter) < 0)
            return false;
        if (!e.IsFreeText)
            return true;
        // Somebody else's name counts as printed: whether the copy gives it can still change, by an arrest this preparer cannot read too.
        var withheld = e.AlwaysWithheld.Select(s => (s.Start, s.Length)).Concat(clerkSpans).ToList();
        for (var i = 0; i < masked.Length; i++)
            if (masked[i] == PseudonymText.MaskCharacter && e.Value[i] != PseudonymText.MaskCharacter
                && !withheld.Any(s => i >= s.Start && i < s.Start + s.Length))
                return true;
        return false;
    }

    private ScreenSubstitution ScreenFor(ReleaseElement e) =>
        _screens.For(NarrativeOf(e.Key) is { } narrative
            ? _incidentsOf.GetValueOrDefault(narrative, []).Append(_incidentId)
            : [_incidentId]);

    /// <summary>The narrative a narrative element is (its key is <c>narrative.{id}</c>), or null.</summary>
    private static Guid? NarrativeOf(string key) =>
        key.StartsWith("narrative.", StringComparison.Ordinal) && Guid.TryParse(key.AsSpan("narrative.".Length), out var id) ? id : null;

    /// <summary>Why including an element that holds what the preparer was shown masked is refused.</summary>
    public const string IncludesMaskedMessage =
        "This item holds a victim's details you may not see (a pseudonym is on file), and the copy would print them. Withhold the masked parts, or ask a user who may see the victim's name to decide it.";
}
