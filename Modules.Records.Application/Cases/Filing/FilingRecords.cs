using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Affidavits;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// What a filing's packet does not hold (roadmap 1.8, D26; the owner's rulings of 26 December 2026). The cover says it to the prosecutor and
/// the officer's statement excepts it, so nobody certifies that everything was disclosed when it was not.
/// </summary>
/// <param name="Records">What is kept back of the records the filing sends, by record: the files of one that is also on another case's report which
/// protects somebody, everything on a named arrest that a court order closed or on the arrest of somebody whose age is not known, and photos whose image is gone.</param>
/// <param name="HasUnread">
/// The reader may not see an arrest or a citation of the report that the filing would list, or an item with files. It is told of without its type or a count, as a
/// refused close tells of one (roadmap 1.3).
/// </param>
internal sealed record FilingLeftOut(IReadOnlyList<FilingPacketRecordLeftOut> Records, bool HasUnread)
{
    public static readonly FilingLeftOut Nothing = new([], false);

    /// <summary>
    /// What no packet holds. Said on every one, whether the report has any or not: to say it only where there is some would tell of a record the
    /// officer cannot read or a court closed, of a child, or that a person's files are a protected victim's.
    /// </summary>
    internal const string NeverSent =
        "other details of the report, the case, the arrests, the citations and the property, such as booking, family violence and offense coding; "
        + "what is recorded only on the warrants, protection orders, dispatch calls, field contacts, vehicles, people and places of the report, "
        + "its arrests, its citations and its property, their files and photos included; arrests, citations and property that are not on the report, and arrests and citations "
        + "of a juvenile other than the defendant, their narratives, files and photos included; anything that a court order closed; physical evidence; digital evidence kept in another system; "
        + "what was deleted, or removed from a record, and is still held";

    /// <summary>What this filing leaves out besides, as the forms and the statement say it: "1 file of arrest 26-000123".</summary>
    /// <param name="replacedOn">The records with details replaced: in a narrative in the packet, or whose it is.</param>
    /// <param name="toFollow">The checklist items the first filing marks as still to come (<see cref="ToFollow"/>).</param>
    public IReadOnlyList<string> Phrases(IReadOnlyList<DisclosableRecord> replacedOn, IReadOnlyList<string> toFollow) =>
    [
        .. toFollow.Count > 0 ? [$"what the checklist marks to follow: {string.Join(", ", toFollow)}"] : Array.Empty<string>(),
        .. Records.Select(r => $"{Counted(r)}{Why(r)}"),
        .. replacedOn.Count > 0 ? [$"the details of {Listed(replacedOn)} marked {PseudonymText.Withheld}"] : Array.Empty<string>(),
        .. HasUnread ? ["a record that I cannot read, with its narratives and files"] : Array.Empty<string>(),
    ];

    /// <summary>On the packet's cover, for the prosecutor.</summary>
    /// <param name="replacedOn"><inheritdoc cref="Phrases" path="/param[@name='replacedOn']"/></param>
    public IEnumerable<string> Notices(IReadOnlyList<DisclosableRecord> replacedOn)
    {
        yield return $"Not in this packet: {NeverSent}. Ask the agency for it.";
        foreach (var r in Records)
            yield return $"{Capitalized(Counted(r))} {(r.Files + r.Narratives + r.Photos < 2 ? "is" : "are")} not in this packet{Why(r)}. Ask the records office.";
        if (replacedOn.Count > 0)
            yield return $"Some details of {Listed(replacedOn)} are withheld and marked {PseudonymText.Withheld}. Ask the records office.";
        if (HasUnread)
            yield return "A record that the officer who made this packet cannot read is not in it, with its narratives and files. Ask the agency for it.";
    }

    /// <summary>At the end of the first filing's statement: ", except the following, which is not in this packet: ...".</summary>
    /// <param name="replacedOn"><inheritdoc cref="Phrases" path="/param[@name='replacedOn']"/></param>
    /// <param name="toFollow"><inheritdoc cref="Phrases" path="/param[@name='toFollow']"/></param>
    public string Except(IReadOnlyList<DisclosableRecord> replacedOn, IReadOnlyList<string> toFollow) =>
        $", except the following, which is not in this packet: {string.Join("; ", Phrases(replacedOn, toFollow).Prepend(NeverSent))}";

    /// <summary>The checklist items marked "Pending, to follow", as the agency names them. The cover lists them in a sentence of its own.</summary>
    public static IReadOnlyList<string> ToFollow(CaseFiling filing) =>
        filing.Checklist.Where(c => c.Answer == CaseFilings.ChecklistPending).OrderBy(c => c.Sequence).Select(c => c.Label).ToList();

    /// <summary>"arrests 26-1, 26-2 and citation 55".</summary>
    private static string Listed(IReadOnlyList<DisclosableRecord> records) => string.Join(" and ", records.GroupBy(r => r.Kind)
        .Select(g => $"{FilingRecordKinds.Word(g.Key)}{(g.Count() == 1 ? "" : "s")} {string.Join(", ", g.Select(r => r.Number))}"));

    /// <summary>"1 file of arrest 26-000123"; "arrest 26-000123" where it has none of the three.</summary>
    private static string Counted(FilingPacketRecordLeftOut r)
    {
        var counted = Counted(r.Narratives, r.Files, r.Photos);
        return $"{(counted.Length == 0 ? "" : $"{counted} of ")}{FilingRecordKinds.Word(r.Kind)} {r.Number}";
    }

    /// <summary>"1 narrative, 2 files and 1 booking photo".</summary>
    internal static string Counted(int narratives, int files, int photos)
    {
        var counted = new[] { (N: narratives, Word: "narrative"), (N: files, Word: "file"), (N: photos, Word: "booking photo") }
            .Where(c => c.N > 0).Select(c => $"{c.N} {c.Word}{(c.N == 1 ? "" : "s")}").ToList();
        return counted.Count < 2 ? string.Concat(counted) : $"{string.Join(", ", counted[..^1])} and {counted[^1]}";
    }

