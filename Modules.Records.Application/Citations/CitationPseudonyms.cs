using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Warrants;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Citations;

/// <summary>
/// Victim pseudonyms where a citation leaves an incident (roadmap 1.17; the owner's ruling of 24 December 2026). The citation's own screens
/// keep the true name (his ruling of 6 December), so nothing of its own is asked about, unlike an arrest's (<c>ArrestPseudonyms</c>). But a
/// field contact linked to it, or a warrant that came from it, is shown under the pseudonyms of the incidents the citation is on, and in full once it is off them,
/// so one from whom either keeps something may not take the citation off. Both requests that take a citation off an incident ask here, the
/// citation's page and the unlink; a court order that removes the incident itself asks whom the contact would name to everybody (roadmap 1.20, <c>CourtOrderVictimNames</c>).
/// </summary>
internal static class CitationPseudonyms
{
    /// <summary>The code of <see cref="ContactHeldMessage"/>, <see cref="WarrantHeldMessage"/> and <see cref="UnseenHeldMessage"/>.</summary>
    public const string HeldCode = "citation.pseudonym";

    public const string ContactHeldMessage =
        "A field contact linked to this citation, or the reason that contact's lock was taken over for, holds the name, the vehicle or a detail, such as the address, of a victim who has a pseudonym on the incident. Only a user who may see the victim's name can take the citation off it.";

    public const string WarrantHeldMessage =
        "A warrant that came from this citation, or the reason its lock was taken over for, holds the name or a detail, such as the address, of a victim who has a pseudonym on the incident. Only a user who may see the victim's name can take the citation off it.";

    /// <summary>As <see cref="ContactHeldMessage"/> or <see cref="WarrantHeldMessage"/>, for one the caller cannot see: that there is one is not theirs to learn.</summary>
    public const string UnseenHeldMessage =
        "Something linked to this citation that you cannot see could show a victim who has a pseudonym on the incident. Only a user who may see the victim's name can take the citation off it.";

    /// <summary>
    /// What taking the citation off <paramref name="incidentIds"/> asks, before the caller saves: refused for one from whom a field contact
    /// linked to it, or a warrant that came from it, keeps something under a pseudonym of one of those incidents, with nothing else that ties it there (another incident
    /// that protects the same victim is not asked about). For anybody else a form that shows a
    /// replacement is stale from here on (<see cref="FieldContactPseudonyms.LeaveIncidentsAsync"/>). Only for incidents the caller can see: the
    /// refusals say that a victim on them has a pseudonym.
    /// </summary>
    public static async Task LeaveIncidentsAsync(
        IApplicationDbContext db, ICurrentUserContext? user, Guid citationId, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        if (incidentIds.Count == 0)
            return;
        var hasWarrants = await db.Warrants.AsNoTracking().ReadToDecide(db.Access).AnyAsync(w => w.CitationId == citationId, cancellationToken);
        if (!hasWarrants && !await db.FieldContacts.AsNoTracking().ReadToDecide(db.Access)
                .AnyAsync(c => c.Links.Any(l => l.RecordType == InvolvementOwnerTypes.Citation && l.RecordId == citationId), cancellationToken))
            return;

        var caller = user ?? throw new InvalidOperationException("Who takes the citation off the incident is not known.");
        var screens = await ScreenPseudonyms.LoadAsync(db, caller, incidentIds.Cast<Guid?>(), cancellationToken);
        // With no pseudonym on them, nothing was replaced and no form is stale.
        if (screens.IsEmpty)
            return;
        if (await FieldContactPseudonyms.LeaveIncidentsAsync(
                db, screens, InvolvementOwnerTypes.Citation, citationId, incidentIds, cancellationToken) is { Count: > 0 } holding)
            throw new DomainException(HeldCode,
                await FieldContactPseudonyms.ShowsAnyAsync(db, holding, cancellationToken) ? ContactHeldMessage : UnseenHeldMessage);
        if (hasWarrants && await WarrantPseudonyms.LeaveIncidentsAsync(
                db, caller, InvolvementOwnerTypes.Citation, citationId, incidentIds, cancellationToken) is { Count: > 0 } warrants)
            throw new DomainException(HeldCode,
                await db.Warrants.AsNoTracking().WhereVisibleTo(db.Access).AnyAsync(w => warrants.Contains(w.Id), cancellationToken)
                    ? WarrantHeldMessage : UnseenHeldMessage);
    }
}
