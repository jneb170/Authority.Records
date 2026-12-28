using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>What the clerk typed on a draft letter.</summary>
/// <param name="Address">The requester's address as the letter prints it. Theirs: in the letter and its file, in no list and no audit entry.</param>
/// <param name="About">A short line about what was asked, in the clerk's words.</param>
/// <param name="Body">The clerk's own paragraph; for a clarification, the question.</param>
public sealed record ReleaseLetterEdit(
    string RecipientName,
    string? Address,
    string? About,
    string? Body,
    DateOnly? AvailableOn,
    TimeOnly? AvailableAt,
    string? Unavailability,
    string? Determination,
    bool EnclosureConfirmed,
    Guid? SignerUserId);

/// <summary>What making a letter final stores with it: the text as printed, who signs, and the file's place in the output log.</summary>
public sealed record ReleaseLetterFinal(
    string Opening, string Closing, string SignerName, string SignerTitle, DateOnly LetterDate, Guid OutputId, string OutputNumber, string Sha256);

/// <summary>
/// A letter to the requester of a public records request (roadmap 3.4, post-MVP item 17): a draft the clerk fills in, then
/// final (drawn, numbered and stored, and never changed again), then sent. A draft or a final letter that was never sent can
/// be thrown away with a reason; the row stays. The letter belongs to its request and names no report, and no field of a
/// record is ever filled into it. Marking it sent writes the entry the request has for that step, by the request's own
/// methods, so its dates and status move by the rules that exist (<see cref="ReleaseRequest"/>); nothing is claimed as sent
/// before then.
/// </summary>
public sealed class ReleaseLetter : AggregateRoot, IMultiTenant, IAgencyOwned, IContentVersioned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid RequestId { get; private set; }

    /// <summary>1, 2, 3 ... within the request.</summary>
    public int Sequence { get; private set; }

    /// <summary>One of <see cref="ReleaseLetters.Kinds"/>.</summary>
    public string Kind { get; private set; } = ReleaseLetters.Clarification;

    /// <summary>One of <see cref="ReleaseLetters.Statuses"/>.</summary>
    public string Status { get; private set; } = ReleaseLetters.Draft;

    public string RecipientName { get; private set; } = string.Empty;
    public string? Address { get; private set; }
    public string? About { get; private set; }
    public string? Body { get; private set; }

    public DateOnly? AvailableOn { get; private set; }

    /// <summary>The hour the information will be available: a wall-clock time in the agency's zone.</summary>
    public TimeOnly? AvailableAt { get; private set; }

    /// <summary>One of <see cref="ReleaseLetters.Unavailabilities"/>, for the in use or in storage letter.</summary>
    public string? Unavailability { get; private set; }

    public string? Determination { get; private set; }
    public bool EnclosureConfirmed { get; private set; }

    public Guid? SignerUserId { get; private set; }

    /// <summary>For a statement of estimated charges (<see cref="ReleaseLetters.CostStatement"/>): the estimate whose lines it prints.</summary>
    public Guid? FeeStatementId { get; private set; }

    /// <summary>The signer's name and title as printed, kept from when the letter was made final.</summary>
    public string? SignerName { get; private set; }
    public string? SignerTitle { get; private set; }

    /// <summary>The agency's opening and closing as printed, kept from when the letter was made final.</summary>
    public string? Opening { get; private set; }
    public string? Closing { get; private set; }

    /// <summary>The date printed on the letter: the agency's calendar day it was made final.</summary>
    public DateOnly? LetterDate { get; private set; }

    /// <summary>The output log row written when it was made final (1.7).</summary>
    public Guid? OutputId { get; private set; }

    public string? OutputNumber { get; private set; }
    public string? ContentSha256 { get; private set; }

    /// <summary>
    /// The state whose statements the final letter prints: the agency's when it was made final. The setting may have changed since, and
    /// the letter still says what it said.
    /// </summary>
    public string? DrawnForState { get; private set; }

    public DateTime? FinalAtUtc { get; private set; }
    public Guid? FinalByUserId { get; private set; }

    public DateOnly? SentOn { get; private set; }

    /// <summary>One of <see cref="ReleaseLetters.SentMethods"/>.</summary>
    public string? SentMethod { get; private set; }

    public string? CertifiedMailNumber { get; private set; }
    public DateTime? SentAtUtc { get; private set; }
    public Guid? SentByUserId { get; private set; }

    public DateTime? DiscardedAtUtc { get; private set; }
    public Guid? DiscardedByUserId { get; private set; }
    public string? DiscardReason { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }

    /// <inheritdoc />
    public Guid ContentVersion { get; private set; }

    public bool IsDraft => Status == ReleaseLetters.Draft;
    public bool IsFinal => Status == ReleaseLetters.Final;
    public bool IsSent => Status == ReleaseLetters.Sent;

    /// <summary>What the letter states as fact, with what its request says.</summary>
    /// <param name="fees">For a statement of estimated charges: the estimate it carries.</param>
    public ReleaseLetterFacts FactsWith(ReleaseRequest request, ReleaseFeeStatementFacts? fees = null) => new(
        AvailableOn, AvailableAt, Unavailability, Determination, EnclosureConfirmed, request.RulingWasRequested,
        Kind == ReleaseLetters.Clarification ? Body : null, request.Status == ReleaseRequests.AwaitingClarification,
        Kind == ReleaseLetters.CostStatement ? fees : null);

    /// <summary>The clerk's own paragraph, where the kind has one beside its question.</summary>
    public string? TypedParagraph => Kind == ReleaseLetters.Clarification ? null : Body;

    private ReleaseLetter() { } // EF Core materialization: must not raise events.

    /// <summary>Starts a draft under an open request, addressed from what the request says of its requester.</summary>
    public static ReleaseLetter Start(
        ReleaseRequest request, int sequence, string kind, StateProfile state, Guid byUserId, DateTime nowUtc, bool starterSigns = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ReleaseLetters.Kinds.Contains(kind))
            throw new DomainException("release.letter.kind", $"'{kind}' is not a kind of letter.");
        return New(request, sequence, kind, state, byUserId, nowUtc, starterSigns, null);
    }

    /// <summary>
    /// Starts the letter that carries a draft estimate as the itemized statement of estimated charges (Texas: Gov't Code
    /// 552.2615). The estimate does not change while the letter is being written; throwing the letter away frees it.
    /// </summary>
    public static ReleaseLetter StartCostStatement(
        ReleaseRequest request, int sequence, ReleaseFeeStatement estimate, IReadOnlyCollection<ReleaseFeeStatement> ofRequest, StateProfile state,
        Guid byUserId, DateTime nowUtc, bool starterSigns = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(estimate);
        if (estimate.RequestId != request.Id)
            throw new ArgumentException("The estimate is of another request.", nameof(estimate));
        var letter = New(request, sequence, ReleaseLetters.CostStatement, state, byUserId, nowUtc, starterSigns, estimate.Id);
        estimate.AttachLetter(letter.Id, state.ReleaseFeeRules, ofRequest);
        return letter;
    }

    private static ReleaseLetter New(
        ReleaseRequest request, int sequence, string kind, StateProfile state, Guid byUserId, DateTime nowUtc, bool starterSigns, Guid? feeStatementId)
    {
        EnsureOpen(request);
        if (!ReleaseLetters.IsOffered(kind, state))
            throw new DomainException("release.letter.kind", "This letter is not offered in the agency's state.");
        if (sequence < 1)
            throw new ArgumentOutOfRangeException(nameof(sequence), "Letters are numbered from 1.");

        // The organization and the contact together can be longer than an address is: then the contact alone, which is the address. A
        // contact that already leads with the organization is the address as it is.
        var address = string.Join("\n", new[] { LeadsWithOrganization(request, request.RequesterContact) ? null : request.RequesterOrganization, request.RequesterContact }
            .Where(line => !string.IsNullOrWhiteSpace(line)));
        if (address.Length > ReleaseLetters.AddressMaxLength)
            address = Trim(request.RequesterContact, ReleaseLetters.AddressMaxLength) ?? string.Empty;
        var letter = new ReleaseLetter
        {
            Id = Guid.NewGuid(),
            JurisdictionId = request.JurisdictionId,
            AgencyId = request.AgencyId,
            RequestId = request.Id,
            Sequence = sequence,
            Kind = kind,
            RecipientName = request.RequesterName,
            Address = address.Length == 0 ? null : address,
            SignerUserId = starterSigns ? byUserId : null,
            FeeStatementId = feeStatementId,
            CreatedAtUtc = nowUtc,
            CreatedByUserId = byUserId,
        };
        letter.Changed(request, "started");
        return letter;
    }

    /// <summary>Saves what the clerk typed on a draft.</summary>
    /// <param name="today">Today on the agency's calendar.</param>
    public void Edit(ReleaseRequest request, ReleaseLetterEdit edit, DateOnly today, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(edit);
        EnsureOf(request);
        EnsureOpen(request);
        EnsureDraft();

        RecipientName = Trim(edit.RecipientName, ReleaseLetters.RecipientMaxLength)
            ?? throw new DomainException("release.letter.recipient", "Name who the letter is to.");
        Address = Trim(edit.Address, ReleaseLetters.AddressMaxLength);
        About = Trim(edit.About, ReleaseLetters.AboutMaxLength);
        Body = Trim(edit.Body, ReleaseLetters.BodyMaxLength);
        Determination = Kind == ReleaseLetters.PreviousDetermination ? Trim(edit.Determination, ReleaseLetters.DeterminationMaxLength) : null;
        EnclosureConfirmed = Kind == ReleaseLetters.RulingNotice && edit.EnclosureConfirmed;
        SignerUserId = edit.SignerUserId;

        var setsDate = Kind is ReleaseLetters.MoreTime or ReleaseLetters.InUseOrStorage;
        if (setsDate && edit.AvailableOn is { } day)
            EnsureAvailableDay(request, day, today);
        AvailableOn = setsDate ? edit.AvailableOn : null;
        AvailableAt = setsDate ? edit.AvailableAt : null;
        if (Kind == ReleaseLetters.InUseOrStorage && edit.Unavailability is { } why && !ReleaseLetters.Unavailabilities.Contains(why))
            throw new DomainException("release.letter.unavailability", $"'{why}' is not in active use or in storage.");
        Unavailability = Kind == ReleaseLetters.InUseOrStorage ? edit.Unavailability : null;

        Changed(request, "changed");
    }

    /// <summary>
    /// The address as the request's contact holds it: without the organization's line above it, which the request keeps in a field of
    /// its own and the next letter puts there again. Null when nothing is left.
    /// </summary>
    public string? AddressAsContact(ReleaseRequest request)
    {
        EnsureOf(request);
        if (Address is not { } address || !LeadsWithOrganization(request, address))
            return Address;
        var under = address.IndexOf('\n');
        return under < 0 ? null : Trim(address[under..], ReleaseLetters.AddressMaxLength);
    }

    private static bool LeadsWithOrganization(ReleaseRequest request, string? address) =>
        !string.IsNullOrWhiteSpace(request.RequesterOrganization) && !string.IsNullOrWhiteSpace(address)
        && string.Equals(address.TrimStart().Split('\n')[0].Trim(), request.RequesterOrganization.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>What the draft still needs before it can be made final.</summary>
    /// <param name="fees">For a statement of estimated charges: the estimate it carries, while that is still its draft.</param>
    public IReadOnlyList<ReleaseLetterGap> Gaps(ReleaseRequest request, StateProfile state, ReleaseFeeStatementFacts? fees = null)
    {
        if (!ReleaseLetters.IsOffered(Kind, state))
            return [new("kind", NotOffered)];
        var gaps = ReleaseLetters.Gaps(Kind, state, FactsWith(request, fees)).ToList();
        if (SignerUserId is null)
            gaps.Add(new("signer", "Choose who signs the letter."));
        return gaps;
    }

    /// <summary>
    /// Makes the draft final: the letter was drawn from exactly this draft and is stored with its number and SHA-256. Refused while
    /// a fact its statements need is missing. A final letter never changes; a mistake is a new letter.
    /// </summary>
    /// <param name="localNow">The agency's clock now.</param>
    public void MakeFinal(
        ReleaseRequest request, StateProfile state, ReleaseLetterFinal final, DateTime localNow, Guid byUserId, DateTime nowUtc,
        ReleaseFeeStatementFacts? fees = null)
    {
        ArgumentNullException.ThrowIfNull(final);
        EnsureOf(request);
        EnsureOpen(request);
        EnsureDraft();
        EnsureReady(request, state, localNow, fees);
        if (string.IsNullOrWhiteSpace(final.SignerName) || string.IsNullOrWhiteSpace(final.SignerTitle))
            throw new DomainException("release.letter.signer", "The letter needs the name and title of who signs it.");

        Status = ReleaseLetters.Final;
        Opening = final.Opening;
        Closing = final.Closing;
        SignerName = Trim(final.SignerName, ReleaseLetters.SignerMaxLength);
        SignerTitle = Trim(final.SignerTitle, ReleaseLetters.SignerMaxLength);
        LetterDate = final.LetterDate;
        OutputId = final.OutputId;
        OutputNumber = final.OutputNumber;
        ContentSha256 = final.Sha256;
        DrawnForState = state.Code;
        FinalAtUtc = nowUtc;
        FinalByUserId = byUserId;
        Changed(request, $"made final as output {final.OutputNumber}");
    }

    /// <summary>The state whose statements this letter prints: the one it was made final for, or for a draft the agency's now.</summary>
    public StateProfile PrintsFor(StateProfile agencyState) => DrawnForState is { } drawn ? new StateProfile(drawn) : agencyState;

    /// <summary>
    /// A letter started while the agency was in a state that writes it is not made final or marked sent once the agency's state
    /// no longer does: it would go out without its required statements and record a step that state does not have.
    /// </summary>
    private void EnsureOffered(StateProfile state)
    {
        if (!ReleaseLetters.IsOffered(Kind, state))
            throw new DomainException("release.letter.kind", NotOffered);
    }

    private const string NotOffered = "This letter is not offered in the agency's state. Throw it away.";

    /// <summary>Refuses a draft that cannot be made final yet, naming what is missing.</summary>
    /// <param name="localNow">The agency's clock now: the day and hour a letter promises are still to come on it.</param>
    public void EnsureReady(ReleaseRequest request, StateProfile state, DateTime localNow, ReleaseFeeStatementFacts? fees = null)
    {
        EnsureDraft();
        EnsureOffered(state);
        var gaps = Gaps(request, state, fees);
        if (gaps.Count > 0)
            throw new DomainException("release.letter.incomplete", string.Join(" ", gaps.Select(g => g.Message)));
        if (AvailableOn is { } day)
            EnsureAvailableDay(request, day, DateOnly.FromDateTime(localNow));
        if (PromisePassed(localNow) is { } passed)
            throw new DomainException("release.letter.date", passed.Message);
    }

    /// <summary>
    /// What is wrong with the day and hour the letter promises once they have passed on the agency's clock; null while they are still to
    /// come, and for a letter that promises none. A final letter can come to this too, when it was not sent in time.
    /// </summary>
    public ReleaseLetterGap? PromisePassed(DateTime localNow)
    {
        var today = DateOnly.FromDateTime(localNow);
        if (AvailableOn is not { } day || day > today)
            return null;
        if (day < today)
            return new("date", "The day the information will be available has passed. Set a new one.");
        return AvailableAt is { } hour && hour < TimeOnly.FromDateTime(localNow)
            ? new("date", "The hour the information will be available has passed. Set a new one.")
            : null;
    }

    /// <summary>
    /// Why the letter cannot be marked sent as things stand, whatever day and way are given; null when nothing stands against it. That the
    /// request is closed is not said here: the page says it of every step.
    /// </summary>
    public ReleaseLetterGap? WhyNotSent(ReleaseRequest request, StateProfile state)
    {
        EnsureOf(request);
        if (!ReleaseLetters.IsOffered(Kind, state))
            return new("release.letter.kind", NotOffered);
        // Its statements are another state's, or are missing this one's: the step would say that the requester was told what the letter does not say.
        if (PrintsFor(state) != state)
            return new("release.letter.state",
                "The agency's state changed after this letter was made final, so it does not say what a letter says there. Throw it away and write a new one.");
        // Two can be made final before either goes out. The request holds one open question at a time.
        if (Kind == ReleaseLetters.Clarification && request.Status == ReleaseRequests.AwaitingClarification)
            return new("release.clarification.pending",
                "A clarification request is already waiting for an answer. Record the answer on the request first, or throw this letter away if it did not go out.");
        return null;
    }

    /// <summary>
    /// Records that the final letter went out, and writes the request's entry for the step with the letter's number in its note:
    /// the same entry, by the same method, as a clerk who wrote the letter elsewhere records by hand. A clarification goes
    /// through <see cref="ReleaseRequest.RecordClarificationSent"/>, so certified mail and e-mail decide as before whether the
    /// request can count as withdrawn.
    /// </summary>
    /// <param name="sentOn">The day it was sent, on the agency's calendar.</param>
    /// <param name="method">One of <see cref="ReleaseLetters.SentMethods"/>.</param>
    /// <param name="estimate">For a statement of estimated charges: the estimate it carries.</param>
    /// <param name="costStatements">With <paramref name="estimate"/>: every cost statement of the request.</param>
    public void MarkSent(
        ReleaseRequest request, ReleaseDeadlinePolicy policy, DateOnly sentOn, string method, string? certifiedMailNumber,
        DateOnly today, Guid byUserId, DateTime nowUtc, ReleaseFeeStatement? estimate = null, IReadOnlyCollection<ReleaseFeeStatement>? costStatements = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureOf(request);
        if (!IsFinal)
            throw new DomainException("release.letter.not-final",
                IsSent ? "The letter is already marked sent." : IsDraft ? "Make the letter final first." : "The letter was thrown away.");
        if (WhyNotSent(request, policy.State) is { } refused)
            throw new DomainException(refused.Code, refused.Message);
        if (!ReleaseLetters.SentMethods.Contains(method))
            throw new DomainException("release.letter.method", $"'{method}' is not a way a letter is sent.");
        var number = Trim(certifiedMailNumber, ReleaseLetters.CertifiedNumberMaxLength);
        if (method == ReleaseLetters.CertifiedMail && number is null)
            throw new DomainException("release.letter.certified-number", "Give the certified mail number.");
        if (method != ReleaseLetters.CertifiedMail)
            number = null;
        if (sentOn > today)
            throw new DomainException("release.date.future", "A letter cannot be sent on a day that has not come yet.");
        if (LetterDate is { } written && sentOn < written)
            throw new DomainException("release.letter.sent-before", $"The letter is dated {written:MM/dd/yyyy}; it cannot have been sent before then.");

        var how = $"Letter {ReleaseLetters.FormatNumber(request.DisplayNumber, Sequence)}, output {OutputNumber}, sent by " +
                  $"{ReleaseLetters.SentMethodLabel(method)}{(number is null ? "" : $" no. {number}")}.";
        var state = policy.State;
        switch (Kind)
        {
            case ReleaseLetters.Clarification:
                // The letter's fixed text states the consequence wherever the state's law has one (ReleaseLetters.Statements).
                request.RecordClarificationSent(sentOn, ReleaseLetters.ClarificationMethod(method),
                    consequenceStated: state.ClarificationWithdrawalDays is not null, how, policy, today, byUserId, nowUtc);
                break;
            case ReleaseLetters.MoreTime or ReleaseLetters.InUseOrStorage:
                var at = AvailableAt is { } hour ? $"; available at {ReleaseLetters.Hour(hour)}" : "";
                var why = Kind == ReleaseLetters.InUseOrStorage
                    ? state.HasPublicInformationAct ? " In active use or in storage (Gov't Code 552.221(c))." : " In use or in storage."
                    : "";
                request.RecordStep(ReleaseRequests.ProductionDateCertified, AvailableOn,
                    $"{how} Sent {sentOn:MM/dd/yyyy}{at}.{why}", today, byUserId, nowUtc);
                break;
            case ReleaseLetters.CostStatement:
                // The estimate writes the request's entry, with the last day for the written answer: sent only through this letter.
                if (estimate is null || estimate.Id != FeeStatementId || estimate.LetterId != Id)
                    throw new DomainException("release.letter.estimate", "The estimate this letter carries is no longer its draft. Throw the letter away.");
                estimate.MarkSent(request, policy, sentOn, method, ReleaseLetters.FormatNumber(request.DisplayNumber, Sequence), null,
                    costStatements ?? throw new ArgumentNullException(nameof(costStatements)), today, byUserId, nowUtc);
                break;
            case ReleaseLetters.PreviousDetermination:
                request.RecordStep(ReleaseRequests.PreviousDetermination, sentOn, $"{ReleaseLetters.DeterminationName(Determination)}. {how}", today, byUserId, nowUtc);
                break;
            default:
                request.RecordStep(ReleaseLetters.EntryKind(Kind), sentOn, how, today, byUserId, nowUtc);
                break;
        }

        Status = ReleaseLetters.Sent;
        SentOn = sentOn;
        SentMethod = method;
        CertifiedMailNumber = number;
        SentAtUtc = nowUtc;
        SentByUserId = byUserId;
        Changed(request, $"marked sent by {ReleaseLetters.SentMethodLabel(method)}");
    }

    /// <summary>Throws away a draft, or a final letter that was never sent, with the reason. The row stays.</summary>
    /// <param name="estimate">For a statement of estimated charges: the estimate it carried, which can change again.</param>
    public void Discard(ReleaseRequest request, string reason, Guid byUserId, DateTime nowUtc, ReleaseFeeStatement? estimate = null)
    {
        EnsureOf(request);
        if (!IsDraft && !IsFinal)
            throw new DomainException("release.letter.not-open",
                IsSent ? "A letter that was sent is not thrown away." : "The letter was already thrown away.");
        var trimmed = Trim(reason, ReleaseLetters.ReasonMaxLength)
            ?? throw new DomainException("release.letter.reason", "Say why the letter is thrown away.");

        var was = IsFinal ? "final letter" : "draft";
        Status = ReleaseLetters.Discarded;
        DiscardedAtUtc = nowUtc;
        DiscardedByUserId = byUserId;
        DiscardReason = trimmed;
        if (estimate is not null && estimate.Id == FeeStatementId)
            estimate.DetachLetter(Id);
        Changed(request, $"{was} thrown away");
    }

    /// <summary>Refuses a save made against an older version (#278).</summary>
    public void EnsureVersion(Guid? expected)
    {
        if (expected is { } version && version != ContentVersion)
            throw new RecordVersionConflictException("letter");
    }

    /// <inheritdoc />
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    public bool IsSavedSeparately(string column) => false;

    private void Changed(ReleaseRequest request, string what)
    {
        MarkContentChanged();
        AddDomainEvent(new ReleaseLetterChangedDomainEvent(Id, RequestId, request.Year, request.Number, Sequence, Kind, what));
    }

    private void EnsureOf(ReleaseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Id != RequestId)
            throw new ArgumentException("The letter belongs to another request.", nameof(request));
    }

    private void EnsureDraft()
    {
        if (!IsDraft)
            throw new DomainException("release.letter.not-draft",
                IsFinal || IsSent ? "A final letter never changes. Write a new letter." : "The letter was thrown away.");
    }

    private static void EnsureOpen(ReleaseRequest request)
    {
        if (request.IsClosed)
            throw new DomainException("release.closed", "The request is closed. Reopen it first.");
    }

    /// <summary>The same bounds a production date recorded by hand has (<see cref="ReleaseRequest.RecordStep"/>).</summary>
    private static void EnsureAvailableDay(ReleaseRequest request, DateOnly day, DateOnly today)
    {
        if (day < request.EarliestReceipt || day > today.AddDays(ReleaseRequests.MaxProductionPromiseDays))
            throw new DomainException("release.entry.date",
                $"The date the information will be available is after the request arrived and within {ReleaseRequests.MaxProductionPromiseDays} days of today.");
    }

    private static string? Trim(string? value, int max)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (trimmed is { Length: var length } && length > max)
            throw new DomainException("release.too-long", $"At most {max} characters.");
        return trimmed;
    }
}

