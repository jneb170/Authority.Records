using System.Globalization;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Prints;

/// <summary>
/// The words the papers about evidence share (roadmap 1.11, D21): the chain of custody, the disposition record and the discrepancy report say the
/// same thing the same way. Times are in the agency's zone with the offset from UTC in force then, so a later change of either moves no printed time.
/// </summary>
/// <param name="words">The agency's words for its codes (<see cref="EvidencePrintRules.WordsAsync"/>).</param>
/// <param name="pseudonyms">What everything typed is read through (1.27).</param>
/// <param name="namesByPseudonym">A victim is named by a pseudonym on the paper besides what was typed.</param>
internal abstract class EvidencePaper(
    ReportPrinter printer, Func<string, string, string> words, PseudonymSubstitution pseudonyms, bool namesByPseudonym)
{
    protected const string NotShown = "Not shown to the person who printed this";

    /// <summary>What is said of an item the reader is told of by its tag alone (<see cref="EvidenceItemDto.TagOnly"/>), beside the tag and the shelf.</summary>
    internal const string LegalHold = "Legal hold";

    /// <summary>Where such an item is while it is on no shelf: out, missing or gone for good, which is not told.</summary>
    internal const string OnNoShelf = "Not on a shelf";

    /// <summary>Whether a victim is named by a pseudonym in what the paper says, once its sections are made.</summary>
    public bool NamesByPseudonym { get; private set; } = namesByPseudonym;

    // ---- The item ----

    /// <summary>The serial number as marked on the thing, or that it has none or none is known.</summary>
    protected static string Serial(ReportPropertySnapshot copy) => copy.SerialNumberState switch
    {
        PropertySerialStates.Known => string.IsNullOrWhiteSpace(copy.SerialNumberAsMarked) ? ReportPrinter.NoCode : copy.SerialNumberAsMarked,
        PropertySerialStates.None => "None",
        _ => "Unknown",
    };

    /// <summary>Where an item stands, in the words the evidence screens use for it.</summary>
    internal static string StatusWord(EvidenceStatus status) => status switch
    {
        EvidenceStatus.Submitted => "Submitted",
        EvidenceStatus.InStorage => "In storage",
        EvidenceStatus.InTransit => "On its way",
        EvidenceStatus.CheckedOut => "Checked out",
        EvidenceStatus.Missing => "Missing",
        _ => "Disposed of",
    };

    /// <summary>
    /// What is said of an item still in storage whose destruction is recorded and waits for its witness, after "Recorded as destroyed": nobody
    /// should look for it on its shelf, nor take it for disposed of.
    /// </summary>
    internal const string NotConfirmedYet = "not confirmed by the witness yet";

    /// <summary>Where an item stands (<paramref name="where"/>), and, while a report that it is missing waits for a second person, that there is one.</summary>
    internal static string OrReportedMissing(string where, bool isReportedMissing) => isReportedMissing ? $"{where}; reported missing, not confirmed yet" : where;

    // ---- Custody ----

    protected string? Endpoint(EvidenceEndpoint? at) =>
        at is null ? null
        : at.Party is { } party ? $"{Word(PicklistTypes.EvidenceExternalParty, party.PartyCode)}: {Line(EvidencePrintRules.Named(party.PersonName, party.PersonNumber))}"
        : at.User is { } user ? EvidencePrintRules.Person(user)
        : at.Location is { } location ? EvidencePrintRules.OneLine(location.Path)
        : null;

    /// <summary>
    /// How an item's custody ended, or what it is kept until, from the act that says so, a line for each thing: the method, the day to look again,
    /// whom it went back to and what they showed, what was attested and why.
    /// </summary>
    /// <param name="withholdsWords">The request it carries out has or had an item from a report sealed to the printing person: the reason may be about that one.</param>
    protected IEnumerable<string> Ended(EvidenceCustodyEvent e, EvidenceChainRelease? release, bool toJuvenile, bool withholdsWords)
    {
        if (e.DestructionMethodCode is { } method)
            yield return $"Method: {Word(PicklistTypes.EvidenceDestructionMethod, method)}";
        if (e.ReviewOn is { } review)
            yield return $"To be looked at again: {Day(review)}";
        if (e.Kind == EvidenceCustodyKind.ReleasedToOwner)
        {
            yield return $"Returned to: {(release?.Recipient is { } to ? EvidencePrintRules.OneLine(to) + (toJuvenile ? " (JUVENILE)" : "") : NotShown)}";
            if (e.ReceivedByName is { } taker)
                yield return $"Taken by: {(release is { TakerWithheld: false } ? Line(taker) : NotShown)}";
            yield return $"Identification shown: {EvidencePrintRules.Shown(e.IdentificationSeen)}";
        }
        foreach (var attested in e.Attested)
            yield return $"Attested: {Attestation(attested)}";
        if (e.Reason is { } reason)
            yield return $"Reason: {(withholdsWords || e.Kind == EvidenceCustodyKind.ReleasedToOwner && release is not { WordsWithheld: false } ? NotShown : Line(reason))}";
    }

    // ---- Disposition ----

    /// <summary>The sign-offs of an item and the decisions on it, in the order they were made: what, when, by whom, its particulars, and whether it still counts.</summary>
    protected IEnumerable<IReadOnlyList<string?>> SignOffsAndDecisions(EvidenceDispositionItemDto item) =>
        item.SignOffs.Select(s => (At: s.RecordedAtUtc, Row: (IReadOnlyList<string?>)
        [
            s.Kind == EvidenceSignOffKind.Prosecutor ? "Prosecutor's sign-off" : s.ForOfficerWhoLeft ? "Case officer's sign-off, by a supervisor" : "Case officer's sign-off",
            Time(s.RecordedAtUtc), EvidencePrintRules.OneLine(s.RecordedByName),
            Lines(s.ProsecutorName, s.ProsecutorOffice, s.SignedOn is { } signed ? $"signed {Day(signed)}" : null, s.DocumentReference,
                s.AttestsGround == true ? "It says what the state's law asks of it" : null),
            YesNo(s.Stands),
        ])).Concat(item.Decisions.Select(d => (At: d.DecidedAtUtc, Row: (IReadOnlyList<string?>)
        [
            d.Approved ? "Approved" : "Denied", Time(d.DecidedAtUtc), EvidencePrintRules.OneLine(d.DecidedByName), Line(d.Note), YesNo(d.Stands),
        ]))).OrderBy(x => x.At).Select(x => x.Row);

    /// <summary>
    /// Why a sign-off or a decision may have stopped counting, said beside every list of them: one that was set aside because an order of the court order
    /// register was named (<see cref="EvidencePrintRules.WithoutOrderChangesAsync"/>), or its hold began, reads as any other.
    /// </summary>
    protected static readonly ReportNote SetAsideNote = new("A sign-off or a decision may count no more once the request is changed, or once something happens to the item: "
        + "a hold on it begins, its class, the reason it is held for or on what basis it was seized changes, or it is found after it was missing. This paper does not say which it was. "
        + "An approval that counts is still asked about again when the request is carried out: somebody else decides where whoever approved has had another part in the item since.");

    /// <summary>What a request asked for before it was changed: a sign-off or a decision on it no longer counts.</summary>
    protected string? Terms(EvidenceDispositionTermsDto terms, bool withheld) => string.Join("\n", new[]
    {
        withheld ? $"Reason: {NotShown}" : Line(terms.Reason) is { } reason ? $"Reason: {reason}" : null,
        Word(PicklistTypes.EvidenceExternalParty, terms.PartyCode) is { } party ? $"To: {party}" : null,
        Line(terms.PartyReference) is { } reference ? $"Reference: {reference}" : null,
        Word(PicklistTypes.EvidenceDestructionMethod, terms.DestructionMethodCode) is { } method ? $"Method: {method}" : null,
        Day(terms.ReviewOn) is { } review ? $"To be looked at again: {review}" : null,
        terms.OrderNumber is null ? null : $"Court order: {Line($"{terms.OrderCourt}, {terms.OrderNumber}")}",
        Line(terms.OrderCondition) is { } condition ? $"Condition of the order: {condition}" : null,
    }.OfType<string>());

    protected string Standing(EvidenceDispositionItemDto item) => item.State switch
    {
        EvidenceDispositionItemState.CarriedOut => "Carried out",
        EvidenceDispositionItemState.Open => "Open",
        var left => $"{(left == EvidenceDispositionItemState.Removed ? "Taken off" : left.ToString())}{(item.EndedAtUtc is { } at ? $" {By(at, item.EndedByName)}" : "")}",
    };

    // ---- Counts ----

    /// <summary>What a completed count says of an item.</summary>
    protected static string Counted(EvidenceInventoryResult result, string? scannedLocationPath)
    {
        var scanned = scannedLocationPath is { } path ? $": {EvidencePrintRules.OneLine(path)}" : "";
        return result switch
        {
            EvidenceInventoryResult.Found => "Found where it was expected",
            EvidenceInventoryResult.FoundElsewhere => $"Found elsewhere in the counted locations{scanned}",
            EvidenceInventoryResult.Unexpected => $"Found where it was not expected{scanned}",
            EvidenceInventoryResult.MovedDuringCount => "Moved while the count was open",
            _ => "NOT FOUND",
        };
    }

    // ---- Words ----

    protected string Time(DateTime utc) => printer.TimeWithOffset(utc);
    protected string By(DateTime utc, string? name) => name is null ? Time(utc) : $"{Time(utc)}, {EvidencePrintRules.OneLine(name)}";
    protected static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    protected static string? Day(DateOnly? day) => day?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
    protected static string YesNo(bool value) => value ? "Yes" : "No, set aside since";
    protected static string Lower(string text) => char.ToLowerInvariant(text[0]) + text[1..];

    /// <summary>A typed text on one line, with a victim's name replaced by their pseudonym.</summary>
    protected string? Line(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var line = EvidencePrintRules.OneLine(text);
        var said = pseudonyms.Text(line);
        NamesByPseudonym |= said != line;
        return said;
    }

    protected string? Lines(params string?[] texts) => string.Join("\n", texts.Select(Line).OfType<string>()) is { Length: > 0 } lines ? lines : null;

    /// <summary>
    /// The agency's word for a code. The check covers the code alone, and a word can be changed on the picklist at any time: so where it is not
    /// the standard one, the code is printed with it.
    /// </summary>
    protected string? Word(string picklist, string? code)
    {
        if (code is null)
            return null;
        var word = words(picklist, code);
        return word == code || PicklistDefaults.For(picklist).Contains((code, word)) ? word : $"{word} (code {code})";
    }

    /// <summary>Why the agency has an item, in words.</summary>
    internal static string Reason(EvidenceCustodyReason reason) => reason switch
    {
        EvidenceCustodyReason.Evidence => "Evidence",
        EvidenceCustodyReason.FoundProperty => "Found property",
        EvidenceCustodyReason.Safekeeping => "Safekeeping",
        _ => "Handed in to be destroyed",
    };

    protected static string Disposition(EvidenceDispositionKind kind) => kind switch
    {
        EvidenceDispositionKind.ReturnToOwner => "return to the owner",
        EvidenceDispositionKind.Destroy => "destroy",
        EvidenceDispositionKind.Sale => "sell",
        EvidenceDispositionKind.DeliverForDisposition => "deliver for disposition",
        EvidenceDispositionKind.ConvertToAgencyUse => "convert to agency use",
        EvidenceDispositionKind.TransferPermanently => "transfer for good",
        EvidenceDispositionKind.KeptByParty => "record as kept by an outside party",
        EvidenceDispositionKind.WriteOff => "write off",
        _ => "keep until a later day",
    };

    protected static string Attestation(EvidenceAttestation attestation) => attestation switch
    {
        EvidenceAttestation.NoObjectionReceived => "no written objection was received",
        EvidenceAttestation.SoldToLicensedDealer => "it was sold to a licensed firearms dealer",
        EvidenceAttestation.SoldByLicensedDealer => "a licensed firearms dealer sold it",
        EvidenceAttestation.NotClaimed => "nobody claimed it",
        EvidenceAttestation.StolenCheckMade => "it was checked against stolen property records",
        _ => "the person may lawfully possess it",
    };

    /// <summary>An act in the words the evidence screens use for it.</summary>
    internal static string Kind(EvidenceCustodyKind kind) => kind switch
    {
        EvidenceCustodyKind.Submitted => "Submitted",
        EvidenceCustodyKind.WitnessConfirmed => "Witness confirmed",
        EvidenceCustodyKind.Accepted => "Accepted into storage",
        EvidenceCustodyKind.Rejected => "Rejected",
        EvidenceCustodyKind.Resubmitted => "Submitted again",
        EvidenceCustodyKind.Moved => "Moved",
        EvidenceCustodyKind.CheckedOut => "Checked out",
        EvidenceCustodyKind.HandedOver => "Handed over",
        EvidenceCustodyKind.Received => "Received",
        EvidenceCustodyKind.Withdrawn => "Hand-off withdrawn",
        EvidenceCustodyKind.ReturnedFromParty => "Returned from an outside party",
        EvidenceCustodyKind.CheckedIn => "Checked in",
        EvidenceCustodyKind.CheckoutExtended => "Checkout extended",
        EvidenceCustodyKind.Recounted => "Recounted",
        EvidenceCustodyKind.Resealed => "Repackaged or resealed",
        EvidenceCustodyKind.ReclassifyRequested => "Reclassification asked",
        EvidenceCustodyKind.ReclassifyConfirmed => "Reclassification confirmed",
        EvidenceCustodyKind.ReclassifyRefused => "Reclassification declined",
        EvidenceCustodyKind.ReportedMissing => "Reported missing",
        EvidenceCustodyKind.MissingConfirmed => "Missing confirmed",
        EvidenceCustodyKind.Found => "Found",
        EvidenceCustodyKind.Corrected => "Correction",
        EvidenceCustodyKind.ReleasedToOwner => "Returned to its owner",
        EvidenceCustodyKind.Destroyed => "Destroyed",
        EvidenceCustodyKind.Sold => "Sold",
        EvidenceCustodyKind.Delivered => "Delivered for disposition",
        EvidenceCustodyKind.Converted => "Converted to agency use",
        EvidenceCustodyKind.TransferredPermanently => "Transferred for good",
        EvidenceCustodyKind.KeptByParty => "Kept by an outside party",
        EvidenceCustodyKind.WrittenOff => "Written off",
        EvidenceCustodyKind.Retained => "Kept until a later day",
        _ => kind.ToString(),
    };
}
