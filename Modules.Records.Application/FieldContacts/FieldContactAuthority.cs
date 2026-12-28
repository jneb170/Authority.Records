using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts;

/// <summary>
/// Whose field contact it is to change now (roadmap 1.17, D8, D10, A5), asked by every write after the request's own
/// permission. A contact is its author's and its reporting officer's until it is reviewed; a holder of
/// <see cref="Permissions.FieldContactReview"/>, at a scope that covers it, also changes a draft, and is the only one who
/// changes it after the review, saying why. Each refusal is about a contact the caller can see, so it may say what it is.
/// A view's <see cref="Steps"/> asks the same refusals, so a screen never offers what the write would refuse.
/// </summary>
internal sealed class FieldContactAuthority
{
    private readonly FieldContact _contact;
    private readonly bool _reviewer;
    private readonly bool _submittedByCaller;

    private FieldContactAuthority(FieldContact contact, bool own, bool reviewer, Guid userId)
    {
        _contact = contact;
        IsOwn = own;
        _reviewer = reviewer;
        _submittedByCaller = userId != Guid.Empty && contact.SubmittedByUserId == userId;
    }

    /// <summary>The caller recorded the contact, or is its reporting officer.</summary>
    public bool IsOwn { get; }

    private bool IsReviewed => _contact.ReviewedAtUtc is not null;

