using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Interfaces.Mapping;

/// <summary>
/// Fills the code lists that are an agency's own (roadmap 1G.0 PR 5a: its users for an officer, its units) for one agency, so
/// the crosswalk screens, an answer's check and the mapping runner all work on a list with codes in it, as with a fixed one.
/// </summary>
/// <remarks>
/// An answer is saved against who and what is current (<c>currentOnly</c>): an active user, an active unit. A message is mapped
/// against all of them: a call an officer took before they left still names them. A user or unit gone from the agency
/// altogether is not one of our codes, so its messages are held for a person.
/// </remarks>
public static class InterfaceAgencyCodes
{
    /// <summary>The code of a user or a unit: its id, as a crosswalk stores it.</summary>
    public static string CodeOf(Guid id) => id.ToString("D");

    /// <summary><paramref name="lists"/> with each agency list filled; a fixed one as it is.</summary>
    /// <param name="emailsIn">The jurisdiction of a reader who holds <c>admin.users</c>, who tells its users with no name apart by
    /// what the directory lists them as; null for any other reader. Labels are never stored: a crosswalk keeps the code.</param>
    public static async Task<IReadOnlyList<InterfaceCodeList>> FillAsync(
        IReadOnlyList<InterfaceCodeList> lists, IApplicationDbContext db, IUserDirectory users, Guid agencyId, bool currentOnly,
        CancellationToken cancellationToken, Guid? emailsIn = null)
    {
        if (lists.All(l => l.Source == InterfaceCodeSource.Fixed))
            return lists;
        var filled = new List<InterfaceCodeList>(lists.Count);
        foreach (var list in lists)
            filled.Add(list.Source switch
            {
                InterfaceCodeSource.AgencyUsers => list with { Codes = await UsersAsync(users, agencyId, currentOnly, emailsIn, cancellationToken) },
                InterfaceCodeSource.AgencyUnits => list with { Codes = await UnitsAsync(db, agencyId, currentOnly, cancellationToken) },
                _ => list,
            });
        return filled;
    }

    /// <summary>
    /// <paramref name="type"/> with the agency lists filled that a mapping of <paramref name="mappedFields"/> uses, for the runner;
    /// the type itself when it uses none. Former users and units are in the lists.
    /// </summary>
    public static async Task<InterfaceMessageType> FillAsync(
        InterfaceMessageType type, IEnumerable<string> mappedFields, IApplicationDbContext db, IUserDirectory users, Guid agencyId,
        CancellationToken cancellationToken)
    {
        var made = mappedFields.ToHashSet(StringComparer.Ordinal);
        var lists = type.Fields.Where(f => made.Contains(f.Key) && f.CodeList is { Source: not InterfaceCodeSource.Fixed })
            .Select(f => f.CodeList!).DistinctBy(l => l.Key).ToList();
        if (lists.Count == 0)
            return type;
        var filled = (await FillAsync(lists, db, users, agencyId, currentOnly: false, cancellationToken)).ToDictionary(l => l.Key, StringComparer.Ordinal);
        return type with
        {
            Fields = type.Fields
                .Select(f => f.CodeList is { } list && filled.TryGetValue(list.Key, out var with) ? f with { CodeList = with } : f)
                .ToList(),
        };
    }

    private static async Task<IReadOnlyList<InterfaceCode>> UsersAsync(
        IUserDirectory users, Guid agencyId, bool currentOnly, Guid? emailsIn, CancellationToken cancellationToken) =>
        (await users.GetAgencyUsersAsync(agencyId, cancellationToken))
            .Where(u => u.IsActive || !currentOnly)
            // A user with no name of their own is shown as that, by their email address only to who is shown emails, and
            // only one of the jurisdiction whose users that reader manages.
            .Select(u => new InterfaceCode(CodeOf(u.UserId), u.HasName || (emailsIn is { } own && u.JurisdictionId == own) ? u.DisplayName : "A user with no name"))
            // By the name shown, so a place in the list says nothing of an email that is not.
            .OrderBy(c => c.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Value, StringComparer.Ordinal)
            .ToList();

    // By the agency, whatever agency the caller works in: the worker works in none. A unit is never soft deleted or restricted.
    private static async Task<IReadOnlyList<InterfaceCode>> UnitsAsync(
        IApplicationDbContext db, Guid agencyId, bool currentOnly, CancellationToken cancellationToken) =>
        (await db.OrgUnits.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(u => u.AgencyId == agencyId && (u.IsActive || !currentOnly))
            .OrderBy(u => u.Path)
            .Select(u => new { u.Id, u.Name, u.Code })
            .ToListAsync(cancellationToken))
        .Select(u => new InterfaceCode(CodeOf(u.Id), string.IsNullOrWhiteSpace(u.Code) ? u.Name : $"{u.Name} ({u.Code})"))
        .ToList();
}
