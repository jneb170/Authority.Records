using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Release.Pseudonyms;

/// <summary>
/// The incident's content version on the entries its screens list and save by their own commands: a NIBRS victim or
/// offender segment, and a person's, vehicle's or property item's entry on the report (roadmap 1.27 follow-up, the owner's
/// ruling of 7 December 2026 on #579, question 1). Such an entry has no version of its own, and its save does not move the
/// incident's. A form of one loaded while a victim's pseudonym was in force shows the entry screened (the pseudonym in
/// place of the name, no name id, free text with the victim's details replaced); withdrawing the pseudonym moves the
/// incident's version (<see cref="ScreenPseudonyms.MoveScreenedVersionsAsync"/>), so a save that sends back the version
/// its entry was read with is refused as stale (409 <c>concurrency</c>) rather than saving the screened copy over the
/// entry or unlinking the hidden person. Each entry read answers the version (<see cref="ReadAsync"/>), and each save
/// checks the one sent back (<see cref="EnsureAsync"/>).
/// <para>An arrest's person, vehicle and property entries are screened too, under the incidents the arrest is linked to
/// (<see cref="ScreenPseudonyms.IncidentsOfAsync"/>), but carry no version: no route or screen saves them today. Before one
/// does, give those saves a version a withdrawal moves (the arrest's, moved with the incident's in
/// <see cref="ScreenPseudonyms.MoveScreenedVersionsAsync"/>, or the linked incidents'), or a form loaded while a pseudonym
/// was in force could save its screened copy after the withdrawal.</para>
/// </summary>
public static class IncidentEntryVersions
{
    /// <summary>
    /// The version of the incident whose entries a read lists, or null when the record is not an incident (an arrest's or
    /// a citation's entries carry none). Read before anything the screens substitute (the pseudonyms in force), so that a
    /// pseudonym withdrawn in between leaves the entries shown in full beside the older version, which a save then finds
    /// stale, never the screened entries beside the newer one. A version in an answer is one at which the incident and
    /// the entries shown agreed, or older.
    /// </summary>
    public static async Task<Guid?> ReadAsync(
        IApplicationDbContext db, string ownerType, Guid ownerId, CancellationToken cancellationToken) =>
        ownerType == InvolvementOwnerTypes.Incident
            ? await db.Incidents.AsNoTracking()
                .Where(i => i.Id == ownerId)
                .Select(i => (Guid?)i.ContentVersion)
                .FirstOrDefaultAsync(cancellationToken)
            : null;

    /// <summary>
    /// Refuses the save of an entry made from a form read at an older version of its incident: <paramref name="expected"/>
    /// is the version the entry was read with (null, from a client that sends none, is not checked). An entry on an arrest
    /// or a citation has no incident version, so one sent for it is refused as invalid. The incident is read to decide,
    /// whatever the caller may see; a save that names one it cannot find is refused as stale. The check is made when the
    /// save is read, not in the save's own write: a withdrawal committed in the instant between them is not caught, the gap
    /// a child write already leaves beside a submission for review (roadmap 1.1).
    /// </summary>
    /// <param name="field">The request property named in a refusal for an entry that is not on an incident.</param>
    public static async Task EnsureAsync(
        IApplicationDbContext db, string ownerType, Guid ownerId, Guid? expected, string field, CancellationToken cancellationToken)
    {
        if (expected is not { } version)
            return;
        if (ownerType != InvolvementOwnerTypes.Incident)
            throw new ValidationException([new ValidationFailure(field,
                "This entry is not on an incident, so there is no incident version to check. Send none.")]);
        var current = await db.Incidents.AsNoTracking().ReadToDecide(db.Access)
            .Where(i => i.Id == ownerId)
            .Select(i => (Guid?)i.ContentVersion)
            .FirstOrDefaultAsync(cancellationToken);
        if (current != version)
            throw new RecordVersionConflictException("incident");
    }
}
