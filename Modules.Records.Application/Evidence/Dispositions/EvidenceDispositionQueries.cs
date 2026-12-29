using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Dispositions;

/// <summary>
/// One disposition request (roadmap 1.11, D14), with each of its items the caller sees, what it still needs and what was said of it, or null
/// when they may not see it (<see cref="EvidenceDispositionAccess"/>).
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.EvidenceDisposition, SubjectKey = nameof(RequestId))]
public sealed record GetEvidenceDispositionQuery(Guid RequestId) : IRequest<EvidenceDispositionDto?>
{
    /// <summary>
    /// It is read for a paper, which names a victim with a pseudonym by it to everyone: the audit row of the print must not say that the true name was
    /// shown. What a paper that is read outside the agency does not say of a sealed report's item, a custodian of records does not get for one either (3.3 B9).
    /// No caller outside this assembly can set it.
    /// </summary>
    internal bool IsForPrint { get; init; }
}

/// <summary>One page of the disposition requests the caller may see, newest first unless asked otherwise.</summary>
/// <param name="ItemId">Those that item is or was on; none for an item the caller may not see.</param>
/// <param name="AwaitingMySignOff">
/// Those still open, to let something go, with an item whose case officer the caller is and that needs that sign-off. An item they may only
/// sign for in place of an officer who left is not among them (<see cref="EvidenceDispositionItemDto.CallerMaySignAsCaseOfficer"/>).
/// </param>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.List)]
public sealed record GetEvidenceDispositionsPageQuery(
    EvidenceDispositionStatus? Status = null,
    EvidenceDispositionKind? Kind = null,
    Guid? ItemId = null,
    bool AwaitingMySignOff = false,
    [property: AuditKeep] string SortField = EvidenceDispositionSortFields.Requested,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<EvidenceDispositionListItemDto>>;

/// <summary>The columns the list of disposition requests sorts by.</summary>
public static class EvidenceDispositionSortFields
{
    public const string Requested = "requested";
    public const string Number = "number";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Requested, Number };
}

/// <summary>One disposition request in the list of them.</summary>
/// <param name="ItemCount">The items still on it that the caller sees: not one its page tells them of by its tag alone.</param>
public sealed record EvidenceDispositionListItemDto(
    Guid Id,
    long RecordNumber,
    EvidenceDispositionKind Kind,
    EvidenceDispositionStatus Status,
    Guid RequestedByUserId,
    string RequestedByName,
    DateTime RequestedAtUtc,
    int ItemCount) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.EvidenceDisposition, Id);
}

/// <summary>One disposition request.</summary>
/// <param name="TermsVersion">The version of the terms in force, which every act on the request names.</param>
/// <param name="EarlierTerms">What was asked for before it was changed, newest first.</param>
/// <param name="WordsWithheld">
/// The reasons, notes, references, prosecutor's particulars, whom a return goes back to and what the state's law asks for are left out: they are for whoever works on it, who holds
/// <c>evidence.custody</c> or <c>evidence.approve-disposition</c> or is the case officer of an item on it. And only where they may see everyone
/// the request gives, or gave, its items back to, as what was typed may name them, and no item was ever on it from a report sealed to them
/// (roadmap 1.20): it is then said neither what was typed nor whom the items go to, or are kept by.
/// </param>
/// <param name="PartNotShown">
/// Part of the request is out of the caller's sight, so they can neither change what it asks for nor decide it. A holder of
/// <c>evidence.custody</c> may still take an item they see off it, and cancel it.
/// </param>
/// <param name="NeedsDestructionWitness">For a destruction: whether the agency asks for a witness now.</param>
public sealed record EvidenceDispositionDto(
    Guid Id,
    long RecordNumber,
    EvidenceDispositionKind Kind,
    EvidenceDispositionStatus Status,
    int TermsVersion,
    EvidenceDispositionTermsDto Terms,
    IReadOnlyList<EvidenceDispositionTermsDto> EarlierTerms,
    Guid RequestedByUserId,
    string RequestedByName,
    DateTime RequestedAtUtc,
    DateTime? CancelledAtUtc,
    Guid? CancelledByUserId,
    string? CancelledByName,
    string? CancelReason,
    bool WordsWithheld,
    bool PartNotShown,
    bool? NeedsDestructionWitness,
    IReadOnlyList<EvidenceDispositionItemDto> Items) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        Items.Select(i => AuditSubject.ById(AuditSubjects.EvidenceItem, i.ItemId)).Prepend(AuditSubject.ById(AuditSubjects.EvidenceDisposition, Id));
}