/// <summary>
/// The PDF of a final letter, stored exactly as it was drawn and never changed (as <see cref="ReleaseCopyFile"/> is): opening the
/// letter later returns these bytes. Not an aggregate, so the jurisdiction and agency query filters are added by hand.
/// </summary>
public sealed class ReleaseLetterFile : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid LetterId { get; private set; }

    public byte[] Content { get; private set; } = [];

    /// <summary>The SHA-256 of <see cref="Content"/>, hex, as the letter records it.</summary>
    public string Sha256 { get; private set; } = string.Empty;

    public int Length { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private ReleaseLetterFile() { } // EF Core materialization

    /// <summary>The file of <paramref name="letter"/>, written once when it is made final.</summary>
    public static ReleaseLetterFile For(ReleaseLetter letter, byte[] content, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(letter);
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0)
            throw new ArgumentException("A letter's file is not empty.", nameof(content));
        return new ReleaseLetterFile
        {
            Id = Guid.NewGuid(),
            JurisdictionId = letter.JurisdictionId,
            AgencyId = letter.AgencyId,
            LetterId = letter.Id,
            Content = content.ToArray(),
            Sha256 = ReleaseCopyFile.HashOf(content),
            Length = content.Length,
            CreatedAtUtc = nowUtc,
        };
    }
}
