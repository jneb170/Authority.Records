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
        var choices = Validated(desired);

        var currentReporting = current.FirstOrDefault(o => o.Role == OfficerOfRecordRoles.Reporting);
        if (!choices.Any(c => c.Role == OfficerOfRecordRoles.Reporting) && currentReporting is not null)
            throw new DomainException("officers.reporting.required",
                $"A report keeps its reporting officer: choose who replaces {currentReporting.Name} instead.");

        var unmatched = current.ToList();
        var added = new List<OfficerOfRecord>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        // The kept assisting officers in the order they were, before any moves: a new order of the same officers is a change
        // to what the report says (the print lists them in order), so it is noted and audited as one.
        var keptBefore = current.Where(o => o.Role == OfficerOfRecordRoles.Assisting).OrderBy(o => o.Position).ToList();
        var keptAfter = new List<OfficerOfRecord>();
        foreach (var choice in choices)
        {
            var position = positions[choice.Role] = positions.GetValueOrDefault(choice.Role, -1) + 1;
            var kept = unmatched.FirstOrDefault(o => Matches(o, choice));
            if (kept is not null)
            {
                unmatched.Remove(kept);
                kept.MoveTo(position);
                if (kept.Role == OfficerOfRecordRoles.Assisting)
                    keptAfter.Add(kept);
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

        var reordered = !keptBefore.Where(keptAfter.Contains).SequenceEqual(keptAfter);
        return new OfficerChanges(added, unmatched, Describe(added, unmatched, reordered));
    }

    /// <summary>
    /// The rules on the list alone, before anyone is looked up (a caller checks them first, so a long or malformed list is
    /// refused without reading the directory): each choice's role and shape, one reporting officer and an agency user, at
    /// most <see cref="OfficerOfRecord.MaxAssisting"/> assisting officers, and each officer once, an agency user by their
    /// account and an officer of another agency by name, agency and badge. The choices with their roles as stored.
    /// </summary>
    public static IReadOnlyList<OfficerChoice> Validated(IReadOnlyList<OfficerChoice> desired)
    {
        ArgumentNullException.ThrowIfNull(desired);
        if (desired.Count > OfficerOfRecord.MaxAssisting + 1)
            throw new DomainException("officers.assisting.max", $"A report lists at most {OfficerOfRecord.MaxAssisting} assisting officers.");
        var choices = desired.Select(Normalized).ToList();

        var reporting = choices.Where(c => c.Role == OfficerOfRecordRoles.Reporting).ToList();
        if (reporting.Count > 1)
            throw new DomainException("officers.reporting.one", "A report has one reporting officer.");
        if (reporting.Count == 1 && reporting[0].UserId is null)
            throw new DomainException("officers.reporting.user", "The reporting officer is one of the agency's users.");
        if (choices.Count(c => c.Role == OfficerOfRecordRoles.Assisting) > OfficerOfRecord.MaxAssisting)
            throw new DomainException("officers.assisting.max", $"A report lists at most {OfficerOfRecord.MaxAssisting} assisting officers.");
        var users = choices.Where(c => c.UserId is not null).Select(c => c.UserId!.Value.ToString());
        var typed = choices.Where(c => c.UserId is null)
            .Select(c => string.Join('\u001f', Collapsed(c.Name), Collapsed(c.OtherAgency),
                string.IsNullOrWhiteSpace(c.BadgeNumber) ? string.Empty : Personnel.NormalizeBadgeNumber(c.BadgeNumber)).ToUpperInvariant());
        if (users.Concat(typed).GroupBy(k => k, StringComparer.Ordinal).Any(g => g.Count() > 1))
            throw new DomainException("officers.repeated", "Each officer is named once on a report.");
        return choices;
    }

    private static string Collapsed(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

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
        string.Equals(stored ?? string.Empty, Collapsed(typed), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// "reporting officer A (#1) named; assisting officer B named; assisting officer C taken off; assisting officers put in
    /// a new order", or null for none.
    /// </summary>
    private static string? Describe(IReadOnlyList<OfficerOfRecord> added, IReadOnlyList<OfficerOfRecord> removed, bool reordered)
    {
        if (added.Count == 0 && removed.Count == 0 && !reordered)
            return null;
        static string Part(OfficerOfRecord o) => o.Role == OfficerOfRecordRoles.Reporting ? "reporting officer" : "assisting officer";
        return string.Join("; ",
            added.OrderBy(o => o.Role == OfficerOfRecordRoles.Reporting ? 0 : 1).Select(o => $"{Part(o)} {o.Describe()} named")
                .Concat(removed.OrderBy(o => o.Role == OfficerOfRecordRoles.Reporting ? 0 : 1).Select(o => $"{Part(o)} {o.Describe()} taken off"))
                .Concat(reordered ? ["assisting officers put in a new order"] : Array.Empty<string>()));
    }
}
