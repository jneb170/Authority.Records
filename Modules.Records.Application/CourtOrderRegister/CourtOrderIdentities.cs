using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// What a line of a mistaken identity (<see cref="CourtOrders.ReIdentify"/>, D17) is held to: the person it takes off the record is the one on it,
/// whoever takes their place is a standing name record of somebody else, and every detail learned from the record that is on
/// another's name record was decided, with what it said before (roadmap 1.29).
/// </summary>
internal static class CourtOrderIdentities
{
    private const string PersonCode = "court-order.person";

    private const string NotStanding =
        "The name record picked for whoever takes the person's place was deleted or merged into another. Pick one that stands.";

    private const string NotAPerson = "Whoever takes the person's place on the record has to be a person. Pick a person's name record, or none.";

    /// <summary>
    /// Refuses a line whose person is not the one on the arrest or the citation, or whose substitute cannot stand in for them. The
    /// substitute is found like the person: a name record the caller cannot open is not found.
    /// </summary>
    public static async Task RequireAsync(
        IApplicationDbContext db, RecordAccess access, string disposition, string recordType, Guid recordId, Guid? personNameId,
        Guid? substituteNameId, CancellationToken cancellationToken)
    {
        if (!CourtOrders.NeedsIdentityBasis(disposition) || personNameId is not { } person)
            return;
        await CourtOrderRules.RequirePersonAsync(db, access, substituteNameId, cancellationToken);
        var people = await CourtOrderInvolvements.PersonAsync(db, access, person, cancellationToken);
        if (!await IsOnAsync(db, access, recordType, recordId, people, cancellationToken, asToldToThem: true))
            throw new DomainException(PersonCode, "The person named is not the one on this record.");
        if (substituteNameId is { } substitute && await ProblemAsync(db, access, people, substitute, cancellationToken) is { } problem)
            throw new DomainException(CourtOrders.SubstituteCode, problem);
    }

