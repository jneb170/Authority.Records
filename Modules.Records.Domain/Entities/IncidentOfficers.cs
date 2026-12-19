using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One officer a save asks for on a record (post-MVP item 1): an agency user by <see cref="UserId"/>, or an officer of
/// another agency by <see cref="Name"/>, <see cref="OtherAgency"/> and <see cref="BadgeNumber"/>.
/// </summary>
public sealed record OfficerChoice(string Role, Guid? UserId, string? Name = null, string? OtherAgency = null, string? BadgeNumber = null);

/// <summary>An agency user as they are now, to be named: their account's name and their badge in the agency.</summary>
public sealed record OfficerIdentity(string Name, string? BadgeNumber);

/// <summary>What <see cref="IncidentOfficers.Apply"/> changed: the rows to add and remove, and the audit wording (null: no change).</summary>
public sealed record OfficerChanges(IReadOnlyList<OfficerOfRecord> Added, IReadOnlyList<OfficerOfRecord> Removed, string? Description)
{
    public bool Any => Description is not null;
}

/// <summary>
/// The rules for an incident's officers of record (post-MVP item 1). One reporting officer, an agency user; once named, the
/// report always has one (it can be replaced, not removed). Up to <see cref="OfficerOfRecord.MaxAssisting"/> assisting
/// officers, agency users or officers of another agency. Each agency user once. An officer kept from before keeps the name
/// and badge they were named with; only a newly named one is copied from their account and personnel record now.
/// </summary>
public static class IncidentOfficers
{
    /// <summary>
    /// The changes that make <paramref name="current"/> the officers <paramref name="desired"/> lists, in its order.
    /// <paramref name="identities"/> holds each newly named agency user's name and badge; one missing is refused.
    /// </summary>
    public static OfficerChanges Apply(
        Incident incident,
        IReadOnlyCollection<OfficerOfRecord> current,
        IReadOnlyList<OfficerChoice> desired,
        IReadOnlyDictionary<Guid, OfficerIdentity> identities,
        Guid byUserId,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(incident);
        var choices = desired.Select(Normalized).ToList();

        var reporting = choices.Where(c => c.Role == OfficerOfRecordRoles.Reporting).ToList();
        if (reporting.Count > 1)
            throw new DomainException("officers.reporting.one", "A report has one reporting officer.");
        if (reporting.Count == 1 && reporting[0].UserId is null)
            throw new DomainException("officers.reporting.user", "The reporting officer is one of the agency's users.");
        var currentReporting = current.FirstOrDefault(o => o.Role == OfficerOfRecordRoles.Reporting);
        if (reporting.Count == 0 && currentReporting is not null)
            throw new DomainException("officers.reporting.required",
                $"A report keeps its reporting officer: choose who replaces {currentReporting.Name} instead.");
        if (choices.Count(c => c.Role == OfficerOfRecordRoles.Assisting) > OfficerOfRecord.MaxAssisting)
            throw new DomainException("officers.assisting.max", $"A report lists at most {OfficerOfRecord.MaxAssisting} assisting officers.");
        var repeated = choices.Where(c => c.UserId is not null).GroupBy(c => c.UserId).FirstOrDefault(g => g.Count() > 1);
        if (repeated is not null)
            throw new DomainException("officers.repeated", "Each officer is named once on a report.");

        var unmatched = current.ToList();
        var added = new List<OfficerOfRecord>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var choice in choices)
        {
            var position = positions[choice.Role] = positions.GetValueOrDefault(choice.Role, -1) + 1;
            var kept = unmatched.FirstOrDefault(o => Matches(o, choice));
            if (kept is not null)
            {
                unmatched.Remove(kept);
                kept.MoveTo(position);
                continue;
            }

            if (choice.UserId is { } userId)
            {
                if (!identities.TryGetValue(userId, out var identity))
                    throw new DomainException("officers.user.unknown", "Officers of record are the agency's users, or an officer of another agency named by hand.");
                added.Add(OfficerOfRecord.ForUser(incident, choice.Role, userId, identity.Name, identity.BadgeNumber, position, byUserId, nowUtc));
            }
            else
            {
                added.Add(OfficerOfRecord.FromOtherAgency(incident, choice.Name ?? string.Empty, choice.OtherAgency ?? string.Empty,
                    choice.BadgeNumber, position, byUserId, nowUtc));
            }
        }

        return new OfficerChanges(added, unmatched, Describe(added, unmatched));
    }

    private static OfficerChoice Normalized(OfficerChoice choice)
    {
        var role = OfficerOfRecordRoles.Normalize(choice.Role)
                   ?? throw new DomainException("officers.role", "An officer is the reporting officer or an assisting officer.");
        if (choice.UserId == Guid.Empty)
            throw new DomainException("officers.user", "Name the officer.");
        if (choice.UserId is not null && (!string.IsNullOrWhiteSpace(choice.OtherAgency) || !string.IsNullOrWhiteSpace(choice.Name)))
            throw new DomainException("officers.user.typed",
                "An agency user is named by their account; type a name and agency only for an officer of another agency.");
        return choice with { Role = role };
    }

    /// <summary>The same agency user in the same part, or an officer of another agency named the same way.</summary>
    private static bool Matches(OfficerOfRecord row, OfficerChoice choice)
    {
        if (row.Role != choice.Role)
            return false;
        if (choice.UserId is { } userId)
            return row.UserId == userId;
        return row.UserId is null
               && Same(row.Name, choice.Name) && Same(row.OtherAgency, choice.OtherAgency)
               && Same(row.BadgeNumber, string.IsNullOrWhiteSpace(choice.BadgeNumber) ? null : Personnel.NormalizeBadgeNumber(choice.BadgeNumber));
    }

    private static bool Same(string? stored, string? typed) =>
        string.Equals(stored ?? string.Empty,
            string.Join(' ', (typed ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>"reporting officer A (#1) named; assisting officer B named; assisting officer C taken off", or null for none.</summary>
    private static string? Describe(IReadOnlyList<OfficerOfRecord> added, IReadOnlyList<OfficerOfRecord> removed)
    {
        if (added.Count == 0 && removed.Count == 0)
            return null;
        static string Part(OfficerOfRecord o) => o.Role == OfficerOfRecordRoles.Reporting ? "reporting officer" : "assisting officer";
        return string.Join("; ",
            added.OrderBy(o => o.Role == OfficerOfRecordRoles.Reporting ? 0 : 1).Select(o => $"{Part(o)} {o.Describe()} named")
                .Concat(removed.OrderBy(o => o.Role == OfficerOfRecordRoles.Reporting ? 0 : 1).Select(o => $"{Part(o)} {o.Describe()} taken off")));
    }
}