/// <summary>What was asked for, in one version of it.</summary>
/// <param name="CourtOrderId">The order of the register that is its basis, for a reader who may open it.</param>
/// <param name="OrderCourt">The court of an order the request names without the register, with <paramref name="OrderNumber"/>.</param>
/// <param name="State">What the law of the agency's state asks for; null where it asks for nothing, and where the words are withheld.</param>
/// <param name="RecipientNameId">Whom a return goes back to, by the record they have now; null for a reader who is not shown them.</param>
/// <param name="RecipientName">Their name as it was when these terms were set.</param>
/// <param name="RecipientNotShown">It goes back to someone the reader may not see in the name index, or whom the screens show by a pseudonym.</param>
/// <param name="RecipientMergedSince">
/// The record these terms named was merged into another since, and <paramref name="RecipientNameId"/> is that one. Nothing is approved again for
/// it, as it is said to be the same person or organization: whoever approves or hands over compares the two first.
/// </param>
/// <param name="OrderCondition">What the order named by court and number makes the return conditional on.</param>
/// <param name="RelinkReason">Why the recipient was corrected from the name index, where that is what made this version.</param>
public sealed record EvidenceDispositionTermsDto(
    int Version,
    string? Reason,
    string? PartyCode,
    string? PartyReference,
    string? DestructionMethodCode,
    DateOnly? ReviewOn,
    Guid? CourtOrderId,
    bool OrderDirectsDisposition,
    string? OrderCourt,
    string? OrderNumber,
    EvidenceStateTerms? State,
    Guid? RecipientNameId,
    string? RecipientName,
    bool RecipientNotShown,
    bool RecipientMergedSince,
    string? OrderCondition,
    string? RelinkReason,
    Guid RecordedByUserId,
    string RecordedByName,
    DateTime RecordedAtUtc);

