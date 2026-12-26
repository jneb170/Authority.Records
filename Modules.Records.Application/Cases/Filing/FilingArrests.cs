using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// What a filing's packet does not hold (roadmap 1.8, D26; the owner's ruling of 26 December 2026). The cover says it to the prosecutor and
/// the officer's statement excepts it, so nobody certifies that everything was disclosed when it was not.
/// </summary>
/// <param name="Arrests">What is kept back of the arrests the filing sends, by arrest: the files of one that is also on another case's report which
/// protects somebody, and everything on one that a court order closed.</param>
/// <param name="HasUnread">
/// An arrest of the defendant on the report that the reader may not see has narratives or files. It is told of without its type or a count, as a
/// refused close tells of one (roadmap 1.3).
/// </param>
internal sealed record FilingLeftOut(IReadOnlyList<FilingPacketArrestFiles> Arrests, bool HasUnread)
{
    public static readonly FilingLeftOut Nothing = new([], false);

    /// <summary>
    /// What no packet holds. Said on every one, whether the report has any or not: to say it only where there is some would tell of a record the
    /// officer cannot read, or that a person's files are a protected victim's.
    /// </summary>
    internal const string NeverSent =
        "other details of the report, the case and the arrests, such as booking, family violence and offense coding; "
        + "what is recorded only on the warrants, protection orders, dispatch calls, citations, field contacts, vehicles, property, people and places of the report "
        + "and its arrests, or on other arrests, their narratives and files included; physical evidence; booking photos; digital evidence kept in another system; "
        + "what was deleted, or removed from a record, and is still held";

    /// <summary>What this filing leaves out besides, as the forms and the statement say it: "1 file of arrest 26-000123".</summary>
    /// <param name="replacedOn">The arrests with a narrative in the packet that has details replaced.</param>
    /// <param name="toFollow">The checklist items the first filing marks as still to come (<see cref="ToFollow"/>).</param>
    public IReadOnlyList<string> Phrases(IReadOnlyList<string> replacedOn, IReadOnlyList<string> toFollow) =>
    [
        .. toFollow.Count > 0 ? [$"what the checklist marks to follow: {string.Join(", ", toFollow)}"] : Array.Empty<string>(),
        .. Arrests.Select(a => $"{Counted(a)} of arrest {a.ArrestNumber}"),
        .. replacedOn.Count > 0 ? [$"the details marked {PseudonymText.Withheld} in the narratives of {ArrestList(replacedOn)}"] : Array.Empty<string>(),
        .. HasUnread ? ["narratives and files on a record that I cannot read"] : Array.Empty<string>(),
    ];

    /// <summary>On the packet's cover, for the prosecutor.</summary>
    /// <param name="replacedOn"><inheritdoc cref="Phrases" path="/param[@name='replacedOn']"/></param>
    public IEnumerable<string> Notices(IReadOnlyList<string> replacedOn)
    {
        yield return $"Not in this packet: {NeverSent}. Ask the agency for it.";
        foreach (var a in Arrests)
            yield return $"{Counted(a)} of arrest {a.ArrestNumber} {(a.Count + a.Narratives == 1 ? "is" : "are")} not in this packet. Ask the records office.";
        if (replacedOn.Count > 0)
            yield return $"Some details in the narratives of {ArrestList(replacedOn)} are withheld and marked {PseudonymText.Withheld}. Ask the records office.";
        if (HasUnread)
            yield return "Narratives and files on a record that the officer who made this packet cannot read are not in it. Ask the agency for them.";
    }

    /// <summary>At the end of the first filing's statement: ", except the following, which is not in this packet: ...".</summary>
    /// <param name="replacedOn"><inheritdoc cref="Phrases" path="/param[@name='replacedOn']"/></param>
    /// <param name="toFollow"><inheritdoc cref="Phrases" path="/param[@name='toFollow']"/></param>
    public string Except(IReadOnlyList<string> replacedOn, IReadOnlyList<string> toFollow) =>
        $", except the following, which is not in this packet: {string.Join("; ", Phrases(replacedOn, toFollow).Prepend(NeverSent))}";

