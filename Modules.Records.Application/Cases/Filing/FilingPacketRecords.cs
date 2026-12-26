using System.Text.RegularExpressions;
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
/// What a reader is handed of the narratives, files and photos of the report's records in a filing packet (the owner's rulings of 26 December 2026). The packet is stored as it
/// was sent, whoever sent it, and an arrest, a citation or an item is a record of its own: it can be restricted, sealed or outside the reader's scope when the case is not.
/// So each time a packet is handed out:
/// <list type="bullet">
/// <item>one that names or holds something of an arrest or a citation that a court has closed since, or says that something of it is not there, is no longer held, for
/// anybody but who may open that record;</item>
/// <item>what it holds of any other record the reader may not open is left out, its number too, and the copy's cover says that something is, not of which
/// record. The number of the arrest that the filing itself names stays, as the rest of what the cover says of it (roadmap 1.3);</item>
/// <item>a narrative's details of somebody protected on another report of the record, by a pseudonym recorded since, are replaced for a reader who
/// may not see their name, as the record's own screens replace them: a citation's show it (the owner's ruling of 6 December 2026).</item>
/// </list>
/// </summary>
internal static class FilingPacketRecords
{
    public static async Task<FilingPacket> ForReaderAsync(
        IApplicationDbContext db, ICurrentUserContext user, Case caseRecord, CaseFiling filing, FilingPacket packet, CancellationToken cancellationToken)
    {
        var records = RecordsIn(packet);
        var closed = new HashSet<Guid>();
        foreach (var (id, kind) in records.Select(r => (r.Key, r.Value.Kind))
                     .Concat(filing.ArrestId is { } itsOwn && !records.ContainsKey(itsOwn) ? [(itsOwn, FilingRecordKinds.Arrest)] : []))
            if (!await AgencyRecordAccess.CanAccessOwnerAsync(db, kind, id, cancellationToken))
                closed.Add(id);
        if (closed.Count > 0)
        {
            if ((await FilingRecords.ClosedByCourtOrderAsync(db, closed, cancellationToken)).Count > 0)
                throw FilingPacketExports.NoLongerHeld();
            packet = Without(packet, closed, records.Values.Where(r => closed.Contains(r.Id) && r.Id != filing.ArrestId).Select(r => r.Number).Distinct().ToList());
        }
        return await WithNamesDecidedAsync(db, user, caseRecord, filing, packet, cancellationToken);
    }

    /// <summary>The arrests, citations and items that the packet holds or says something of, or says it leaves something out of, by id.</summary>
    public static IReadOnlyDictionary<Guid, FilingPacketRecordRef> RecordsIn(FilingPacket packet) =>
        packet.Narratives.Select(n => n.Record).Concat((packet.Attachments ?? []).Select(f => f.Record)).OfType<FilingPacketRecordRef>()
            .Concat((packet.OtherRecords ?? []).Select(r => new FilingPacketRecordRef(r.Id, r.Kind, r.Number)))
            .Concat((packet.LeftOut ?? []).Select(r => new FilingPacketRecordRef(r.Id, r.Kind, r.Number)))
            .DistinctBy(r => r.Id).ToDictionary(r => r.Id);

    /// <param name="closed">The records of which the reader gets nothing.</param>
    /// <param name="numbers">Their numbers, which the cover and the statement can say.</param>
    private static FilingPacket Without(FilingPacket packet, IReadOnlySet<Guid> closed, IReadOnlyList<string> numbers)
    {
        var narratives = packet.Narratives.Where(n => n.Record is not { } on || !closed.Contains(on.Id)).ToList();
        var files = packet.Attachments?.Where(f => f.Record is not { } on || !closed.Contains(on.Id)).ToList();
        var leftOut = packet.LeftOut?.Where(r => !closed.Contains(r.Id)).ToList();
        var others = packet.OtherRecords?.Where(r => !closed.Contains(r.Id)).ToList();
        var notices = packet.Notices.Select(n => WithoutNumbers(n, numbers)).ToList();
        var statement = packet.Statement is { } signed ? signed with { Text = WithoutNumbers(signed.Text, numbers) } : null;

        var gone = (packet.Attachments ?? []).Where(f => f.Record is { } on && closed.Contains(on.Id)).ToLookup(f => f.IsPhoto);
        var narrativesGone = packet.Narratives.Count - narratives.Count;
        if (narrativesGone + gone[true].Count() + gone[false].Count() > 0)
            notices.Add(LeftOutNotice(narrativesGone, gone[false].Count(), gone[true].Count()));
        else if (others?.Count != packet.OtherRecords?.Count || statement != packet.Statement || !notices.SequenceEqual(packet.Notices))
            notices.Add(NotShownNotice);
        return packet with
        {
            Narratives = narratives, Attachments = files, LeftOut = leftOut is { Count: > 0 } ? leftOut : null, OtherRecords = others is { Count: > 0 } ? others : null,
            Notices = notices, Statement = statement,
        };
    }

