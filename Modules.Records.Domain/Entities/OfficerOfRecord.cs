using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Domain.Entities;

/// <summary>The part an officer of record had in a record (post-MVP item 1).</summary>
public static class OfficerOfRecordRoles
{
    /// <summary>The officer who wrote, or is answerable for, an incident report or a field contact: one per record, an agency user.</summary>
    public const string Reporting = "Reporting";

    /// <summary>An officer who assisted: an agency user, or an officer of another agency named by hand.</summary>
    public const string Assisting = "Assisting";

    /// <summary>The officer who made an arrest and answers for its report: one per arrest, an agency user (PR 2).</summary>
    public const string Arresting = "Arresting";

    /// <summary>The officer who took the arrested person to jail: at most one per arrest, an agency user or an officer of another agency (PR 2).</summary>
    public const string Transporting = "Transporting";

    /// <summary>The roles an incident's officers may have.</summary>
    public static readonly IReadOnlyList<string> ForIncident = [Reporting, Assisting];

    /// <summary>The roles an arrest's officers may have.</summary>
    public static readonly IReadOnlyList<string> ForArrest = [Arresting, Transporting, Assisting];

    /// <summary>The roles a field contact's officers may have (roadmap 1.17, A6): who answers for it, and the others present.</summary>
    public static readonly IReadOnlyList<string> ForFieldContact = [Reporting, Assisting];

    /// <summary>The roles a record of <paramref name="ownerType"/> may name officers in; none for another type.</summary>
    public static IReadOnlyList<string> For(string ownerType) => ownerType switch
    {
        RestrictableRecordTypes.Incident => ForIncident,
        RestrictableRecordTypes.Arrest => ForArrest,
        RestrictableRecordTypes.FieldContact => ForFieldContact,
        _ => [],
    };

    /// <summary>
    /// The role that answers for a record of <paramref name="ownerType"/>: the incident's or field contact's reporting officer, the
    /// arrest's arresting officer. One per record, an agency user, who holds the <see cref="RecordAccessReason.OfficerOfRecord"/>
    /// grant and counts as one of the record's authors.
    /// </summary>
    public static string Answering(string ownerType) => ownerType == RestrictableRecordTypes.Arrest ? Arresting : Reporting;

    /// <summary>The role, as stored, for <paramref name="value"/> in any letter case, among an incident's roles; null when it is not one.</summary>
    public static string? Normalize(string? value) => Normalize(RestrictableRecordTypes.Incident, value);