    /// <summary>The checklist items marked "Pending, to follow", as the agency names them. The cover lists them in a sentence of its own.</summary>
    public static IReadOnlyList<string> ToFollow(CaseFiling filing) =>
        filing.Checklist.Where(c => c.Answer == CaseFilings.ChecklistPending).OrderBy(c => c.Sequence).Select(c => c.Label).ToList();

    private static string ArrestList(IReadOnlyList<string> numbers) => $"{(numbers.Count == 1 ? "arrest" : "arrests")} {string.Join(", ", numbers)}";

    private static string Counted(FilingPacketArrestFiles a) => string.Join(" and ", new[]
    {
        a.Narratives switch { 0 => null, 1 => "1 narrative", var n => $"{n} narratives" },
        a.Count switch { 0 => null, 1 => "1 file", var n => $"{n} files" },
    }.OfType<string>());
}

/// <summary>
/// The narratives and files of the arrests a case's filings are about (the owner's ruling of 26 December 2026: "Arrest info should obviously be
/// there. This is Michael Morton law"), read once for all of the case's filings and narrowed to each. A filing sends those of the arrest it names and
/// of its defendant's other arrests on the report. Somebody else's arrest is that person's record: it is named among what the packet leaves out.
/// </summary>
/// <remarks>
/// <para>
/// An arrest can be on several reports. A person protected on another of them is not told of here (the owner's ruling of 24 December 2026 on place
/// names: a protected victim's name goes only with their own case): their details in a narrative or its title become <see cref="PseudonymText.Withheld"/>,
/// whoever files and whether or not the agency's screens show pseudonyms, as on a print; and since no code can read a name in a scan or a photo, and an
/// arrest's file cannot be cleared (D13), its files stay behind. Somebody protected on this case's own report keeps their name, as in the
/// rest of its packet (his ruling of 6 December 2026), and so does the defendant. Whoever else the packet names keeps their whole name beside a
/// protected person who shares their surname, and the defendant the surname alone too (<see cref="PseudonymSubstitution.Beside"/>).
/// </para>
/// <para>
/// Of an arrest a court sealed, or that is held for a court order, nothing goes, and nothing is told beside it to its custodian either (3.3 D25): only a filing that
/// names it says that its records are not in the packet.
/// </para>
/// </remarks>
internal sealed class FilingArrests
{
    private static readonly IReadOnlyDictionary<(Guid, int, Guid), (string, string)> NothingSent = new Dictionary<(Guid, int, Guid), (string, string)>();

    public static readonly FilingArrests None = new(Guid.Empty, [], [], PrintPseudonyms.None, NothingSent);

    private readonly Guid _incidentId;
    private readonly IReadOnlyList<Guid> _people;
    private readonly IReadOnlyList<OnArrest> _arrests;
    private readonly PrintPseudonyms _pseudonyms;
    private readonly IReadOnlyDictionary<(Guid FilingId, int Disclosure, Guid NarrativeId), (string Title, string Content)> _sent;

    /// <param name="people">Those on the case's incident.</param>
    /// <param name="sent">Narratives as a packet sent them, where that is not how they would go now (<see cref="WithSentAsync"/>).</param>
    private FilingArrests(Guid incidentId, IReadOnlyList<Guid> people, IReadOnlyList<OnArrest> arrests, PrintPseudonyms pseudonyms,
        IReadOnlyDictionary<(Guid, int, Guid), (string, string)> sent) =>
        (_incidentId, _people, _arrests, _pseudonyms, _sent) = (incidentId, people, arrests, pseudonyms, sent);

    /// <param name="IsOnReport">Linked to the case's incident, so it speaks for its person on a filing that does not name it.</param>
    /// <param name="IsSeen">The reader may open it. Of one they may not, only whether it has anything is known here.</param>
    /// <param name="IsClosed">Sealed, or held for a court order.</param>
    /// <param name="Incidents">Every report it is on.</param>
    /// <param name="Narratives">None on one the reader may not open.</param>
    /// <param name="Files"><inheritdoc cref="Narratives" path="/node()"/></param>
    /// <param name="UnreadNarratives">Those on one the reader may not open. One of them can be on another arrest that they may.</param>
    /// <param name="HasUnreadFiles">It has files, and the reader may not open it.</param>
    private sealed record OnArrest(
        DisclosableArrest Arrest, Guid? NameId, bool IsOnReport, bool IsSeen, bool IsClosed, IReadOnlyList<Guid?> Incidents,
        IReadOnlyList<(DisclosableNarrative Narrative, IReadOnlyList<Guid?> Incidents)> Narratives, IReadOnlyList<Attachment> Files,
        IReadOnlyList<Guid> UnreadNarratives, bool HasUnreadFiles);

