using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Printing;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts;

/// <summary>
/// Which field contacts may be disposed of (roadmap 1.17, D20), asked when a disposal is proposed and asked again, of the same tables in the
/// transaction that removes them, when it is confirmed.
/// </summary>
internal static class FieldContactDisposalRules
{
    /// <summary>The disposal, while the caller answers for the agency's retention.</summary>
    public static async Task<FieldContactDisposal> FindAsync(
        IApplicationDbContext db, Guid id, CancellationToken cancellationToken, bool tracked = true)
    {
        var disposals = db.FieldContactDisposals.Where(d => d.AgencyId == db.Access.AgencyId);
        return await (tracked ? disposals : disposals.AsNoTracking()).FirstOrDefaultAsync(d => d.Id == id, cancellationToken)
            ?? throw new InvalidOperationException("Disposal not found.");
    }

    /// <summary>The caller's access, with the retention periods as the database has them now.</summary>
    public static RecordAccess AccessNow(IApplicationDbContext db, AgencySettings settings, DateTime nowUtc) =>
        db.Access.WithFieldContactCutoffs(FieldContactRules.RetentionOf(settings).At(nowUtc));

    /// <summary>Whether the agency's setting asks for a second person to confirm a disposal.</summary>
    public static bool AsksForAnotherUser(AgencySettings settings) =>
        FieldContactSettings.DisposalConfirmation(settings.Effective(ConfigurationKeys.FieldContactDisposalConfirmation))
        != FieldContactDisposalConfirmations.SameUserMayConfirm;

    /// <summary>
    /// The contacts of <paramref name="ids"/>, each of which the caller finds on their own retention queue and no court order that is still open
    /// names. Any other refuses them all: what was chosen is not what would be disposed of.
    /// </summary>
    /// <param name="access">The caller's, from <see cref="AccessNow"/>.</param>
    /// <param name="remedy">What to do about a refusal.</param>
    public static async Task<List<FieldContact>> ReadToDisposeOfAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> ids, string remedy, CancellationToken cancellationToken,
        bool tracked = false)
    {
        var expired = db.FieldContacts.ReadExpired(access).Where(c => ids.Contains(c.Id));
        var contacts = await (tracked ? expired : expired.AsNoTracking()).OrderBy(c => c.RecordNumber).ToListAsync(cancellationToken);

        // By its lines and what was set aside from it, and not only by the mark a contact carries: an order still being searched has marked none.
        var onLines = await db.CourtOrders.AsNoTracking().ReadToDecide(access).Where(o => !o.IsDeleted && CourtOrders.OpenStatuses.Contains(o.Status))
            .SelectMany(o => o.ScopeLines).Where(l => l.RecordType == CourtOrders.FieldContactRecord && ids.Contains(l.RecordId))
            .Select(l => l.RecordId).ToListAsync(cancellationToken);
        var setAside = await db.CourtOrders.AsNoTracking().ReadToDecide(access).Where(o => !o.IsDeleted && CourtOrders.OpenStatuses.Contains(o.Status))
            .SelectMany(o => o.SetAsides).Where(l => l.RecordType == CourtOrders.FieldContactRecord && ids.Contains(l.RecordId))
            .Select(l => l.RecordId).ToListAsync(cancellationToken);
        var named = onLines.Concat(setAside).ToHashSet();

        var kept = contacts.Where(c => named.Contains(c.Id)).Select(c => c.RecordNumber).ToList();
        if (kept.Count == 0 && contacts.Count == ids.Count)
            return contacts;
        // Only numbers the caller sees on their queue. What keeps one, or hides it from them, is not theirs to be told.
        throw new DomainException(FieldContactDisposal.SelectionChangedCode, kept.Count > 0
            ? $"{Named(kept)} cannot be disposed of now. {remedy}"
            : $"Some of these field contacts are not on your retention queue now. {remedy}");
    }

    /// <summary>Refuses contacts another proposal already names: whoever decides on that one decides on them.</summary>
    public static async Task EnsureNotProposedAsync(
        IApplicationDbContext db, IReadOnlyCollection<FieldContact> contacts, CancellationToken cancellationToken)
    {
        var proposed = await OpenProposalsOfAsync(db, contacts.Select(c => c.Id).ToList(), cancellationToken);
        if (proposed.Count > 0)
            throw new DomainException(FieldContactDisposal.Code,
                $"{Named(contacts.Where(c => proposed.ContainsKey(c.Id)).Select(c => c.RecordNumber).ToList())} "
                + $"{(proposed.Count == 1 ? "is" : "are")} already proposed for disposal. Confirm or withdraw that proposal first.");
    }

    /// <summary>The open disposal each of the contacts is on; one that is on none is not among them.</summary>
    public static async Task<Dictionary<Guid, Guid>> OpenProposalsOfAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> contactIds, CancellationToken cancellationToken) =>
        (await db.FieldContactDisposals.AsNoTracking().Where(d => d.Status == FieldContactDisposalStatuses.Proposed)
            .SelectMany(d => d.Lines).Where(l => contactIds.Contains(l.FieldContactId))
            .Select(l => new { l.FieldContactId, l.DisposalId }).ToListAsync(cancellationToken))
        .GroupBy(l => l.FieldContactId).ToDictionary(g => g.Key, g => g.First().DisposalId);

    /// <summary>
    /// What was typed about some of the contacts as everybody is shown it: a victim protected on a report one of them is tied to by the pseudonym,
    /// whoever reads it. What is typed about a disposal outlives the links that would tell, so it is stored like this.
    /// </summary>
    /// <returns>The words of a disposal, by the contacts it names.</returns>
    public static async Task<Func<IEnumerable<Guid>, PseudonymSubstitution>> WordsAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> contactIds, CancellationToken cancellationToken)
    {
        var incidentsOf = await PrintPseudonyms.IncidentsOfContactsAsync(db, contactIds, cancellationToken);
        List<Guid?> Of(IEnumerable<Guid> ids) => [.. ids.SelectMany(id => incidentsOf.GetValueOrDefault(id) ?? []).Distinct().Select(i => (Guid?)i)];
        var pseudonyms = await PrintPseudonyms.LoadAsync(db, Of(contactIds), cancellationToken);
        return ids => pseudonyms.For(Of(ids));
    }

    private static string Named(IReadOnlyList<long> numbers) => numbers.Count == 1
        ? $"Field contact {numbers[0]}"
        : $"Field contacts {string.Join(", ", numbers.Take(numbers.Count - 1))} and {numbers[^1]}";
}
