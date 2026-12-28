using System.Globalization;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>How the law protects one element of a release copy (D12 to D15), as the builder found it.</summary>
public enum ReleaseProtection
{
    None,

    /// <summary>Withheld whatever the clerk decides: a protected person's identifying element, a location at their address.</summary>
    Withheld,

    /// <summary>A pseudonym victim's name: its value is the pseudonym, which may be included.</summary>
    Pseudonym,

    /// <summary>Cannot be included until the clerk confirms the person's age (D12(c)).</summary>
    NeedsAgeConfirmation,

    /// <summary>Cannot be included until the clerk confirms it is not a protected person's residence or a shelter (D14).</summary>
    NeedsLocationConfirmation,

    /// <summary>
    /// The person preparing the copy cannot read this part of the record (D22): they cannot decide it, a decision someone
    /// else made stays, and it blocks issue until someone who can read it decides it.
    /// </summary>
    Unreadable,
}

/// <summary>What the domain needs to know about one element to accept a decision on it.</summary>
/// <param name="Fingerprint">A hash of the element's content now (included content only is ever stored).</param>
/// <param name="ConfirmationKey">For <see cref="ReleaseProtection.NeedsAgeConfirmation"/>, the person; for a location, the element itself.</param>
/// <param name="WithheldUnder">
/// For <see cref="ReleaseProtection.Withheld"/>, the system reason's code when it is not a protected person's (an order of
/// nondisclosure, 3.3 D26); null for theirs.
/// </param>
public sealed record ReleaseElementFacts(
    string Key, ReleaseProtection Protection, bool IsFreeText, int TextLength, string Fingerprint, string? ConfirmationKey, string? WithheldUnder = null);

/// <summary>A span the clerk withholds in a free text, as stored.</summary>
public sealed record ReleaseClerkSpan(int Start, int Length, string ReasonCode);

/// <summary>A clerk's decision on one element, as sent.</summary>
public sealed record ReleaseDecisionInput(string Key, string Decision, string? ReasonCode, string? Note, bool Reviewed, IReadOnlyList<ReleaseClerkSpan>? Spans);

/// <summary>A decision on one element of a release copy (D10).</summary>
public sealed class ReleaseCopyDecision
{
    public Guid Id { get; private set; }
    public Guid CopyId { get; private set; }
    public string ElementKey { get; private set; } = string.Empty;

    /// <summary><see cref="ReleaseCopies.Included"/> or <see cref="ReleaseCopies.Withheld"/>.</summary>
    public string Decision { get; private set; } = string.Empty;

    public string? ReasonCode { get; private set; }
    public string? ReasonLabel { get; private set; }
    public string? PrintedCitation { get; private set; }
    public string? Note { get; private set; }

    /// <summary>For included free text: the clerk confirmed reading it (D15).</summary>
    public bool Reviewed { get; private set; }

    /// <summary>For included free text: the clerk's withheld spans, as "start:length:code" joined by ";".</summary>
    public string? SpansText { get; private set; }

    /// <summary>A hash of the included content when decided; null for a withheld element, whose value is never fingerprinted.</summary>
    public string? Fingerprint { get; private set; }

    public Guid DecidedByUserId { get; private set; }
    public DateTime DecidedAtUtc { get; private set; }

    public bool IsIncluded => Decision == ReleaseCopies.Included;

    public IReadOnlyList<ReleaseClerkSpan> ClerkSpans() => ReleaseCopies.ParseSpans(SpansText);

    private ReleaseCopyDecision() { }

    internal ReleaseCopyDecision(Guid copyId, string key) { Id = Guid.NewGuid(); CopyId = copyId; ElementKey = key; }

    internal void Set(string decision, ReleaseReason? reason, string? note, bool reviewed, string? spans, string? fingerprint, Guid byUserId, DateTime nowUtc)
    {
        Decision = decision;
        ReasonCode = reason?.Code;
        ReasonLabel = reason?.Label;
        PrintedCitation = reason?.PrintedCitation;
        Note = note;
        Reviewed = reviewed;
        SpansText = spans;
        Fingerprint = fingerprint;
        DecidedByUserId = byUserId;
        DecidedAtUtc = nowUtc;
    }
}