    /// <summary>
    /// What <paramref name="filing"/> sends of its arrests, and what it leaves out: nothing that its prosecutor was sent before, as it is now, by a filing
    /// made when nobody was protected yet or the arrest was not closed.
    /// </summary>
    /// <returns>Besides, the files sent before that would stay behind now: a copy leaves them out for whoever may not see the name they can hold.</returns>
    public (IReadOnlyList<DisclosableNarrative> Narratives, IReadOnlyList<DisclosableAttachment> Files, FilingLeftOut LeftOut,
        IReadOnlyList<DisclosableAttachment> SentBefore) For(CaseFiling filing)
    {
        var narratives = new List<DisclosableNarrative>();
        var files = new List<DisclosableAttachment>();
        var sentBefore = new List<DisclosableAttachment>();
        var leftOut = new List<FilingPacketArrestFiles>();
        OnArrest? namedButClosed = null;
        var unread = new List<OnArrest>();
        foreach (var a in _arrests)
        {
            var isNamed = a.Arrest.Id == filing.ArrestId;
            if (!isNamed && !(a.IsOnReport && !a.IsClosed && a.NameId == filing.DefendantNameId))
                continue;
            if (!a.IsSeen)
            {
                // One the filing names is no question here: such a filing is refused (CaseFilingSupport.HiddenArrest).
                if (a.IsOnReport && !a.IsClosed && a.NameId == filing.DefendantNameId)
                    unread.Add(a);
                continue;
            }
            if (a.IsClosed)
            {
                namedButClosed = a;
                continue;
            }

            foreach (var (narrative, incidents) in a.Narratives)
                // One on two of the defendant's arrests goes once.
                if (narratives.All(n => n.Id != narrative.Id))
                    narratives.Add(Shown(narrative, incidents, filing) with { Arrest = a.Arrest });
            if (a.Files.Count == 0)
                continue;
            if (OthersOn(a.Incidents, filing).IsNothing)
            {
                files.AddRange(a.Files.Select(f => FileOf(a, f)));
                continue;
            }
            sentBefore.AddRange(a.Files.Select(f => FileOf(a, f)).Where(f => f.IsSentOn(filing)));
            if (NotSent(a) is > 0 and var kept)
                leftOut.Add(new FilingPacketArrestFiles(a.Arrest.Id, a.Arrest.Number, kept));
        }
        int NotSent(OnArrest a) => a.Files.Count(f => !FileOf(a, f).IsSentOn(filing));
        // A narrative that goes with another arrest is not left out.
        bool Goes(Guid narrativeId) => narratives.Exists(n => n.Id == narrativeId);
        if (namedButClosed is { } closed)
        {
            var (kept, keptFiles) = (closed.Narratives.Count(n => !Goes(n.Narrative.Id) && !Shown(n.Narrative, n.Incidents, filing).IsSentOn(filing)), NotSent(closed));
            if (kept + keptFiles > 0)
                leftOut.Add(new FilingPacketArrestFiles(closed.Arrest.Id, closed.Arrest.Number, keptFiles, kept));
        }
        var hasUnread = unread.Exists(a => a.HasUnreadFiles || a.UnreadNarratives.Any(id => !Goes(id)));
        return (narratives, files, new FilingLeftOut(leftOut, hasUnread), sentBefore);
    }

    private PseudonymSubstitution OthersOn(IReadOnlyList<Guid?> incidents, CaseFiling filing) =>
        _pseudonyms.ForFiling(incidents, _incidentId, filing.DefendantNameId, _people);