/// <summary>An item on a disposition request.</summary>
/// <param name="TagOnly">
/// Still on the request, under a legal hold, and told by its tag and where it is kept alone, as <see cref="EvidenceItemDto.TagOnly"/>: whatever
/// else is asked of it waits for a custodian of records. Everything else is null, empty or false.
/// </param>
/// <param name="State">Where it stands on the request: open, or how it left it.</param>
/// <param name="SignOffsNeeded">
/// The sign-offs it still needs before it can be approved, on the terms in force. None once it has left the request. That the prosecutor's stands
/// but does not say the ground is told only to whom the words are.
/// </param>
/// <param name="Blockers">
/// The codes of the rules an approval, or carrying it out, would be refused by now, the sign-offs aside; for a destruction that waits for its
/// witness, their confirmation, an approval set aside since included: that destruction is corrected before the item is approved again. Of a return
/// they say too that whom it goes back to is no longer in the name index. None once it has left the request.
/// </param>
/// <param name="MayGoOn">
/// The first day the state's law lets it go, counted from its notices, which may be still to come: it can be approved before that, and not
/// carried out. Null where the law counts none, and where the words are withheld.
/// </param>
/// <param name="ProsecutorMustAttest">What the prosecutor's document must say, where the law asks it; null where the words are withheld.</param>
/// <param name="AttestationsNeeded">What whoever carries it out confirms: of a return in every state, else where the state's law asks it. None where the words are withheld.</param>
/// <param name="IsCaseOfficer">The caller is its case officer, who signs it off (not said of an item that has left the request).</param>
/// <param name="CallerMaySignAsCaseOfficer">
/// It still needs the case officer's sign-off, and the caller may give it: as its case officer, or as a supervisor in place of one who left.
/// </param>
/// <param name="CallerMayRecordProsecutor">
/// It still needs the prosecutor's sign-off, and the caller may record it: they hold <c>evidence.custody</c>, and neither asked for the item's
/// disposition nor approved it. Of a destruction that waits for its witness, nor did they record it or watch it: their sign-off would have its
/// confirmation refused.
/// </param>
/// <param name="CallerMayDecide">
/// The caller may approve or deny it: it has no approval that counts, and they see all of the request, hold the permission and had no part in
/// the item.
/// </param>
/// <param name="CallerMayCarryOut">
/// The caller may carry it out now: it is approved and nothing stands in its way, and they see all of the request, hold <c>evidence.custody</c>,
/// and neither approved the item nor recorded the prosecutor's sign-off on it.
/// </param>
/// <param name="Outcome">What was carried out, or the destruction that waits for its witness.</param>
/// <param name="EarlierDenials">The denials of the item on other requests, newest first.</param>
public sealed record EvidenceDispositionItemDto(
    Guid ItemId,
    string TagNumber,
    bool TagOnly,
    string? CategoryCode,
    string? RetentionClass,
    EvidenceStatus? Status,
    string? LocationPath,
    EvidenceDispositionItemState State,
    DateTime? EndedAtUtc,
    string? EndedByName,
    IReadOnlyList<EvidenceSignOffKind> SignOffsNeeded,
    IReadOnlyList<string> Blockers,
    DateOnly? MayGoOn,
    string? ProsecutorMustAttest,
    IReadOnlyList<EvidenceAttestation> AttestationsNeeded,
    bool IsCaseOfficer,
    bool CallerMaySignAsCaseOfficer,
    bool CallerMayRecordProsecutor,
    bool CallerMayDecide,
    bool CallerMayCarryOut,
    EvidenceDispositionOutcomeDto? Outcome,
    IReadOnlyList<EvidenceDispositionSignOffDto> SignOffs,
    IReadOnlyList<EvidenceDispositionDecisionDto> Decisions,
    IReadOnlyList<EvidenceDispositionDecisionDto> EarlierDenials)
{
    /// <summary>An item still on the request that the reader is told of by its tag alone (<see cref="EvidenceItemRules.TagOnly"/>).</summary>
    internal static EvidenceDispositionItemDto OfTagOnly(EvidenceItem item) => new(
        item.Id, item.TagNumber, TagOnly: true, CategoryCode: null, RetentionClass: null, Status: null, item.LocationPath,
        EvidenceDispositionItemState.Open, EndedAtUtc: null, EndedByName: null, SignOffsNeeded: [], Blockers: [], MayGoOn: null,
        ProsecutorMustAttest: null, AttestationsNeeded: [], IsCaseOfficer: false, CallerMaySignAsCaseOfficer: false, CallerMayRecordProsecutor: false,
        CallerMayDecide: false, CallerMayCarryOut: false, Outcome: null, SignOffs: [], Decisions: [], EarlierDenials: []);
}

/// <summary>How an item was carried out: who did it, when, on which version of the terms, and by which event of its chain.</summary>
/// <param name="AwaitsWitness">It is a destruction whose witness has not confirmed it, so the item is not disposed of yet.</param>
public sealed record EvidenceDispositionOutcomeDto(
    Guid CustodyEventId,
    int TermsVersion,
    DateTime CarriedOutAtUtc,
    Guid CarriedOutByUserId,
    string CarriedOutByName,
    Guid? WitnessUserId,
    string? WitnessName,
    DateTime? WitnessConfirmedAtUtc,
    bool AwaitsWitness);

/// <summary>A sign-off of an item.</summary>
/// <param name="Stands">
/// It still counts. Changed terms set it aside, and so does what happened to the item since: a hold that began, though it ended again, another
/// class, custody reason or seizure basis, or that it was found after it was missing. It is then given again.
/// </param>
/// <param name="ForOfficerWhoLeft">A supervisor gave it because the case officer had left the agency.</param>
/// <param name="AttestsGround">The prosecutor's document says what the state's law asks of it; null where the words are withheld.</param>
public sealed record EvidenceDispositionSignOffDto(
    EvidenceSignOffKind Kind,
    int TermsVersion,
    bool Stands,
    bool ForOfficerWhoLeft,
    string? ProsecutorName,
    string? ProsecutorOffice,
    DateOnly? SignedOn,
    string? DocumentReference,
    bool? AttestsGround,
    Guid RecordedByUserId,
    string RecordedByName,
    DateTime RecordedAtUtc);