/// <summary>A clerk's confirmation of a fact the system could not decide (D12(c), D14).</summary>
public sealed class ReleaseCopyConfirmation
{
    public Guid Id { get; private set; }
    public Guid CopyId { get; private set; }

    /// <summary><see cref="ReleaseCopies.AgeConfirmation"/> or <see cref="ReleaseCopies.LocationConfirmation"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The person or element confirmed.</summary>
    public string Key { get; private set; } = string.Empty;

    public Guid ByUserId { get; private set; }
    public DateTime AtUtc { get; private set; }

    private ReleaseCopyConfirmation() { }

    internal ReleaseCopyConfirmation(Guid copyId, string kind, string key, Guid byUserId, DateTime atUtc)
    {
        Id = Guid.NewGuid();
        CopyId = copyId;
        Kind = kind;
        Key = key;
        ByUserId = byUserId;
        AtUtc = atUtc;
    }
}

/// <summary>Someone who prepared a copy: created it, decided an element or confirmed a fact (D19).</summary>
public sealed class ReleaseCopyPreparer
{
    public Guid Id { get; private set; }
    public Guid CopyId { get; private set; }
    public Guid UserId { get; private set; }

    private ReleaseCopyPreparer() { }

    internal ReleaseCopyPreparer(Guid copyId, Guid userId) { Id = Guid.NewGuid(); CopyId = copyId; UserId = userId; }
}