    private static string Capitalized(string phrase) => char.ToUpperInvariant(phrase[0]) + phrase[1..];

    private static string Why(FilingPacketRecordLeftOut r) => r.Reason switch
    {
        FilingPacketRecordLeftOut.AgeUnknown => ", because the person's date of birth is not recorded",
        FilingPacketRecordLeftOut.Nobody => ", because no person is recorded on it",
        FilingPacketRecordLeftOut.NoImage => ", because the image is missing",
        _ => string.Empty,
    };
}

/// <summary>What one filing sends of its records.</summary>
/// <param name="Going">The arrests and citations that go with it, with something of theirs to send or not: the packet lists whose each is.</param>
/// <param name="SentBefore">The files sent before that would stay behind now: a copy leaves them out for whoever may not see the name they can hold.</param>
/// <param name="PhotosSentBefore">The booking photos, the same.</param>
/// <param name="Unnamed">The records whose person is protected on another report of the record: the packet does not say whose they are.</param>
/// <param name="Unplaced">Those that were at the address of somebody protected on another report of the record, whose name the place would give away: it does not say where.</param>
/// <param name="Told">What an earlier packet of the filing said of such a record: this one says the same, and it is in neither of the two above.</param>
/// <param name="Named">The arrest that the filing names, if the reader may see it.</param>
internal sealed record FilingSends(
    IReadOnlyList<DisclosableRecord> Going, IReadOnlyList<DisclosableNarrative> Narratives, IReadOnlyList<DisclosableAttachment> Files,
    IReadOnlyList<DisclosablePhoto> Photos, FilingLeftOut LeftOut, IReadOnlyList<DisclosableAttachment> SentBefore, IReadOnlyList<DisclosablePhoto> PhotosSentBefore, IReadOnlySet<Guid> Unnamed,
    IReadOnlySet<Guid> Unplaced, IReadOnlyDictionary<Guid, FilingRecordTold> Told, DisclosableRecord? Named);

/// <summary>
/// Whose an arrest or a citation is, or where it was, as the prosecutor was told before somebody was protected on another report of it. A mark in its place in a later
/// packet would say, beside the earlier one, that this very person or address is protected.
/// </summary>
/// <param name="Person">Null where no packet named the person the record has now.</param>
/// <param name="Place">Null where no packet gave a place that is withheld now.</param>
internal sealed record FilingRecordTold(string? Person, long? NameRecordNumber, string? Place);

/// <summary>The kinds of records of the report, besides the report itself, that a filing sends narratives, files or photos of.</summary>
public static class FilingRecordKinds
{
    public const string Arrest = AttachmentOwnerTypes.Arrest;
    public const string Citation = AttachmentOwnerTypes.Citation;
    public const string Property = AttachmentOwnerTypes.Property;

    /// <summary>What a sentence calls one. A copy finds a number by it (<c>FilingPacketRecords.WithoutNumbers</c>).</summary>
    public static string Word(string kind) => kind switch { Citation => "citation", Property => "item", _ => "arrest" };

    /// <summary>"Arrest 26-000123", "Citation 55", "Item 3".</summary>
    public static string Title(string kind, string number) =>
        $"{kind switch { Citation => "Citation", Property => "Item", _ => "Arrest" }} {number}".Trim();
}

/// <summary>
/// The narratives, files and booking photos of the records on a case's report that its filings send (the owner's rulings of 26 December 2026: "Arrest info should
/// obviously be there. This is Michael Morton law", then the report's citations and property, booking photos and other adults' arrests), read once for all of the
/// case's filings and narrowed to each: the arrest it names, its defendant's other arrests and citations on the report, those of every other adult, and
/// the report's property. A person, a place or a vehicle is shared by the cases of many people, so its files are named among what no packet holds.
/// </summary>
/// <remarks>
/// <para>
/// A record can be on several reports. A person protected on another of them is not told of here (the owner's ruling of 24 December 2026 on place
/// names: a protected victim's name goes only with their own case): their details in a narrative or its title become <see cref="PseudonymText.Withheld"/>,
/// whoever files and whether or not the agency's screens show pseudonyms, as on a print; and since no code can read a name in a scan or a photo, and
/// such a record's file cannot be cleared (D13), its files stay behind. A booking photo is of the person arrested, so it stays behind only where they are the one
/// protected. Somebody protected on this case's own report keeps their name, as in the
/// rest of its packet (his ruling of 6 December 2026), and so does the defendant. Whoever else the packet names keeps their whole name beside a
/// protected person who shares their surname, and the defendant the surname alone too (his ruling of 26 December; <see cref="PseudonymSubstitution.Beside"/>).
/// </para>
/// <para>
/// Of an arrest or a citation a court sealed, or that is held for a court order, nothing goes, and nothing is told beside it to its custodian either (3.3 D25): only a
/// filing that names it says that its records are not in the packet. Nor do the files of property, or a photo, that is on such a record too: what every
/// packet says it never holds covers them. An arrest or a citation of a juvenile other than the defendant stays out the same way, by the mark the record carries
/// (1.3, D15); one of a person whose age is not known is left out and said to be, so that it goes once a date of birth is recorded.
/// </para>
/// </remarks>
internal sealed class FilingRecords
{
    private static readonly IReadOnlyDictionary<(Guid, int, Guid), (string, string)> NothingSent = new Dictionary<(Guid, int, Guid), (string, string)>();

    private static readonly IReadOnlyDictionary<(Guid, Guid), FilingRecordTold> NothingTold = new Dictionary<(Guid, Guid), FilingRecordTold>();

    public static readonly FilingRecords None = new(Guid.Empty, [], [], PrintPseudonyms.None, NothingSent, NothingTold);

    private readonly Guid _incidentId;
    private readonly IReadOnlyList<Guid> _people;
    private readonly IReadOnlyList<OnRecord> _records;
    private readonly PrintPseudonyms _pseudonyms;
    private readonly IReadOnlyDictionary<(Guid FilingId, int Disclosure, Guid NarrativeId), (string Title, string Content)> _sent;
    private readonly IReadOnlyDictionary<(Guid FilingId, Guid RecordId), FilingRecordTold> _told;