    public static async Task<FieldContactAuthority> OfAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid userId, FieldContact contact, CancellationToken cancellationToken)
    {
        var own = contact.IsAuthor(userId) || (userId != Guid.Empty && await db.OfficersOfRecord.AsNoTracking().AnyAsync(o =>
            o.OwnerType == RestrictableRecordTypes.FieldContact && o.OwnerId == contact.Id
            && o.Role == OfficerOfRecordRoles.Reporting && o.UserId == userId, cancellationToken));
        var reviewer = await RecordScopeCheck.HoldsForAsync(
            db, currentUser, Permissions.FieldContactReview, RecordTarget.FieldContact(contact.Id), cancellationToken);
        return new FieldContactAuthority(contact, own, reviewer, userId);
    }

    /// <summary>Whether the caller may change what the contact says, and with the reason that takes (D10).</summary>
    public void EnsureMayChange(string? reason) => Ensure(ChangeRefusal(HasText(reason)));

    private Exception? ChangeRefusal(bool reasonGiven)
    {
        if (IsReviewed)
            return ReviewerOnly("This contact is reviewed, so only a reviewer changes it.")
                ?? ReasonFor(reasonGiven, "Say why the contact is changed after its review.");
        if (IsOwn)
            return null;
        return ReviewerOnly("Only the officer whose contact this is, or a reviewer, changes it.")
            ?? (_contact.ContactStatus == FieldContactStatus.Submitted
                ? new DomainException(FieldContact.StatusCode,
                    "This contact is its officer's to change until it is reviewed. Return it to them, or mark it reviewed first.")
                : null);
    }

    /// <summary>A draft is submitted by the officer whose contact it is, or by a reviewer.</summary>
    public void EnsureMaySubmit() => Ensure(SubmitRefusal());

    private Exception? SubmitRefusal() =>
        IsOwn ? null : ReviewerOnly("Only the officer whose contact this is, or a reviewer, submits it.");

    /// <summary>
    /// Whether the caller may mark the contact reviewed (D11). The agency's rule that someone else than a report's author
    /// approves it holds here too, so that one person never makes a contact and passes it: not the officer whose contact it is,
    /// nor whoever submitted it for them. A reviewer who changed the draft may, once its officer has submitted it and so
    /// answered for what it says.
    /// </summary>
    public void EnsureMayMarkReviewed(AgencySettings settings) => Ensure(ReviewRefusal(settings));

    private Exception? ReviewRefusal(AgencySettings settings) =>
        (IsOwn || _submittedByCaller) && SeparationRules.IsOn(SeparationRules.AuthorApprover, settings)
            ? new DomainException(FieldContactReviewHandlers.OwnContactCode, IsOwn
                ? "This is your own contact, so another reviewer marks it reviewed."
                : "You submitted this contact, so another reviewer marks it reviewed.")
            : null;

    /// <summary>
    /// Another reporting officer is a reviewer's to name (D3): whoever they name can then change the contact as its officer.
    /// Not while the contact is submitted and not reviewed: a reviewer who is its officer could change what it says, hand it to
    /// someone else and then mark their own words reviewed (D11). Returned first, the officer who submits it answers for it.
    /// </summary>
    public void EnsureMayNameReportingOfficer() => Ensure(ReportingOfficerRefusal());

    private Exception? ReportingOfficerRefusal() =>
        ReviewerOnly("Only a reviewer changes a contact's reporting officer.")
        ?? (_contact.ContactStatus == FieldContactStatus.Submitted && !IsReviewed
            ? new DomainException(FieldContact.StatusCode,
                "This contact is submitted, so its reporting officer stays until it is reviewed. Return it first to name another.")
            : null);

    /// <summary>
    /// Whether the caller may tie the contact to a record of <paramref name="recordType"/>, or take that tie away (D8): the
    /// officer whose contact it is, freely on their draft, and with a citation or an arrest until the review (the paperwork a
    /// stop leads to is often written after it, A5). Anyone else, and any other link, takes a reviewer and a reason.
    /// </summary>
    public void EnsureMayLink(string recordType, string? reason) => Ensure(LinkRefusal(recordType, HasText(reason)));

    private Exception? LinkRefusal(string recordType, bool reasonGiven)
    {
        var late = _contact.ContactStatus == FieldContactStatus.Submitted;
        if (IsOwn && !IsReviewed && (!late || recordType is InvolvementOwnerTypes.Citation or InvolvementOwnerTypes.Arrest))
            return null;
        return ReviewerOnly(!IsOwn ? "Only the officer whose contact this is, or a reviewer, changes what it is linked to."
                : IsReviewed ? "This contact is reviewed, so only a reviewer changes what it is linked to."
                : "This contact is submitted, so only a reviewer changes the incidents it is linked to.")
            ?? ReasonFor(reasonGiven, "Say why the contact's links are changed.");
    }

    /// <summary>
    /// What the caller may do with the contact as it stands, for a screen: the answers above, with the permission each request
    /// needs at a scope that covers the contact, and the status it applies to. A step can still be refused for what it sends, or
    /// for the lock.
    /// </summary>
    /// <param name="mayWrite">The caller holds <c>fieldcontact.write</c> at a scope that covers the contact.</param>
    /// <param name="mayDelete">The same of <c>fieldcontact.delete</c>.</param>
    public FieldContactStepsDto Steps(AgencySettings settings, bool mayWrite, bool mayDelete)
    {
        if (_contact.IsDeleted)
            return new FieldContactStepsDto { Restore = mayDelete };
        FieldContactStepDto Step(Func<bool, Exception?> refusal) => new(
            mayWrite && refusal(true) is null, mayWrite && refusal(true) is null && refusal(false) is not null);

        var change = Step(ChangeRefusal);
        var submitted = _contact.ContactStatus == FieldContactStatus.Submitted;
        return new FieldContactStepsDto
        {
            Change = change,
            NameReportingOfficer = change.Allowed && ReportingOfficerRefusal() is null,
            Submit = !submitted && mayWrite && SubmitRefusal() is null,
            Review = submitted && !IsReviewed && _reviewer && ReviewRefusal(settings) is null,
            Return = submitted && _reviewer,
            LinkIncident = Step(given => LinkRefusal(InvolvementOwnerTypes.Incident, given)),
            LinkCitationOrArrest = Step(given => LinkRefusal(InvolvementOwnerTypes.Citation, given)),
            Delete = mayDelete,
        };
    }

    /// <summary>
    /// Whether the caller could do anything with the contact's lock: change it, link it or review it. Nobody else takes it, so
    /// a colleague with <c>fieldcontact.write</c> cannot keep an officer out of their own contact.
    /// </summary>
    /// <param name="mayWrite">The caller holds <c>fieldcontact.write</c> at a scope that covers the contact.</param>
    public void EnsureMayLock(bool mayWrite)
    {
        if (!_reviewer && !(IsOwn && !IsReviewed && mayWrite))
            throw new UnauthorizedAccessException(IsOwn && IsReviewed
                ? "This contact is reviewed, so only a reviewer opens it to change it."
                : "Only the officer whose contact this is, or a reviewer, opens it to change it.");
    }

    /// <summary><see cref="EnsureMayLock"/> for the user asking, as the lock's acquisition and its takeover both ask it.</summary>
    public static async Task EnsureMayLockAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid userId, FieldContact contact, CancellationToken cancellationToken)
    {
        var authority = await OfAsync(db, currentUser, userId, contact, cancellationToken);
        authority.EnsureMayLock(await RecordScopeCheck.HoldsForAsync(
            db, currentUser, Permissions.FieldContactWrite, RecordTarget.FieldContact(contact.Id), cancellationToken));
    }

    private Exception? ReviewerOnly(string refusal) => _reviewer ? null : new UnauthorizedAccessException(refusal);

    private static Exception? ReasonFor(bool given, string refusal) =>
        given ? null : new DomainException(FieldContact.ReasonRequiredCode, refusal);

    private static bool HasText(string? reason) => !string.IsNullOrWhiteSpace(reason);

    private static void Ensure(Exception? refusal)
    {
        if (refusal is not null)
            throw refusal;
    }
}