    /// <summary>
    /// What keeps the scope from being declared or confirmed: the lines whose person is no longer on the record (somebody put it right meanwhile), those
    /// whose substitute no longer stands in for the person, and the undecided details of each line. Those the caller cannot see count as well.
    /// </summary>
    public static async Task<CourtOrderIdentitiesOpen> OpenAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        var lines = order.ScopeLines.Where(l => CourtOrders.NeedsIdentityBasis(l.Disposition) && l.PersonNameId is not null).ToList();
        if (lines.Count == 0)
            return CourtOrderIdentitiesOpen.None;
        var people = await CourtOrderInvolvements.PeopleAsync(db, access, lines.Select(l => l.PersonNameId!.Value).ToList(), cancellationToken);
        var rows = await CourtOrderSourcedRows.ReadAsync(db, access, CourtOrderSourcedRows.PeopleOn(lines, id => people[id]), cancellationToken);
        var open = new Dictionary<Guid, CourtOrderIdentityOpen>();
        foreach (var line in lines)
        {
            var person = people[line.PersonNameId!.Value].ToHashSet();
            open[line.Id] = new CourtOrderIdentityOpen(
                await IsOnAsync(db, access, line.RecordType, line.RecordId, person, cancellationToken),
                line.SubstituteNameId is not { } substitute
                    || (!order.RemovesName(substitute) && await ProblemAsync(db, access, person, substitute, cancellationToken) is null),
                rows.Where(r => r.SourceId == line.RecordId).Select(r => new CourtOrderIdentityRow(r, WhatBecomesOf(line, r, person))).ToList());
        }
        return new CourtOrderIdentitiesOpen(open);
    }

    /// <summary>What the order does with a detail learned from the line's record: the wrongly named person's own go, and of any other what was decided. Null when nobody has.</summary>
    private static string? WhatBecomesOf(CourtOrderScopeLine line, CourtOrderSourcedRow row, IReadOnlySet<Guid> person) =>
        CourtOrderSourcedRows.ToDecide(line, [row], person).Any() ? CourtOrderSourcedRows.DecisionOn(line, row, person) : CourtOrders.DeleteRow;

    /// <summary>
    /// Refuses a declaration or a confirmation while a line does not say which mistake it is about, its person is not on the record, its substitute does not
    /// stand or a detail is undecided. It names no record and no person (D25).
    /// </summary>
    public static async Task RequireDecidedAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        // First, since saying it clears what was decided of the line's details.
        order.EnsureIdentitiesSaid();
        var open = await OpenAsync(db, access, order, cancellationToken);
        if (open.PersonsNotOnRecord > 0)
            throw new DomainException(PersonCode,
                "A person this scope takes off a record is not on it any more: the record names somebody else now. Change the line, or take the record out of the scope.");
        if (open.SubstitutesNotStanding > 0)
            throw new DomainException(CourtOrders.SubstituteCode,
                "Whoever takes the person's place on a record in this scope cannot: their name record was deleted, was merged into another, or is removed by this order. "
                + "Change the line and pick another, or none.");
        if (open.UndecidedRows > 0)
            throw new DomainException(CourtOrders.RowsCode, open.UndecidedRows == 1
                ? "One detail learned from a record in this scope is still undecided. Say whether it is the wrongly named person's."
                : $"{open.UndecidedRows} details learned from the records in this scope are still undecided. Say of each whether it is the wrongly named person's.");
    }

    /// <summary>
    /// Whether the person is on the arrest or the citation: as the one arrested or cited, as the one it copied then, in any role, or as who drove or owned a
    /// vehicle on it or owned an item. A record that says of nobody whom the index knows that they were arrested or cited can be anyone's, so whoever the clerk names is taken. A report or a case is
    /// asked by the entries it takes off (<see cref="CourtOrderInvolvements.ToTakeOffAsync"/>). Read to decide: the answer is the same whoever declares or confirms.
    /// </summary>
    /// <param name="asToldToThem">Counts a vehicle and an item only for a caller who may read them: for whoever names the person.</param>
    private static async Task<bool> IsOnAsync(
        IApplicationDbContext db, RecordAccess access, string recordType, Guid recordId, IReadOnlySet<Guid> people, CancellationToken cancellationToken,
        bool asToldToThem = false)
    {
        if (recordType is not (CourtOrders.ArrestRecord or CourtOrders.CitationRecord))
            return true;
        var subjects = recordType == CourtOrders.ArrestRecord
            ? (await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => a.Id == recordId).Select(a => a.NameId).ToListAsync(cancellationToken))
                .Concat(await db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(access).Where(s => s.ArrestId == recordId)
                    .Select(s => s.SourceNameId).ToListAsync(cancellationToken))
            : (await db.Citations.AsNoTracking().ReadToDecide(access).Where(c => c.Id == recordId).Select(c => c.DefendantNameId).ToListAsync(cancellationToken))
                .Concat(await db.CitationNameSnapshots.AsNoTracking().ReadToDecide(access).Where(s => s.CitationId == recordId)
                    .Select(s => s.SourceNameId).ToListAsync(cancellationToken));
        var known = subjects.OfType<Guid>().ToHashSet();
        return known.Count == 0 || known.Overlaps(people)
               || await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
                   .AnyAsync(x => x.OwnerType == recordType && x.OwnerId == recordId && people.Contains(x.NameId), cancellationToken)
               || (await CourtOrderDriversAndOwners.OnAsync(db, access, recordType, [recordId], cancellationToken, withEnded: true))
                   .Any(x => people.Contains(x.NameId) && (!asToldToThem || access.MayBeTold(x.ByVehicle)));
    }

    /// <summary>Why the name record cannot take the person's place, or null. One that is gone altogether stands no more either.</summary>
    private static async Task<string?> ProblemAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlySet<Guid> people, Guid substitute, CancellationToken cancellationToken)
    {
        if (people.Contains(substitute))
            return CourtOrders.SamePersonNote;
        var name = await db.Names.AsNoTracking().ReadToDecide(access).Where(n => n.Id == substitute)
            .Select(n => new { IsPerson = n.NameType == NameTypes.Person, Stands = !n.IsDeleted && n.MergedIntoNameId == null })
            .FirstOrDefaultAsync(cancellationToken);
        if (name is not { Stands: true })
            return NotStanding;
        return name.IsPerson ? null : NotAPerson;
    }
}

/// <param name="Decision">What becomes of it, one of <see cref="CourtOrders.RowDecisions"/>; null when nobody has decided.</param>
internal sealed record CourtOrderIdentityRow(CourtOrderSourcedRow Row, string? Decision);

/// <summary>How one line of a mistaken identity stands now.</summary>
/// <param name="IsPersonOn">False when the person is no longer the one on the arrest or the citation, nor in any role on it.</param>
/// <param name="SubstituteStands">False when the substitute was deleted, merged away, is removed by the order itself or turned out to be the person.</param>
/// <param name="Rows">Every detail learned from its record, on whichever name record.</param>
internal sealed record CourtOrderIdentityOpen(bool IsPersonOn, bool SubstituteStands, IReadOnlyList<CourtOrderIdentityRow> Rows)
{
    public int Undecided => Rows.Count(r => r.Decision is null);
}

/// <param name="Lines">Each line of a mistaken identity that names its person.</param>
internal sealed record CourtOrderIdentitiesOpen(IReadOnlyDictionary<Guid, CourtOrderIdentityOpen> Lines)
{
    public static readonly CourtOrderIdentitiesOpen None = new(new Dictionary<Guid, CourtOrderIdentityOpen>());

    public int PersonsNotOnRecord => Lines.Values.Count(l => !l.IsPersonOn);

    public int SubstitutesNotStanding => Lines.Values.Count(l => !l.SubstituteStands);

    public IReadOnlyDictionary<Guid, int> UndecidedByLine => Lines.ToDictionary(l => l.Key, l => l.Value.Undecided);

    public int UndecidedRows => Lines.Values.Sum(l => l.Undecided);

    public bool IsNothing => PersonsNotOnRecord == 0 && SubstitutesNotStanding == 0 && UndecidedRows == 0;
}