    /// <param name="people">Those every filing's packet names: on the case's incident, or on an arrest or a citation of it that goes.</param>
    /// <param name="sent">Narratives as a packet sent them, where that is not how they would go now (<see cref="WithSentAsync"/>).</param>
    /// <param name="told">What the filings' packets said of the records whose person or place would be withheld now (<see cref="WithSentAsync"/>).</param>
    private FilingRecords(Guid incidentId, IReadOnlyList<Guid> people, IReadOnlyList<OnRecord> records, PrintPseudonyms pseudonyms,
        IReadOnlyDictionary<(Guid, int, Guid), (string, string)> sent, IReadOnlyDictionary<(Guid, Guid), FilingRecordTold> told) =>
        (_incidentId, _people, _records, _pseudonyms, _sent, _told) = (incidentId, people, records, pseudonyms, sent, told);

    private enum Age { Adult, Juvenile, Unknown }

    /// <param name="IsOnReport">On the case's incident, so it goes with a filing that does not name it.</param>
    /// <param name="Age">Of the person on it, when it happened. Property has none, and is as an adult's.</param>
    /// <param name="IsSeen">The reader may open it. Of one they may not, nothing on it is known here, and of an item only whether it has files.</param>
    /// <param name="IsClosed">Sealed, or held for a court order; property, where another record it is on is.</param>
    /// <param name="Incidents">Every report it is on.</param>
    /// <param name="Streets">What its place is known by, for one that is on a report with somebody protected.</param>
    /// <param name="Narratives">None on one the reader may not open.</param>
    /// <param name="Files"><inheritdoc cref="Narratives" path="/node()"/></param>
    /// <param name="Photos"><inheritdoc cref="Narratives" path="/node()"/></param>
    private sealed record OnRecord(
        DisclosableRecord Record, Age Age, bool IsOnReport, bool IsSeen, bool IsClosed, IReadOnlyList<Guid?> Incidents, IReadOnlyList<string> Streets,
        IReadOnlyList<(DisclosableNarrative Narrative, IReadOnlyList<Guid?> Incidents)> Narratives, IReadOnlyList<Attachment> Files,
        IReadOnlyList<DisclosablePhoto> Photos)
    {
        /// <summary>It goes with <paramref name="filing"/> though the filing does not name it, if the reader may open it.</summary>
        public bool GoesBeside(CaseFiling filing) => IsOnReport && !IsClosed && (IsOf(filing) || Age != Age.Juvenile);

        public bool IsOf(CaseFiling filing) => Record.PersonNameId is { } person && person == filing.DefendantNameId;
    }

    /// <summary>
    /// What <paramref name="filing"/> sends of its records, and what it leaves out: nothing that its prosecutor was sent before, as it is now, by a filing
    /// made when nobody was protected yet or the record was not closed.
    /// </summary>
    public FilingSends For(CaseFiling filing)
    {
        var going = new List<DisclosableRecord>();
        var narratives = new List<DisclosableNarrative>();
        var files = new List<DisclosableAttachment>();
        var photos = new List<DisclosablePhoto>();
        var sentBefore = new List<DisclosableAttachment>();
        var photosSentBefore = new List<DisclosablePhoto>();
        var leftOut = new List<FilingPacketRecordLeftOut>();
        var whole = new List<(OnRecord Record, string? Reason)>();
        var hasUnread = false;
        // The defendant's first, so that what is on two records stands with theirs.
        foreach (var r in _records.OrderBy(r => r.Record.Id != filing.ArrestId && !r.IsOf(filing)))
        {
            var isNamed = r.Record.Id == filing.ArrestId;
            if (!isNamed && !r.GoesBeside(filing))
                continue;
            if (!r.IsSeen)
            {
                // One the filing names is no question here: such a filing is refused (CaseFilingSupport.HiddenArrest).
                hasUnread |= r.GoesBeside(filing);
                continue;
            }
            if (r.IsClosed || (!isNamed && !r.IsOf(filing) && r.Age == Age.Unknown))
            {
                whole.Add((r, r.IsClosed ? null : r.Record.PersonNameId is null ? FilingPacketRecordLeftOut.Nobody : FilingPacketRecordLeftOut.AgeUnknown));
                continue;
            }

            if (r.Record.Kind != FilingRecordKinds.Property)
                going.Add(r.Record);
            foreach (var (narrative, incidents) in r.Narratives)
                // One on two of the records goes once.
                if (narratives.All(n => n.Id != narrative.Id))
                    narratives.Add(Shown(narrative, incidents, filing) with { Record = r.Record });
            var others = OthersOn(r.Incidents, filing);
            var (keptFiles, keptPhotos) = (0, 0);
            if (others.IsNothing)
            {
                files.AddRange(r.Files.Select(f => FileOf(r, f)));
            }
            else
            {
                sentBefore.AddRange(r.Files.Select(f => FileOf(r, f)).Where(f => f.IsSentOn(filing)));
                keptFiles = NotSent(r);
            }
            if (IsWithheld(others, r))
            {
                photosSentBefore.AddRange(r.Photos.Where(p => p.IsSentOn(filing)));
                keptPhotos = r.Photos.Count(p => !p.IsSentOn(filing));
            }
            else
                photos.AddRange(r.Photos.Where(p => photos.All(x => x.Id != p.Id)));
            if (keptFiles + keptPhotos > 0)
                leftOut.Add(new FilingPacketRecordLeftOut(r.Record.Id, r.Record.Kind, r.Record.Number, keptFiles, Photos: keptPhotos));
        }
        int NotSent(OnRecord r) => r.Files.Count(f => !FileOf(r, f).IsSentOn(filing));
        // A narrative that goes with another record is not left out.
        bool Goes(Guid narrativeId) => narratives.Exists(n => n.Id == narrativeId);
        foreach (var (r, reason) in whole)
        {
            var kept = r.Narratives.Count(n => !Goes(n.Narrative.Id) && !Shown(n.Narrative, n.Incidents, filing).IsSentOn(filing));
            var (keptFiles, keptPhotos) = (NotSent(r), r.Photos.Count(p => photos.All(x => x.Id != p.Id) && !p.IsSentOn(filing)));
            // One with nothing on it is told of too where a reason is: the list would have had it.
            if (kept + keptFiles + keptPhotos > 0 || (reason is not null && r.Narratives.Count + r.Files.Count + r.Photos.Count == 0))
                leftOut.Add(new FilingPacketRecordLeftOut(r.Record.Id, r.Record.Kind, r.Record.Number, keptFiles, kept, keptPhotos, reason));
        }
        // Whoever is protected on another report of their own record is not named where the packet says whose it is either, nor is their address where it says where it was,
        // unless this prosecutor was told before they were protected.
        var told = _records.Select(r => (r.Record.Id, Told: _told.GetValueOrDefault((filing.Id, r.Record.Id)))).Where(r => r.Told is not null).ToDictionary(r => r.Id, r => r.Told!);
        var unnamed = _records.Where(r => IsWithheld(OthersOn(r.Incidents, filing), r) && told.GetValueOrDefault(r.Record.Id)?.Person is null).Select(r => r.Record.Id).ToHashSet();
        var unplaced = _records.Where(r => IsAtTheirs(OthersOn(r.Incidents, filing), r) && told.GetValueOrDefault(r.Record.Id)?.Place is null).Select(r => r.Record.Id).ToHashSet();
        return new FilingSends(going, narratives, files, photos, new FilingLeftOut(leftOut, hasUnread), sentBefore, photosSentBefore, unnamed, unplaced, told,
            _records.FirstOrDefault(r => r.IsSeen && r.Record.Id == filing.ArrestId)?.Record);
    }

