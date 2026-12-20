using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;

namespace Modules.Records.Application.DTOs;

/// <summary>
/// When a row about an organization's people was recorded, by whom (only to the agency that recorded it, roadmap 1.13 D15),
/// and the report it came from as the reader may see it: a report of a type the reader cannot read is not named at all,
/// another agency's shows its type only, and one where the row's own person is a victim with a pseudonym in force is not
/// named to a reader who may not see the true name.
/// </summary>
public sealed record OrganizationRowProvenanceDto(
    DateTime RecordedAtUtc,
    Guid? RecordedByUserId,
    string? SourceOwnerType,
    Guid? SourceOwnerId,
    long? SourceRecordNumber,
    string? SourceNumber);

/// <summary>What a row of an organization's people is (roadmap 1.13, D15).</summary>
public static class OrganizationPersonKinds
{
    /// <summary>A contact of the organization: its own row, in a role.</summary>
    public const string Contact = "Contact";

    /// <summary>A name whose employer row names the organization.</summary>
    public const string Employee = "Employee";
}

/// <summary>
/// One person (or organization) of an organization's people (roadmap 1.13, D15): a contact in its role, or a name whose
/// employer row links the organization. The name is the one the index shows now (a contact merged into another record
/// shows as that record). Names itself in the audit row of the list that showed it.
/// </summary>
/// <param name="Kind">One of <see cref="OrganizationPersonKinds"/>.</param>
/// <param name="ContactItemId">The contact row's id, which the contact routes correct, review and remove; null for an employee.</param>
/// <param name="Role">The contact's role (an <c>OrganizationContactRoles</c> code); null for an employee.</param>
/// <param name="Occupation">An employee's occupation, as their employer row gives it.</param>
/// <param name="IsCurrent">Not ended before today in the reader's agency.</param>
/// <param name="Phone">A contact's after-hours phone, when it differs from the name's own.</param>
/// <param name="ReviewedOn">The day a contact was last confirmed (D13); null when never.</param>
/// <param name="DueForReviewSince">The day a contact became due for review under the reader's agency's setting; null when not due.</param>
public sealed record OrganizationPersonDto(
    string Kind,
    Guid? ContactItemId,
    Guid NameId,
    long RecordNumber,
    string NameType,
    string LastOrBusinessName,
    string? FirstName,
    string? MiddleName,
    string? Role,
    string? RoleLabel,
    string? Occupation,
    DateTime? FromDate,
    DateTime? ToDate,
    bool IsCurrent,
    string? Phone,
    DateOnly? ReviewedOn,
    DateOnly? DueForReviewSince,
    OrganizationRowProvenanceDto Provenance) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Name, NameId);
}

/// <summary>
/// A part the name plays for an organization, on the name's own profile (roadmap 1.13, D15): which organization, in which
/// role, when, and its review state.
/// </summary>
/// <param name="Id">The contact row's id (the organization's).</param>
/// <param name="OrganizationType">The organization's <c>OrganizationTypes</c> code; null when not recorded.</param>
public sealed record NameOrganizationRoleDto(
    Guid Id,
    Guid OrganizationNameId,
    long OrganizationRecordNumber,
    string OrganizationName,
    string? OrganizationType,
    DateOnly? OrganizationClosedOn,
    string Role,
    string RoleLabel,
    DateTime? FromDate,
    DateTime? ToDate,
    bool IsCurrent,
    string? Phone,
    DateOnly? ReviewedOn,
    DateOnly? DueForReviewSince,
    OrganizationRowProvenanceDto Provenance);

/// <summary>
/// Who to call about a place (roadmap 1.13, D16): an open organization whose current premises is the location, with its
/// current key holders and emergency contacts.
/// </summary>
/// <param name="OrganizationType">Its <c>OrganizationTypes</c> code; null when not recorded.</param>
/// <param name="Phone">The organization's own primary phone.</param>
public sealed record LocationOrganizationDto(
    Guid NameId,
    long RecordNumber,
    string Name,
    string? OrganizationType,
    string? OrganizationTypeLabel,
    string? Phone,
    IReadOnlyList<LocationOrganizationContactDto> Contacts);

/// <summary>
/// A current key holder or emergency contact of an organization at a location (D16).
/// </summary>
/// <param name="Phone">The after-hours phone the contact row gives, when it differs from the name's own.</param>
/// <param name="NamePhone">The contact name's own primary phone.</param>
/// <param name="DueForReviewSince">The day the contact became due for review under the reader's agency's setting; null when not due.</param>
public sealed record LocationOrganizationContactDto(
    Guid ContactItemId,
    Guid NameId,
    long RecordNumber,
    string NameType,
    string LastOrBusinessName,
    string? FirstName,
    string? MiddleName,
    string Role,
    string RoleLabel,
    string? Phone,
    string? NamePhone,
    DateOnly? ReviewedOn,
    DateOnly? DueForReviewSince);

/// <summary>
/// A page of the organizations at a location (D16). Names, for the audit row of the list that showed it, every organization
/// and every contact on the page.
/// </summary>
public sealed record LocationOrganizationsPage(PagedResult<LocationOrganizationDto> Page) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        Page.Items.SelectMany(o => o.Contacts.Select(c => c.NameId).Prepend(o.NameId))
            .Distinct()
            .Select(id => AuditSubject.ById(AuditSubjects.Name, id));
}
