using System.Globalization;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Prints;

/// <summary>Whom the item went back to, as the paper may say it (D17).</summary>
/// <param name="Recipient">Their name, or a victim's pseudonym; null when the printing person may not see them.</param>
/// <param name="TakerWithheld">Who took it for them is not named: it could name a person the paper hides.</param>
/// <param name="WordsWithheld">Nor is anything typed about the return.</param>
/// <param name="NamedByPseudonym"><paramref name="Recipient"/> is a victim's pseudonym.</param>
internal sealed record EvidenceChainRelease(string? Recipient, bool TakerWithheld, bool WordsWithheld, bool NamedByPseudonym = false);

/// <summary>What one completed audit or inventory says of the item: its last line of it.</summary>
internal sealed record EvidenceChainCount(
    Guid Id, long RecordNumber, EvidenceInventoryKind Kind, string LocationPath, DateTime OpenedAtUtc, DateTime CompletedAtUtc,
    string ConductorName, string? WitnessName, EvidenceInventoryResult Result, string? ScannedLocationPath);

/// <summary>Everything a chain of custody prints, already cut to what the printing person may see.</summary>
/// <param name="OtherTags">The other times the same property was taken in that the printing person may see, the first tag first.</param>
/// <param name="Reports">How the reports they may see are named, by id: the item's own, and those that hold it.</param>
/// <param name="SealedRequests">The requests of its disposals that have or had an item from a report sealed to them: what was typed there may be about that one.</param>
/// <param name="WithholdsVehicle">The description was copied from a vehicle record, whose identifiers they may not see.</param>
/// <param name="WithholdsVictimVehicle">The item is a vehicle that leads back to a victim with a pseudonym, whose numbers no paper gives.</param>
internal sealed record EvidenceChainContent(
    EvidenceItem Item, IReadOnlyList<EvidenceCustodyEvent> Chain, EvidenceChainFindings Check, EvidenceChainRelease? Release, bool ToJuvenile,
    IReadOnlyList<EvidenceDispositionDto> Requests, IReadOnlyList<EvidenceHoldDto> Holds, IReadOnlyList<EvidenceChainCount> Counts,
    IReadOnlyDictionary<Guid, string> Reports, IReadOnlyList<EvidenceChainOtherTag> OtherTags, IReadOnlySet<Guid> SealedRequests,
    bool WithholdsVehicle, bool WithholdsVictimVehicle)
{
    /// <summary>Whether what was typed of an entry may be about an item from a report sealed to the printing person.</summary>
    public bool WithholdsWords(EvidenceCustodyEvent e) => e.DispositionRequestId is { } request && SealedRequests.Contains(request);
}

/// <summary>Another time the same property was taken into evidence: its chain of custody is a paper of its own.</summary>
internal sealed record EvidenceChainOtherTag(Guid ItemId, string TagNumber, bool InCustody);

/// <summary>
/// What the check of a chain found, with the chain's own rules (D21, D25): each event against the audit trail and the trail against the events
/// (<see cref="IEvidenceChainVerification"/>), and the item's columns against what replaying its chain gives. No trigger protects those columns,
/// as they move with each act.
/// </summary>
/// <param name="State">What the chain says of the item now; null when it cannot be followed to its end.</param>
internal sealed record EvidenceChainFindings(EvidenceChainCheck Trail, EvidenceCustodyState? State, int? BreaksAt, bool ItemDiffers, IReadOnlyList<EvidenceCustodyEvent> Chain)
{
    public static EvidenceChainFindings Of(EvidenceItem item, IReadOnlyList<EvidenceCustodyEvent> chain, EvidenceChainCheck trail)
    {
        var replay = EvidenceChainReplay.Replay(chain);
        return new EvidenceChainFindings(trail, replay.State, replay.Succeeded ? null : replay.FailedSequence ?? 1, replay.State is { } state && state != item.State, chain);
    }

    public EvidenceEventCheck this[EvidenceCustodyEvent e] => Trail.Events.GetValueOrDefault(e.Id, EvidenceEventCheck.NoEntry);

