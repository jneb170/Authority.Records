using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Printing;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Warrants;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests;

/// <summary>
/// Victim pseudonyms on an arrest that leaves an incident (roadmap 1.27). An arrest's narratives, files, juvenile's custody record, review
/// comments and amendment reasons are shown under the pseudonyms of the incidents it is linked to: the texts with the victim's details
/// replaced, the files not at all. So is a field contact linked to the arrest, a warrant that it served, a protection order that arose from it, and the reason its lock, or a narrative's, was taken over
/// for, in the notice to whoever lost it; the audit log withholds that. Off the incident all of it is shown in full, so one from whom
/// something is kept may not take it off, as with a field contact's own links (<see cref="FieldContactPseudonyms.EnsureMayUnlinkAsync"/>).
/// Both requests that take an arrest off an incident ask here, the arrest's page and the unlink; a court order that removes the incident
/// itself asks whom the arrest would name to everybody (roadmap 1.20, <c>CourtOrderVictimNames</c>).
/// </summary>
/// <remarks>
/// Asked of what the arrest holds, not of the incident alone: with no file, and texts and field contacts that keep nothing of the
/// victim's from this caller, it is taken off by whoever may change it. Its people, vehicles and property are screened too, but no route puts any on an arrest
/// (<see cref="IncidentEntryVersions"/>); before one does, they are asked about here as well.
/// </remarks>
internal static class ArrestPseudonyms
{
    /// <summary>
    /// The code of <see cref="NarrativeHeldMessage"/>, <see cref="ReviewHeldMessage"/>, <see cref="ContactHeldMessage"/>,
    /// <see cref="WarrantHeldMessage"/>, <see cref="UnseenHeldMessage"/> and <see cref="FileHeldMessage"/>.
    /// </summary>
    public const string HeldCode = "arrest.pseudonym";

    public const string NarrativeHeldMessage =
        "A narrative of this arrest (it may be a deleted one) holds the name or a detail, such as the address, of a victim who has a pseudonym on the incident. Only a user who may see the victim's name can take the arrest off it.";

    /// <summary>Said to one who may not read the comments too: that there are some is told to every reader (<c>CommentsHidden</c>).</summary>
    public const string ReviewHeldMessage =
        "A review comment, an amendment reason or the reason for a lock takeover on this arrest or a narrative of it holds the name or a detail, such as the address, of a victim who has a pseudonym on the incident. Only a user who may see the victim's name can take the arrest off it.";

    public const string ContactHeldMessage =
        "A field contact linked to this arrest, or the reason that contact's lock was taken over for, holds the name, the vehicle or a detail, such as the address, of a victim who has a pseudonym on the incident. Only a user who may see the victim's name can take the arrest off it.";

    /// <summary>
    /// As <see cref="ContactHeldMessage"/> or <see cref="WarrantHeldMessage"/>, for one the caller cannot see: that there is one is not theirs to learn. And for any
    /// protection order, which may not say that it goes with the arrest.
    /// </summary>
    public const string UnseenHeldMessage =
        "Something linked to this arrest that you cannot see could show a victim who has a pseudonym on the incident. Only a user who may see the victim's name can take the arrest off it.";

    public const string WarrantHeldMessage =
        "A warrant that this arrest served, or the reason its lock was taken over for, holds the name or a detail, such as the address, of a victim who has a pseudonym on the incident. Only a user who may see the victim's name can take the arrest off it.";

    public const string FileHeldMessage =
        "This arrest has a file (it may be a removed one, or a kept print of an affidavit) that could name or show a victim who has a pseudonym on the incident. Only a user who may see the victim's name can take the arrest off it.";

