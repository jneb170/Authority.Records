using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A person or organization in the name index who plays a part for an organization (roadmap 1.13, D11): its owner, a
/// manager, a key holder, an emergency contact, its registered agent, its alarm company. A row of the organization's
/// repeating detail, as an employer row is a person's, with the dates the part was held, an after-hours phone when it
/// differs from the contact's own, and the date someone last confirmed it (D13).
/// <para>
/// The contact is a second name, so the row is read only through the organization's people view
/// (<c>GetOrganizationPeopleQuery</c>), which filters, screens and audits that name, never through the organization's
/// profile (A3). Who recorded it is shown only to the agency that recorded it (D15), which the row keeps for that.
/// </para>
/// </summary>
public sealed class NameOrganizationContact : NameProfileItem
{
    /// <summary>The widest after-hours phone, as the name's own phones.</summary>
    public const int PhoneMaxLength = 30;

    /// <summary>The contact's own entry in the name index: a person or an organization, never the organization itself.</summary>
    public Guid ContactNameId { get; private set; }

    /// <summary>One of <see cref="OrganizationContactRoles"/>.</summary>
    public string RoleCode { get; private set; } = string.Empty;

    public DateTime? FromDate { get; private set; }
    public DateTime? ToDate { get; private set; }

    /// <summary>The number to call the contact on in this part (after hours), when it differs from their own.</summary>
    public string? Phone { get; private set; }

    /// <summary>The day someone last confirmed the contact still holds the part (D13); null when never reviewed.</summary>
    public DateOnly? ReviewedOn { get; private set; }

    /// <summary>The agency of the user who recorded the row: only it is shown who that was (D15).</summary>
    public Guid RecordedByAgencyId { get; private set; }

    public override string Kind => NameProfileItemKinds.OrganizationContact;

    private NameOrganizationContact() { } // EF Core materialization

    internal NameOrganizationContact(
        Guid nameId, Guid jurisdictionId, Guid recordedByUserId, Guid recordedByAgencyId, SourceReport? source,
        Guid contactNameId, string roleCode, DateTime? fromDate, DateTime? toDate, string? phone)
        : base(nameId, jurisdictionId, recordedByUserId, source)
    {
        RecordedByAgencyId = recordedByAgencyId;
        Set(contactNameId, roleCode, fromDate, toDate, phone);
    }

    /// <summary>True when the row is held now: not removed, and not ended before <paramref name="today"/>.</summary>
    public bool IsCurrentOn(DateOnly today) =>
        !IsRemoved && (ToDate is not { } to || DateOnly.FromDateTime(to) >= today) && (FromDate is not { } from || DateOnly.FromDateTime(from) <= today);

    /// <summary>True when the row records the same name in the same role.</summary>
    public bool IsSameAs(Guid contactNameId, string roleCode) =>
        ContactNameId == contactNameId && string.Equals(RoleCode, roleCode, StringComparison.Ordinal);

    /// <summary>
    /// A correction of the row. When it names another person the review date becomes <paramref name="today"/>: the one
    /// correcting it vouches for the new name, and the old name's review says nothing about it (D13).
    /// </summary>
    internal void Update(
        Guid contactNameId, string roleCode, DateTime? fromDate, DateTime? toDate, string? phone, SourceReport? source, DateOnly today)
    {
        var otherName = contactNameId != ContactNameId;
        Set(contactNameId, roleCode, fromDate, toDate, phone);
        if (otherName)
            ReviewedOn = today;
        TakeSource(source);
    }

    /// <summary>The contact's name was merged into, or back out of, another index entry (D14).</summary>
    internal void PointContactAt(Guid contactNameId) => ContactNameId = contactNameId;

    /// <summary>Someone confirmed the contact on <paramref name="on"/> (D13). False when it was already reviewed that day.</summary>
    internal bool MarkReviewed(DateOnly on)
    {
        if (ReviewedOn == on)
            return false;
        ReviewedOn = on;
        return true;
    }

    /// <summary>
    /// A merge kept this row once for the same contact in the same role on both records (D14): it takes the earlier start,
    /// the later end (no end, a part still held, outlasts any) and the later review of the two. Returns false when none
    /// changes.
    /// </summary>
    internal bool KeepOnceWith(NameOrganizationContact other)
    {
        var fromDate = Earlier(FromDate, other.FromDate);
        var toDate = ToDate is null || other.ToDate is null ? null : ToDate > other.ToDate ? ToDate : other.ToDate;
        var reviewedOn = Later(ReviewedOn, other.ReviewedOn);
        if (fromDate == FromDate && toDate == ToDate && reviewedOn == ReviewedOn)
            return false;
        FromDate = fromDate;
        ToDate = toDate;
        ReviewedOn = reviewedOn;
        return true;
    }

    /// <summary>An unmerge puts back the start, end and review dates a merge changed (D14).</summary>
    internal void RestoreDates(DateTime? fromDate, DateTime? toDate, DateOnly? reviewedOn)
    {
        FromDate = fromDate;
        ToDate = toDate;
        ReviewedOn = reviewedOn;
    }

    private void Set(Guid contactNameId, string roleCode, DateTime? fromDate, DateTime? toDate, string? phone)
    {
        if (contactNameId == Guid.Empty)
            throw new DomainException("name.profile.required", "Contact is required.");
        if (contactNameId == NameId)
            throw new DomainException(SelfCode, "An organization cannot be its own contact.");
        var role = OrganizationContactRoles.Find(roleCode)
            ?? throw new DomainException(UnknownRoleCode, $"'{roleCode}' is not a contact role.");
        EnsureDateRange(fromDate, toDate);
        var trimmedPhone = Optional(phone);
        if (trimmedPhone?.Length > PhoneMaxLength)
            throw new DomainException("name.profile.contact.phone", $"The phone can be at most {PhoneMaxLength} characters.");

        ContactNameId = contactNameId;
        RoleCode = role;
        FromDate = fromDate?.Date;
        ToDate = toDate?.Date;
        Phone = trimmedPhone;
    }

    private static DateTime? Earlier(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a < b ? a : b;

    private static DateOnly? Later(DateOnly? a, DateOnly? b) => a is null ? b : b is null ? a : a > b ? a : b;

    /// <summary>The refusal of a contact naming the organization itself.</summary>
    public const string SelfCode = "name.profile.contact.self";

    /// <summary>The refusal of a code that is not one of <see cref="OrganizationContactRoles"/>.</summary>
    public const string UnknownRoleCode = "name.profile.contact.role";
}