    private static DisclosableAttachment FileOf(OnArrest a, Attachment file) =>
        new(file, CaseDisclosableItems.AttachmentFingerprint(file)) { Arrest = a.Arrest };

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
            Fingerprint = CaseDisclosableItems.NarrativeFingerprint(title, content),
            WholeFingerprint = narrative.Fingerprint,
        };
        // The text as it was sent, with fewer details replaced: nothing in it has changed since, and it says all that the text would say now. To offer it
        // again would send two texts that differ only by the name of somebody protected since.
        return filing.LastDisclosureOf(CaseFilings.NarrativeItem, narrative.Id, shown.Fingerprint) is { Unchanged: false } last
            && _sent.TryGetValue((filing.Id, last.Disclosure.Number, narrative.Id), out var sent)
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
    /// or withdrawn since, or the text was changed, which their fingerprints cannot tell apart.
    /// </summary>
    private async Task<FilingArrests> WithSentAsync(
        IApplicationDbContext db, IReadOnlyCollection<CaseFiling> filings, CancellationToken cancellationToken)
    {
        var differing = filings.SelectMany(f => For(f).Narratives
                .Where(n => n.WholeFingerprint is not null && !n.IsSentOn(f))
                .Select(n => f.LastDisclosureOf(CaseFilings.NarrativeItem, n.Id, n.Fingerprint) is { } last
                    ? (FilingId: f.Id, Disclosure: last.Disclosure.Number, NarrativeId: n.Id) : default))
            .Where(x => x != default).ToHashSet();
        if (differing.Count == 0)
            return this;
        var (ids, numbers) = (differing.Select(x => x.FilingId).Distinct().ToList(), differing.Select(x => x.Disclosure).Distinct().ToList());
        var packets = await db.CaseFilingPackets.AsNoTracking()
            .Where(p => ids.Contains(p.FilingId) && numbers.Contains(p.DisclosureNumber))
            .Select(p => new { p.FilingId, p.DisclosureNumber, p.Content }).ToListAsync(cancellationToken);
        return new FilingArrests(_incidentId, _people, _arrests, _pseudonyms, packets
            .SelectMany(p => FilingPacket.Deserialize(p.Content).Narratives.Where(n => n.Id is not null)
                .Select(n => (Key: (p.FilingId, p.DisclosureNumber, n.Id!.Value), Text: (n.Title, n.Content))))
            .Where(n => differing.Contains(n.Key)).ToDictionary(n => n.Key, n => n.Text));
    }

    public static async Task<FilingArrests> ReadAsync(
        IApplicationDbContext db, Guid incidentId, IReadOnlyCollection<CaseFiling> filings, CancellationToken cancellationToken)
    {
        if (filings.Count == 0)
            return None;
        var onReport = (await db.IncidentArrestLinks.AsNoTracking().Where(l => l.IncidentId == incidentId)
            .Select(l => l.ArrestId).ToListAsync(cancellationToken)).ToHashSet();
        var named = filings.Select(f => f.ArrestId).OfType<Guid>().ToHashSet();
        var defendants = filings.Select(f => f.DefendantNameId).Distinct().ToList();
        var candidates = named.Union(onReport).ToList();
        if (candidates.Count == 0)
            return None;

        // One the reader may not see is read to decide what the officer can certify, and never shown.
        var arrests = await db.Arrests.AsNoTracking().ReadToDecide(db.Access)
            .Where(a => candidates.Contains(a.Id) && !a.IsDeleted)
            .Where(a => named.Contains(a.Id) || (a.NameId != null && defendants.Contains(a.NameId.Value)))
            .Select(a => new { a.Id, a.ArrestNum, a.RecordNumber, a.NameId })
            .ToListAsync(cancellationToken);
        if (arrests.Count == 0)
            return None;
        var ids = arrests.Select(a => a.Id).ToList();
        var seen = (await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken)).ToHashSet();
        var closed = await ClosedByCourtOrderAsync(db, ids, cancellationToken);

        // A narrative on the report too is the report's, and goes with it.
        var ofReport = db.NarrativeLinks.Where(l => l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == incidentId).Select(l => l.NarrativeId);
        var links = await (
                from link in db.NarrativeLinks.AsNoTracking()
                where link.OwnerType == NarrativeOwnerTypes.Arrest && ids.Contains(link.OwnerId) && !ofReport.Contains(link.NarrativeId)
                join narrative in db.Narratives.AsNoTracking() on link.NarrativeId equals narrative.Id
                select new { ArrestId = link.OwnerId, link.NarrativeId })
            .Distinct().ToListAsync(cancellationToken);
        var seenNarratives = links.Where(l => seen.Contains(l.ArrestId)).Select(l => l.NarrativeId).Distinct().ToList();
        var narratives = await CaseDisclosableItems.NarrativesAsync(db.Narratives.Where(n => seenNarratives.Contains(n.Id)), cancellationToken);
        var filesOn = db.Attachments.AsNoTracking().Where(f => f.OwnerType == AttachmentOwnerTypes.Arrest);
        var files = (await filesOn.Where(f => seen.Contains(f.OwnerId)).ToListAsync(cancellationToken)).ToLookup(f => f.OwnerId);
        var unseen = ids.Where(id => !seen.Contains(id)).ToList();
        var unseenWithFiles = unseen.Count == 0 ? [] : await filesOn.Where(f => unseen.Contains(f.OwnerId)).Select(f => f.OwnerId).Distinct().ToListAsync(cancellationToken);

        var incidentsOfArrest = await PrintPseudonyms.IncidentsOfArrestsAsync(db, seen, cancellationToken);
        var incidentsOfNarrative = await ScreenPseudonyms.IncidentsOfNarrativesAsync(db, seenNarratives, cancellationToken);
        var others = incidentsOfArrest.Values.SelectMany(x => x).Concat(incidentsOfNarrative.Values.SelectMany(x => x).OfType<Guid>())
            .Distinct().Where(id => id != incidentId).ToList();
        var people = others.Count == 0 ? [] : await PeopleOnReportAsync(db, incidentId, cancellationToken);
        var pseudonyms = others.Count == 0 ? PrintPseudonyms.None
            : await PrintPseudonyms.LoadAsync(db, others.Append(incidentId).Cast<Guid?>(), cancellationToken, asking: people.Concat(defendants).Cast<Guid?>());

        var read = new FilingArrests(incidentId, people, arrests
            .OrderBy(a => a.ArrestNum, StringComparer.Ordinal).ThenBy(a => a.RecordNumber)
            .Select(a => new OnArrest(
                new DisclosableArrest(a.Id, a.ArrestNum, a.RecordNumber), a.NameId, onReport.Contains(a.Id), seen.Contains(a.Id), closed.Contains(a.Id),
                incidentsOfArrest.GetValueOrDefault(a.Id, []).Cast<Guid?>().ToList(),
                narratives.Where(n => seen.Contains(a.Id) && links.Any(l => l.ArrestId == a.Id && l.NarrativeId == n.Id))
                    .Select(n => (n, incidentsOfNarrative.GetValueOrDefault(n.Id, []))).ToList(),
                files[a.Id].OrderBy(f => f.Sequence).ToList(),
                seen.Contains(a.Id) ? [] : links.Where(l => l.ArrestId == a.Id).Select(l => l.NarrativeId).ToList(), unseenWithFiles.Contains(a.Id)))
            .Where(a => a.Narratives.Count > 0 || a.Files.Count > 0 || a.UnreadNarratives.Count > 0 || a.HasUnreadFiles)
            .ToList(), pseudonyms, NothingSent);
        return pseudonyms.IsEmpty ? read : await read.WithSentAsync(db, filings, cancellationToken);
    }

    /// <summary>The people on the case's incident, whom a packet names beside its defendant.</summary>
    public static async Task<IReadOnlyList<Guid>> PeopleOnReportAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken) =>
        await db.NameInvolvements.AsNoTracking()
            .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident && i.OwnerId == incidentId && i.UnlinkedAtUtc == null)
            .Select(i => i.NameId).Distinct().ToListAsync(cancellationToken);

    /// <summary>Those of <paramref name="arrestIds"/> that a court sealed, or that are held for a court order, whoever asks.</summary>
    public static async Task<IReadOnlySet<Guid>> ClosedByCourtOrderAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> arrestIds, CancellationToken cancellationToken)
    {
        var closed = arrestIds.Except(await db.NotHeldForCourtOrderAsync(arrestIds, cancellationToken)).ToHashSet();
        closed.UnionWith(await SealedRecords.Ids(db).Where(id => arrestIds.Contains(id)).ToListAsync(cancellationToken));
        return closed;
    }
}