    /// <summary>
    /// A sentence of <see cref="FilingLeftOut"/> without the numbers of the records: "1 file of arrest 26-000123". It says a number after the word
    /// "arrest", "citation" or "item", or in a list after "details of arrests" (in a packet of before, "narratives of arrests"), so no other number, a count of files
    /// among them, is taken for one. A number is whatever the agency typed, a line
    /// break included.
    /// </summary>
    internal static string WithoutNumbers(string text, IReadOnlyList<string> numbers)
    {
        if (numbers.Count == 0)
            return text;
        var number = $@"(?:{string.Join("|", numbers.OrderByDescending(n => n.Length).Select(Regex.Escape))})(?![\w-])";
        // What stands before is looked at only where a number is: from everywhere in a long text it would take too long.
        return Regex.Replace(text, $@"(?={number})(?<=\b(?:[Aa]rrest|[Cc]itation|[Ii]tem)s? |\b(?:details|narratives) of (?:arrest|citation)s? .*, ){number}", NotShown,
            RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
    }

    private const string NotShown = "[not shown]";

    private static async Task<FilingPacket> WithNamesDecidedAsync(
        IApplicationDbContext db, ICurrentUserContext user, Case caseRecord, CaseFiling filing, FilingPacket packet, CancellationToken cancellationToken)
    {
        var onRecords = packet.Narratives.Where(n => n.Record is not null).ToList();
        var others = packet.OtherRecords ?? [];
        var itsArrest = packet.Arrest is not null ? filing.ArrestId : null;
        if (onRecords.Count + others.Count == 0 && itsArrest is null)
            return packet;
        var arrests = onRecords.Select(n => (n.Record!.Id, n.Record.Kind)).Concat(others.Select(r => (r.Id, r.Kind)))
            .Where(r => r.Kind == FilingRecordKinds.Arrest).Select(r => r.Id).Concat(itsArrest is { } its ? [its] : []).Distinct().ToList();
        var ofArrests = await PrintPseudonyms.IncidentsOfArrestsAsync(db, arrests, cancellationToken);
        var ofNarratives = await ScreenPseudonyms.IncidentsOfNarrativesAsync(db, onRecords.Select(n => n.Id).OfType<Guid>().ToList(), cancellationToken);
        // The arrest's reports even where the narrative was taken off it since, and the narrative's where it was put on another record.
        IReadOnlyList<Guid?> IncidentsOf(Guid recordId, Guid? narrativeId = null) =>
        [
            .. ofArrests.GetValueOrDefault(recordId, []).Cast<Guid?>(),
            .. narrativeId is { } id ? ofNarratives.GetValueOrDefault(id, []) : [],
        ];
        var named = (await FilingRecords.PeopleOnReportAsync(db, caseRecord.IncidentId, cancellationToken))
            .Concat(await db.Arrests.AsNoTracking().ReadToDecide(db.Access).Where(a => arrests.Contains(a.Id) && a.NameId != null)
                .Select(a => a.NameId!.Value).ToListAsync(cancellationToken)).Distinct().ToList();
        var screens = await ScreenPseudonyms.LoadAsync(
            db, user, onRecords.SelectMany(n => IncidentsOf(n.Record!.Id, n.Id)).Concat(arrests.SelectMany(id => IncidentsOf(id))).Append(caseRecord.IncidentId), cancellationToken,
            asking: named.Append(filing.DefendantNameId).Cast<Guid?>());
        if (screens.IsEmpty)
            return packet;

        var isReplaced = false;
        var narratives = packet.Narratives.Select(n =>
        {
            if (n.Record is null)
                return n;
            var protectedOthers = screens.ForOthersOn(IncidentsOf(n.Record.Id, n.Id), caseRecord.IncidentId, filing.DefendantNameId, named);
            var shown = n with { Title = protectedOthers.Text(n.Title)!, Content = protectedOthers.Text(n.Content)! };
            isReplaced |= shown != n;
            return shown;
        }).ToList();
        ScreenSubstitution On(Guid recordId) => screens.ForOthersOn(IncidentsOf(recordId), caseRecord.IncidentId, filing.DefendantNameId, named);
        // The packet has the place in words alone, which are looked at as they are.
        string? Place(Guid recordId, string? place)
        {
            if (!On(recordId).HidesAddress(null, place))
                return place;
            isReplaced = true;
            return PseudonymText.Withheld;
        }
        var records = others.Select(r =>
        {
            var shown = r with { Place = Place(r.Id, r.Place) };
            var person = On(r.Id).Text(r.Person)!;
            if (person == r.Person)
                return shown;
            isReplaced = true;
            return shown with { Person = person, NameRecordNumber = null };
        }).ToList();
        var arrest = itsArrest is { } arrestId ? packet.Arrest! with { Location = Place(arrestId, packet.Arrest.Location) } : packet.Arrest;
        return !isReplaced ? packet : packet with
        {
            Arrest = arrest, Narratives = narratives, OtherRecords = packet.OtherRecords is null ? null : records, Notices = [.. packet.Notices, ReplacedNotice],
        };
    }

    /// <summary>On the cover of a copy without what is on some of the records, so it is not taken for the copy the prosecutor gets.</summary>
    internal static string LeftOutNotice(int narratives, int files, int photos) =>
        $"{FilingLeftOut.Counted(narratives, files, photos)} on a record that whoever made this copy cannot open {(narratives + files + photos == 1 ? "is" : "are")} left out of it. "
        + "Somebody who can must make the copy the prosecutor is given.";

    /// <summary>On the cover of a copy that has every narrative, file and photo of the packet, but not a record's number or its line in the list of whose each is.</summary>
    internal const string NotShownNotice =
        "What the packet says of a record that whoever made this copy cannot open, its number included, is not shown in it. "
        + "Somebody who can must make the copy the prosecutor is given.";

    /// <summary>On the cover of a copy with details replaced that were sent as recorded.</summary>
    internal const string ReplacedNotice =
        "Details of this copy's arrests and citations are withheld because they may name a protected victim. "
        + "Somebody who may see protected victims' names must make the copy the prosecutor is given.";
}