    /// <summary>
    /// Without the citations and property, for a reader who may not see the report: which of them are on it is the report's to tell. The arrests they may see are listed on
    /// the case for them too.
    /// </summary>
    public FilingRecords OfArrests() =>
        new(_incidentId, _people, _records.Where(r => r.Record.Kind == FilingRecordKinds.Arrest).ToList(), _pseudonyms, _sent, _told);

    /// <summary>The person on the record is one of those that the packet does not name.</summary>
    private static bool IsWithheld(PseudonymSubstitution others, OnRecord r) => r.Record.PersonNameId is { } person && others.VictimOf(person) is not null;

    /// <summary>The record was at the address of one of those that the packet does not name: beside the mark in place of the name, it would say who they are.</summary>
    private static bool IsAtTheirs(PseudonymSubstitution others, OnRecord r) =>
        r.Record.LocationId is { } place && (others.IsVictimAddress(place, null) || r.Streets.Any(s => others.IsVictimAddress(null, s)));

    private PseudonymSubstitution OthersOn(IReadOnlyList<Guid?> incidents, CaseFiling filing) =>
        _pseudonyms.ForFiling(incidents, _incidentId, filing.DefendantNameId, _people);

    private static DisclosableAttachment FileOf(OnRecord r, Attachment file) =>
        new(file, CaseDisclosableItems.AttachmentFingerprint(file)) { Record = r.Record };

    private DisclosableNarrative Shown(DisclosableNarrative narrative, IReadOnlyList<Guid?> incidents, CaseFiling filing)
    {
        var others = OthersOn(incidents, filing);
        var (title, content) = (others.Text(narrative.Title)!, others.Text(narrative.Content)!);
        if (title == narrative.Title && content == narrative.Content)
            return narrative;
        var shown = narrative with
        {
            Title = title,
            Content = content,
            Fingerprint = CaseDisclosableItems.NarrativeFingerprint(title, content, narrative.KindId, narrative.Affidavit),
            WholeFingerprint = narrative.Fingerprint,
        };
        // The text as it was sent, with fewer details replaced: nothing in it has changed since, and it says all that the text would say now. To offer it
        // again would send two texts that differ only by the name of somebody protected since, and that holds where its kind is another since too. Where the
        // text is word for word the one they have, only its kind is another, and that is told.
        return filing.LastDisclosureOf(CaseFilings.NarrativeItem, narrative.Id, shown.Fingerprint) is { Unchanged: false } last
            && _sent.TryGetValue((filing.Id, last.Disclosure.Number, narrative.Id), out var sent)
            && sent != (shown.PacketTitle, shown.Content)
            && Fills(sent.Title, narrative.PacketTitle) && Fills(sent.Content, narrative.Content)
            && Fills(shown.PacketTitle, sent.Title) && Fills(shown.Content, sent.Content)
            ? shown with { SaysNothingNew = true }
            : shown;
    }

    /// <summary>Whether <paramref name="text"/> is <paramref name="replaced"/> with something in place of each <see cref="PseudonymText.Withheld"/>.</summary>
    internal static bool Fills(string replaced, string text)
    {
        var parts = replaced.Split(PseudonymText.Withheld);
        if (parts.Length == 1)
            return replaced == text;
        var (at, end) = (parts[0].Length, text.Length - parts[^1].Length);
        if (at > end || !text.StartsWith(parts[0], StringComparison.Ordinal) || !text.EndsWith(parts[^1], StringComparison.Ordinal))
            return false;
        // The first place each part can be leaves the most text for those after it.
        foreach (var part in parts[1..^1])
        {
            var found = text.IndexOf(part, at, end - at, StringComparison.Ordinal);
            if (found < 0)
                return false;
            at = found + part.Length;
        }
        return true;
    }