    /// <summary>Whether an entry and the trail say different things, or one has what the other has not.</summary>
    public bool DiffersFromTrail => Trail.EntriesWithoutEvent.Count > 0 || Chain.Any(e => EvidenceChainCheck.IsFailure(this[e]));

    public bool HasFailed => State is null || ItemDiffers || DiffersFromTrail;

    /// <summary>The entries that could be neither verified nor failed.</summary>
    public IReadOnlyList<int> NotChecked => Chain.Where(e => this[e] == EvidenceEventCheck.NotChecked).Select(e => e.Sequence).ToList();

    /// <summary>What failed, for the error log: places and codes, never what an entry says.</summary>
    public string ForLog() => string.Join("; ",
    [
        .. Chain.Where(e => EvidenceChainCheck.IsFailure(this[e])).Select(e => $"entry {e.Sequence} {this[e]}"),
        .. Trail.EntriesWithoutEvent.Select(e => e.EntryAltered ? "an altered audit entry" : $"no event for the audit entry of entry {e.Sequence?.ToString(CultureInfo.InvariantCulture) ?? "?"}"),
        .. State is null ? [$"the chain breaks at entry {BreaksAt}"] : Array.Empty<string>(),
        .. ItemDiffers ? ["the item differs from its chain"] : Array.Empty<string>(),
    ]);
}

