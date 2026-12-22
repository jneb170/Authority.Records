using Modules.Records.Domain.Common;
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
/// officers, agency users or officers of another agency. Each officer once. An officer kept from before keeps the name
/// and badge they were named with; only a newly named one is copied from their account and personnel record now.
/// The rules themselves are <see cref="RecordOfficers"/>, which an arrest's officers share.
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
        DateTime nowUtc) =>
        RecordOfficers.Apply(OfficerOwner.Of(incident), current, desired, identities, byUserId, nowUtc);

    /// <summary>The rules on an incident's list alone, before anyone is looked up (<see cref="RecordOfficers.Validated"/>).</summary>
    public static IReadOnlyList<OfficerChoice> Validated(IReadOnlyList<OfficerChoice> desired) =>
        RecordOfficers.Validated(RestrictableRecordTypes.Incident, desired);
}

/// <summary>
/// The rules for a record's officers of record (post-MVP item 1), an incident's, an arrest's (PR 2) or a field contact's (roadmap
/// 1.17, A6: as an incident's). The role that answers
/// for the record (<see cref="OfficerOfRecordRoles.Answering"/>: the incident's reporting officer, the arrest's arresting
/// officer) is one agency user; once named, the record always has one (it can be replaced, not removed). An arrest has at
/// most one transporting officer, an agency user or an officer of another agency, who may also be its arresting officer.
/// Up to <see cref="OfficerOfRecord.MaxAssisting"/> assisting officers, agency users or officers of another agency, none of
/// them also named in another part. Each officer once in a part. An officer kept from before keeps the name and badge they
/// were named with; only a newly named one is copied from their account and personnel record now.
/// </summary>
public static class RecordOfficers
{
    /// <summary>
    /// The changes that make <paramref name="current"/> the officers <paramref name="desired"/> lists, in its order.
    /// <paramref name="identities"/> holds each newly named agency user's name and badge; one missing is refused.
    /// </summary>
    public static OfficerChanges Apply(
        OfficerOwner owner,
        IReadOnlyCollection<OfficerOfRecord> current,
        IReadOnlyList<OfficerChoice> desired,
        IReadOnlyDictionary<Guid, OfficerIdentity> identities,
        Guid byUserId,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var choices = Validated(owner.Type, desired);
        var answering = OfficerOfRecordRoles.Answering(owner.Type);

        var currentAnswering = current.FirstOrDefault(o => o.Role == answering);
        if (!choices.Any(c => c.Role == answering) && currentAnswering is not null)
            throw new DomainException(OfficerOfRecord.AnsweringCode(owner.Type, "required"),
                $"{Article(owner.Type)} keeps its {OfficerOfRecordRoles.Part(answering)}: choose who replaces {currentAnswering.Name} instead.");

        var unmatched = current.ToList();
        var added = new List<OfficerOfRecord>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        // The kept assisting officers in the order they were, before any moves: a new order of the same officers is a change
        // to what the record says (the print lists them in order), so it is noted and audited as one.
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
                added.Add(OfficerOfRecord.ForUser(owner, choice.Role, userId, identity.Name, identity.BadgeNumber, position, byUserId, nowUtc));
            }
            else
            {
                added.Add(OfficerOfRecord.FromOtherAgency(owner, choice.Role, choice.Name ?? string.Empty, choice.OtherAgency ?? string.Empty,
                    choice.BadgeNumber, position, byUserId, nowUtc));
            }
        }

        var reordered = !keptBefore.Where(keptAfter.Contains).SequenceEqual(keptAfter);
        return new OfficerChanges(added, unmatched, Describe(owner.Type, added, unmatched, reordered));
    }

    /// <summary>
    /// The rules on the list alone, before anyone is looked up (a caller checks them first, so a long or malformed list is
    /// refused without reading the directory): each choice's role and shape, one answering officer and an agency user, at
    /// most one transporting officer, at most <see cref="OfficerOfRecord.MaxAssisting"/> assisting officers, and each officer
    /// once in a part and an assisting officer in no other part, an agency user by their account and an officer of another
    /// agency by name, agency and badge. The choices with their roles as stored.
    /// </summary>
    public static IReadOnlyList<OfficerChoice> Validated(string ownerType, IReadOnlyList<OfficerChoice> desired)
    {
        ArgumentNullException.ThrowIfNull(desired);
        var roles = OfficerOfRecordRoles.For(ownerType);
        if (roles.Count == 0)
            throw new ArgumentException($"Officers of record are not named on a {ownerType}.", nameof(ownerType));
        var answering = OfficerOfRecordRoles.Answering(ownerType);
        var maxAssisting = $"{Article(ownerType)} lists at most {OfficerOfRecord.MaxAssisting} assisting officers.";
        if (desired.Count > OfficerOfRecord.MaxAssisting + roles.Count - 1)
            throw new DomainException("officers.assisting.max", maxAssisting);
        var choices = desired.Select(c => Normalized(ownerType, c)).ToList();

        var answeringChoices = choices.Where(c => c.Role == answering).ToList();
        if (answeringChoices.Count > 1)
            throw new DomainException(OfficerOfRecord.AnsweringCode(ownerType, "one"), $"{Article(ownerType)} has one {OfficerOfRecordRoles.Part(answering)}.");
        if (answeringChoices.Count == 1 && answeringChoices[0].UserId is null)
            throw new DomainException(OfficerOfRecord.AnsweringCode(ownerType, "user"), $"The {OfficerOfRecordRoles.Part(answering)} is one of the agency's users.");
        if (choices.Count(c => c.Role == OfficerOfRecordRoles.Transporting) > 1)
            throw new DomainException("officers.transporting.one", "An arrest has one transporting officer.");
        if (choices.Count(c => c.Role == OfficerOfRecordRoles.Assisting) > OfficerOfRecord.MaxAssisting)
            throw new DomainException("officers.assisting.max", maxAssisting);

        // Each officer once in a part; an assisting officer is not also named in another part (an arrest's arresting officer
        // may also be its transporting officer). On an incident, with its two parts, that is each officer once.
        var keyed = choices.Select(c => (c.Role, Key: Key(c))).ToList();
        var assisting = keyed.Where(k => k.Role == OfficerOfRecordRoles.Assisting).Select(k => k.Key).ToList();
        var others = keyed.Where(k => k.Role != OfficerOfRecordRoles.Assisting).Select(k => k.Key).ToHashSet(StringComparer.Ordinal);
        if (keyed.GroupBy(k => k, KeyComparer).Any(g => g.Count() > 1) || assisting.Any(others.Contains))
            throw new DomainException("officers.repeated", ownerType == RestrictableRecordTypes.Arrest
                ? "Each officer is named once in each part of an arrest, and an assisting officer is not also its arresting or transporting officer."
                : $"Each officer is named once on {Article(ownerType).ToLowerInvariant()}.");
        return choices;
    }

    private static readonly IEqualityComparer<(string Role, string Key)> KeyComparer = EqualityComparer<(string, string)>.Default;

    /// <summary>An agency user by account, an officer of another agency by name, agency and badge, in capitals.</summary>
    private static string Key(OfficerChoice c) => c.UserId is { } userId
        ? userId.ToString()
        : string.Join('\u001f', Collapsed(c.Name), Collapsed(c.OtherAgency),
            string.IsNullOrWhiteSpace(c.BadgeNumber) ? string.Empty : Personnel.NormalizeBadgeNumber(c.BadgeNumber)).ToUpperInvariant();

    /// <summary>"A report", "An arrest" or "A field contact", to start a refusal.</summary>
    private static string Article(string ownerType) => ownerType switch
    {
        RestrictableRecordTypes.Arrest => "An arrest",
        RestrictableRecordTypes.FieldContact => "A field contact",
        _ => "A report",
    };

    private static string Collapsed(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static OfficerChoice Normalized(string ownerType, OfficerChoice choice)
    {
        var role = OfficerOfRecordRoles.Normalize(ownerType, choice.Role)
                   ?? throw new DomainException("officers.role", OfficerOfRecord.RoleRefusal(ownerType));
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

    /// <summary>The order a change note and a print name the parts in: the answering officer, the transporting officer, the assisting officers.</summary>
    public static int RoleOrder(string role) => role switch
    {
        OfficerOfRecordRoles.Reporting or OfficerOfRecordRoles.Arresting => 0,
        OfficerOfRecordRoles.Transporting => 1,
        _ => 2,
    };

    /// <summary>
    /// "reporting officer A (#1) named; assisting officer B named; assisting officer C taken off; assisting officers put in
    /// a new order", or null for none.
    /// </summary>
    private static string? Describe(string ownerType, IReadOnlyList<OfficerOfRecord> added, IReadOnlyList<OfficerOfRecord> removed, bool reordered)
    {
        if (added.Count == 0 && removed.Count == 0 && !reordered)
            return null;
        return string.Join("; ",
            added.OrderBy(o => RoleOrder(o.Role)).Select(o => $"{OfficerOfRecordRoles.Part(o.Role)} {o.Describe()} named")
                .Concat(removed.OrderBy(o => RoleOrder(o.Role)).Select(o => $"{OfficerOfRecordRoles.Part(o.Role)} {o.Describe()} taken off"))
                .Concat(reordered ? ["assisting officers put in a new order"] : Array.Empty<string>()));
    }
}
