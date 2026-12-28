using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// What a list of field contacts shows and filters on (roadmap 1.17). It names nobody and quotes nothing: the people, the
/// vehicles, the legal basis and the narrative stay on the contact (D9), and so does whether it is a juvenile's, which the
/// record restrictions answer (<c>RestrictedRecords</c>), so there is one answer and none to go stale here.
/// A deleted contact keeps its row, flagged <see cref="IsDeleted"/>: those who may see deleted contacts list them, and they
/// expire on the same clock as the rest (D19).
/// </summary>
public sealed class FieldContactReadModel : IStampedReadModel
{
    public Guid Id { get; private set; }
    public long RecordNumber { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The unit the contact belongs to (roadmap 1.3), copied from the contact.</summary>
    public Guid? OwningUnitId { get; private set; }

    /// <summary>The kind, a <c>FieldContactKind</c> by name.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>An item of the agency's <c>FieldContactReason</c> list.</summary>
    public Guid? ReasonId { get; private set; }

    /// <summary>
    /// Why a motor vehicle stop was made, a code of its stop data (<c>StopDataCodes.Reasons</c>), which stands in for the reason
    /// a stop is not asked (amendment A7 a); null without stop data.
    /// </summary>
    public string? StopReason { get; private set; }

    /// <summary>The contact holds stop data, complete or not.</summary>
    public bool HasStopData { get; private set; }

    /// <summary>A stop with a search, force or an arrest, which the review queue takes by default (A7 c).</summary>
    public bool IsNotableStop { get; private set; }

    /// <summary>Whether it is a draft or submitted, a <c>FieldContactStatus</c> by name.</summary>
    public string ContactStatus { get; private set; } = string.Empty;

    public DateTime ContactedAtUtc { get; private set; }
    public short ContactedAtOffsetMinutes { get; private set; }
    public string TimeZoneId { get; private set; } = string.Empty;
    public DateTime? EndedAtUtc { get; private set; }
    public Guid? LocationId { get; private set; }

    public DateTime? SubmittedAtUtc { get; private set; }
    public DateTime? ReviewedAtUtc { get; private set; }

    public bool IsDeleted { get; private set; }
    public bool IsLocked { get; private set; }
    public Guid? LockedByUserId { get; private set; }

    public Guid CreatedBy { get; private set; }
    public Guid? ModifiedBy { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>The contact's content version when this row was copied from it, as on <see cref="IncidentReadModel.ContentVersion"/>.</summary>
    public Guid ContentVersion { get; private set; }

    private FieldContactReadModel() { } // EF

    /// <summary>
    /// The row for <paramref name="contact"/> as it stands now. This and <see cref="Refresh"/> are the one mapping from the
    /// contact to its row: the projection (<c>FieldContactReadModelSync</c>) and the read-model rebuild both use it.
    /// </summary>
    public static FieldContactReadModel From(FieldContact contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        var readModel = new FieldContactReadModel { Id = contact.Id };
        readModel.Refresh(contact);
        return readModel;
    }

    /// <summary>
    /// Copies every column from <paramref name="contact"/> as it stands, so a late or repeated event cannot put older
    /// content back.
    /// </summary>
    public void Refresh(FieldContact contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        RecordNumber = contact.RecordNumber;
        JurisdictionId = contact.JurisdictionId;
        AgencyId = contact.AgencyId;
        OwningUnitId = contact.OwningUnitId;
        Kind = contact.Kind.ToString();
        ReasonId = contact.ReasonId;
        StopReason = contact.StopData?.Reason;
        HasStopData = contact.StopData is not null;
        IsNotableStop = contact.IsNotableStop;
        ContactStatus = contact.ContactStatus.ToString();
        ContactedAtUtc = contact.ContactedAtUtc;
        ContactedAtOffsetMinutes = contact.ContactedAtOffsetMinutes;
        TimeZoneId = contact.TimeZoneId;
        EndedAtUtc = contact.EndedAtUtc;
        LocationId = contact.LocationId;
        SubmittedAtUtc = contact.SubmittedAtUtc;
        ReviewedAtUtc = contact.ReviewedAtUtc;
        IsDeleted = contact.IsDeleted;
        IsLocked = contact.IsLocked;
        LockedByUserId = contact.IsLocked ? contact.LockedByUserId : null;
        CreatedBy = contact.CreatedBy;
        ModifiedBy = RecordEdits.LastEditedBy(contact);
        CreatedAtUtc = contact.CreatedAt;
        UpdatedAtUtc = contact.ModifiedAt ?? contact.CreatedAt;
        ContentVersion = contact.ContentVersion;
    }
}