/// <summary>
/// A release copy of one record under one public information request (roadmap 1.19, D10 to D21): every releasable
/// element of the record decided, included or withheld with a reason, then issued once and kept as issued. The copy
/// never changes the record it is made from. Protected elements can only be withheld; free text is included only
/// after the clerk's review; a person of unknown age and a location near a protected person need a confirmation.
/// </summary>
public sealed class ReleaseCopy : AggregateRoot, IMultiTenant, IAgencyOwned, IContentVersioned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid RequestId { get; private set; }

    /// <summary>1, 2, 3 ... within the request.</summary>
    public int Sequence { get; private set; }

    /// <summary>One of <see cref="ReleaseCopies.Kinds"/>.</summary>
    public string Kind { get; private set; } = ReleaseCopies.Report;

    /// <summary>"Incident" in this item (D22).</summary>
    public string RecordType { get; private set; } = ReleaseCopies.IncidentRecord;

    public Guid RecordId { get; private set; }
    public long RecordNumber { get; private set; }

    /// <summary>One of <see cref="ReleaseCopies.Statuses"/>.</summary>
    public string Status { get; private set; } = ReleaseCopies.Draft;

    public DateTime CreatedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }

    public DateTime? IssuedAtUtc { get; private set; }
    public Guid? IssuedByUserId { get; private set; }

    /// <summary>The output log row the issue wrote (1.7).</summary>
    public Guid? OutputId { get; private set; }

    public string? ContentSha256 { get; private set; }
    public int? IncludedCount { get; private set; }
    public int? WithheldCount { get; private set; }

    /// <summary>The issued copy withholds something under a code that needs a ruling (D8).</summary>
    public bool WithholdsUnderRuling { get; private set; }

    public DateTime? DiscardedAtUtc { get; private set; }
    public Guid? DiscardedByUserId { get; private set; }
    public string? DiscardReason { get; private set; }

    /// <inheritdoc />
    public Guid ContentVersion { get; private set; }

    private readonly List<ReleaseCopyDecision> _decisions = [];
    public IReadOnlyList<ReleaseCopyDecision> Decisions => _decisions.AsReadOnly();

    private readonly List<ReleaseCopyConfirmation> _confirmations = [];
    public IReadOnlyList<ReleaseCopyConfirmation> Confirmations => _confirmations.AsReadOnly();

    private readonly List<ReleaseCopyPreparer> _preparers = [];
    public IReadOnlyList<ReleaseCopyPreparer> Preparers => _preparers.AsReadOnly();

    public bool IsDraft => Status == ReleaseCopies.Draft;
    public bool IsIssued => Status == ReleaseCopies.Issued;

    private ReleaseCopy() { } // EF Core materialization: must not raise events.

    /// <summary>
    /// Starts a copy of an incident under an open request. <paramref name="initial"/> holds the decisions it starts with
    /// (D11: the basic information defaults, or an earlier copy's decisions), checked against today's
    /// <paramref name="elements"/>: a protected element starts withheld whatever was asked, and an inclusion the facts no
    /// longer allow (free text not reviewed on this copy, a confirmation not made, changed content) starts undecided.
    /// </summary>
    public static ReleaseCopy Create(
        ReleaseRequest request, int sequence, string kind, Guid recordId, long recordNumber,
        IReadOnlyCollection<(string Key, ReleaseReason? Reason, string? Fingerprint, bool Included)> initial,
        IReadOnlyDictionary<string, ReleaseElementFacts> elements, StateProfile state, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(elements);
        ArgumentNullException.ThrowIfNull(request);
        if (request.IsClosed)
            throw new DomainException("release.closed", "The request is closed. Reopen it first.");
        if (!ReleaseCopies.Kinds.Contains(kind))
            throw new DomainException("release.copy.kind", $"'{kind}' is not a kind of release copy.");
        if (recordId == Guid.Empty || sequence < 1)
            throw new ArgumentException("A copy is of a record, numbered from 1.");

        var copy = new ReleaseCopy
        {
            Id = Guid.NewGuid(),
            JurisdictionId = request.JurisdictionId,
            AgencyId = request.AgencyId,
            RequestId = request.Id,
            Sequence = sequence,
            Kind = kind,
            RecordId = recordId,
            RecordNumber = recordNumber,
            CreatedAtUtc = nowUtc,
            CreatedByUserId = byUserId,
        };
        foreach (var (key, reason, fingerprint, included) in initial)
        {
            if (!elements.TryGetValue(key, out var facts) || facts.Protection == ReleaseProtection.Unreadable
                || (!included && reason is not { IsSystem: false }))
                continue;
            var decision = new ReleaseCopyDecision(copy.Id, key);
            // An inclusion carried from an earlier copy keeps that copy's fingerprint, so content changed since starts
            // undecided again (D11); a default inclusion takes today's.
            decision.Set(included ? ReleaseCopies.Included : ReleaseCopies.Withheld, included ? null : reason, null, reviewed: false,
                null, included ? fingerprint ?? facts.Fingerprint : null, byUserId, nowUtc);
            copy._decisions.Add(decision);
        }
        copy.Recheck(elements, state, byUserId, nowUtc);
        copy.AddPreparer(byUserId);
        copy.MarkContentChanged();
        copy.AddDomainEvent(new ReleaseCopyCreatedDomainEvent(copy.Id, request.Id, request.Year, request.Number, sequence, kind, recordId, recordNumber));
        return copy;
    }

    /// <summary>
    /// Records the clerk's decisions and confirmations. A protected element can only be withheld (a pseudonym victim's
    /// name may be included: it is the pseudonym); an included free text needs the review; an element that needs a
    /// confirmation cannot be included without it. Fingerprints are kept for included content only.
    /// </summary>
    public void Decide(
        IReadOnlyCollection<ReleaseDecisionInput> inputs,
        IReadOnlyCollection<(string Kind, string Key)> confirmations,
        IReadOnlyDictionary<string, ReleaseElementFacts> elements,
        StateProfile state, Guid byUserId, DateTime nowUtc, IReadOnlyCollection<string>? confirmableKeys = null)
    {
        EnsureDraft();
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(elements);
        Recheck(elements, state, byUserId, nowUtc);

        foreach (var (kind, key) in confirmations.Distinct())
        {
            if (kind is not (ReleaseCopies.AgeConfirmation or ReleaseCopies.LocationConfirmation))
                throw new DomainException("release.confirmation", $"'{kind}' is not something a clerk confirms.");
            // An element's confirmation, or one the copy needs for a person who has no element of their own (a cited
            // person, whose citation is never in a copy, D12(c)).
            var waits = kind == ReleaseCopies.AgeConfirmation ? ReleaseProtection.NeedsAgeConfirmation : ReleaseProtection.NeedsLocationConfirmation;
            if (elements.Values.All(e => e.ConfirmationKey != key || e.Protection != waits)
                && !(kind == ReleaseCopies.AgeConfirmation && confirmableKeys?.Contains(key) == true))
                throw new DomainException("release.confirmation", "Nothing on this copy waits for that confirmation.");
            if (_confirmations.All(c => (c.Kind, c.Key) != (kind, key)))
                _confirmations.Add(new ReleaseCopyConfirmation(Id, kind, key, byUserId, nowUtc));
        }

        foreach (var input in inputs)
        {
            if (!elements.TryGetValue(input.Key, out var facts))
                throw new DomainException("release.element", "That item is not on this copy.");
            if (facts.Protection == ReleaseProtection.Unreadable)
                throw new DomainException("release.unreadable", "You cannot read this part of the record; someone who can must decide it.");

            string? spans = null;
            ReleaseReason? reason = null;
            if (input.Decision == ReleaseCopies.Included)
            {
                if (facts.Protection == ReleaseProtection.Withheld)
                    throw new DomainException("release.protected", "The law protects this item; it can only be withheld.");
                if (facts.Protection is ReleaseProtection.NeedsAgeConfirmation or ReleaseProtection.NeedsLocationConfirmation
                    && !IsConfirmed(facts))
                    throw new DomainException("release.confirmation-needed",
                        facts.Protection == ReleaseProtection.NeedsAgeConfirmation
                            ? "Confirm the person was not under the age at the time before including this."
                            : "Confirm the location is not a protected person's residence or a shelter before including it.");
                if (facts.IsFreeText && !input.Reviewed)
                    throw new DomainException("release.review", "Confirm you have read this text and withheld what the law requires.");
                if (!facts.IsFreeText && input.Spans is { Count: > 0 })
                    throw new DomainException("release.spans", "Only free text has spans.");
                if (input.Spans is { Count: > 0 } clerkSpans)
                {
                    if (clerkSpans.Count > ReleaseCopies.MaxSpansPerElement)
                        throw new DomainException("release.spans", $"At most {ReleaseCopies.MaxSpansPerElement} withheld parts in one item.");
                    foreach (var span in clerkSpans)
                    {
                        // Written so it cannot overflow: a start and length near int.MaxValue would wrap a sum negative.
                        if (span.Start < 0 || span.Length < 1 || span.Length > facts.TextLength - span.Start)
                            throw new DomainException("release.spans", "A withheld part lies outside the text.");
                        if (ReleaseReasons.Find(state, span.ReasonCode) is not { IsSystem: false } spanReason)
                            throw new DomainException("release.reason", "Choose a reason for each withheld part.");
                        if (spanReason.NeedsNote && string.IsNullOrWhiteSpace(input.Note))
                            throw new DomainException("release.note", "Name the law relied on for the withheld parts.");
                    }
                    spans = ReleaseCopies.FormatSpans(clerkSpans);
                }
            }
            else if (input.Decision == ReleaseCopies.Withheld)
            {
                reason = facts.Protection == ReleaseProtection.Withheld
                    ? ReleaseReasons.SystemFor(state, facts.WithheldUnder)
                    : ReleaseReasons.Find(state, input.ReasonCode) is { IsSystem: false } chosen
                        ? chosen
                        : throw new DomainException("release.reason", "Choose a reason for withholding this item.");
                if (reason.NeedsNote && string.IsNullOrWhiteSpace(input.Note))
                    throw new DomainException("release.note", "Name the law relied on.");
            }
            else
                throw new DomainException("release.decision", "Include or withhold each item.");

            var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
            if (note is { Length: > ReleaseCopies.NoteMaxLength })
                throw new DomainException("release.note", $"At most {ReleaseCopies.NoteMaxLength} characters.");

            var decision = _decisions.FirstOrDefault(d => d.ElementKey == input.Key);
            if (decision is null)
            {
                decision = new ReleaseCopyDecision(Id, input.Key);
                _decisions.Add(decision);
            }
            var included = input.Decision == ReleaseCopies.Included;
            decision.Set(input.Decision, reason, note, included && input.Reviewed, spans, included ? facts.Fingerprint : null, byUserId, nowUtc);
        }

        AddPreparer(byUserId);
        MarkContentChanged();
        AddDomainEvent(new ReleaseCopyDecidedDomainEvent(Id, RequestId, Sequence, inputs.Count, confirmations.Count));
    }

    /// <summary>
    /// Brings earlier decisions in line with today's facts (an element can become protected after it was decided, or its
    /// content can change): a protected element is withheld with the protection's reason, and an inclusion the facts no
    /// longer allow (a confirmation not made, free text not reviewed, changed content) goes back to undecided.
    /// </summary>
    private void Recheck(IReadOnlyDictionary<string, ReleaseElementFacts> elements, StateProfile state, Guid byUserId, DateTime nowUtc)
    {
        foreach (var facts in elements.Values.Where(f => f.Protection == ReleaseProtection.Withheld))
        {
            var decision = _decisions.FirstOrDefault(d => d.ElementKey == facts.Key);
            var protectedReason = ReleaseReasons.SystemFor(state, facts.WithheldUnder);
            if (decision is { IsIncluded: false } && decision.ReasonCode == protectedReason.Code)
                continue;
            if (decision is null)
            {
                decision = new ReleaseCopyDecision(Id, facts.Key);
                _decisions.Add(decision);
            }
            decision.Set(ReleaseCopies.Withheld, protectedReason, null, reviewed: false, null, null, byUserId, nowUtc);
        }

        // What an order of nondisclosure no longer withholds is the clerk's to decide again: nobody chose that reason.
        _decisions.RemoveAll(d => elements.TryGetValue(d.ElementKey, out var facts) && WithholdingLapsed(d, facts, state));

        // A decision on an element this caller cannot read (the element is Unreadable, or it sits in a section shown to
        // them as one Unreadable element) is left as it is: the issue rebuilds the elements with the issuer's
        // permissions and checks every one. An inclusion of an element no longer on the record is dropped.
        _decisions.RemoveAll(d => d.IsIncluded && (elements.TryGetValue(d.ElementKey, out var facts)
            ? InclusionLapsed(d, facts)
            : !HiddenBySection(d.ElementKey, elements)));
    }

    /// <summary>
    /// An inclusion the element no longer allows: its content changed, it is now protected, its free text was not
    /// reviewed, or the confirmation it now waits for is not made. Unknown for an element the caller cannot read.
    /// </summary>
    public bool InclusionLapsed(ReleaseCopyDecision decision, ReleaseElementFacts facts) =>
        decision.IsIncluded && facts.Protection != ReleaseProtection.Unreadable
        && (facts.Protection == ReleaseProtection.Withheld
            || decision.Fingerprint != facts.Fingerprint
            || (facts.IsFreeText && !decision.Reviewed)
            || (facts.Protection is ReleaseProtection.NeedsAgeConfirmation or ReleaseProtection.NeedsLocationConfirmation && !IsConfirmed(facts)));

    /// <summary>
    /// An element withheld under an order of nondisclosure that no longer covers it (3.3 D26): it is to be decided again, since the
    /// law it cites does not apply. Unknown for an element the caller cannot read.
    /// </summary>
    public static bool WithholdingLapsed(ReleaseCopyDecision decision, ReleaseElementFacts facts, StateProfile state) =>
        !decision.IsIncluded && decision.ReasonCode == ReleaseReasons.NondisclosureFor(state).Code
        && facts.Protection is not (ReleaseProtection.Withheld or ReleaseProtection.Unreadable);

    private static bool HiddenBySection(string key, IReadOnlyDictionary<string, ReleaseElementFacts> elements) =>
        ReleaseCopies.SectionOf(key) is { } section
        && elements.TryGetValue(section, out var placeholder)
        && placeholder.Protection == ReleaseProtection.Unreadable;

    /// <summary>True when the confirmation an element waits for was made.</summary>
    public bool IsConfirmed(ReleaseElementFacts facts) =>
        facts.ConfirmationKey is { } key && _confirmations.Any(c => c.Key == key && c.Kind ==
            (facts.Protection == ReleaseProtection.NeedsAgeConfirmation ? ReleaseCopies.AgeConfirmation : ReleaseCopies.LocationConfirmation));

    /// <summary>True when <paramref name="userId"/> prepared the copy (D19).</summary>
    public bool WasPreparedBy(Guid userId) => _preparers.Any(p => p.UserId == userId);

    /// <summary>
    /// Refuses to issue unless every element is decided as it stands now (D20): no element the issuer cannot read, none
    /// undecided, no inclusion the element no longer allows, and every person's age confirmed that needs it.
    /// </summary>
    public void EnsureIssuable(
        IReadOnlyDictionary<string, ReleaseElementFacts> elements, IReadOnlyCollection<string> requiredAgeConfirmations, StateProfile state)
    {
        EnsureDraft();
        ArgumentNullException.ThrowIfNull(elements);
        ArgumentNullException.ThrowIfNull(requiredAgeConfirmations);
        ArgumentNullException.ThrowIfNull(state);
        foreach (var facts in elements.Values)
        {
            if (facts.Protection == ReleaseProtection.Unreadable)
                throw new DomainException("release.unreadable", "Part of this record is one you cannot read. Someone who can must decide and issue it.");
            if (_decisions.FirstOrDefault(d => d.ElementKey == facts.Key) is not { } decision)
                throw new DomainException("release.undecided", "Every item must be included or withheld before the copy is issued.");
            if (InclusionLapsed(decision, facts)
                // Now protected, but withheld under the clerk's own reason: it would be listed by its label (D17).
                || (facts.Protection == ReleaseProtection.Withheld && decision.ReasonCode != ReleaseReasons.SystemFor(state, facts.WithheldUnder).Code)
                || WithholdingLapsed(decision, facts, state)
                // A reason the agency's state no longer has (the state was changed since): it would cite another state's law.
                || (!decision.IsIncluded && ReleaseReasons.Find(state, decision.ReasonCode) is null)
                || decision.ClerkSpans().Any(s => ReleaseReasons.Find(state, s.ReasonCode) is null))
                throw new DomainException("release.changed", "The record or the agency's settings changed since an item was decided. Decide it again before issuing.");
        }
        if (requiredAgeConfirmations.Any(key => _confirmations.All(c => c.Kind != ReleaseCopies.AgeConfirmation || c.Key != key)))
            throw new DomainException("release.confirmation-needed", "A person's age must be confirmed before the copy is issued.");
    }

    /// <summary>Marks the copy issued: called by the issue command once the file is rendered and the output logged.</summary>
    public void MarkIssued(Guid outputId, string sha256, int included, int withheld, bool withholdsUnderRuling, Guid byUserId, DateTime nowUtc)
    {
        EnsureDraft();
        Status = ReleaseCopies.Issued;
        OutputId = outputId;
        ContentSha256 = sha256;
        IncludedCount = included;
        WithheldCount = withheld;
        WithholdsUnderRuling = withholdsUnderRuling;
        IssuedAtUtc = nowUtc;
        IssuedByUserId = byUserId;
        MarkContentChanged();
    }

    /// <summary>Discards a draft with a reason. An issued copy is never discarded: it left the agency.</summary>
    public void Discard(string reason, Guid byUserId, DateTime nowUtc)
    {
        EnsureDraft();
        var trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmed is null || trimmed.Length > ReleaseCopies.NoteMaxLength)
            throw new DomainException("release.discard.reason", $"Say why, at most {ReleaseCopies.NoteMaxLength} characters.");
        Status = ReleaseCopies.Discarded;
        DiscardedAtUtc = nowUtc;
        DiscardedByUserId = byUserId;
        DiscardReason = trimmed;
        MarkContentChanged();
        AddDomainEvent(new ReleaseCopyDiscardedDomainEvent(Id, RequestId, Sequence));
    }

    /// <summary>Refuses a save made against an older version (#278).</summary>
    public void EnsureVersion(Guid? expected)
    {
        if (expected is { } version && version != ContentVersion)
            throw new RecordVersionConflictException("release copy");
    }

    /// <inheritdoc />
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    public bool IsSavedSeparately(string column) => false;

    private void AddPreparer(Guid userId)
    {
        if (userId != Guid.Empty && !WasPreparedBy(userId))
            _preparers.Add(new ReleaseCopyPreparer(Id, userId));
    }

    private void EnsureDraft()
    {
        if (!IsDraft)
            throw new DomainException("release.copy.not-draft", IsIssued ? "The copy was issued and cannot change." : "The copy was discarded.");
    }
}