/// <summary>A decision on an item.</summary>
/// <param name="RequestNumber">The number of the request it was made on.</param>
/// <param name="Stands">
/// It still counts; an approval is set aside as a sign-off is (<see cref="EvidenceDispositionSignOffDto"/>), and no longer counts either once
/// whoever gave it has had another part in the item, say by moving it.
/// </param>
public sealed record EvidenceDispositionDecisionDto(
    Guid RequestId,
    long RequestNumber,
    EvidenceDispositionKind Kind,
    int TermsVersion,
    bool Stands,
    bool Approved,
    string? Note,
    Guid DecidedByUserId,
    string DecidedByName,
    DateTime DecidedAtUtc);

public sealed class GetEvidenceDispositionsPageValidator : AbstractValidator<GetEvidenceDispositionsPageQuery>
{
    public GetEvidenceDispositionsPageValidator()
    {
        this.AddPagingRules(q => q.PageNumber, q => q.PageSize);
        RuleFor(q => q.SortField).Must(EvidenceDispositionSortFields.All.Contains).WithMessage("Unknown sort column.");
        RuleFor(q => q.Status).IsInEnum().When(q => q.Status is not null);
        RuleFor(q => q.Kind).IsInEnum().When(q => q.Kind is not null);
    }
}

public sealed class GetEvidenceDispositionHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IUserDirectory directory,
    IAgencyTimeZoneProvider timeZones) : IRequestHandler<GetEvidenceDispositionQuery, EvidenceDispositionDto?>
{
    public async Task<EvidenceDispositionDto?> Handle(GetEvidenceDispositionQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var me = tenant.GetUserId();
        var access = await EvidenceDispositionAccess.FindOrDefaultAsync(db, currentUser, agencyId, me, request.RequestId, cancellationToken, forPaper: request.IsForPrint);
        if (access is null)
            return null;
        var disposition = access.Request;
        var approves = currentUser.HasPermission(Permissions.EvidenceApproveDisposition);
        var carriesOut = currentUser.HasPermission(Permissions.EvidenceCustody);
        var worksOnThem = approves || carriesOut;
        var worksOnThis = worksOnThem || access.OwnCases.Count > 0;
        // Whom each version names, by the record they have now: whoever may not see that one is not shown the name it had either, nor what was
        // typed on the request, which may say it.
        var recipients = worksOnThis
            ? await EvidenceRecipients.SurvivorsAsync(db, disposition.JurisdictionId, disposition.TermsVersions.Select(t => t.RecipientNameId).OfType<Guid>().ToList(), cancellationToken)
            : new Dictionary<Guid, Guid>();
        // An item from a report sealed to them is, or was, on it: whom that one goes to is not told, and what was typed is about it too.
        var hasSealed = access.Sealed.Count > 0;
        var hidden = hasSealed
            ? recipients.Values.ToHashSet()
            : await EvidenceRecipients.UnseenAsync(db, currentUser, disposition.JurisdictionId, recipients.Values.Distinct().ToList(), cancellationToken);
        var seesWords = worksOnThis && !hasSealed && hidden.Count == 0;
        // Deleted from the index since: for whoever is shown them, as everyone else is told that part of the request is out of their sight.
        var recipientGone = seesWords && disposition.RecipientNameId is { } to
            && await EvidenceRecipients.FindAsync(db, currentUser, disposition.JurisdictionId, to, cancellationToken) is null;

        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var shown = access.Seen.Values.Concat(access.OwnCases.Values).Distinct().ToList();
        var open = disposition.OpenItemIds.ToHashSet();
        var checks = await EvidenceDispositionChecks.ReadAsync(db, timeZones, settings, agencyId, shown.Where(i => open.Contains(i.Id)).ToList(), cancellationToken);
        var terms = EvidenceDispositionAccess.TermsAsShown(disposition, access.OrdersUnseen);
        // Why an item was denied before is for its own case officer, not for that of another item here.
        var denials = await EarlierDenialsAsync(agencyId, disposition.Id, shown.Select(i => i.Id).ToList(),
            itemId => worksOnThem || access.OwnCases.ContainsKey(itemId), cancellationToken);

        var verdicts = shown.Where(i => open.Contains(i.Id)).ToDictionary(i => i.Id, i => access.AwaitingWitness.Contains(i.Id)
            ? checks.VerdictAtConfirmation(i.Id, disposition.Kind, terms)
            : checks.Verdict(i.Id, disposition.Kind, terms));
        var outcomes = await OutcomesAsync(disposition, shown.Where(i => access.AwaitingWitness.Contains(i.Id)).Select(i => i.PendingWitnessEventId!.Value).ToList(),
            cancellationToken);
        var now = DateTime.UtcNow;
        var today = EvidenceItemRules.AgencyDate(timeZones, agencyId, now);
        var missing = verdicts.ToDictionary(v => v.Key, v => disposition.MissingSignOffs(v.Key, v.Value));
        bool NeedsCaseOfficer(EvidenceItem item) => missing.TryGetValue(item.Id, out var kinds) && kinds.Contains(EvidenceSignOffKind.CaseOfficer);
        var standsInFor = await new EvidenceCaseOfficerStandIn(db, currentUser, directory, agencyId)
            .ReportsAsync(shown.Where(i => NeedsCaseOfficer(i) && !access.OwnCases.ContainsKey(i.Id)).Select(i => (i.OwnerType, i.OwnerId)), cancellationToken);

        // A prosecutor's sign-off that stands and is asked for again does not say the ground: for who may not know that, it is one that stands.
        IReadOnlyList<EvidenceSignOffKind> Needed(Guid itemId) => missing.GetValueOrDefault(itemId) is not { } kinds ? []
            : seesWords || !disposition.SignOffs.Any(s => s.EvidenceItemId == itemId && s.Kind == EvidenceSignOffKind.Prosecutor && disposition.Stands(s)) ? kinds
            : kinds.Where(k => k != EvidenceSignOffKind.Prosecutor).ToList();

        EvidenceDispositionItemDto Item(EvidenceDispositionItem row, EvidenceItem item)
        {
            var isOpen = row.State == EvidenceDispositionItemState.Open;
            var awaitsWitness = access.AwaitingWitness.Contains(item.Id);
            var verdict = verdicts.GetValueOrDefault(item.Id);
            return new EvidenceDispositionItemDto(
                item.Id, item.TagNumber, TagOnly: false, item.CategoryCode, item.RetentionClass, item.Status, item.LocationPath, row.State, row.EndedAtUtc, row.EndedByName,
                Needed(item.Id),
                verdict is null ? [] : verdict.Problems.Select(p => p.Code)
                    .Concat(awaitsWitness && !disposition.IsApproved(item.Id, checks.People[item.Id]) ? [EvidenceDispositionRequest.NotApprovedCode] : [])
                    .Concat(recipientGone ? [EvidenceDispositionRequest.RecipientCode] : [])
                    .Distinct().ToList(),
                // Each of the three tells the ground or a notice's day.
                seesWords ? verdict?.NotBefore : null, seesWords ? verdict?.ProsecutorAttests : null, seesWords && verdict is not null ? verdict.Attestations.Order().ToList() : [],
                isOpen && access.OwnCases.ContainsKey(item.Id),
                NeedsCaseOfficer(item) && !disposition.HasApproved(item.Id, me) && (access.OwnCases.ContainsKey(item.Id) || standsInFor.Contains(item.OwnerId)),
                isOpen && carriesOut && Needed(item.Id).Contains(EvidenceSignOffKind.Prosecutor)
                    && !disposition.AskedBy(item.Id).Contains(me) && !disposition.HasApproved(item.Id, me)
                    && !(awaitsWitness && outcomes.GetValueOrDefault(item.Id) is { } pending && (pending.CarriedOutByUserId == me || pending.WitnessUserId == me)),
                isOpen && !awaitsWitness && approves && !access.PartUnseen && !disposition.IsApproved(item.Id, checks.People[item.Id])
                    && disposition.WhyNotDecider(item.Id, me, checks.People[item.Id]) is null,
                isOpen && !awaitsWitness && carriesOut && !access.PartUnseen && !recipientGone
                    && disposition.CarryOutProblems(item.Id, new EvidenceCarryOutAct(me, null, now, today, [.. verdict!.Attestations]), verdict, checks.People[item.Id]).Count == 0,
                outcomes.GetValueOrDefault(item.Id),
                disposition.SignOffs.Where(s => s.EvidenceItemId == item.Id).OrderBy(s => s.RecordedAtUtc).Select(s => new EvidenceDispositionSignOffDto(
                    s.Kind, s.TermsVersion, disposition.Stands(s), s.ForOfficerWhoLeft,
                    seesWords ? s.ProsecutorName : null, seesWords ? s.ProsecutorOffice : null, s.SignedOn, seesWords ? s.DocumentReference : null, seesWords ? s.AttestsGround : null,
                    s.RecordedByUserId, s.RecordedByName, s.RecordedAtUtc)).ToList(),
                disposition.Decisions.Where(d => d.EvidenceItemId == item.Id).OrderBy(d => d.DecidedAtUtc).Select(d => new EvidenceDispositionDecisionDto(
                    disposition.Id, disposition.RecordNumber, disposition.Kind, d.TermsVersion,
                    // While the item is open, as the rules ask: not by someone who has had another part in it since.
                    disposition.Stands(d) && !(isOpen && d.Approved && disposition.WhyNotDecider(item.Id, d.DecidedByUserId, checks.People[item.Id]) is not null), d.Approved,
                    seesWords ? d.Note : null, d.DecidedByUserId, d.DecidedByName, d.DecidedAtUtc)).ToList(),
                denials[item.Id].ToList());
        }

        // An item taken off and put on again has a row for each time: the last one is how it stands.
        var last = disposition.Items.GroupBy(i => i.EvidenceItemId).ToDictionary(g => g.Key, g => g.MaxBy(i => (i.State == EvidenceDispositionItemState.Open, i.AddedAtUtc))!);
        if (!request.IsForPrint)
            await EvidenceRecipients.RecordShownAsync(db, currentUser, disposition.JurisdictionId, recipients.Values.Distinct().Except(hidden).ToList(), cancellationToken);
        bool SeesOrder(EvidenceDispositionTermsVersion t) => t.CourtOrderId is { } order && !access.OrdersUnseen.Contains(order);
        Guid? RecipientOf(EvidenceDispositionTermsVersion t) => t.RecipientNameId is { } named && recipients.TryGetValue(named, out var now) && !hidden.Contains(now) ? now : null;

        var versions = disposition.TermsVersions.OrderByDescending(t => t.Version).Select(t => new EvidenceDispositionTermsDto(
            t.Version, seesWords ? t.Reason : null, hasSealed ? null : t.PartyCode, seesWords ? t.PartyReference : null, t.DestructionMethodCode, t.ReviewOn,
            SeesOrder(t) ? t.CourtOrderId : null, SeesOrder(t) && t.OrderDirectsDisposition,
            seesWords ? t.OrderCourt : null, seesWords ? t.OrderNumber : null, seesWords ? t.Terms.State : null,
            RecipientOf(t), RecipientOf(t) is null ? null : t.RecipientName, RecipientNotShown: worksOnThis && t.RecipientNameId is not null && RecipientOf(t) is null,
            RecipientMergedSince: RecipientOf(t) is { } now && now != t.RecipientNameId,
            seesWords ? t.OrderCondition : null, seesWords ? t.RelinkReason : null, t.RecordedByUserId, t.RecordedByName, t.RecordedAtUtc)).ToList();
        return new EvidenceDispositionDto(
            disposition.Id, disposition.RecordNumber, disposition.Kind, disposition.Status, disposition.TermsVersion, versions[0], versions.Skip(1).ToList(),
            disposition.RequestedByUserId, disposition.RequestedByName, disposition.RequestedAtUtc,
            disposition.CancelledAtUtc, disposition.CancelledByUserId, disposition.CancelledByName, seesWords ? disposition.CancelReason : null,
            WordsWithheld: !seesWords, access.TellsPartUnseen(worksOnThem),
            disposition.Kind == EvidenceDispositionKind.Destroy
                ? EvidenceDestructionWitness.IsRequired(settings.Effective(ConfigurationKeys.EvidenceDestructionWitness))
                : null,
            shown.Select(i => Item(last[i.Id], i)).Concat(access.TagOnly.Values.Select(EvidenceDispositionItemDto.OfTagOnly))
                .OrderBy(i => i.TagNumber, StringComparer.Ordinal).ToList());
    }

    /// <summary>What was carried out of each item, by the item's id, with the destructions (<paramref name="awaiting"/>) that wait for their witness.</summary>
    private async Task<Dictionary<Guid, EvidenceDispositionOutcomeDto>> OutcomesAsync(
        EvidenceDispositionRequest disposition, List<Guid> awaiting, CancellationToken cancellationToken)
    {
        var recorded = awaiting.Count == 0
            ? []
            : await db.EvidenceCustodyEvents.AsNoTracking().Where(e => e.AgencyId == disposition.AgencyId && awaiting.Contains(e.Id)).ToListAsync(cancellationToken);
        return disposition.Outcomes
            .Select(o => (o.EvidenceItemId, new EvidenceDispositionOutcomeDto(o.EvidenceCustodyEventId, o.TermsVersion, o.CarriedOutAtUtc,
                o.CarriedOutByUserId, o.CarriedOutByName, o.WitnessUserId, o.WitnessName, o.WitnessConfirmedAtUtc, AwaitsWitness: false)))
            .Concat(recorded.Select(e => (e.EvidenceItemId, new EvidenceDispositionOutcomeDto(e.Id, disposition.TermsVersion, e.OccurredAtUtc,
                e.RecordedByUserId, e.RecordedByName, e.WitnessUserId, e.WitnessName, null, AwaitsWitness: true))))
            .ToDictionary(o => o.EvidenceItemId, o => o.Item2);
    }

    /// <summary>
    /// The denials of the items shown, on other requests. A caller who sees the item may read those requests; its case officer who sees it no
    /// other way could while the item was on them, and is told here how that ended.
    /// </summary>
    private async Task<ILookup<Guid, EvidenceDispositionDecisionDto>> EarlierDenialsAsync(
        Guid agencyId, Guid requestId, List<Guid> itemIds, Func<Guid, bool> seesNote, CancellationToken cancellationToken)
    {
        var denials = await db.EvidenceDispositionDecisions.AsNoTracking()
            .Where(d => d.AgencyId == agencyId && !d.Approved && d.EvidenceDispositionRequestId != requestId && itemIds.Contains(d.EvidenceItemId))
            .Join(db.EvidenceDispositionRequests, d => d.EvidenceDispositionRequestId, r => r.Id, (d, r) => new { Decision = d, r.JurisdictionId, r.RecordNumber, r.Kind, r.TermsVersion })
            .ToListAsync(cancellationToken);
        var withheld = denials.Count == 0 ? new HashSet<Guid>() : await EvidenceRecipients.RequestsWithUnseenAsync(
            db, currentUser, denials[0].JurisdictionId, denials.Select(d => d.Decision.EvidenceDispositionRequestId).Distinct().ToList(), cancellationToken);
        return denials
            .OrderByDescending(d => d.Decision.DecidedAtUtc)
            .ToLookup(d => d.Decision.EvidenceItemId, d => new EvidenceDispositionDecisionDto(
                d.Decision.EvidenceDispositionRequestId, d.RecordNumber, d.Kind, d.Decision.TermsVersion, d.Decision.TermsVersion == d.TermsVersion, false,
                seesNote(d.Decision.EvidenceItemId) && !withheld.Contains(d.Decision.EvidenceDispositionRequestId) ? d.Decision.Note : null,
                d.Decision.DecidedByUserId, d.Decision.DecidedByName, d.Decision.DecidedAtUtc));
    }
}

public sealed class GetEvidenceDispositionsPageHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyTimeZoneProvider timeZones)
    : IRequestHandler<GetEvidenceDispositionsPageQuery, PagedResult<EvidenceDispositionListItemDto>>
{
    public async Task<PagedResult<EvidenceDispositionListItemDto>> Handle(GetEvidenceDispositionsPageQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        // Read on its own: who the case officer is, is decided past the caller's sight, which must not reach the page's query.
        var ownCases = await EvidenceCaseOfficers.OpenRequestsOfAsync(db, agencyId, tenant.GetUserId(), cancellationToken);
        var ownRequests = ownCases.Select(r => r.Key).ToList();
        var ownItems = ownCases.SelectMany(r => r).Distinct().ToList();

        var visible = EvidenceItemRules.Visible(db, agencyId);
        var query = db.EvidenceDispositionRequests.AsNoTracking().Where(r => r.AgencyId == agencyId
            && (ownRequests.Contains(r.Id) || r.Items.Any(i => visible.Any(v => v.Id == i.EvidenceItemId))));
        if (request.Status is { } status)
            query = query.Where(r => r.Status == status);
        if (request.Kind is { } kind)
            query = query.Where(r => r.Kind == kind);
        if (request.ItemId is { } itemId)
            query = query.Where(r => r.Items.Any(i => i.EvidenceItemId == itemId
                && (visible.Any(v => v.Id == itemId) || (i.State == EvidenceDispositionItemState.Open && ownItems.Contains(itemId)))));
        if (request.AwaitingMySignOff)
        {
            var awaiting = await AwaitingAsync(agencyId, tenant.GetUserId(), ownCases, cancellationToken);
            query = query.Where(r => awaiting.Contains(r.Id));
        }

        var ordered = (request.SortField, request.SortDescending) switch
        {
            (EvidenceDispositionSortFields.Number, true) => query.OrderByDescending(r => r.RecordNumber),
            (EvidenceDispositionSortFields.Number, false) => query.OrderBy(r => r.RecordNumber),
            (_, true) => query.OrderByDescending(r => r.RequestedAtUtc).ThenByDescending(r => r.RecordNumber),
            _ => query.OrderBy(r => r.RequestedAtUtc).ThenBy(r => r.RecordNumber),
        };
        var (rows, totalCount, page) = await ordered
            .Select(r => new EvidenceDispositionListItemDto(r.Id, r.RecordNumber, r.Kind, r.Status, r.RequestedByUserId, r.RequestedByName, r.RequestedAtUtc,
                r.Items.Count(i => i.State == EvidenceDispositionItemState.Open
                    && (ownItems.Contains(i.EvidenceItemId) || visible.Any(v => v.Id == i.EvidenceItemId)))))
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new PagedResult<EvidenceDispositionListItemDto>(rows, totalCount, page, request.PageSize);
    }

    /// <summary>
    /// The requests that wait for the caller's sign-off on an item of <paramref name="ownCases"/>, by the rules
    /// <see cref="GetEvidenceDispositionHandler"/> shows it by: many an item needs none, by its kind, its past or the agency's setting. An
    /// approved request counts too, as the rules may ask for one since.
    /// </summary>
    private async Task<List<Guid>> AwaitingAsync(Guid agencyId, Guid userId, ILookup<Guid, Guid> ownCases, CancellationToken cancellationToken)
    {
        var requestIds = ownCases.Select(r => r.Key).ToList();
        var requests = await db.EvidenceDispositionRequests.Include(r => r.TermsVersions)
            .Where(r => r.AgencyId == agencyId && requestIds.Contains(r.Id))
            .ToListAsync(cancellationToken);
        if (requests.Count == 0)
            return [];
        var itemIds = requests.SelectMany(r => ownCases[r.Id]).Distinct().ToList();
        // Tracked, so that the context puts them on the requests, which know what still counts: of the caller's own items only.
        await db.EvidenceDispositionItems.Where(i => requestIds.Contains(i.EvidenceDispositionRequestId) && itemIds.Contains(i.EvidenceItemId)).LoadAsync(cancellationToken);
        await db.EvidenceSignOffs.Where(s => requestIds.Contains(s.EvidenceDispositionRequestId) && itemIds.Contains(s.EvidenceItemId)).LoadAsync(cancellationToken);
        await db.EvidenceDispositionDecisions.Where(d => requestIds.Contains(d.EvidenceDispositionRequestId) && itemIds.Contains(d.EvidenceItemId)).LoadAsync(cancellationToken);
        var items = await db.EvidenceItems.AsNoTracking().Where(i => i.AgencyId == agencyId && itemIds.Contains(i.Id)).ToListAsync(cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var checks = await EvidenceDispositionChecks.ReadAsync(db, timeZones, settings, agencyId, items, cancellationToken);
        var ordersUnseen = await EvidenceDispositionAccess.OrdersUnseenAsync(db, currentUser, requests, cancellationToken);
        return requests
            .Where(r => ownCases[r.Id].Any(itemId => !r.HasApproved(itemId, userId)
                && r.MissingSignOffs(itemId, checks.Verdict(itemId, r.Kind, EvidenceDispositionAccess.TermsAsShown(r, ordersUnseen))).Contains(EvidenceSignOffKind.CaseOfficer)))
            .Select(r => r.Id)
            .ToList();
    }
}