/// <summary>
/// The words of a chain of custody (roadmap 1.11, D21), from <see cref="EvidenceChainContent"/>. What it shows is fixed, not a setting. Times are
/// in the agency's zone with the offset from UTC in force then, so a later change of either moves no printed time.
/// </summary>
internal sealed class EvidenceChainDocument(
    EvidenceChainContent content, ReportPrinter printer, Func<string, string, string> words, PseudonymSubstitution pseudonyms)
    : EvidencePaper(printer, words, pseudonyms, namesByPseudonym: content.Release is { NamedByPseudonym: true })
{
    public const string ItemSection = "item";

    private readonly EvidenceItem _item = content.Item;
    private readonly IReadOnlyList<EvidenceCustodyEvent> _chain = content.Chain;
    private readonly EvidenceCustodyState _state = content.Check.State ?? content.Item.State;
    private readonly Dictionary<Guid, EvidenceCustodyEvent> _events = content.Chain.ToDictionary(e => e.Id);
    private readonly Dictionary<Guid, EvidenceCustodyEvent> _correctedBy =
        content.Chain.Where(e => e.CorrectsEventId is not null).GroupBy(e => e.CorrectsEventId!.Value).ToDictionary(g => g.Key, g => g.First());

    public IReadOnlyList<ReportSection> Sections() =>
    [
        new("verification", "Check against the audit trail", [Verification()]),
        new(ItemSection, "The item", [Item()]),
        new("intake", "As described when it was taken in", [Intake()]),
        new("values", "Values", [Values()]),
        new("chain", "Chain of custody", [Chain()]),
        new("holds", "Holds",
        [
            Holds(),
            new ReportNote("A hold that follows from an open or voided report, an open case or a prosecution is shown only while it is in force and the item is in custody. "
                + "This paper does not say when one began or ended."
                + (_state.Status == EvidenceStatus.Disposed ? " The item has left custody, and may have left while one was in force: an item can be written off, kept by an outside party, returned or "
                    + "transferred for good under some of them." : "")),
        ]),
        new("disposition", "Disposition", Dispositions()),
        new("counts", "Audits and inventories", [Counts(), new ReportNote("Only a completed count is listed: not one that is still open or was called off.")]),
    ];

    // ---- The check ----

    private ReportText Verification()
    {
        var check = content.Check;
        var log = check.Trail.Log;
        const string scope = "The check covers the entries of the chain and what the item is. Holds, disposition requests, audits and inventories are printed as they are recorded. "
            + "The report's number and the agency's words for its codes are printed as they are today: the check covers the codes, and one whose word is not the standard one is "
            + "printed beside it.";
        string[] open =
        [
            .. check.NotChecked.Count == 0 ? Array.Empty<string>() :
                [$"{Entries(check.NotChecked)} could not be checked: a key or a record that the check needs cannot be read now. Whether {(check.NotChecked.Count == 1 ? "it was" : "they were")} "
                    + "changed is not known."],
            .. !log.HasOpenFindings ? Array.Empty<string>() :
                ["The audit trail's own check found something in the log that holds this item's records that is not settled yet. It may have nothing to do with this item, but until it is "
                    + "settled an entry removed together with its record in the trail cannot be ruled out."],
        ];
        string[] trail = log.HasOpenFindings ? [] : [TrailsOwnCheck(log), .. log.Settled is { } settled ? [FoundBefore(settled)] : Array.Empty<string>()];
        if (check.HasFailed)
            return new ReportText("NOT VERIFIED", null, string.Join("\n",
                [check.DiffersFromTrail ? "This chain of custody does not agree with the audit trail:" : "No entry below was found to differ from the audit trail, but the chain of custody does not hold together:", .. Failures().Select(f => $"- {f}"), .. open, scope]));
        if (check.NotChecked.Count == _chain.Count)
            return new ReportText("Could not be checked", null, string.Join("\n", ["No entry below could be compared with its record in the audit trail.", .. open, .. trail, scope]));
        if (open.Length > 0)
            return new ReportText("Could not be checked in full", null,
                string.Join("\n", [$"Nothing was found wrong with the {(check.NotChecked.Count > 0 ? "other " : "")}{(_chain.Count - check.NotChecked.Count == 1 ? "entry" : "entries")} below.", .. open, .. trail, scope]));
        return new ReportText("Verified against the audit trail", null, string.Join("\n",
        [
            $"When this was printed, {(_chain.Count == 1 ? "the one entry" : $"each of the {Number(_chain.Count)} entries")} below agreed with the record of it that the agency's tamper-evident audit trail "
                + "keeps, every record the trail has of this item's custody had its entry below, and what the item's own record says agreed with its chain.",
            .. trail,
            scope,
        ]));
    }

    /// <summary>What the check made here cannot see, who looks for it, and how far they have looked: the reader of a verified paper is told all three.</summary>
    private string TrailsOwnCheck(EvidenceTrailState log) =>
        "An entry removed together with its record in the trail leaves nothing here to compare. The trail's own check is for that: every day it looks for records missing from the log, and "
        + "every week it reads the whole log, which alone finds a record rewritten to be about something else. A record removed within moments of being written, before the trail "
        + "had sealed it, leaves nothing for either to find. "
        + (log.CheckedAtUtc is not { } at ? "No completed run of that check can be shown."
            : $"It last ran {Time(at)}, {(log.ReadInFullAtUtc is { } whole ? $"last read the whole log {Time(whole)}" : "has no reading of the whole log to show")}, and has nothing open in the log "
                + "that holds this item's records.");

    /// <summary>Settled, and so no bar to "verified". But settling puts nothing back, and whoever relies on the paper may ask what it was.</summary>
    private string FoundBefore(EvidenceTrailFindings found)
    {
        var unsettled = found.Count - found.Accepted;
        return $"It has found something in that log before: {(found.Count == 1 ? "1 finding, first made" : $"{Number(found.Count)} findings, the latest first made")} {Time(found.LastFoundAtUtc)}."
            + (found.LastAcceptedAtUtc is { } accepted
                ? $" A person accepted {(found.Accepted == found.Count ? found.Count == 1 ? "it" : "them" : $"{Number(found.Accepted)} of them")} as known, the last time {Time(accepted)}. That puts nothing "
                    + "back: what was found may still be so."
                : "")
            + (unsettled > 0 ? $" {(unsettled == found.Count ? found.Count == 1 ? "It is" : "They are" : $"{Number(unsettled)} of them {(unsettled == 1 ? "is" : "are")}")} from before that check was begun again, and nobody "
                + $"accepted {(unsettled == 1 ? "it" : "them")}." : "")
            + " Whether any of it had to do with this item is not said by the check made here.";
    }

    private IEnumerable<string> Failures()
    {
        var check = content.Check;
        foreach (var e in _chain)
        {
            var what = $"Entry {Number(e.Sequence)} ({Kind(e.Kind)}, recorded {Time(e.RecordedAtUtc)})";
            var covers = e.Kind == EvidenceCustodyKind.Submitted ? " It covers the item's tag, its report and its description at intake as well." : "";
            if (check[e] switch
                {
                    EvidenceEventCheck.Differs => $"{what} is not as the audit trail recorded it.{covers}",
                    EvidenceEventCheck.EntryAltered => $"The audit trail's record of entry {Number(e.Sequence)} was altered, so the entry cannot be vouched for.{covers}",
                    EvidenceEventCheck.NoEntry => $"{what} has no record in the audit trail.{covers}",
                    _ => null,
                } is { } failure)
                yield return failure;
        }
        foreach (var entry in check.Trail.EntriesWithoutEvent)
            yield return entry.EntryAltered
                ? $"A record of this item's custody in the audit trail{(entry.WrittenAtUtc is { } at ? $", written {Time(at)}," : "")} was altered and matches no entry below."
                : $"The audit trail recorded an entry that is not below: {(entry.Sequence is { } sequence ? $"entry {Number(sequence)}, " : "")}"
                    + $"{(Enum.TryParse<EvidenceCustodyKind>(entry.Kind, out var kind) ? $"{Kind(kind)}, " : "")}its record written {(entry.WrittenAtUtc is { } on ? Time(on) : "at a time not known")}.";
        if (check.State is null)
            yield return (_chain.Count == 0 ? "The item has no chain of custody."
                    : $"The entries cannot be followed as far as entry {Number(check.BreaksAt ?? 1)}: one before it is missing, or it could not have been recorded as it stands.")
                + " What this paper says of what the item is held as, where it is and who has it is then the item's own record, which no chain bears out.";
        if (check.ItemDiffers)
            yield return "The item's own record of its values, or of where it is and who has it, is not what its chain says. This paper prints what the chain says.";
    }

    private static string Entries(IReadOnlyList<int> sequences) =>
        sequences.Count == 1 ? $"Entry {Number(sequences[0])}" : $"Entries {string.Join(", ", sequences.Take(sequences.Count - 1).Select(s => Number(s)))} and {Number(sequences[^1])}";

    private static string Result(EvidenceEventCheck check) => check switch
    {
        EvidenceEventCheck.Verified => "Verified",
        EvidenceEventCheck.NotChecked => "Could not be checked",
        EvidenceEventCheck.Differs => "FAILED: differs from the audit trail",
        EvidenceEventCheck.EntryAltered => "FAILED: its audit record was altered",
        _ => "FAILED: no audit record",
    };

    // ---- The item ----

    private ReportFields Item() => new(
    [
        new("Tag", _item.TagNumber),
        new("Same property under another tag", content.OtherTags.Count == 0 ? null
            : string.Join(", ", content.OtherTags.Select(t => t.InCustody ? $"{t.TagNumber} (in custody)" : $"{t.TagNumber} (no longer in custody)"))),
        new("Report", content.Reports.TryGetValue(_item.OwnerId, out var report) ? $"{report}, item {Number(_item.ReportItemNumber)}" : NotShown),
        new("Held as", Reason(_state.Classification.Reason)),
        new("Category", Word(PicklistTypes.EvidenceCategory, _state.Classification.CategoryCode)),
        new("Retention class", EvidenceRetentionClasses.Label(_state.Classification.RetentionClass)),
        new("Taken in by", EvidencePrintRules.Person(_state.SubmittedBy)),
        new("Taken in", _chain is [{ Kind: EvidenceCustodyKind.Submitted } submitted, ..] ? Time(submitted.OccurredAtUtc) : "Not known"),
        new("Status when printed", Status()),
        new("Where it was", _state.Status == EvidenceStatus.Disposed ? null : Endpoint(_state.Whereabouts) ?? "Not known"),
        new("Due back", Day(_state.DueOn)),
        new("To be looked at again", Day(_state.ReviewOn)),
    ]);

    private string Status() => _state.Status switch
    {
        EvidenceStatus.Submitted => "Submitted, not yet accepted into storage",
        EvidenceStatus.InStorage => _state.AwaitsDestructionWitness ? "In storage; a destruction is recorded and waits for its witness" : "In storage",
        EvidenceStatus.InTransit => "Handed over, not yet received",
        EvidenceStatus.CheckedOut => "Checked out",
        EvidenceStatus.Missing => "Missing",
        _ => Enum.TryParse<EvidenceCustodyKind>(_state.DisposedKind, out var kind) ? $"No longer in custody: {Lower(Kind(kind))}" : "No longer in custody",
    };

    private ReportFields Intake()
    {
        var copy = _item.IntakeCopy;
        string? Vehicle(string? value) => content.WithholdsVehicle ? NotShown : Line(value);
        string? Number(string? value) => content.WithholdsVictimVehicle ? PseudonymSubstitution.WithheldCell : Vehicle(value);
        return new ReportFields(
        [
            new("Kind of property", PropertyItemRules.DescriptionLabel(copy.PropertyDescriptionCode)),
            new("Article", Word(PicklistTypes.ArticleType, copy.ArticleTypeCode)),
            new("Make", Vehicle(copy.Make)),
            new("Model", Vehicle(copy.Model)),
            new("Serial number", Number(Serial(copy))),
            new("Owner-applied number", copy.OwnerAppliedNumber is null ? null : Number(copy.OwnerAppliedNumberAsMarked ?? copy.OwnerAppliedNumber)),
            new("Color", Vehicle(copy.Color)),
            new("Size", Line(copy.Size)),
            new("Gun type", Word(PicklistTypes.GunType, copy.GunTypeCode)),
            new("Gun make", Word(PicklistTypes.GunMake, copy.GunMakeCode)),
            new("Caliber", Line(copy.Caliber)),
            new("Barrel length", copy.BarrelLength is { } length ? $"{length.ToString("0.#", CultureInfo.InvariantCulture)} in" : null),
            // The description is the report's, so it is shown only with it (D24).
            new("Description", content.Reports.ContainsKey(_item.OwnerId) ? Line(copy.Description) : NotShown),
        ]);
    }

    // ---- The values ----

    /// <summary>
    /// The values as submitted and as fixed at acceptance, and each recount, reseal and change of class that took effect: one asked for, waiting
    /// for its witness or set aside changed nothing, and is in the chain alone.
    /// </summary>
    private ReportTable Values()
    {
        var rows = new List<IReadOnlyList<string?>>();
        foreach (var e in _chain)
        {
            var what = e.Kind switch
            {
                EvidenceCustodyKind.Submitted => "As submitted",
                EvidenceCustodyKind.Resubmitted => "As submitted again",
                EvidenceCustodyKind.Accepted => "Fixed at acceptance",
                EvidenceCustodyKind.Recounted or EvidenceCustodyKind.Resealed when ConfirmedBy(e) is { } witness => $"{Kind(e.Kind)}, confirmed by entry {Number(witness.Sequence)}",
                EvidenceCustodyKind.ReclassifyConfirmed => Kind(e.Kind),
                _ => null,
            };
            if (what is null || IsSetAside(e) || (e.NewPackage is null && e.NewClassification is null))
                continue;
            var (package, classification) = (e.NewPackage, e.NewClassification);
            rows.Add(
            [
                Number(e.Sequence), Time(e.OccurredAtUtc), what,
                package is null ? null : Number(package.Quantity),
                package is null ? null : EvidencePrintRules.Measured(package),
                package is null ? null : Word(PicklistTypes.EvidencePackaging, package.PackagingCode),
                package is null ? null : Line(package.SealNumber),
                classification is null ? null : Classification(classification),
            ]);
        }
        return new ReportTable(["Entry", "When", "What", "Quantity", "Amount or weight", "Packaging", "Seal", "Held as"], rows, "No values are recorded.",
            Widths: [0.9f, 2.2f, 2.2f, 1.2f, 1.6f, 1.7f, 1.5f, 2.6f]);
    }

    private string Classification(EvidenceClassification c) => string.Join(", ", new[]
    {
        Reason(c.Reason), Word(PicklistTypes.EvidenceCategory, c.CategoryCode), $"retention class {EvidenceRetentionClasses.Label(c.RetentionClass)}",
        c.SeizureBasis is { } basis ? Basis(basis) : null,
        c.IsFromPawnshop is { } pawnshop ? pawnshop ? "from a pawnshop" : "not from a pawnshop" : null,
    }.OfType<string>());

    // ---- The chain ----

    private ReportTable Chain() => new(["Entry", "When", "What happened", "From", "To", "Recorded by", "Check"],
        _chain.Select(e => (IReadOnlyList<string?>)
        [
            Number(e.Sequence),
            Time(e.OccurredAtUtc) + (e.IsLateEntry ? $"\nLATE ENTRY, recorded {Time(e.RecordedAtUtc)}" : ""),
            string.Join("\n", What(e)),
            Endpoint(e.From),
            Endpoint(e.To),
            EvidencePrintRules.Person(e.RecordedBy),
            Result(content.Check[e]),
        ]).ToList(), "No entry of its chain is on file.", Widths: [0.9f, 2.2f, 4.2f, 2.2f, 2.2f, 1.8f, 1.6f]);

    /// <summary>What an entry says, a line for each thing: what was done, what became of the entry since, and what was recorded with it.</summary>
    private IEnumerable<string> What(EvidenceCustodyEvent e)
    {
        yield return Kind(e.Kind);
        if (_correctedBy.TryGetValue(e.Id, out var correction))
            yield return IsSetAside(e)
                ? $"SET ASIDE by entry {Number(correction.Sequence)}"
                : $"CORRECTED by entry {Number(correction.Sequence)}, which says where it went {(correction.To is null ? "from" : correction.From is null ? "to" : "from and to")}";
        // What its correction left standing still waits.
        if (!IsSetAside(e) && Waits(e) is { } waits)
            yield return waits;
        if (e.CorrectsEventId is { } corrects)
            yield return $"Corrects {EntryOf(corrects)}";
        if (e.RefersToEventId is { } refersTo)
            yield return $"Of {EntryOf(refersTo)}";

        if (e.PurposeCode is { } purpose)
            yield return $"Purpose: {Word(PicklistTypes.EvidenceCheckoutPurpose, purpose)}";
        if (e.DueOn is { } due)
            yield return $"Due back: {Day(due)}";
        if (e.ExternalReference is { } reference)
            yield return $"Reference: {(content.WithholdsWords(e) ? NotShown : Line(reference))}";
        if (e.SealIntact is { } intact)
            yield return intact ? "Seal intact" : "SEAL NOT INTACT";
        if (e.NewPackage is { } package && (e.OldPackage is null || e.OldPackage != package))
            yield return $"Values: {Package(package)}{(e.OldPackage is { } before ? $". Before: {Package(before)}" : "")}";
        if (e.NewClassification is { } classification && (e.OldClassification is null || e.OldClassification != classification))
            yield return $"Held as: {Classification(classification)}{(e.OldClassification is { } was ? $". Before: {Classification(was)}" : "")}";
        if (e.Witness is { } witness)
            yield return $"Witness: {EvidencePrintRules.Person(witness)}, {(ConfirmedBy(e) is { } confirmed ? $"confirmed by entry {Number(confirmed.Sequence)}" : "NOT CONFIRMED by them in any entry below")}";
        if (e.DispositionRequestId is { } request)
            yield return content.Requests.FirstOrDefault(r => r.Id == request) is { } known ? $"On disposition request {Number(known.RecordNumber)}" : "On a disposition request";
        foreach (var line in Ended(e, content.Release, content.ToJuvenile, content.WithholdsWords(e)))
            yield return line;
    }

    /// <summary>What an entry still waits for, so that nothing asked for or half done reads as done.</summary>
    private string? Waits(EvidenceCustodyEvent e) =>
        e.Id == _state.PendingWitnessEventId ? e.Kind switch
        {
            EvidenceCustodyKind.Destroyed => "RECORDED, NOT CONFIRMED: it waits for its witness, and the item is not disposed of",
            EvidenceCustodyKind.Submitted or EvidenceCustodyKind.Resubmitted => "Waiting for its witness to confirm it",
            _ => "RECORDED, NOT CONFIRMED: it waits for its witness, and changed nothing yet",
        }
        : e.Id == _state.PendingMissingEventId ? "RECORDED, NOT CONFIRMED: it waits for a second person"
        : e.Id == _state.PendingReclassificationEventId ? "Asked for, not answered: it changed nothing yet"
        : e.Id == _state.PendingHandOffEventId ? "Waiting to be received"
        : null;

    /// <summary>The witness's confirmation of an entry, which is never set aside.</summary>
    private EvidenceCustodyEvent? ConfirmedBy(EvidenceCustodyEvent e) =>
        _chain.FirstOrDefault(c => c.Kind == EvidenceCustodyKind.WitnessConfirmed && c.RefersToEventId == e.Id);

    /// <summary>Whether a correction set an entry aside whole, and did not only say where the item went.</summary>
    private bool IsSetAside(EvidenceCustodyEvent e) => _correctedBy.TryGetValue(e.Id, out var correction) && correction.From is null && correction.To is null;

    private string EntryOf(Guid eventId) => _events.TryGetValue(eventId, out var e) ? $"entry {Number(e.Sequence)}" : "an entry that is not here";

    private string Package(EvidencePackage p) => string.Join(", ", new[]
    {
        $"quantity {Number(p.Quantity)}", EvidencePrintRules.Measured(p),
        Word(PicklistTypes.EvidencePackaging, p.PackagingCode), p.SealNumber is { } seal ? $"seal {Line(seal)}" : null,
    }.OfType<string>());

    // ---- Holds ----

    private ReportTable Holds() => new(["Hold", "On or from", "Placed", "Particulars", "Lifted"],
        content.Holds.Select(h => (IReadOnlyList<string?>)
        [
            HoldReason(h.Reason),
            h.OwnerId is { } on && content.Reports.TryGetValue(on, out var report) ? report : h.OnUnseenReport ? "A related report" : null,
            h.PlacedAtUtc is { } placed ? $"{Time(placed)}\n{Line(h.PlacedByName)}" : null,
            Lines(h.Court, h.OrderNumber, h.Note),
            h.Lift is { } lift ? $"{Time(lift.RecordedAtUtc)}\n{Lines(lift.RecordedByName, lift.Court, lift.Reference, lift.Reason)}" : null,
        ]).ToList(), "No hold is shown.", Widths: [1.8f, 2, 2.2f, 2.6f, 2.6f]);

    // ---- Disposition ----

    private IReadOnlyList<ReportBlock> Dispositions()
    {
        var blocks = new List<ReportBlock>();
        foreach (var request in content.Requests)
            if (request.Items.FirstOrDefault(i => i.ItemId == _item.Id) is { } onIt)
            {
                blocks.Add(new ReportFields(
                [
                    new("Request", $"{Number(request.RecordNumber)}: {Disposition(request.Kind)}"),
                    new("Asked for", $"{Time(request.RequestedAtUtc)}, {EvidencePrintRules.OneLine(request.RequestedByName)}"),
                    new("The item on it", Standing(onIt)),
                    new("Reason", request.WordsWithheld ? NotShown : Line(request.Terms.Reason)),
                    new("To", Word(PicklistTypes.EvidenceExternalParty, request.Terms.PartyCode)),
                    new("Reference", request.WordsWithheld ? null : Line(request.Terms.PartyReference)),
                    new("Method", Word(PicklistTypes.EvidenceDestructionMethod, request.Terms.DestructionMethodCode)),
                    new("To be looked at again", Day(request.Terms.ReviewOn)),
                    new("Court order", request.WordsWithheld || request.Terms.OrderNumber is null ? null : Line($"{request.Terms.OrderCourt}, {request.Terms.OrderNumber}")),
                    new("Condition of the order", request.WordsWithheld ? null : Line(request.Terms.OrderCondition)),
                    new("Carried out", onIt.Outcome is { } done
                        ? $"{Time(done.CarriedOutAtUtc)}, {EvidencePrintRules.OneLine(done.CarriedOutByName)}{(done.AwaitsWitness ? "; NOT CONFIRMED by its witness" : "")}, {EntryOf(done.CustodyEventId)}"
                        : null),
                    new("Terms changed", request.EarlierTerms.Count > 0 ? $"{Time(request.Terms.RecordedAtUtc)}, {EvidencePrintRules.OneLine(request.Terms.RecordedByName)}" : null),
                    new("Cancelled", request.CancelledAtUtc is { } cancelled ? By(cancelled, request.CancelledByName) : null),
                    new("Why it was cancelled", request.CancelledAtUtc is null ? null : request.WordsWithheld ? NotShown : Line(request.CancelReason)),
                ]));
                blocks.Add(new ReportTable(["Sign-off or decision", "When", "By", "Particulars", "Still counts"],
                    SignOffsAndDecisions(onIt).ToList(), "No sign-off and no decision.", Widths: [2.2f, 2.2f, 1.8f, 3, 1]));
                if (request.EarlierTerms.Count > 0)
                    blocks.Add(new ReportTable(["Asked for before", "By", "What was asked"],
                        request.EarlierTerms.Reverse().Select(t => (IReadOnlyList<string?>)[Time(t.RecordedAtUtc), EvidencePrintRules.OneLine(t.RecordedByName), Terms(t, request.WordsWithheld)]).ToList(),
                        Widths: [2.2f, 1.8f, 6.4f]));
            }
        return blocks.Count > 0 ? [.. blocks, SetAsideNote] : [new ReportNote("The item is on no disposition request.")];
    }

    // ---- Counts ----

    private ReportTable Counts() => new(["Count", "Of", "Completed", "By", "What it says of the item"],
        content.Counts.Select(c => (IReadOnlyList<string?>)
        [
            $"{(c.Kind == EvidenceInventoryKind.Audit ? "Audit" : "Inventory")} {Number(c.RecordNumber)}",
            EvidencePrintRules.OneLine(c.LocationPath),
            Time(c.CompletedAtUtc),
            EvidencePrintRules.OneLine(c.ConductorName) + (c.WitnessName is { } witness ? $"\nWitness: {EvidencePrintRules.OneLine(witness)}" : ""),
            Counted(c.Result, c.ScannedLocationPath),
        ]).ToList(), "No completed audit or inventory that the printing person may read covered the item.", Widths: [1.6f, 2.6f, 2.2f, 2.2f, 2.8f]);

    // ---- Words ----

    private static string Basis(EvidenceSeizureBasis basis) => basis switch
    {
        EvidenceSeizureBasis.WeaponOffense => "seized with an offense",
        EvidenceSeizureBasis.EmergencyDetention => "seized at an emergency detention",
        _ => "seized for another reason",
    };

    private static string HoldReason(EvidenceHoldReason reason) => reason switch
    {
        EvidenceHoldReason.CourtOrder => "Court order",
        EvidenceHoldReason.LegalHold => "Legal hold",
        EvidenceHoldReason.Prosecutor => "Prosecutor's hold",
        EvidenceHoldReason.ReportOpen => "Its report is open",
        EvidenceHoldReason.ReportVoided => "Its report was voided and nobody has released it",
        EvidenceHoldReason.CaseOpen => "Its case is open",
        EvidenceHoldReason.ProsecutionPending => "A prosecution is not concluded",
        _ => "Other hold",
    };
}