    /// <summary>
    /// With what the packets say of the narratives that would go now with other details replaced than when they were last sent: a pseudonym was recorded
    /// or withdrawn since, or the text was changed, which their fingerprints cannot tell apart. And with what they say of the records whose person or place
    /// would be withheld now (<see cref="FilingRecordTold"/>).
    /// </summary>
    private async Task<FilingRecords> WithSentAsync(
        IApplicationDbContext db, IReadOnlyCollection<CaseFiling> filings, CancellationToken cancellationToken)
    {
        var sending = filings.Where(f => f.Disclosures.Count > 0).Select(f => (Filing: f, Sends: For(f))).ToList();
        var differing = sending.SelectMany(x => x.Sends.Narratives
                .Where(n => n.WholeFingerprint is not null && !n.IsSentOn(x.Filing))
                .Select(n => x.Filing.LastDisclosureOf(CaseFilings.NarrativeItem, n.Id, n.Fingerprint) is { } last
                    ? (FilingId: x.Filing.Id, Disclosure: last.Disclosure.Number, NarrativeId: n.Id) : default))
            .Where(x => x != default).ToHashSet();
        var withheld = sending.Where(x => x.Sends.Unnamed.Count + x.Sends.Unplaced.Count > 0).ToDictionary(x => x.Filing.Id);
        if (differing.Count == 0 && withheld.Count == 0)
            return this;
        var (ids, numbers, all) = (differing.Select(x => x.FilingId).Distinct().ToList(), differing.Select(x => x.Disclosure).Distinct().ToList(), withheld.Keys.ToList());
        var packets = (await db.CaseFilingPackets.AsNoTracking()
                .Where(p => all.Contains(p.FilingId) || (ids.Contains(p.FilingId) && numbers.Contains(p.DisclosureNumber)))
                .Select(p => new { p.FilingId, p.DisclosureNumber, p.Content }).ToListAsync(cancellationToken))
            .Select(p => (p.FilingId, p.DisclosureNumber, Packet: FilingPacket.Deserialize(p.Content))).ToList();
        var sent = packets
            .SelectMany(p => p.Packet.Narratives.Where(n => n.Id is not null).Select(n => (Key: (p.FilingId, p.DisclosureNumber, n.Id!.Value), Text: (n.Title, n.Content))))
            .Where(n => differing.Contains(n.Key)).ToDictionary(n => n.Key, n => n.Text);
        await AddSentWholeAsync(db, filings, differing.Where(key => !sent.ContainsKey(key)).ToList(), sent, cancellationToken);

        var people = _records.Where(r => withheld.Values.Any(x => x.Sends.Unnamed.Contains(r.Record.Id))).Select(r => r.Record.PersonNameId).OfType<Guid>().Distinct().ToList();
        // With the name records merged into theirs: a packet from before a merge has the number of then.
        var standing = people.Count == 0 ? new Dictionary<Guid, Guid>() : await CourtOrderCandidateSearch.NamesStandingForAsync(db, db.Access, people, cancellationToken);
        var nameIds = standing.Keys.ToList();
        var numbersOf = (nameIds.Count == 0 ? [] : await db.Names.AsNoTracking().ReadToDecide(db.Access)
                .Where(n => nameIds.Contains(n.Id)).Select(n => new { n.Id, n.RecordNumber }).ToListAsync(cancellationToken))
            .ToLookup(n => standing[n.Id], n => (long?)n.RecordNumber);
        var told = new Dictionary<(Guid, Guid), FilingRecordTold>();
        foreach (var (filing, sends) in withheld.Values)
            foreach (var r in _records)
            {
                // The latest first. What one of them withheld already does not undo what an earlier one said.
                var said = packets.Where(p => p.FilingId == filing.Id).OrderByDescending(p => p.DisclosureNumber)
                    .Select(p => (Row: p.Packet.OtherRecords?.FirstOrDefault(o => o.Id == r.Record.Id), Arrest: r.Record.Id == filing.ArrestId ? p.Packet.Arrest : null)).ToList();
                // Whom the record names now, and an address of theirs: a record corrected since says something they were not told.
                var person = sends.Unnamed.Contains(r.Record.Id) && r.Record.PersonNameId is { } id
                    ? said.Select(x => x.Row).FirstOrDefault(row => row?.NameRecordNumber is { } number && numbersOf[id].Contains(number)) : null;
                var place = sends.Unplaced.Contains(r.Record.Id) && OthersOn(r.Incidents, filing) is var others
                    ? said.Select(x => x.Row?.Place ?? x.Arrest?.Location).FirstOrDefault(p => others.IsVictimAddress(null, p)) : null;
                if (person is not null || place is not null)
                    told[(filing.Id, r.Record.Id)] = new FilingRecordTold(person?.Person, person?.NameRecordNumber, place);
            }
        return new FilingRecords(_incidentId, _people, _records, _pseudonyms, sent, told);
    }

    /// <summary>
    /// The narratives of <paramref name="missing"/> that were sent whole as they read now, told from the fingerprint alone: a court order took the packet, or
    /// it is from before packets said which narrative each is. Such a one can have been given another kind since, which its fingerprint holds too, so
    /// each kind there is, and none, is tried. An item of a list is switched off and never deleted, so the kind it was sent with is among them. An affidavit has
    /// no kind, and can have been sworn to since.
    /// </summary>
    private async Task AddSentWholeAsync(
        IApplicationDbContext db, IReadOnlyCollection<CaseFiling> filings, IReadOnlyList<(Guid FilingId, int Disclosure, Guid NarrativeId)> missing,
        Dictionary<(Guid, int, Guid), (string, string)> sent, CancellationToken cancellationToken)
    {
        if (missing.Count == 0)
            return;
        var kinds = await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(p => p.PicklistType == PicklistTypes.NarrativeKind).Select(p => (Guid?)p.Id).ToListAsync(cancellationToken);
        foreach (var key in missing)
        {
            var filing = filings.First(f => f.Id == key.FilingId);
            var whole = _records.SelectMany(r => r.Narratives).First(n => n.Narrative.Id == key.NarrativeId).Narrative;
            var fingerprints = whole.Affidavit is null
                ? kinds.Append(null).Select(kind => CaseDisclosableItems.NarrativeFingerprint(whole.Title, whole.Content, kind))
                : AffidavitLines.States.Select(state => CaseDisclosableItems.NarrativeFingerprint(whole.Title, whole.Content, affidavit: state));
            if (fingerprints.Any(sentAs => filing.LastDisclosureOf(CaseFilings.NarrativeItem, whole.Id, sentAs) is { Unchanged: true }))
                sent[key] = (whole.PacketTitle, whole.Content);
        }
    }

