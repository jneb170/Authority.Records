using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// What a reader is handed of the arrests' narratives and files in a filing packet (the owner's ruling of 26 December 2026). The packet is stored as it
/// was sent, whoever sent it, and an arrest is a record of its own: it can be restricted, sealed or outside the reader's scope when the case is not.
/// So each time a packet is handed out:
/// <list type="bullet">
/// <item>one that holds something of an arrest a court has closed since, or says that something of it is not there, is no longer held, for anybody but
/// who may open that arrest;</item>
/// <item>what it holds of any other arrest the reader may not open is left out, and the copy's cover says that something is, not of which record;</item>
/// <item>a narrative's details of somebody protected on another report of the arrest, by a pseudonym recorded since, are replaced for a reader who
/// may not see their name, as the arrest's own screens replace them.</item>
/// </list>
/// </summary>
internal static class FilingPacketArrests
{
    public static async Task<FilingPacket> ForReaderAsync(
        IApplicationDbContext db, ICurrentUserContext user, Case caseRecord, CaseFiling filing, FilingPacket packet, CancellationToken cancellationToken)
    {
        var arrests = ArrestsIn(packet);
        var closed = new HashSet<Guid>();
        foreach (var arrest in arrests.Concat((packet.ArrestFiles ?? []).Select(a => a.ArrestId)).Distinct())
            if (!await AgencyRecordAccess.CanAccessOwnerAsync(db, AttachmentOwnerTypes.Arrest, arrest, cancellationToken))
                closed.Add(arrest);
        if (closed.Count > 0 && (await FilingArrests.ClosedByCourtOrderAsync(db, closed, cancellationToken)).Count > 0)
            throw FilingPacketExports.NoLongerHeld();
        if (arrests.Any(closed.Contains))
        {
            var narratives = packet.Narratives.Where(n => n.Arrest is not { } on || !closed.Contains(on.Id)).ToList();
            var files = packet.Attachments?.Where(f => f.Arrest is not { } on || !closed.Contains(on.Id)).ToList();
            packet = packet with
            {
                Narratives = narratives,
                Attachments = files,
                Notices = [.. packet.Notices, LeftOutNotice(packet.Narratives.Count - narratives.Count, (packet.Attachments?.Count ?? 0) - (files?.Count ?? 0))],
            };
        }
        return await WithNamesDecidedAsync(db, user, caseRecord, filing, packet, cancellationToken);
    }

    /// <summary>The arrests that a narrative or a file of the packet is on.</summary>
    public static IReadOnlyList<Guid> ArrestsIn(FilingPacket packet) =>
        packet.Narratives.Select(n => n.Arrest).Concat((packet.Attachments ?? []).Select(f => f.Arrest))
            .OfType<FilingPacketArrestRef>().Select(a => a.Id).Distinct().ToList();

    private static async Task<FilingPacket> WithNamesDecidedAsync(
        IApplicationDbContext db, ICurrentUserContext user, Case caseRecord, CaseFiling filing, FilingPacket packet, CancellationToken cancellationToken)
    {
        var onArrests = packet.Narratives.Where(n => n.Arrest is not null).ToList();
        if (onArrests.Count == 0)
            return packet;
        var ofArrests = await PrintPseudonyms.IncidentsOfArrestsAsync(db, onArrests.Select(n => n.Arrest!.Id), cancellationToken);
        var ofNarratives = await ScreenPseudonyms.IncidentsOfNarrativesAsync(db, onArrests.Select(n => n.Id).OfType<Guid>().ToList(), cancellationToken);
        // The arrest's reports even where the narrative was taken off it since, and the narrative's where it was put on another record.
        IReadOnlyList<Guid?> IncidentsOf(FilingPacketNarrative n) =>
            [.. ofArrests[n.Arrest!.Id].Cast<Guid?>(), .. n.Id is { } id ? ofNarratives.GetValueOrDefault(id, []) : []];
        var screens = await ScreenPseudonyms.LoadAsync(
            db, user, onArrests.SelectMany(IncidentsOf).Append(caseRecord.IncidentId), cancellationToken, asking: [filing.DefendantNameId]);
        if (screens.IsEmpty)
            return packet;

        var isReplaced = false;
        var narratives = packet.Narratives.Select(n =>
        {
            if (n.Arrest is null)
                return n;
            var others = screens.ForOthersOn(IncidentsOf(n), caseRecord.IncidentId, filing.DefendantNameId);
            var shown = n with { Title = others.Text(n.Title)!, Content = others.Text(n.Content)! };
            isReplaced |= shown != n;
            return shown;
        }).ToList();
        return !isReplaced ? packet : packet with { Narratives = narratives, Notices = [.. packet.Notices, ReplacedNotice] };
    }

    /// <summary>On the cover of a copy without some of the arrests' records, so it is not taken for the copy the prosecutor gets.</summary>
    internal static string LeftOutNotice(int narratives, int files)
    {
        var counted = string.Join(" and ", new[]
        {
            narratives switch { 0 => null, 1 => "1 narrative", _ => $"{narratives} narratives" },
            files switch { 0 => null, 1 => "1 file", _ => $"{files} files" },
        }.OfType<string>());
        return $"{counted} on a record that whoever made this copy cannot open {(narratives + files == 1 ? "is" : "are")} left out of it. "
            + "Somebody who can must make the copy the prosecutor is given.";
    }

    /// <summary>On the cover of a copy with details replaced that were sent as recorded.</summary>
    internal const string ReplacedNotice =
        "Details in this copy's arrest narratives are withheld because they may name a protected victim. "
        + "Somebody who may see protected victims' names must make the copy the prosecutor is given.";
}