    /// <summary>The role, as stored, for <paramref name="value"/> in any letter case, among the roles of <paramref name="ownerType"/>; null when it is not one.</summary>
    public static string? Normalize(string ownerType, string? value) =>
        For(ownerType).FirstOrDefault(r => string.Equals(r, value?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>"reporting officer", "arresting officer", "transporting officer" or "assisting officer", as prints and the audit trail say it.</summary>
    public static string Part(string role) => role switch
    {
        Reporting => "reporting officer",
        Arresting => "arresting officer",
        Transporting => "transporting officer",
        _ => "assisting officer",
    };
}

/// <summary>The record officers are named on (post-MVP item 1): an incident, an arrest (PR 2) or a field contact (roadmap 1.17, A6).</summary>
public sealed record OfficerOwner(string Type, Guid Id, Guid JurisdictionId, Guid AgencyId)
{
    public static OfficerOwner Of(Incident incident)
    {
        ArgumentNullException.ThrowIfNull(incident);
        return new(RestrictableRecordTypes.Incident, incident.Id, incident.JurisdictionId, incident.AgencyId);
    }

    public static OfficerOwner Of(Arrest arrest)
    {
        ArgumentNullException.ThrowIfNull(arrest);
        return new(RestrictableRecordTypes.Arrest, arrest.Id, arrest.JurisdictionId, arrest.AgencyId);
    }

    public static OfficerOwner Of(FieldContact contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        return new(RestrictableRecordTypes.FieldContact, contact.Id, contact.JurisdictionId, contact.AgencyId);
    }
}

/// <summary>
/// An officer named on a record (post-MVP item 1, the Patrol review's P3 and the Records Administrator review's H3): the
/// reporting officer of an incident and its assisting officers; the arresting, transporting and assisting officers of an
/// arrest (PR 2). Kept beside the record, as its charges are, and saved with
/// it: a change is a change to what the report says (the review freeze covers it), and the record raises
/// <see cref="DomainEvents.OfficersOfRecordChangedDomainEvent"/> for the audit trail.
/// <para>
/// An agency user is kept with <see cref="UserId"/> and their name and badge or ID number as they were when named, so a later
/// rename or badge change does not rewrite the report. An officer of another agency (an assisting officer only) has no user:
/// their name, agency and badge as typed.
/// </para>
/// <para>
/// The reporting officer (an arrest's arresting officer) counts as one of the record's authors (they may not decide its
/// review, and may ask for a report to be reopened) and holds the <see cref="RecordAccessReason.OfficerOfRecord"/> grant,
/// which lets them work on it as its writer does. Transporting and assisting officers are named only: no grant, no authorship.
/// </para>
/// </summary>
public sealed class OfficerOfRecord : IMultiTenant, IAgencyOwned
{
    public const int NameMaxLength = 120;
    public const int AgencyMaxLength = 120;

    /// <summary>The most assisting officers on one record.</summary>
    public const int MaxAssisting = 20;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The record it is on, of a type <see cref="OfficerOfRecordRoles.For"/> has roles for.</summary>
    public string OwnerType { get; private set; } = string.Empty;

    public Guid OwnerId { get; private set; }

    /// <summary>One of <see cref="OfficerOfRecordRoles"/>.</summary>
    public string Role { get; private set; } = string.Empty;

    /// <summary>The agency user named; null for an officer of another agency.</summary>
    public Guid? UserId { get; private set; }

    /// <summary>Their name as it was when named, or as typed for an officer of another agency.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Their badge or ID number when named (an agency user's from their personnel record), or null.</summary>
    public string? BadgeNumber { get; private set; }

    /// <summary>The other agency an assisting officer is from; null for one of this agency's users.</summary>
    public string? OtherAgency { get; private set; }

    /// <summary>The order the record lists its officers in, within a role, from 0.</summary>
    public int Position { get; private set; }

    public DateTime NamedAtUtc { get; private set; }
    public Guid NamedByUserId { get; private set; }

    private OfficerOfRecord() { } // EF

    private OfficerOfRecord(Guid jurisdictionId, Guid agencyId, string ownerType, Guid ownerId, string role, Guid? userId,
        string name, string? badgeNumber, string? otherAgency, int position, Guid namedByUserId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        OwnerType = ownerType;
        OwnerId = ownerId;
        Role = role;
        UserId = userId;
        Name = name;
        BadgeNumber = badgeNumber;
        OtherAgency = otherAgency;
        Position = position;
        NamedByUserId = namedByUserId;
        NamedAtUtc = nowUtc;
    }

    /// <summary>An agency user named in <paramref name="role"/> on an incident, with their name and badge as they are now.</summary>
    public static OfficerOfRecord ForUser(Incident incident, string role, Guid userId, string name, string? badgeNumber,
        int position, Guid namedByUserId, DateTime nowUtc) =>
        ForUser(OfficerOwner.Of(incident), role, userId, name, badgeNumber, position, namedByUserId, nowUtc);

    /// <summary>An agency user named in <paramref name="role"/> on <paramref name="owner"/>, with their name and badge as they are now.</summary>
    public static OfficerOfRecord ForUser(OfficerOwner owner, string role, Guid userId, string name, string? badgeNumber,
        int position, Guid namedByUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (userId == Guid.Empty)
            throw new DomainException("officers.user", "Name the officer.");
        return new OfficerOfRecord(owner.JurisdictionId, owner.AgencyId, owner.Type, owner.Id,
            RequireRole(owner.Type, role), userId, RequireName(name, shorten: true), BadgeAsKept(badgeNumber), null, position,
            namedByUserId, nowUtc);
    }

    /// <summary>An officer of another agency, assisting on an incident, by name, agency and badge as typed.</summary>
    public static OfficerOfRecord FromOtherAgency(Incident incident, string name, string otherAgency, string? badgeNumber,
        int position, Guid namedByUserId, DateTime nowUtc) =>
        FromOtherAgency(OfficerOwner.Of(incident), OfficerOfRecordRoles.Assisting, name, otherAgency, badgeNumber, position, namedByUserId, nowUtc);

    /// <summary>
    /// An officer of another agency in <paramref name="role"/> on <paramref name="owner"/> (assisting, or an arrest's
    /// transporting officer), by name, agency and badge as typed. The role that answers for the record is always an agency user.
    /// </summary>
    public static OfficerOfRecord FromOtherAgency(OfficerOwner owner, string role, string name, string otherAgency, string? badgeNumber,
        int position, Guid namedByUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var stored = RequireRole(owner.Type, role);
        if (stored == OfficerOfRecordRoles.Answering(owner.Type))
            throw new DomainException(AnsweringCode(owner.Type, "user"), $"The {OfficerOfRecordRoles.Part(stored)} is one of the agency's users.");
        var agency = Clean(otherAgency);
        if (agency is null)
            throw new DomainException("officers.other-agency", $"Say which agency the {OfficerOfRecordRoles.Part(stored)} is from.");
        if (agency.Length > AgencyMaxLength)
            throw new DomainException("officers.other-agency", $"An agency's name is at most {AgencyMaxLength} characters.");
        return new OfficerOfRecord(owner.JurisdictionId, owner.AgencyId, owner.Type, owner.Id,
            stored, null, RequireName(name), Personnel.NormalizeBadgeNumber(badgeNumber), agency,
            position, namedByUserId, nowUtc);
    }

    /// <summary>"officers.reporting.{what}" on an incident, "officers.arresting.{what}" on an arrest.</summary>
    internal static string AnsweringCode(string ownerType, string what) =>
        $"officers.{OfficerOfRecordRoles.Answering(ownerType).ToLowerInvariant()}.{what}";

    /// <summary>Moves the officer to <paramref name="position"/> in the record's list.</summary>
    public void MoveTo(int position) => Position = position;

    /// <summary>"Name (#badge)", with the other agency after it, as prints and the audit trail name the officer.</summary>
    public string Describe() => Describe(Name, BadgeNumber, OtherAgency);

    /// <summary>"Name (#badge)", with the other agency after it.</summary>
    public static string Describe(string name, string? badgeNumber, string? otherAgency) =>
        name + (badgeNumber is null ? "" : $" (#{badgeNumber})") + (otherAgency is null ? "" : $", {otherAgency}");

    private static string RequireRole(string ownerType, string role) =>
        OfficerOfRecordRoles.Normalize(ownerType, role) ?? throw new DomainException("officers.role", RoleRefusal(ownerType));

    /// <summary>The refusal of a role the record does not have.</summary>
    internal static string RoleRefusal(string ownerType) => ownerType == RestrictableRecordTypes.Arrest
        ? "An arrest's officer is its arresting officer, its transporting officer or an assisting officer."
        : "An officer is the reporting officer or an assisting officer.";

    /// <param name="shorten">For an agency user's account name, which is cut to fit rather than refused.</param>
    private static string RequireName(string name, bool shorten = false)
    {
        var cleaned = Clean(name) ?? throw new DomainException("officers.name", "Give the officer's name.");
        if (cleaned.Length > NameMaxLength)
            return shorten ? cleaned[..NameMaxLength].TrimEnd()
                : throw new DomainException("officers.name", $"An officer's name is at most {NameMaxLength} characters.");
        return cleaned;
    }

    /// <summary>
    /// An agency user's badge as their personnel record holds it, which the personnel record already checked; one that would
    /// no longer pass (a rule tightened since) is left off rather than refusing to name them.
    /// </summary>
    private static string? BadgeAsKept(string? badgeNumber)
    {
        try
        {
            return Personnel.NormalizeBadgeNumber(badgeNumber);
        }
        catch (DomainException)
        {
            return null;
        }
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var cleaned = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Any(char.IsControl))
            throw new DomainException("officers.text", "An officer's name and agency are plain text.");
        return cleaned;
    }
}