    /// <summary>
    /// What taking the arrest off <paramref name="incidentIds"/> asks, before the caller saves: refused for one from whom something of the
    /// arrest's is kept under a pseudonym of those incidents. For anybody else a form that shows a replacement is stale from here on.
    /// Only for incidents the caller can see: the refusals say that a victim on them has a pseudonym.
    /// </summary>
    public static async Task LeaveIncidentsAsync(
        IApplicationDbContext db, ICurrentUserContext? user, Arrest arrest, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        if (incidentIds.Count == 0)
            return;
        var arrestId = arrest.Id;
        var custodyNames = await JuvenileCustody.NamesRecordedAsync(db, arrestId, cancellationToken);
        var narrativeIds = await db.NarrativeLinks.AsNoTracking()
            .Where(l => l.OwnerType == NarrativeOwnerTypes.Arrest && l.OwnerId == arrestId)
            .Select(l => l.NarrativeId).Distinct().ToListAsync(cancellationToken);
        // A removed file too: whoever may remove one may restore it.
        var hasFiles = await db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .AnyAsync(a => a.OwnerType == AttachmentOwnerTypes.Arrest && a.OwnerId == arrestId, cancellationToken)
            // And a kept print of an affidavit, which reads as it did when it was made.
            || await db.ArrestAffidavitFiles.AsNoTracking().AnyAsync(f => f.ArrestId == arrestId, cancellationToken);
        // What a reviewer wrote, why an approved report was changed, and why the arrest's lock was taken over (a narrative's: LeaveNarrativesAsync):
        // an amendment's reason on an approved report alone, and otherwise only in the audit log, whose viewers withhold it while the arrest is
        // on the incident (AuditLogPseudonyms), as the notice to whoever lost the lock does (GetLockTakeoverNoticeHandler). No form sends any
        // of them back, so none is stale.
        var reviewTexts = arrest.Reviews.Select(r => r.Comments).Concat(arrest.Amendments.Select(a => a.Reason)).OfType<string>()
            .Concat((await LockTakeoverRows.ReasonsAsync(db, [arrestId], cancellationToken))[arrestId]).ToList();
        var hasContacts = await db.FieldContacts.AsNoTracking().ReadToDecide(db.Access)
            .AnyAsync(c => c.Links.Any(l => l.RecordType == InvolvementOwnerTypes.Arrest && l.RecordId == arrestId), cancellationToken);
        var hasPapers = await db.Warrants.AsNoTracking().ReadToDecide(db.Access).AnyAsync(w => w.Services.Any(s => s.ArrestId == arrestId), cancellationToken)
            || await db.ProtectionOrders.AsNoTracking().ReadToDecide(db.Access).AnyAsync(o => o.ArrestId == arrestId, cancellationToken);
        if (custodyNames is null && narrativeIds.Count == 0 && !hasFiles && reviewTexts.Count == 0 && !hasContacts && !hasPapers)
            return;

        var caller = user ?? throw new InvalidOperationException("Who takes the arrest off the incident is not known.");
        // As recorded before the caller's save, so with those it leaves.
        var before = (await PrintPseudonyms.IncidentsOfArrestsAsync(db, [arrestId], cancellationToken))[arrestId].Concat(incidentIds).Cast<Guid?>().ToList();
        var screens = await ScreenPseudonyms.LoadAsync(db, caller, before, cancellationToken);
        var left = screens.For(incidentIds.Cast<Guid?>());
        // With no pseudonym on them, nothing was replaced and no form is stale.
        if (!left.IsNothing)
        {
            // Those whose victims this caller may not see, each on its own as if they were left one at a time: a grant that covers the
            // incident whose victim is named is not lost for another left with it.
            var hiding = incidentIds.Select(id => screens.For(id)).Where(s => !s.SeesTrueName).ToList();
            if (custodyNames is not null)
                await JuvenileCustody.LeaveAsync(db, hiding, arrestId, custodyNames, cancellationToken);
            await LeaveNarrativesAsync(db, hiding, left, screens.For(before), narrativeIds, cancellationToken);
            if (reviewTexts.Exists(text => hiding.Any(screen => screen.MatchesText(text))))
                throw new DomainException(HeldCode, ReviewHeldMessage);
            if (hasContacts && await FieldContactPseudonyms.LeaveIncidentsAsync(
                    db, screens, InvolvementOwnerTypes.Arrest, arrestId, incidentIds, cancellationToken) is { Count: > 0 } holding)
                throw new DomainException(HeldCode,
                    await FieldContactPseudonyms.ShowsAnyAsync(db, holding, cancellationToken) ? ContactHeldMessage : UnseenHeldMessage);
            if (hasPapers)
            {
                var warrants = await WarrantPseudonyms.LeaveIncidentsAsync(db, caller, InvolvementOwnerTypes.Arrest, arrestId, incidentIds, cancellationToken);
                if (warrants.Count > 0)
                    throw new DomainException(HeldCode,
                        await db.Warrants.AsNoTracking().WhereVisibleTo(db.Access).AnyAsync(w => warrants.Contains(w.Id), cancellationToken)
                            ? WarrantHeldMessage : UnseenHeldMessage);
                if (await ProtectionOrderPseudonyms.LeaveIncidentsAsync(db, caller, arrestId, incidentIds, cancellationToken))
                    throw new DomainException(HeldCode, UnseenHeldMessage);
            }
        }

        // No code reads a name in a file, so each is withheld while an incident has a pseudonym: what would withhold one added to the
        // incident now is what withholds the arrest's, which are never cleared.
        if (hasFiles)
        {
            var files = await AttachmentWithholding.ForOwnersAsync(
                db, caller, incidentIds.Select(id => (AttachmentOwnerTypes.Incident, id)), cancellationToken);
            if (incidentIds.Any(id => files.WithholdsNewFile(AttachmentOwnerTypes.Incident, id)))
                throw new DomainException(HeldCode, FileHeldMessage);
        }
    }