    public static async Task<FilingRecords> ReadAsync(
        IApplicationDbContext db, Guid incidentId, IReadOnlyCollection<CaseFiling> filings, CancellationToken cancellationToken)
    {
        if (filings.Count == 0)
            return None;
        var onReport = (await db.IncidentArrestLinks.AsNoTracking().Where(l => l.IncidentId == incidentId)
            .Select(l => l.ArrestId).ToListAsync(cancellationToken)).ToHashSet();
        var named = filings.Select(f => f.ArrestId).OfType<Guid>().ToHashSet();
        var defendants = filings.Select(f => f.DefendantNameId).ToHashSet();

        // One the reader may not see is read to decide what the officer can certify, and never shown.
        var arrestIds = named.Union(onReport).ToList();
        var arrested = arrestIds.Count == 0 ? [] : await db.Arrests.AsNoTracking().ReadToDecide(db.Access)
            .Where(a => arrestIds.Contains(a.Id) && !a.IsDeleted)
            .Select(a => new { a.Id, a.ArrestNum, a.RecordNumber, a.NameId, a.LocationId, a.CreatedAt, a.ArrestedAtUtc }).ToListAsync(cancellationToken);
        var citationIds = await db.IncidentCitationLinks.AsNoTracking().Where(l => l.IncidentId == incidentId)
            .Select(l => l.CitationId).Distinct().ToListAsync(cancellationToken);
        var cited = citationIds.Count == 0 ? [] : await db.Citations.AsNoTracking().ReadToDecide(db.Access)
            .Where(c => citationIds.Contains(c.Id) && !c.IsDeleted)
            .Select(c => new { c.Id, c.CitationNum, c.RecordNumber, c.DefendantNameId, c.LocationId, c.CreatedAt, c.IssuedAtUtc }).ToListAsync(cancellationToken);
        var records = arrested.Select(a => new DisclosableRecord(a.Id, FilingRecordKinds.Arrest, a.ArrestNum, a.RecordNumber, a.NameId)
                { LocationId = a.LocationId, AddedAtUtc = a.CreatedAt, HappenedAtUtc = a.ArrestedAtUtc })
            .Concat(cited.Select(c => new DisclosableRecord(c.Id, FilingRecordKinds.Citation, c.CitationNum, c.RecordNumber, c.DefendantNameId)
                { LocationId = c.LocationId, AddedAtUtc = c.CreatedAt, HappenedAtUtc = c.IssuedAtUtc })).ToList();
        var closed = await ClosedByCourtOrderAsync(db, records.Select(r => r.Id).ToList(), cancellationToken);
        var ages = await AgesAsync(db, records, cancellationToken);
        // An item can be on the report twice, as stolen and as recovered, under one number.
        records.AddRange((await (
                    from entry in db.PropertyInvolvements.AsNoTracking()
                    where entry.OwnerType == InvolvementOwnerTypes.Incident && entry.OwnerId == incidentId && entry.UnlinkedAtUtc == null
                    join item in db.PropertyItems.AsNoTracking() on entry.PropertyItemId equals item.Id
                    select new { item.Id, item.RecordNumber, entry.ItemNumber }).ToListAsync(cancellationToken))
            .DistinctBy(i => i.Id)
            .Select(i => new DisclosableRecord(i.Id, FilingRecordKinds.Property, i.ItemNumber.ToString(CultureInfo.InvariantCulture), i.RecordNumber, null)));
        if (records.Count == 0)
            return None;

        var ids = records.ToLookup(r => r.Kind, r => r.Id);
        List<Guid> arrests = [.. ids[FilingRecordKinds.Arrest]], citations = [.. ids[FilingRecordKinds.Citation]], items = [.. ids[FilingRecordKinds.Property]];
        var seen = (await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(a => arrests.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken)).ToHashSet();
        seen.UnionWith(await db.Citations.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(c => citations.Contains(c.Id)).Select(c => c.Id).ToListAsync(cancellationToken));
        if (db.Access.CanReadOwner(FilingRecordKinds.Property))
            seen.UnionWith(items);

        // A narrative on the report too is the report's, and goes with it.
        var ofReport = db.NarrativeLinks.Where(l => l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == incidentId).Select(l => l.NarrativeId);
        var seenRecords = seen.ToList();
        var links = await (
                from link in db.NarrativeLinks.AsNoTracking()
                where (link.OwnerType == NarrativeOwnerTypes.Arrest || link.OwnerType == NarrativeOwnerTypes.Citation) && seenRecords.Contains(link.OwnerId)
                      && !ofReport.Contains(link.NarrativeId)
                join narrative in db.Narratives.AsNoTracking() on link.NarrativeId equals narrative.Id
                select new { RecordId = link.OwnerId, link.NarrativeId })
            .Distinct().ToListAsync(cancellationToken);
        var seenNarratives = links.Select(l => l.NarrativeId).Distinct().ToList();
        var narratives = await CaseDisclosableItems.NarrativesAsync(db, db.Narratives.Where(n => seenNarratives.Contains(n.Id)), cancellationToken);
        var filesOn = db.Attachments.AsNoTracking().Where(f =>
            (f.OwnerType == AttachmentOwnerTypes.Arrest && arrests.Contains(f.OwnerId))
            || (f.OwnerType == AttachmentOwnerTypes.Citation && citations.Contains(f.OwnerId))
            || (f.OwnerType == AttachmentOwnerTypes.Property && items.Contains(f.OwnerId)));
        var files = (await filesOn.Where(f => seenRecords.Contains(f.OwnerId)).ToListAsync(cancellationToken)).ToLookup(f => f.OwnerId);
        var unseenItems = items.Where(id => !seen.Contains(id)).ToList();
        var unseenWithFiles = unseenItems.Count == 0 ? []
            : (await filesOn.Where(f => unseenItems.Contains(f.OwnerId)).Select(f => f.OwnerId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var photos = await PhotosAsync(db, records.Where(r => r.Kind == FilingRecordKinds.Arrest && seen.Contains(r.Id)).ToList(), closed, cancellationToken);

        // What each item is on besides: the reports it leads to say whom its files can name, and a closed one closes them.
        var itemsOn = await RecordsWithItemsAsync(db, items, cancellationToken);
        var closedItems = await ClosedItemsAsync(db, itemsOn, cancellationToken);
        var linked = records.Where(r => r.Kind != FilingRecordKinds.Property && seen.Contains(r.Id)).Select(r => (r.Kind, r.Id))
            .Concat(itemsOn.Select(i => (Kind: i.OwnerType, Id: i.OwnerId))).Distinct().ToList();
        var incidentsOfLink = await PrintPseudonyms.IncidentsOfLinksAsync(db, linked, cancellationToken);
        var incidentsOf = records.Where(r => seen.Contains(r.Id)).ToDictionary(r => r.Id, r => (r.Kind == FilingRecordKinds.Property
                ? itemsOn.Where(i => i.ItemId == r.Id).SelectMany(i => incidentsOfLink(i.OwnerType, i.OwnerId))
                : incidentsOfLink(r.Kind, r.Id)).Distinct().Cast<Guid?>().ToList());
        var incidentsOfNarrative = await ScreenPseudonyms.IncidentsOfNarrativesAsync(db, seenNarratives, cancellationToken);
        var others = incidentsOf.Values.SelectMany(x => x).Concat(incidentsOfNarrative.Values.SelectMany(x => x)).OfType<Guid>()
            .Distinct().Where(id => id != incidentId).ToList();
        // The packets name whose each arrest and citation is that goes with every filing. A filing adds its own defendant.
        var people = others.Count == 0 ? []
            : (await PeopleOnReportAsync(db, incidentId, cancellationToken)).Concat(records
                .Where(r => r.PersonNameId is not null && (r.Kind != FilingRecordKinds.Arrest || onReport.Contains(r.Id))
                            && seen.Contains(r.Id) && !closed.Contains(r.Id) && ages[r.Id] == Age.Adult)
                .Select(r => r.PersonNameId!.Value)).Distinct().ToList();
        var pseudonyms = others.Count == 0 ? PrintPseudonyms.None
            : await PrintPseudonyms.LoadAsync(db, others.Append(incidentId).Cast<Guid?>(), cancellationToken,
                asking: people.Concat(defendants).Concat(records.Select(r => r.PersonNameId).OfType<Guid>()).Distinct().Cast<Guid?>());

        var streetsOf = (pseudonyms.IsEmpty ? []
                : await ReleaseDecideReads.StreetLinesAsync(db, db.Access, records.Select(r => r.LocationId).OfType<Guid>().Distinct().ToList(), cancellationToken))
            .ToLookup(x => x.Id, x => x.StreetLine);

        var read = new FilingRecords(incidentId, people, records
            .OrderBy(r => r.Kind switch { FilingRecordKinds.Arrest => 0, FilingRecordKinds.Citation => 1, _ => 2 })
            .ThenBy(r => r.Kind == FilingRecordKinds.Property ? string.Empty : r.Number, StringComparer.Ordinal).ThenBy(r => r.RecordNumber)
            .Select(r => new OnRecord(
                r, ages.GetValueOrDefault(r.Id), r.Kind != FilingRecordKinds.Arrest || onReport.Contains(r.Id), seen.Contains(r.Id),
                closed.Contains(r.Id) || closedItems.Contains(r.Id),
                incidentsOf.GetValueOrDefault(r.Id, []), r.LocationId is { } place ? streetsOf[place].ToList() : [],
                narratives.Where(n => links.Any(l => l.RecordId == r.Id && l.NarrativeId == n.Id))
                    .Select(n => (n, (IReadOnlyList<Guid?>)incidentsOfNarrative.GetValueOrDefault(n.Id, []).Union(incidentsOf[r.Id]).ToList())).ToList(),
                files[r.Id].OrderBy(f => f.Sequence).ToList(),
                photos.Where(p => p.Record.Id == r.Id).ToList()))
            .Where(r => r.Record.Kind != FilingRecordKinds.Property || r.Files.Count > 0 || unseenWithFiles.Contains(r.Record.Id))
            .ToList(), pseudonyms, NothingSent, NothingTold);
        return pseudonyms.IsEmpty ? read : await read.WithSentAsync(db, filings, cancellationToken);
    }

    /// <summary>
    /// Whether the person on each arrest and citation was an adult: the record's own Juvenile mark says who was not (1.3, D15), and one with no date of birth
    /// anywhere is unknown, since the mark is made from it. A business has none and is nobody's child.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, Age>> AgesAsync(
        IApplicationDbContext db, IReadOnlyList<DisclosableRecord> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0)
            return new Dictionary<Guid, Age>();
        var ids = records.Select(r => r.Id).ToList();
        var juvenile = (await db.RestrictedRecords.AsNoTracking()
            .Where(r => ids.Contains(r.RecordId) && (r.Restrictions & (int)RecordRestrictions.Juvenile) != 0)
            .Select(r => r.RecordId).ToListAsync(cancellationToken)).ToHashSet();
        var people = records.Select(r => r.PersonNameId).OfType<Guid>().Distinct().ToList();
        var known = (await db.Names.AsNoTracking().ReadToDecide(db.Access)
            .Where(n => people.Contains(n.Id) && (n.DateOfBirth != null || n.NameType == NameTypes.Business))
            .Select(n => n.Id).ToListAsync(cancellationToken)).ToHashSet();
        var copied = (await db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(db.Access)
                .Where(s => ids.Contains(s.ArrestId) && s.DateOfBirth != null).Select(s => s.ArrestId).ToListAsync(cancellationToken))
            .Concat(await db.CitationNameSnapshots.AsNoTracking().ReadToDecide(db.Access)
                .Where(s => ids.Contains(s.CitationId) && s.DateOfBirth != null).Select(s => s.CitationId).ToListAsync(cancellationToken)).ToHashSet();
        return records.ToDictionary(r => r.Id, r => juvenile.Contains(r.Id) ? Age.Juvenile
            : copied.Contains(r.Id) || (r.PersonNameId is { } person && known.Contains(person)) ? Age.Adult : Age.Unknown);
    }

