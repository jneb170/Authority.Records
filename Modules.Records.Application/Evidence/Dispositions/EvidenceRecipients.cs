using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Evidence.Dispositions;

/// <summary>Whom a return goes back to, as the name index has them now.</summary>
/// <param name="NameId">Their record: the one a merge left, where it was merged since.</param>
/// <param name="Name">Their name, as the index lists it.</param>
/// <param name="IsOrganization">Someone else takes the item for it.</param>
internal sealed record EvidenceRecipient(Guid NameId, string Name, bool IsOrganization);

/// <summary>
/// Whom a return of evidence goes back to (roadmap 1.11, D17): a person or an organization of the name index the caller can find there, by
/// default the owner the report records. A victim whose pseudonym the screens show (1.27) is found, and shown, only where the caller may see
/// the true name.
/// </summary>
internal static class EvidenceRecipients
{
    private const string NotFoundMessage = "That person or organization was not found in the name index.";

    internal const string GoneMessage = "Whom the items go back to is no longer in the name index. Restore the record, or change who they go back to.";

    /// <summary>The recipient as the caller may name them, or a refusal in the words of one that does not exist.</summary>
    /// <param name="items">What goes back to them: a duplicate record of a victim whom one of its reports hides from the caller is not found either.</param>
    public static async Task<EvidenceRecipient> RequireAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, Guid nameId, IEnumerable<EvidenceItem> items, CancellationToken cancellationToken) =>
        await FindForAsync(db, user, jurisdictionId, nameId, items, cancellationToken)
        ?? throw new ValidationException([new ValidationFailure($"Terms.{nameof(EvidenceDispositionTerms.RecipientNameId)}", NotFoundMessage)]);

    /// <summary>As <see cref="RequireAsync"/>, with null in place of the refusal.</summary>
    public static async Task<EvidenceRecipient?> FindForAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, Guid nameId, IEnumerable<EvidenceItem> items, CancellationToken cancellationToken) =>
        await FindAsync(db, user, jurisdictionId, nameId, cancellationToken) is { } found
            && (await ScreenPseudonyms.ReportsHidingPersonAsync(db, user, found.NameId, items.Select(i => (i.OwnerType, i.OwnerId)), cancellationToken)).Count == 0
        ? found : null;

    /// <summary>The recipient, by the record theirs was merged into, or null for one the caller cannot find.</summary>
    public static async Task<EvidenceRecipient?> FindAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, Guid nameId, CancellationToken cancellationToken)
    {
        // Read past the index's filter, which hides more than this list does; who may be told is decided on the record asked for and on the
        // one it was merged into.
        if (!db.Access.CanReadNames || await ActiveNames.FindAsync(db, nameId, jurisdictionId, cancellationToken, keptOnRecord: true) is not { } name)
            return null;
        Guid[] both = [nameId, name.Id];
        if (!(await ToldAsync(db, user, jurisdictionId, both, cancellationToken)).IsSupersetOf(both) || await IsHiddenAsync(db, user, jurisdictionId, name.Id, cancellationToken))
            return null;
        return new EvidenceRecipient(name.Id, Display(name), name.NameType == NameTypes.Business);
    }

    /// <summary>
    /// The one owner recorded for all of <paramref name="items"/> on the reports they were taken in from, or null: none recorded, more than one,
    /// or one the caller would not find, which reads the same.
    /// </summary>
    public static async Task<Guid?> OwnerOnReportsAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid agencyId, Guid jurisdictionId, IReadOnlyCollection<EvidenceItem> items,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0 || !db.Access.CanReadProperty)
            return null;
        var reports = items.Select(i => (i.OwnerType, i.OwnerId)).Distinct().ToList();
        var visible = await EvidenceItemViews.VisibleReportsAsync(db, reports, cancellationToken);
        if (reports.Any(r => !visible.Contains(r.OwnerId)))
            return null;
        var (reportIds, propertyIds) = (reports.Select(r => r.OwnerId).ToList(), items.Select(i => i.PropertyItemId).Distinct().ToList());
        var owners = (await db.PropertyInvolvements.AsNoTracking()
                .Where(p => p.AgencyId == agencyId && reportIds.Contains(p.OwnerId) && propertyIds.Contains(p.PropertyItemId))
                .Select(p => new { p.OwnerId, p.PropertyItemId, p.OwnerNameId })
                .ToListAsync(cancellationToken))
            .ToLookup(p => (p.OwnerId, p.PropertyItemId), p => p.OwnerNameId);
        // An entry with no owner on any of them says that nobody recorded who that one goes back to.
        var named = items.SelectMany(i => owners[(i.OwnerId, i.PropertyItemId)].DefaultIfEmpty()).Distinct().ToList();
        // The reports show a victim's pseudonym for their duplicate record too.
        return named is [{ } owner] && (await ScreenPseudonyms.ReportsHidingPersonAsync(db, user, owner, reports, cancellationToken)).Count == 0
            ? (await FindAsync(db, user, jurisdictionId, owner, cancellationToken))?.NameId
            : null;
    }

    /// <summary>
    /// Whether the recipient is out of the caller's sight: they read no names, may not see this one, or the screens hide the victim it is. One
    /// deleted from the index is not: the request itself says who they were.
    /// </summary>
    public static async Task<bool> IsUnseenAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, Guid nameId, CancellationToken cancellationToken) =>
        (await UnseenAsync(db, user, jurisdictionId, [nameId], cancellationToken)).Contains(nameId);

    /// <summary>Which of <paramref name="nameIds"/> are out of the caller's sight, as <see cref="IsUnseenAsync"/> says of one.</summary>
    public static async Task<IReadOnlySet<Guid>> UnseenAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        if (nameIds.Count == 0)
            return new HashSet<Guid>();
        if (!db.Access.CanReadNames)
            return nameIds.ToHashSet();
        var told = await ToldAsync(db, user, jurisdictionId, nameIds, cancellationToken);
        var unseen = nameIds.Except(told).ToHashSet();
        foreach (var id in told)
            if (await IsHiddenAsync(db, user, jurisdictionId, id, cancellationToken))
                unseen.Add(id);
        return unseen;
    }

    /// <summary>
    /// Which of <paramref name="nameIds"/> the caller may be told, a victim's pseudonym aside: those the name index shows them, and for a holder of
    /// <c>evidence.custody</c> also somebody it hides because each of their records is sensitive or internal. Whoever hands an item over has to know
    /// to whom (owner, 22 December 2026). Not somebody on a record that is a juvenile's, sealed or otherwise under a court's order and closed
    /// to them. A deleted name keeps who may see it.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> ToldAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var ids = nameIds.Distinct().ToList();
        // The visibility filter alone decides here.
        var told = await db.Names.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && ids.Contains(n.Id))
            .Select(n => n.Id)
            .ToHashSetAsync(cancellationToken);
        var rest = ids.Except(told).ToList();
        if (rest.Count == 0 || !user.HasPermission(Permissions.EvidenceCustody))
            return told;

        const RecordRestrictions kept = RecordRestrictions.Juvenile | RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder | RecordRestrictions.Nondisclosed;
        var closing = (int)kept & db.Access.NameClosingRestrictions;
        var closed = await db.JuvenileOnlyNameRecords
            .Where(j => rest.Contains(j.NameId) && db.RestrictedRecords.Any(r => r.RecordId == j.RecordId && (r.Restrictions & closing) != 0))
            .Select(j => j.NameId).Distinct().ToListAsync(cancellationToken);
        told.UnionWith(await db.Names.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility]).AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && rest.Contains(n.Id) && !closed.Contains(n.Id)
                // A record of a name can be held for an order itself. Any other mark it has of its own is among the rows above.
                && !db.RestrictedRecords.Any(r => r.RecordId == n.Id && (r.Restrictions & (int)RecordRestrictions.HeldForCourtOrder) != 0))
            .Select(n => n.Id)
            .ToListAsync(cancellationToken));
        return told;
    }

    /// <summary>
    /// Which of <paramref name="requestIds"/> give, or in an earlier version gave, their items back to someone out of the caller's sight, or have or
    /// had an item from a report sealed to them. What was typed on those (a reason, a note, a condition) may name that person, or say what that
    /// item is, so it is withheld whole.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> RequestsWithUnseenAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, IReadOnlyCollection<Guid> requestIds, CancellationToken cancellationToken)
    {
        if (requestIds.Count == 0)
            return new HashSet<Guid>();
        var agencyId = db.Access.AgencyId;
        var named = (await db.EvidenceDispositionRequests.AsNoTracking()
                .Where(r => r.AgencyId == agencyId && requestIds.Contains(r.Id))
                .SelectMany(r => r.TermsVersions, (r, t) => new { r.Id, r.RecipientNameId, Named = t.RecipientNameId })
                // Of the versions too where the request itself names nobody: a court order that removes the recipient's name record empties the
                // request's pointer and leaves an earlier version's, to somebody else, as it is (roadmap 1.20 PR 4d-2).
                .Where(r => r.RecipientNameId != null || r.Named != null)
                .ToListAsync(cancellationToken))
            .SelectMany(r => new[] { (r.Id, Name: r.RecipientNameId), (r.Id, Name: r.Named) })
            .Where(r => r.Name is not null).Select(r => (r.Id, Name: r.Name!.Value)).Distinct().ToList();
        var survivors = await SurvivorsAsync(db, jurisdictionId, named.Select(r => r.Name).ToList(), cancellationToken);
        var unseen = await UnseenAsync(db, user, jurisdictionId, survivors.Values.Distinct().ToList(), cancellationToken);
        var withheld = named.Where(r => unseen.Contains(survivors[r.Name])).Select(r => r.Id).ToHashSet();
        withheld.UnionWith(await WithSealedItemAsync(db, agencyId, requestIds, cancellationToken));
        return withheld;
    }

    /// <summary>
    /// Which of <paramref name="requestIds"/> have, or had, an item from a report sealed to the caller: what was typed on one, or as it was
    /// carried out, and whom it gives its items to, may then be about that item (roadmap 1.20), whoever is named.
    /// </summary>
    /// <param name="forPaper">For a paper that is read outside the agency: an item from a sealed report whoever prints it, a custodian of records too (3.3 B9).</param>
    public static async Task<IReadOnlySet<Guid>> WithSealedItemAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Guid> requestIds, CancellationToken cancellationToken, bool forPaper = false)
    {
        if (requestIds.Count == 0)
            return new HashSet<Guid>();
        var sealedToThem = (forPaper ? EvidenceItemRules.OfSealedReports(db, agencyId) : EvidenceItemRules.SealedToCaller(db, agencyId)).Select(i => i.Id);
        return await db.EvidenceDispositionItems.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && requestIds.Contains(i.EvidenceDispositionRequestId) && sealedToThem.Contains(i.EvidenceItemId))
            .Select(i => i.EvidenceDispositionRequestId).ToHashSetAsync(cancellationToken);
    }

    /// <summary>
    /// Whom the item of a chain went back to (D17), by the name record its request has now, and whether the caller may see them. It goes back
    /// once, so one answer does for the chain.
    /// </summary>
    /// <returns>That person, null when it went back to nobody or nobody can be found; whether they are hidden from the caller; and whether what was
    /// typed of the return is, as anyone its request ever named is.</returns>
    public static async Task<(Guid? Recipient, bool IsHidden, bool AreWordsHidden)> OfChainAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid agencyId, IReadOnlyList<EvidenceCustodyEvent> events, CancellationToken cancellationToken)
    {
        if (events.FirstOrDefault(e => e.Kind == EvidenceCustodyKind.ReleasedToOwner)?.DispositionRequestId is not { } requestId)
            return (null, false, false);
        var recipient = await db.EvidenceDispositionRequests.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && r.Id == requestId)
            .Select(r => new { r.JurisdictionId, r.RecipientNameId })
            .FirstOrDefaultAsync(cancellationToken);
        if (recipient is null)
            return (null, true, true);
        // A court order removed their name record (roadmap 1.20 PR 4d-2): nobody is left to be out of the caller's sight. What was typed was read
        // for that order, and reads as it was left; an earlier version may still name somebody else.
        if (recipient.RecipientNameId is not { } nameId)
            return (null, false, (await RequestsWithUnseenAsync(db, user, recipient.JurisdictionId, [requestId], cancellationToken)).Count > 0);
        // By the record it was merged into, as for the words, should the request not have followed a merge.
        var person = (await SurvivorsAsync(db, recipient.JurisdictionId, [nameId], cancellationToken))[nameId];
        return await IsUnseenAsync(db, user, recipient.JurisdictionId, person, cancellationToken)
            ? (person, true, true)
            : (person, false, (await RequestsWithUnseenAsync(db, user, recipient.JurisdictionId, [requestId], cancellationToken)).Count > 0);
    }

    /// <summary>
    /// Records on the request's audit row that the true names of victims with a pseudonym among <paramref name="shown"/> were shown (1.27): by their own
    /// record, or by a duplicate that a report hides from others (<see cref="IsHiddenAsync"/>).
    /// </summary>
    public static async Task RecordShownAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, IReadOnlyCollection<Guid> shown, CancellationToken cancellationToken)
    {
        if (shown.Count == 0)
            return;
        var victims = await ScreenPseudonyms.PeopleAsync(db, user, shown, cancellationToken);
        foreach (var nameId in shown.Where(id => !victims.ContainsKey(id)))
            await ScreenPseudonyms.RecordPersonShownAsync(db, user, nameId, await ReportsGivenBackAsync(db, jurisdictionId, nameId, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// The record each of <paramref name="nameIds"/> was merged into, at the end of the chain, or itself. Read past the caller's sight, to decide
    /// with (<see cref="UnseenAsync"/>).
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, Guid>> SurvivorsAsync(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var survivors = nameIds.Distinct().ToDictionary(id => id, id => id);
        for (var link = 0; link < ActiveNames.MaxChain && survivors.Count > 0; link++)
        {
            var at = survivors.Values.Distinct().ToList();
            var merged = await db.Names.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility]).AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && at.Contains(n.Id) && n.MergedIntoNameId != null)
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value })
                .ToDictionaryAsync(n => n.Id, n => n.Into, cancellationToken);
            if (merged.Count == 0)
                break;
            foreach (var (id, survivor) in survivors.ToList())
                if (merged.TryGetValue(survivor, out var into))
                    survivors[id] = into;
        }
        return survivors;
    }

    /// <summary>
    /// The requests of the caller's agency to give evidence back to <paramref name="nameId"/>, open or closed, with an item they see; null for
    /// someone who does not work on such requests, who is never told that there are any. Not one with an item from a report sealed to them: the
    /// request does not say whom that one goes back to, so neither does the name.
    /// </summary>
    public static IQueryable<EvidenceDispositionRequest>? RequestsTo(IApplicationDbContext db, ICurrentUserContext user, Guid nameId)
    {
        var agencyId = db.Access.AgencyId;
        if (agencyId == Guid.Empty || !user.HasPermission(Permissions.EvidenceRead)
            || !(user.HasPermission(Permissions.EvidenceCustody) || user.HasPermission(Permissions.EvidenceApproveDisposition)))
            return null;
        var visible = EvidenceItemRules.Visible(db, agencyId).Select(i => i.Id);
        var sealedToThem = EvidenceItemRules.SealedToCaller(db, agencyId).Select(i => i.Id);
        return db.EvidenceDispositionRequests.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && r.RecipientNameId == nameId && r.Items.Any(i => visible.Contains(i.EvidenceItemId))
                && !r.Items.Any(i => sealedToThem.Contains(i.EvidenceItemId)));
    }

    /// <summary>The records merged into <paramref name="nameId"/>, at any link of the chain, read past the caller's sight.</summary>
    public static async Task<IReadOnlySet<Guid>> MergedIntoAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid nameId, CancellationToken cancellationToken)
    {
        var all = new HashSet<Guid>();
        var into = new List<Guid> { nameId };
        for (var link = 0; link < ActiveNames.MaxChain && into.Count > 0; link++)
        {
            var next = await db.Names.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility]).AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId != null && into.Contains(n.MergedIntoNameId.Value))
                .Select(n => n.Id)
                .ToListAsync(cancellationToken);
            into = next.Where(all.Add).ToList();
        }
        return all;
    }

    /// <summary>
    /// The screens show them to this caller by a pseudonym: on whichever incident the victim has it; or, for a duplicate of the victim's record, on a
    /// report an item came from that a request of the agency gives, or in an earlier version gave, back to it.
    /// </summary>
    private static async Task<bool> IsHiddenAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, Guid nameId, CancellationToken cancellationToken)
    {
        if (await ScreenPseudonyms.ForNameAsync(db, user, nameId, cancellationToken) is { Hide: true })
            return true;
        return (await ScreenPseudonyms.ReportsHidingPersonAsync(db, user, nameId, await ReportsGivenBackAsync(db, jurisdictionId, nameId, cancellationToken), cancellationToken)).Count > 0;
    }

    /// <summary>
    /// The reports the items came from that a request of the agency gives, or in an earlier version gave, back to this name record or to one merged
    /// into it since: an earlier version keeps the record it was written with.
    /// </summary>
    private static async Task<IReadOnlyList<(string OwnerType, Guid OwnerId)>> ReportsGivenBackAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid nameId, CancellationToken cancellationToken)
    {
        var agencyId = db.Access.AgencyId;
        Guid[] records = [nameId, .. await MergedIntoAsync(db, jurisdictionId, nameId, cancellationToken)];
        var given = db.EvidenceDispositionRequests
            .Where(r => r.AgencyId == agencyId && ((r.RecipientNameId != null && records.Contains(r.RecipientNameId.Value))
                || r.TermsVersions.Any(t => t.RecipientNameId != null && records.Contains(t.RecipientNameId.Value))))
            .SelectMany(r => r.Items, (_, i) => i.EvidenceItemId);
        var reports = await db.EvidenceItems.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && given.Contains(i.Id))
            .Select(i => new { i.OwnerType, i.OwnerId }).Distinct().ToListAsync(cancellationToken);
        return reports.Select(r => (r.OwnerType, r.OwnerId)).ToList();
    }

    /// <summary>As the name index lists them: last name first.</summary>
    internal static string Display(Name name) =>
        name.NameType == NameTypes.Business || string.IsNullOrWhiteSpace($"{name.FirstName}{name.MiddleName}")
            ? name.LastOrBusinessName.Trim()
            : $"{name.LastOrBusinessName.Trim()}, {string.Join(' ', new[] { name.FirstName, name.MiddleName }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()))}";
}