    /// <summary>
    /// Refused where a narrative's title or text, or the reason its lock was taken over for, names a victim of an incident left whom the caller may
    /// not see (<paramref name="hiding"/>). Otherwise a new version, which the caller saves, for each that names a victim of any incident left
    /// (<paramref name="left"/>) or that the arrest was on (<paramref name="before"/>): a name is shown only to one who may see it on all of them,
    /// so leaving one can show them the victim of another. A deleted one too: whoever may delete it may restore it.
    /// </summary>
    private static async Task LeaveNarrativesAsync(
        IApplicationDbContext db, IReadOnlyCollection<ScreenSubstitution> hiding, ScreenSubstitution left, ScreenSubstitution before,
        IReadOnlyCollection<Guid> narrativeIds, CancellationToken cancellationToken)
    {
        if (narrativeIds.Count == 0)
            return;
        // Whatever this caller can read: a narrative carries no visibility filter of its own, and the tenant filters stay.
        var narratives = await db.Narratives.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(n => narrativeIds.Contains(n.Id)).ToListAsync(cancellationToken);
        if (narratives.Exists(n => hiding.Any(screen => Names(screen, n))))
            throw new DomainException(HeldCode, NarrativeHeldMessage);
        // Read after the narratives, each of which the save holds as it was read: words that name a victim, typed since then in one of them or to take
        // over its lock, conflict with it.
        var takeovers = await LockTakeoverRows.ReasonsAsync(db, narrativeIds, cancellationToken);
        if (takeovers.SelectMany(r => r).Any(reason => hiding.Any(screen => screen.MatchesText(reason))))
            throw new DomainException(HeldCode, ReviewHeldMessage);
        foreach (var narrative in narratives)
            if (Names(left, narrative) || Names(before, narrative))
                narrative.MarkContentChanged();
            else
                db.TouchConcurrencyToken(narrative);
    }

    private static bool Names(ScreenSubstitution screen, Narrative narrative) =>
        screen.MatchesText(narrative.Title) || screen.MatchesText(narrative.Content);
}