    /// <summary>
    /// The booking photos of <paramref name="arrests"/>. One that is linked to an arrest a court closed too is closed with it, whatever else it is linked to (3.3 D18), but on
    /// the closed arrest itself, of which it is counted as left out.
    /// </summary>
    private static async Task<IReadOnlyList<DisclosablePhoto>> PhotosAsync(
        IApplicationDbContext db, IReadOnlyList<DisclosableRecord> arrests, IReadOnlySet<Guid> closed, CancellationToken cancellationToken)
    {
        var ids = arrests.Select(a => a.Id).ToList();
        var photos = ids.Count == 0 ? [] : await (
                from link in db.MugshotLinks.AsNoTracking()
                where link.OwnerType == MugshotOwnerTypes.Arrest && ids.Contains(link.OwnerId)
                join photo in db.Mugshots.AsNoTracking() on link.MugshotId equals photo.Id
                select new { ArrestId = link.OwnerId, photo.Id, photo.ContentType, photo.StoragePath, photo.CreatedBy, photo.CreatedAt, photo.CapturedAtUtc })
            .ToListAsync(cancellationToken);
        if (photos.Count == 0)
            return [];
        var alsoClosed = await ClosedPhotosAsync(db, photos.Select(p => p.Id).Distinct().ToList(), cancellationToken);
        return photos.Where(p => closed.Contains(p.ArrestId) || !alsoClosed.ContainsKey(p.Id))
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => new DisclosablePhoto(p.Id, p.ContentType, p.StoragePath, p.CreatedBy, p.CreatedAt, p.CapturedAtUtc, arrests.First(a => a.Id == p.ArrestId))).ToList();
    }

    /// <summary>Those of <paramref name="photoIds"/> that are linked to arrests a court closed, whoever asks, each with those arrests.</summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> ClosedPhotosAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> photoIds, CancellationToken cancellationToken)
    {
        var on = await db.MugshotLinks.AsNoTracking().Where(l => l.OwnerType == MugshotOwnerTypes.Arrest && photoIds.Contains(l.MugshotId))
            .Select(l => new { l.MugshotId, l.OwnerId }).ToListAsync(cancellationToken);
        var closed = await ClosedByCourtOrderAsync(db, on.Select(l => l.OwnerId).Distinct().ToList(), cancellationToken);
        return on.Where(l => closed.Contains(l.OwnerId)).GroupBy(l => l.MugshotId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(l => l.OwnerId).ToList());
    }

    /// <summary>Every record that lists one of <paramref name="itemIds"/>, whoever asks.</summary>
    public static async Task<IReadOnlyList<(Guid ItemId, string OwnerType, Guid OwnerId)>> RecordsWithItemsAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken) =>
        itemIds.Count == 0 ? [] : (await db.PropertyInvolvements.AsNoTracking().ReadToDecide(db.Access)
                .Where(p => itemIds.Contains(p.PropertyItemId) && p.UnlinkedAtUtc == null)
                .Select(p => new { p.PropertyItemId, p.OwnerType, p.OwnerId }).ToListAsync(cancellationToken))
            .Select(p => (p.PropertyItemId, p.OwnerType, p.OwnerId)).ToList();

    /// <summary>The items that are also on a record a court closed, of <paramref name="itemsOn"/>.</summary>
    private static async Task<IReadOnlySet<Guid>> ClosedItemsAsync(
        IApplicationDbContext db, IReadOnlyList<(Guid ItemId, string OwnerType, Guid OwnerId)> itemsOn, CancellationToken cancellationToken)
    {
        var closed = await ClosedByCourtOrderAsync(db, itemsOn.Select(i => i.OwnerId).Distinct().ToList(), cancellationToken);
        return itemsOn.Where(i => closed.Contains(i.OwnerId)).Select(i => i.ItemId).ToHashSet();
    }

    /// <summary>
    /// Those of <paramref name="itemIds"/> that are also on a record a court closed which the reader may not open: a packet made now would not have their files, and
    /// neither has the reader's copy of one that was sent before.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> ItemsClosedToAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        var on = await RecordsWithItemsAsync(db, itemIds, cancellationToken);
        var closed = await ClosedByCourtOrderAsync(db, on.Select(i => i.OwnerId).Distinct().ToList(), cancellationToken);
        var result = new HashSet<Guid>();
        foreach (var (item, type, id) in on.Where(i => closed.Contains(i.OwnerId)))
            if (!await AgencyRecordAccess.CanAccessOwnerAsync(db, type, id, cancellationToken))
                result.Add(item);
        return result;
    }

    /// <summary>The people on the case's incident, whom a packet names beside its defendant.</summary>
    public static async Task<IReadOnlyList<Guid>> PeopleOnReportAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken) =>
        await db.NameInvolvements.AsNoTracking()
            .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident && i.OwnerId == incidentId && i.UnlinkedAtUtc == null)
            .Select(i => i.NameId).Distinct().ToListAsync(cancellationToken);

    /// <summary>Those of <paramref name="recordIds"/>, arrests, citations or reports, that a court sealed, or that are held for a court order, whoever asks.</summary>
    public static async Task<IReadOnlySet<Guid>> ClosedByCourtOrderAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        var closed = recordIds.Except(await db.NotHeldForCourtOrderAsync(recordIds, cancellationToken)).ToHashSet();
        closed.UnionWith(await SealedRecords.Ids(db).Where(id => recordIds.Contains(id)).ToListAsync(cancellationToken));
        return closed;
    }
}
