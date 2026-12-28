using System.Globalization;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Prints;

/// <summary>Whom one version of a request's terms gives the items back to, as the paper says it: by name, or a victim by their pseudonym.</summary>
internal sealed record EvidenceDispositionRecipient(string Name, bool IsJuvenile);

/// <summary>Everything a disposition record prints, already cut to what the printing person may see.</summary>
/// <param name="Request">The request, with the items they are shown on its page.</param>
/// <param name="Items">Those of its items they see as items. One they only sign for as its case officer is not among them.</param>
/// <param name="Acts">The entries of those items' chains that carried the request out, the earliest first.</param>
/// <param name="Answers">The entries that confirmed one of <paramref name="Acts"/> or set it aside, and those that found one of the items.</param>
/// <param name="Release">For a return carried out: whom the items went back to.</param>
/// <param name="Recipients">Whom each version of the terms names, by version; none for one they are not shown.</param>
/// <param name="Reports">How the reports they may see are named, by id.</param>
/// <param name="HasSealedItem">It has or had an item from a report sealed to them: what was typed as it was carried out may be about that one.</param>
/// <param name="WithheldVehicles">The items whose description was copied from a vehicle record, whose identifiers they may not see.</param>
/// <param name="VictimVehicles">The items that are a vehicle that leads back to a victim with a pseudonym, whose numbers no paper gives.</param>
internal sealed record EvidenceDispositionContent(
    EvidenceDispositionDto Request, IReadOnlyDictionary<Guid, EvidenceItem> Items, IReadOnlyList<EvidenceCustodyEvent> Acts, IReadOnlyList<EvidenceCustodyEvent> Answers,
    EvidenceChainRelease? Release, bool ToJuvenile, IReadOnlyDictionary<int, EvidenceDispositionRecipient> Recipients, IReadOnlyDictionary<Guid, string> Reports,
    bool HasSealedItem, IReadOnlySet<Guid> WithheldVehicles, IReadOnlySet<Guid> VictimVehicles)
{
    /// <summary>The entry that set an act aside: a destruction its witness never confirmed.</summary>
    public EvidenceCustodyEvent? SetAsideBy(EvidenceCustodyEvent act) => Answers.FirstOrDefault(a => a.CorrectsEventId == act.Id);

    /// <summary>The witness's own confirmation of an act.</summary>
    public EvidenceCustodyEvent? ConfirmedBy(EvidenceCustodyEvent act) =>
        Answers.FirstOrDefault(a => a.Kind == EvidenceCustodyKind.WitnessConfirmed && a.RefersToEventId == act.Id);

    /// <summary>The item an act wrote off was found after it, which no correction undoes, wherever it went since.</summary>
    public bool WasFoundSince(EvidenceCustodyEvent act) =>
        Answers.Any(a => a.Kind == EvidenceCustodyKind.Found && a.EvidenceItemId == act.EvidenceItemId && a.Sequence > act.Sequence);
}

