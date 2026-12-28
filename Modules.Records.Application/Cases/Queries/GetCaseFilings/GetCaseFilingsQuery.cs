using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Queries.GetCaseFilings;

/// <summary>
/// The filings on a case, what each prosecutor has not received yet, and the choices the filing
/// forms offer. Null when the case is not found or belongs to another agency.
/// A person with a pseudonym in force on the case's incident is shown by it to a reader who may not see their name (roadmap
/// 1.27: a victim who was arrested too), and what somebody typed is shown with a victim's details replaced; the packet the
/// prosecutor is sent keeps the true name (the owner's ruling of 6 December 2026).
/// </summary>
[RequiresPermission(Permissions.CaseRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record GetCaseFilingsQuery(Guid CaseId) : IRequest<CaseFilingsDto?>
{
    /// <summary>
    /// The names and the text as recorded, whoever asks: for the prints, which show a victim's pseudonym themselves
    /// (roadmap 1.27), so a view that shows no true name is not recorded as one. Never settable over the API.
    /// </summary>
    internal bool AsRecorded { get; init; }
}

public sealed class GetCaseFilingsHandler(
    IApplicationDbContext db, IUserLookupService users, ICurrentUserContext currentUser, IMugshotStorageService images)
    : IRequestHandler<GetCaseFilingsQuery, CaseFilingsDto?>
{
    /// <summary>How a deleted name record is named to a reader who may not see it (D30).</summary>
    internal const string DeletedNameLabel = "Deleted name record";

    public async Task<CaseFilingsDto?> Handle(GetCaseFilingsQuery request, CancellationToken cancellationToken)
    {
        // A case is the follow-up of an incident: reading it needs the incident too (roadmap 1.3).
        var access = db.Access;
        if (!access.CanReadCases)
            return null;

        var caseRecord = await db.Cases.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.CaseId, cancellationToken);
        if (caseRecord is null || await CaseVisibility.IsHiddenAsDeletedAsync(db, caseRecord.IncidentId, cancellationToken))
            return null;

        // A filing whose arrest a court sealed goes with it (3.3 B15 g): left out whole, for all but a custodian of records.
        var filings = await db.CaseFilings.AsNoTracking().WhereArrestOpenTo(access)
            .Where(f => f.CaseId == caseRecord.Id)
            .OrderBy(f => f.Number)
            .ToListAsync(cancellationToken);

        var (checklistBlocks, inCustodyDays) = await CaseFilingSupport.GetSettingsAsync(db, caseRecord.AgencyId, cancellationToken);
        var clock = await CaseCommandSupport.GetClockAsync(db, caseRecord.AgencyId, DateTime.UtcNow, cancellationToken);
        // A reader who sees the case only through the unit it is assigned to may not see its incident (owner, 6 December 2026):
        // the incident's narratives and the people on its report are the incident's, withheld from them; the case's own
        // filings, activity log and the arrests they may see are not.
        var incidentHidden = await CaseVisibility.IsIncidentHiddenAsync(db, caseRecord.IncidentId, cancellationToken);
        var disclosable = await CaseDisclosableItems.ReadAsync(db, caseRecord, cancellationToken);
        // Files need records.read, as their own list does (roadmap 1.8, D8): without it nothing is said of them.
        var readsFiles = currentUser.HasPermission(Permissions.RecordsRead);
        disclosable = disclosable with
        {
            Narratives = incidentHidden ? [] : disclosable.Narratives,
            Files = disclosable.Files
                .Where(f => readsFiles && (!incidentHidden || f.File.OwnerType != AttachmentOwnerTypes.Incident)).ToList(),
        };
        // Each filing sends the narratives, files and booking photos of the report's arrests, citations and property besides (the owner's rulings of 26 December
        // 2026): those of the ones this reader may see, and of one who may not see the report, of the arrests alone, as above.
        var records = await FilingRecords.ReadAsync(db, caseRecord.IncidentId, filings, cancellationToken);
        if (incidentHidden)
            records = records.OfArrests();
        var sends = filings.ToDictionary(f => f.Id, f => disclosable.With(records, f));
        if (!readsFiles)
            sends = sends.ToDictionary(s => s.Key, s => s.Value with
            {
                Files = [],
                Photos = [],
                SentBefore = [],
                PhotosSentBefore = [],
                LeftOut = FilingLeftOut.Nothing,
            });
        // A photo whose image is missing cannot be sent, and the officer's statement will say so: neither is one offered here.
        var missing = await CaseDisclosableSet.MissingImagesAsync(
            images, filings.SelectMany(f => sends[f.Id].Photos.Where(p => !p.IsSentOn(f))), cancellationToken);
        if (missing.Count > 0)
            sends = filings.ToDictionary(f => f.Id, f => sends[f.Id].WithoutImages(missing, f));
        // One that may name a protected victim is named by its reference only to a reader who may not see it (D12). The prints ask
        // for the text as recorded and show no file by its title, so they are given none.
        var withholding = await AttachmentWithholding.ForOwnersAsync(
            db, currentUser, sends.Values.Append(disclosable).SelectMany(s => s.Files.Concat(s.SentBefore)).Select(f => (f.File.OwnerType, f.File.OwnerId)), cancellationToken);
        // A photo is of one person, so it is withheld where they are the victim: the packet's own rule.
        var victimOf = await FilingPacketFiles.ArrestedVictimsAsync(
            db, currentUser, sends.Values.SelectMany(s => s.Photos.Concat(s.PhotosSentBefore)).Select(p => p.Record.Id).Distinct().ToList(), cancellationToken);
        (string Label, DateTime LastChanged) FileShown(DisclosableAttachment item)
        {
            var file = item.File;
            var label = item.Record is { } on ? $"{FilingRecordKinds.Title(on.Kind, on.Number)}, file {file.Reference}" : $"File {file.Reference}";
            if (request.AsRecorded)
                return (label, file.ModifiedAt ?? file.CreatedAt);
            // Nor when it was last changed: a new title right after a pseudonym says what the old one held.
            if (withholding.Withholds(file))
                return ($"{label}: {AttachmentIndex.WithheldTitle.ToLowerInvariant()}", file.CreatedAt);
            withholding.RecordShown(file);
            return ($"{label}: {file.Title}", file.ModifiedAt ?? file.CreatedAt);
        }
        // How many files a disclosure sent is said only to a reader told of every file on the case and its incident; and of what it sent of an arrest, a
        // citation or an item, only to one who may see that record.
        var countsFiles = readsFiles && !incidentHidden;
        var onHidden = await OnHiddenRecordsAsync(caseRecord.IncidentId, incidentHidden, filings, cancellationToken);

        // People on the report, and arrests linked to it with their charges.
        var involvements = await db.NameInvolvements.AsNoTracking()
            .Where(i => !incidentHidden)
            .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident && i.OwnerId == caseRecord.IncidentId && i.UnlinkedAtUtc == null)
            .OrderBy(i => i.SequenceNumber)
            .Select(i => new { i.NameId, i.RoleId, i.SequenceNumber })
            .ToListAsync(cancellationToken);

        var arrests = await (
                from link in db.IncidentArrestLinks.AsNoTracking()
                where link.IncidentId == caseRecord.IncidentId
                join a in db.Arrests.AsNoTracking().WhereVisibleTo(access) on link.ArrestId equals a.Id
                select new { a.Id, a.RecordNumber, a.ArrestNum, a.ArrestedAt, a.ArrestedAtUtc, a.NameId })
            .ToListAsync(cancellationToken);
        var arrestIds = arrests.Select(a => a.Id).ToList();

        var arrestCharges = await (
                from link in db.ArrestChargeLinks.AsNoTracking()
                where arrestIds.Contains(link.ArrestId)
                join c in db.Charges.AsNoTracking() on link.ChargeId equals c.Id
                orderby link.Sequence == null, link.Sequence
                select new { link.ArrestId, link.Counts, c.Id, c.OffenseName, c.StatuteCode, c.StatuteCitation, c.OffenseLevel, c.ChargeLevel, c.StateClass, c.DpsOffenseCode })
            .ToListAsync(cancellationToken);

        var nameIds = involvements.Select(i => i.NameId)
            .Concat(arrests.Where(a => a.NameId != null).Select(a => a.NameId!.Value))
            .Concat(filings.Select(f => f.DefendantNameId))
            .Distinct().ToList();
        var names = await db.Names.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(n => nameIds.Contains(n.Id))
            .ToDictionaryAsync(n => n.Id, cancellationToken);

        var roleIds = involvements.Select(i => i.RoleId).Distinct().ToList();
        var officeIds = filings.Select(f => f.ProsecutorOfficeId).Distinct().ToList();
        var picklists = await db.PicklistItems.AsNoTracking()
            .Where(p => roleIds.Contains(p.Id) || officeIds.Contains(p.Id) ||
                        (p.AgencyId == caseRecord.AgencyId && p.IsActive &&
                         (p.PicklistType == PicklistTypes.ProsecutorOffice || p.PicklistType == PicklistTypes.FilingChecklistItem)))
            .ToListAsync(cancellationToken);
        string? Label(Guid id) => picklists.FirstOrDefault(p => p.Id == id)?.Label;

        var userIds = filings.SelectMany(f => new[] { (Guid?)f.DraftedByUserId, f.FiledByUserId, f.DecidedByUserId })
            .Concat(filings.SelectMany(f => f.Disclosures.Select(d => (Guid?)d.CertifiedByUserId)))
            .Where(id => id is not null && id != Guid.Empty).Select(id => id!.Value).Distinct();
        var userNames = await users.GetDisplayNamesAsync(userIds, cancellationToken);
        string? UserName(Guid? id) => id is { } x ? userNames.GetValueOrDefault(x) : null;
        // A deleted name record (kept on the filing, which still names its defendant) shows its details only to a reader
        // who may see deleted names (roadmap 1.3, D30); anyone else is told it was deleted.
        bool Hidden(Name n) => n.IsDeleted && !access.CanSeeDeletedNames;
        string NameOf(Guid id) => names.TryGetValue(id, out var n)
            ? Hidden(n) ? DeletedNameLabel : FilingPacketBuilder.FormatName(n)
            : "Unknown person";

        // Victim pseudonyms (roadmap 1.27): a victim who was arrested too is on the filings, the arrests and the choices. One
        // the reader may not see by name is shown by the pseudonym, with no id that leads to their record, and is not offered
        // as a choice: a save keeps them, or takes them from their arrest, with none sent (CaseFilingSupport.ResolveDetailsAsync).
        var pseudonyms = request.AsRecorded
            ? CaseFilingPseudonyms.Nothing
            : await CaseFilingPseudonyms.LoadAsync(db, currentUser, caseRecord.IncidentId, cancellationToken);
        var screen = pseudonyms.Screen;
        var protectedPeople = nameIds
            .Select(id => (Id: id, Shown: pseudonyms.Shown(id, names.GetValueOrDefault(id),
                showsTrueName: access.CanReadNames && names.TryGetValue(id, out var n) && !Hidden(n))))
            .Where(p => p.Shown is not null)
            .ToDictionary(p => p.Id, p => p.Shown!);
        ScreenSubstitution.Shown? Protected(Guid? id) => id is { } x ? protectedPeople.GetValueOrDefault(x) : null;

        // Defendant choices: suspects and arrestees first, then everyone else on the report.
        var defendants = new List<FilingDefendantOptionDto>();
        foreach (var group in involvements.GroupBy(i => i.NameId).Where(g => Protected(g.Key) is not { Hide: true }))
        {
            var roles = group.Select(i => (Value: picklists.FirstOrDefault(p => p.Id == i.RoleId)?.Value, Text: $"{Label(i.RoleId) ?? "Involved"} {i.SequenceNumber}")).ToList();
            var likely = roles.Any(r => r.Value is "Suspect" or "Arrestee") || arrests.Any(a => a.NameId == group.Key);
            defendants.Add(new FilingDefendantOptionDto(group.Key, NameOf(group.Key), DobOf(group.Key), string.Join(", ", roles.Select(r => r.Text)), likely)
            {
                Pseudonym = Protected(group.Key)?.PseudonymShown,
            });
        }
        foreach (var arrest in arrests.Where(a => a.NameId is { } id && Protected(id) is not { Hide: true } && defendants.All(d => d.NameId != id)))
            defendants.Add(new FilingDefendantOptionDto(arrest.NameId!.Value, NameOf(arrest.NameId.Value), DobOf(arrest.NameId.Value), $"Arrest {arrest.ArrestNum}", true)
            {
                Pseudonym = Protected(arrest.NameId)?.PseudonymShown,
            });

        string? DobOf(Guid id) => names.TryGetValue(id, out var n) && !Hidden(n) ? n.DateOfBirth?.ToString("MM/dd/yyyy") : null;

        // #134: in arrest order by instant; a row the startup backfill has not reached is read in the agency's zone.
        var arrestOptions = arrests
            .OrderBy(a => RecordTimes.Instant(a.ArrestedAtUtc, a.ArrestedAt, clock.TimeZone))
            .Select(a => new FilingArrestOptionDto(
                a.Id, a.RecordNumber, a.ArrestNum, RecordTimes.Instant(a.ArrestedAtUtc, a.ArrestedAt, clock.TimeZone),
                Protected(a.NameId) is { Hide: true } ? null : a.NameId,
                // The arrestee's name is the name index's, so it is withheld without name.read, as the defendant's is.
                Protected(a.NameId) is { Hide: true } hidden ? hidden.NameCell : a.NameId is { } id && access.CanReadNames ? NameOf(id) : null,
                // A filing lists each charge once, with its counts, whatever lines the arrest has it on (post-MVP item 5).
                arrestCharges.Where(c => c.ArrestId == a.Id).GroupBy(c => c.Id)
                    .Select(lines => (Charge: lines.First(), Counts: Math.Min(lines.Sum(l => l.Counts), CaseFiling.MaxCounts)))
                    .Select(c => new FilingChargeOptionDto(
                        c.Charge.Id, c.Charge.OffenseName,
                        ChargeLabels.Statute(c.Charge.StatuteCode, c.Charge.StatuteCitation),
                        ChargeLabels.Level(c.Charge.OffenseLevel, c.Charge.ChargeLevel, c.Charge.StateClass),
                        c.Charge.DpsOffenseCode, c.Counts))
                    .ToList())
            {
                Pseudonym = Protected(a.NameId)?.PseudonymShown,
                NameWithheld = Protected(a.NameId) is { Hide: true },
            })
            .ToList();

        // The arrests the filings name that the reader may not see (restricted, or outside their arrest scope, roadmap 1.3
        // PR 5): live ones the reader's view leaves out, read to decide and never shown.
        var namedArrests = filings.Where(f => f.ArrestId is not null).Select(f => f.ArrestId!.Value).Distinct().ToList();
        var seenArrests = namedArrests.Count == 0 || !access.CanReadArrests ? [] : await db.Arrests.AsNoTracking().WhereVisibleTo(access)
            .Where(a => namedArrests.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken);
        var unseen = namedArrests.Except(seenArrests).ToList();
        var hiddenArrests = unseen.Count == 0 || !access.CanReadArrests ? [] : (await db.Arrests.AsNoTracking().ReadToDecide(access)
            .Where(a => unseen.Contains(a.Id) && !a.IsDeleted).Select(a => a.Id).ToListAsync(cancellationToken)).ToHashSet();

        // What each prosecutor has not received. A narrative's title is shown as its own list shows it, under the pseudonyms of
        // every record it is on; only the titles shown are read, so a true name that is not shown is not recorded as shown.
        var pending = filings.Where(f => f.TakesDisclosures).ToDictionary(f => f.Id, f => sends[f.Id].NotYetDisclosedTo(f));
        IReadOnlyDictionary<Guid, string> titles = pending.Values.SelectMany(x => x.Narratives).DistinctBy(n => n.Id).ToDictionary(n => n.Id, n => n.Title);
        if (!request.AsRecorded)
            titles = await ScreenPseudonyms.TitlesAsync(db, currentUser, titles, cancellationToken);

        // Whoever files or discloses is told what stays behind before they certify that everything goes. That there is something on a record the
        // reader may not open is told only to somebody who could file: who works cases and sees the report.
        var mayFile = !incidentHidden && currentUser.HasPermission(Permissions.CaseWork);

        var nowUtc = DateTime.UtcNow;
        var filingDtos = filings.Select(f =>
        {
            var arrest = arrests.FirstOrDefault(a => a.Id == f.ArrestId);
            int? daysInCustody = f.IsDraft && f.CustodyStatus == CaseFilings.InCustody && arrest is not null
                ? Math.Max(0, (int)(nowUtc - RecordTimes.Instant(arrest.ArrestedAtUtc, arrest.ArrestedAt, clock.TimeZone)).TotalDays)
                : null;
            var undisclosed = pending.TryGetValue(f.Id, out var items) ? Undisclosed(items, f, titles, screen, FileShown) : [];
            var defendant = Protected(f.DefendantNameId);
            var sending = sends[f.Id];
            var leftOut = mayFile ? sending.LeftOut : sending.LeftOut with { HasUnread = false };
            // Withheld from a reader who cannot read arrests, or this arrest (restricted, or outside their arrest scope, PR 5).
            var hiddenArrest = f.ArrestId is { } named && (!access.CanReadArrests || hiddenArrests.Contains(named));

            return new CaseFilingDto(
                f.Id, f.Number, f.Status, CaseFilings.StatusLabel(f.Status),
                // The filing keeps naming its defendant by id, so a draft's update keeps it; the name itself is withheld
                // from a reader who cannot read names (the rule book, after #248). One shown by a pseudonym has no id
                // here, and a draft's update keeps them with none sent.
                defendant is { Hide: true } ? Guid.Empty : f.DefendantNameId,
                defendant is { Hide: true } ? defendant.NameCell : access.CanReadNames ? NameOf(f.DefendantNameId) : null,
                hiddenArrest ? null : f.ArrestId, arrest?.ArrestNum, arrest is null ? null : RecordTimes.Instant(arrest.ArrestedAtUtc, arrest.ArrestedAt, clock.TimeZone),
                f.ProsecutorOfficeId, Label(f.ProsecutorOfficeId) ?? "Prosecutor",
                f.CustodyStatus, CaseFilings.CustodyLabel(f.CustodyStatus),
                daysInCustody,
                hiddenArrest ? null : daysInCustody is { } days && inCustodyDays > 0 && days > inCustodyDays,
                f.RefilesFilingId is { } refId ? filings.FirstOrDefault(x => x.Id == refId)?.Number : null,
                filings.FirstOrDefault(x => x.RefilesFilingId == f.Id && x.Status != CaseFilings.Discarded)?.Number,
                f.DraftedAtUtc, UserName(f.DraftedByUserId),
                f.FiledAtUtc, UserName(f.FiledByUserId),
                f.FilingMethod is { } m ? CaseFilings.MethodLabel(m) : null,
                pseudonyms.CaseNumber(f.ProsecutorCaseNumber, f.DefendantNameId, names.GetValueOrDefault(f.DefendantNameId)),
                f.DecidedAtUtc, UserName(f.DecidedByUserId),
                f.DeclineReason, f.DeclineReason is { } r ? CaseFilings.DeclineReasonLabel(r) : null,
                screen.Text(f.DecisionNote),
                f.FiledCharges.Select(Charge).ToList(),
                f.AcceptedCharges.Select(Charge).ToList(),
                f.Checklist.OrderBy(c => c.Sequence)
                    .Select(c => new CaseFilingChecklistDto(c.ItemCode, c.Label, c.Answer, CaseFilings.ChecklistAnswerLabel(c.Answer), screen.Text(c.Note)))
                    .ToList(),
                f.Disclosures.OrderBy(d => d.Number)
                    .Select(d =>
                    {
                        var items = f.DisclosedItems.Where(i => i.DisclosureNumber == d.Number).ToList();
                        var unsaid = items.Count(i => onHidden.Contains(i.ItemId));
                        var files = items.Count(i => i.ItemType is CaseFilings.AttachmentItem or CaseFilings.PhotoItem && !onHidden.Contains(i.ItemId));
                        return new CaseFilingDisclosureDto(
                            d.Number, d.DisclosedAtUtc, UserName(d.CertifiedByUserId),
                            // For anybody else the items are counted without them, or the count beside the rest would say how many.
                            d.ItemCount - unsaid - (countsFiles ? 0 : files),
                            d.IsSupplemental,
                            countsFiles ? files : 0);
                    })
                    .ToList(),
                undisclosed,
                sending.Count,
                sending.Files.Concat(sending.SentBefore).Count(x => withholding.Withholds(x.File))
                    + sending.Photos.Concat(sending.PhotosSentBefore).Count(p => victimOf(p.Record.Id, false) is { Hide: true }),
                // As the packet it would make now says it: a later disclosure tells of details replaced only in what it sends, and can itself be the very
                // thing the first filing's checklist marked to follow.
                leftOut.Phrases((items ?? sending).WithDetailsReplaced, f.IsDraft ? FilingLeftOut.ToFollow(f) : []),
                hiddenArrest)
            {
                Pseudonym = defendant?.PseudonymShown,
                NameWithheld = defendant is { Hide: true },
            };
        }).ToList();

        return new CaseFilingsDto(
            caseRecord.Id,
            CaseStatuses.IsWorking(caseRecord.Status),
            checklistBlocks,
            inCustodyDays,
            filingDtos,
            // Lists of the name index and of arrests are withheld (null), not empty, from a reader who cannot read
            // them (the rule book, after #248).
            access.CanReadNames ? defendants.OrderByDescending(d => d.IsLikelyDefendant).ThenBy(d => d.Name).ToList() : null,
            access.CanReadArrests ? arrestOptions : null,
            Options(PicklistTypes.ProsecutorOffice),
            Options(PicklistTypes.FilingChecklistItem));

        IReadOnlyList<FilingOptionDto> Options(string type) => picklists
            .Where(p => p.PicklistType == type && p.AgencyId == caseRecord.AgencyId && p.IsActive)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Label)
            .Select(p => new FilingOptionDto(p.Id, p.Value, p.Label))
            .ToList();
    }

    /// <summary>
    /// What the filings' disclosures sent of arrests, citations and items that this reader may not open, now restricted, sealed or out of their scope: that the packet lists
    /// them, narratives that are not on the report, files and photos. A citation or an item is hidden with the report. Read to decide what a disclosure's count may say; only ids are read, and none is shown.
    /// </summary>
    private async Task<IReadOnlySet<Guid>> OnHiddenRecordsAsync(
        Guid incidentId, bool incidentHidden, IReadOnlyList<CaseFiling> filings, CancellationToken cancellationToken)
    {
        List<Guid> Sent(string type) => filings.SelectMany(f => f.DisclosedItems).Where(i => i.ItemType == type).Select(i => i.ItemId).Distinct().ToList();
        var (narratives, files, photos) = (Sent(CaseFilings.NarrativeItem), Sent(CaseFilings.AttachmentItem), Sent(CaseFilings.PhotoItem));
        var kinds = new[] { FilingRecordKinds.Arrest, FilingRecordKinds.Citation, FilingRecordKinds.Property };
        var links = narratives.Count == 0 ? [] : await db.NarrativeLinks.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(l => narratives.Contains(l.NarrativeId)).Select(l => new { l.NarrativeId, l.OwnerType, l.OwnerId }).ToListAsync(cancellationToken);
        var onReport = links.Where(l => l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == incidentId).Select(l => l.NarrativeId).ToHashSet();
        var on = links.Where(l => kinds.Contains(l.OwnerType) && !onReport.Contains(l.NarrativeId)).Select(l => (Item: l.NarrativeId, Record: (l.OwnerType, l.OwnerId)))
            .Concat((files.Count == 0 ? [] : await db.Attachments.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(a => kinds.Contains(a.OwnerType) && files.Contains(a.Id)).Select(a => new { a.Id, a.OwnerType, a.OwnerId }).ToListAsync(cancellationToken))
                .Select(a => (Item: a.Id, Record: (a.OwnerType, a.OwnerId))))
            .Concat((photos.Count == 0 ? [] : await db.MugshotLinks.AsNoTracking()
                .Where(l => l.OwnerType == MugshotOwnerTypes.Arrest && photos.Contains(l.MugshotId)).Select(l => new { l.MugshotId, l.OwnerId }).ToListAsync(cancellationToken))
                .Select(l => (Item: l.MugshotId, Record: (OwnerType: FilingRecordKinds.Arrest, l.OwnerId))))
            .Concat(Sent(CaseFilings.ArrestItem).Select(id => (Item: id, Record: (OwnerType: FilingRecordKinds.Arrest, OwnerId: id))))
            .Concat(Sent(CaseFilings.CitationItem).Select(id => (Item: id, Record: (OwnerType: FilingRecordKinds.Citation, OwnerId: id))))
            .ToList();
        // As the packet's own copy asks: a deleted one is open to whoever may see deleted ones (D30).
        var seen = new HashSet<(string, Guid)>();
        foreach (var record in on.Select(x => x.Record).Distinct())
            if ((!incidentHidden || record.OwnerType == FilingRecordKinds.Arrest)
                && await AgencyRecordAccess.CanAccessOwnerAsync(db, record.OwnerType, record.OwnerId, cancellationToken))
                seen.Add(record);
        return on.GroupBy(x => x.Item).Where(g => !g.Any(x => seen.Contains(x.Record))).Select(g => g.Key).ToHashSet();
    }

    private static CaseFilingChargeDto Charge(CaseFilingCharge c)
        => new(c.Sequence, c.ChargeId, c.OffenseName, c.StatuteCitation, c.OffenseLevel, c.DpsOffenseCode, c.Counts);

    private static IReadOnlyList<UndisclosedItemDto> Undisclosed(
        CaseDisclosableSet items, CaseFiling filing, IReadOnlyDictionary<Guid, string> titles, ScreenSubstitution screen,
        Func<DisclosableAttachment, (string Label, DateTime LastChanged)> fileShown)
    {
        int? Earlier(string type, Guid id) => filing.DisclosedItems
            .Where(i => i.ItemType == type && i.ItemId == id)
            .Select(i => (int?)i.DisclosureNumber)
            .Max();

        return items.Narratives
            .Select(n => new UndisclosedItemDto(
                CaseFilings.NarrativeItem, n.Id,
                $"{(n.Record is { } on ? $"{FilingRecordKinds.Title(on.Kind, on.Number)}, narrative" : "Narrative")} #{n.RecordNumber}: {(string.IsNullOrWhiteSpace(titles[n.Id]) ? "untitled" : titles[n.Id])}",
                n.LastChangedAtUtc ?? n.WrittenAtUtc,
                Earlier(CaseFilings.NarrativeItem, n.Id)))
            .Concat(items.Activities.Select(a => new UndisclosedItemDto(
                CaseFilings.ActivityItem, a.Entry.Id,
                (a.Entry.IsStruck ? "Struck log entry: " : "Log entry: ") +
                // Replaced before it is cut: part of a name is not found.
                Shorten(screen.Text(a.Entry.Summary) ?? a.Entry.Summary),
                a.Entry.StruckOnUtc ?? a.Entry.LoggedOnUtc,
                Earlier(CaseFilings.ActivityItem, a.Entry.Id))))
            .Concat(items.Files.Select(f => (f.File, Shown: fileShown(f), Sent: Earlier(CaseFilings.AttachmentItem, f.File.Id))).Select(f => new UndisclosedItemDto(
                CaseFilings.AttachmentItem, f.File.Id, f.Shown.Label, f.Sent is null ? f.File.CreatedAt : f.Shown.LastChanged, f.Sent)))
            .Concat(items.Photos.Select(p => new UndisclosedItemDto(
                CaseFilings.PhotoItem, p.Id, $"{FilingRecordKinds.Title(p.Record.Kind, p.Record.Number)}, booking photo {p.Reference}", p.AddedAtUtc,
                Earlier(CaseFilings.PhotoItem, p.Id))))
            .Concat(items.Records.Select(r => new UndisclosedItemDto(
                r.Ref.ItemType, r.Id, FilingRecordKinds.Title(r.Kind, r.Number), r.AddedAtUtc, Earlier(r.Ref.ItemType, r.Id))))
            .OrderBy(i => i.AtUtc)
            .ToList();
    }

    private static string Shorten(string text) => text.Length <= 80 ? text : text[..79] + "…";
}