/// <summary>
/// The words of a disposition record (roadmap 1.11, D14 to D18), from <see cref="EvidenceDispositionContent"/>: what was asked for and on what
/// basis, what became of each item, how it was carried out and before whom, and who signed it off and decided. What it shows is fixed, not a setting.
/// </summary>
internal sealed class EvidenceDispositionDocument(
    EvidenceDispositionContent content, ReportPrinter printer, Func<string, string, string> words, PseudonymSubstitution pseudonyms, bool namesByPseudonym)
    : EvidencePaper(printer, words, pseudonyms, namesByPseudonym)
{
    public const string RequestSection = "request";

    private readonly EvidenceDispositionDto _request = content.Request;

    public IReadOnlyList<ReportSection> Sections() =>
    [
        new(RequestSection, "The request", [Request()]),
        new("basis", "What was asked for, and on what basis", Basis()),
        new("items", "The items", [Items()]),
        new("carried-out", "How it was carried out",
        [
            Acts(),
            new ReportNote("This paper prints the request, and the entries of the chain of custody that carried it out, as they are recorded. It was not checked against the audit trail: "
                + "each item's own chain of custody is, whenever it is printed."),
        ]),
        new("sign-offs", "Sign-offs and decisions", [SignOffs(), SetAsideNote]),
    ];

    // ---- The request ----

    private ReportFields Request() => new(
    [
        new("Request", $"{Number(_request.RecordNumber)}: {Disposition(_request.Kind)}"),
        new("Status when printed", _request.Status switch
        {
            EvidenceDispositionStatus.Requested => "Waiting for a sign-off or a decision",
            EvidenceDispositionStatus.Approved => "Approved, and not yet carried out for every item",
            EvidenceDispositionStatus.Denied => "Denied",
            EvidenceDispositionStatus.Cancelled => "Cancelled",
            _ => "Closed: nothing is left to carry out",
        }),
        new("Asked for", By(_request.RequestedAtUtc, _request.RequestedByName)),
        new("Terms changed", _request.EarlierTerms.Count > 0 ? By(_request.Terms.RecordedAtUtc, _request.Terms.RecordedByName) : null),
        new("Cancelled", _request.CancelledAtUtc is { } cancelled ? By(cancelled, _request.CancelledByName) : null),
        new("Why it was cancelled", _request.CancelledAtUtc is null ? null : _request.WordsWithheld ? NotShown : Line(_request.CancelReason)),
    ]);

    private IReadOnlyList<ReportBlock> Basis()
    {
        var terms = _request.Terms;
        var blocks = new List<ReportBlock>
        {
            new ReportFields(
            [
                new("Reason", _request.WordsWithheld ? NotShown : Line(terms.Reason)),
                new("Back to", Recipient(terms)),
                new("Why whom it goes back to was corrected", Line(terms.RelinkReason)),
                new("To", Word(PicklistTypes.EvidenceExternalParty, terms.PartyCode)),
                new("Reference", Line(terms.PartyReference)),
                new("Method", Word(PicklistTypes.EvidenceDestructionMethod, terms.DestructionMethodCode)),
                new("To be looked at again", Day(terms.ReviewOn)),
                new("Court order", terms.OrderNumber is null ? null : Line($"{terms.OrderCourt}, {terms.OrderNumber}")),
                new("Condition of the order", Line(terms.OrderCondition)),
                .. StateTerms(terms.State).Select(t => new ReportField(t.Label, t.Value)),
            ]),
        };
        if (_request.EarlierTerms.Count > 0)
            blocks.Add(new ReportTable(["Asked for before", "By", "What was asked"],
                _request.EarlierTerms.Reverse().Select(t => (IReadOnlyList<string?>)
                [
                    Time(t.RecordedAtUtc), EvidencePrintRules.OneLine(t.RecordedByName),
                    string.Join("\n", new[]
                    {
                        Terms(t, _request.WordsWithheld),
                        Recipient(t) is { } to ? $"Back to: {to}" : null,
                        Line(t.RelinkReason) is { } why ? $"Why whom it goes back to was corrected: {why}" : null,
                    }.OfType<string>().Where(l => l.Length > 0).Concat(StateTerms(t.State).Select(s => $"{s.Label}: {s.Value}"))),
                ]).ToList(), Widths: [2.2f, 1.8f, 6.4f]));
        return blocks;
    }

    /// <summary>Whom these terms give the items back to; null for a request that is not a return.</summary>
    private string? Recipient(EvidenceDispositionTermsDto terms) =>
        _request.Kind != EvidenceDispositionKind.ReturnToOwner ? null
        : content.Recipients.TryGetValue(terms.Version, out var to) ? $"{EvidencePrintRules.OneLine(to.Name)}{(to.IsJuvenile ? " (JUVENILE)" : "")}"
        : NotShown;

    /// <summary>What the law of the agency's state asked for (D18), in words that name no statute: the same paper serves every state.</summary>
    private static IEnumerable<(string Label, string Value)> StateTerms(EvidenceStateTerms? terms)
    {
        if (terms is null)
            yield break;
        if (terms.Ground is { } ground)
            yield return ("Ground", Ground(ground));
        foreach (var (label, day, said) in new[]
                 {
                     ("Notice to the defendant", terms.DefendantNoticeProvedOn, "proof came on"),
                     ("Notice to their last attorney", terms.AttorneyNoticeMailedOn, "mailed on"),
                     ("Notice to the convicting court", terms.CourtNoticeMailedOn, "mailed on"),
                     ("Notice of how long the specimen is kept", terms.RetentionNoticeOn, "given on"),
                 })
            if (Day(day) is { } on)
                yield return (label, $"{said} {on}");
        if (terms.OwnerNotice is { } notice)
            yield return ("Notice to the owner", $"{Notice(notice)}{(Day(terms.OwnerNoticeOn) is { } told ? $", {told}" : "")}");
        if (terms.FairMarketValue is { } value)
            yield return ("Fair market value, of the item worth the most", value.ToString("$#,##0.00", CultureInfo.InvariantCulture));
        if (Day(terms.SaleNoticeOn) is { } sale)
            yield return ("Notice of the sale", $"published on {sale}");
        if (Day(terms.ReturnNoticeOn) is { } returning)
            yield return ("Notice of how the firearm is returned", $"given on {returning}");
        if (Day(terms.ReturnRequestedOn) is { } asked)
            yield return ("Asked for back in writing", asked);
        if (terms.OwnershipContested is { } contested)
            yield return ("Whose it is", contested ? "Disputed" : "Not disputed");
    }

    // ---- The items ----

    private ReportTable Items() => new(["Tag", "What it is", "Report", "Held as", "Quantity", "On this request"],
        _request.Items.Select(i => (IReadOnlyList<string?>)
        [
            i.TagNumber,
            content.Items.TryGetValue(i.ItemId, out var item) ? string.Join("\n", What(item)) : NotShown,
            item is not null && content.Reports.TryGetValue(item.OwnerId, out var report) ? $"{report}, item {Number(item.ReportItemNumber)}" : NotShown,
            string.Join("\n", new[] { item is null ? null : Reason(item.CustodyReason), Word(PicklistTypes.EvidenceCategory, i.CategoryCode), $"Retention class: {EvidenceRetentionClasses.Label(i.RetentionClass!)}" }.OfType<string>()),
            item is null ? NotShown : string.Join("\n", new[] { Number(item.Quantity), EvidencePrintRules.Measured(item.Package) }.OfType<string>()),
            string.Join("\n", OnRequest(i)),
        ]).ToList(), Widths: [1.5f, 2.6f, 1.9f, 1.9f, 1.3f, 2.8f]);

    /// <summary>What was taken in, by its codes and numbers: the report's own description of it, which is typed, is not part of this paper.</summary>
    private IEnumerable<string> What(EvidenceItem item)
    {
        var copy = item.IntakeCopy;
        yield return PropertyItemRules.DescriptionLabel(copy.PropertyDescriptionCode);
        if (Together(", ", Word(PicklistTypes.ArticleType, copy.ArticleTypeCode), Word(PicklistTypes.GunType, copy.GunTypeCode), Word(PicklistTypes.GunMake, copy.GunMakeCode), Line(copy.Caliber)) is { } kind)
            yield return kind;
        if (content.WithheldVehicles.Contains(item.Id))
        {
            yield return $"Make, model and numbers: {NotShown}";
            yield break;
        }
        if (Together(" ", Line(copy.Make), Line(copy.Model)) is { } make)
            yield return make;
        if (content.VictimVehicles.Contains(item.Id))
        {
            yield return $"Vehicle numbers: {PseudonymSubstitution.WithheldCell}";
            yield break;
        }
        yield return $"Serial number: {Line(Serial(copy))}";
        if (Line(copy.OwnerAppliedNumber is null ? null : copy.OwnerAppliedNumberAsMarked ?? copy.OwnerAppliedNumber) is { } applied)
            yield return $"Owner-applied number: {applied}";
    }

    private static string? Together(string between, params string?[] texts) =>
        string.Join(between, texts.OfType<string>()) is { Length: > 0 } text ? text : null;

    /// <summary>How the item stands on the request, by which entry of its chain it was carried out, and that one written off was found since.</summary>
    private IEnumerable<string> OnRequest(EvidenceDispositionItemDto item)
    {
        yield return Standing(item);
        if (item.Outcome is not { } outcome)
            yield break;
        if (outcome.AwaitsWitness)
            yield return "A destruction is recorded, NOT CONFIRMED by its witness: the item is not disposed of";
        var act = content.Acts.FirstOrDefault(a => a.Id == outcome.CustodyEventId);
        if (act is not null)
            yield return $"Entry {Number(act.Sequence)} of its chain of custody{(act.From is { } from ? $", from {Endpoint(from)}" : "")}";
        if (_request.Kind != EvidenceDispositionKind.WriteOff || item.State != EvidenceDispositionItemState.CarriedOut)
            yield break;
        if (item.Status != EvidenceStatus.Disposed)
            yield return "FOUND SINCE, and in custody again";
        else if (act is not null && content.WasFoundSince(act))
            yield return "FOUND SINCE, and has left custody again: its own chain of custody says how";
    }

    // ---- How it was carried out ----

    /// <summary>
    /// Each act, once for all the items it was recorded for in the same words. One recorded on an item the printing person only signs for, as its
    /// case officer, is told by when, by whom and its witness, as the request's page tells it.
    /// </summary>
    private ReportTable Acts() => new(["Items", "When", "What was done", "To", "Recorded by"],
        Grouped(content.Acts.Select(a => (Tag: Tag(a.EvidenceItemId), Row: (IReadOnlyList<string?>)
            [
                Time(a.OccurredAtUtc) + (a.IsLateEntry ? $"\nLATE ENTRY, recorded {Time(a.RecordedAtUtc)}" : ""),
                string.Join("\n", Done(a)),
                Endpoint(a.To),
                EvidencePrintRules.Person(a.RecordedBy),
            ])).Concat(_request.Items.Where(i => i.Outcome is not null && !content.Items.ContainsKey(i.ItemId)).Select(i => (Tag: i.TagNumber, Row: (IReadOnlyList<string?>)
            [
                Time(i.Outcome!.CarriedOutAtUtc),
                string.Join("\n", new[]
                {
                    i.Outcome.AwaitsWitness ? Unconfirmed : "Carried out",
                    i.Outcome.WitnessName is { } witness ? $"Witness: {EvidencePrintRules.OneLine(witness)}{(i.Outcome.WitnessConfirmedAtUtc is { } at ? $", confirmed {Time(at)}" : "")}" : null,
                    $"Particulars: {NotShown}",
                }.OfType<string>()),
                null,
                EvidencePrintRules.OneLine(i.Outcome.CarriedOutByName),
            ])))),
        "Nothing was carried out for the items above.", Widths: [1.8f, 2.2f, 4.2f, 2.2f, 1.8f]);

    private const string Unconfirmed = "RECORDED, NOT CONFIRMED: it waits for its witness, and the item is not disposed of";

    private IEnumerable<string> Done(EvidenceCustodyEvent act)
    {
        yield return Kind(act.Kind);
        var (setAside, confirmed) = (content.SetAsideBy(act), content.ConfirmedBy(act));
        if (setAside is not null)
            yield return $"SET ASIDE by a correction, {By(setAside.OccurredAtUtc, setAside.RecordedBy.Name)}: it did not take effect";
        if (act.ExternalReference is { } reference)
            yield return $"Reference: {(content.HasSealedItem ? NotShown : Line(reference))}";
        if (act.Witness is { } witness)
        {
            if (confirmed is null && setAside is null)
                yield return Unconfirmed;
            yield return $"Witness: {EvidencePrintRules.Person(witness)}, {(confirmed is null ? "who did NOT CONFIRM it" : $"who confirmed it {Time(confirmed.OccurredAtUtc)}")}";
        }
        foreach (var line in Ended(act, content.Release, content.ToJuvenile, content.HasSealedItem))
            yield return line;
    }

    // ---- Sign-offs and decisions ----

    private ReportTable SignOffs() => new(["Items", "Sign-off or decision", "When", "By", "Particulars", "Still counts"],
        Grouped(_request.Items.SelectMany(i => SignOffsAndDecisions(i).Select(row => (Tag: i.TagNumber, Row: row)))),
        "No sign-off and no decision on the items above.", Widths: [1.8f, 2, 2.2f, 1.8f, 2.8f, 1]);

    // ---- Words ----

    private string Tag(Guid itemId) => _request.Items.First(i => i.ItemId == itemId).TagNumber;

    /// <summary>
    /// Rows that say the same of several items as one row, that names them all first. "All of the items above" is only said of every item the
    /// paper lists: it says nothing of one that is out of the printing person's sight.
    /// </summary>
    private IReadOnlyList<IReadOnlyList<string?>> Grouped(IEnumerable<(string Tag, IReadOnlyList<string?> Row)> rows)
    {
        // Compared cell by cell, a character no printed text holds between them.
        return rows.GroupBy(r => string.Join('\u001f', r.Row), StringComparer.Ordinal).Select(same =>
        {
            var tags = same.Select(r => r.Tag).Distinct(StringComparer.Ordinal).ToList();
            return (IReadOnlyList<string?>)
            [
                tags.Count > 1 && tags.Count == _request.Items.Count ? $"All {Number(tags.Count)} items above" : string.Join(", ", tags),
                .. same.First().Row,
            ];
        }).ToList();
    }

    private static string Ground(EvidenceReleaseGround ground) => ground switch
    {
        EvidenceReleaseGround.LimitationExpired => "The years the law names have passed, and the limitation period has run",
        EvidenceReleaseGround.SentenceServed => "Every sentence, supervision or commitment is over, and nobody is still sought",
        EvidenceReleaseGround.SpecimenNoCharge => "A blood or urine specimen of an intoxication case with no charge, or one dismissed without prejudice",
        EvidenceReleaseGround.SpecimenSentenceServed => "A blood or urine specimen of an intoxication case whose sentence or supervision is over",
        EvidenceReleaseGround.SpecimenAcquitted => "A blood or urine specimen of an intoxication case that ended in an acquittal or a dismissal with prejudice",
        _ => "The law does not have it kept",
    };

    private static string Notice(EvidenceOwnerNotice notice) => notice switch
    {
        EvidenceOwnerNotice.CertifiedMail => "By certified mail",
        EvidenceOwnerNotice.Newspaper => "Published in a newspaper",
        EvidenceOwnerNotice.AgencyWebsites => "Posted on the agency's website and social media",
        EvidenceOwnerNotice.AtRelease => "Given at their release",
        _ => "None: the owner or their address is not known, and the property is worth less than the law asks a notice for",
    };
}
