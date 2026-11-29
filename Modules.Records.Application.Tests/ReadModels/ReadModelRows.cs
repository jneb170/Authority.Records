using System.Linq.Expressions;
using System.Reflection;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.ReadModels;

/// <summary>
/// Read-model rows for tests that set a row up directly, without its record: a query's test that needs a row with
/// given columns, or a test of what happens to a row no record stands behind.
///
/// <para>The application builds a row only from its record (<c>From</c> and <c>Refresh</c> on each read model, called
/// by its sync and by the rebuild), so the read models offer no other way to fill one, and these helpers set the
/// columns through reflection. They are the factories and the mutators the read models carried while projections
/// copied their events (retired 2026-11-29, <c>Documents/specs/read-model-order-safety.md</c>), with the same
/// parameters and the same effect, so the tests that used those read as before. A test of a projection or of the
/// rebuild should start from the record instead.</para>
///
/// <para>Compiled into <c>Infrastructure.IntegrationTests</c> as well (a linked file in its project).</para>
/// </summary>
public static class ReadModelRows
{
    public static IncidentReadModel Incident(
        Guid id, long recordNumber, Guid jurisdictionId, Guid agencyId,
        IncidentDetails details,
        RecordStatus status, DateTime createdAtUtc, Guid createdBy) =>
        Row.Of<IncidentReadModel>()
            .Set(r => r.Id, id)
            .Set(r => r.RecordNumber, recordNumber)
            .Set(r => r.JurisdictionId, jurisdictionId)
            .Set(r => r.AgencyId, agencyId)
            .Set(r => r.IncidentNum, details.IncidentNum)
            .Set(r => r.LocalNum, details.LocalNum)
            .Set(r => r.Description, details.Description)
            .Set(r => r.CFSNum, details.CFSNum)
            .Set(r => r.Status, status.ToString())
            .Set(r => r.CreatedBy, createdBy)
            .Set(r => r.CreatedAtUtc, createdAtUtc)
            .Set(r => r.UpdatedAtUtc, createdAtUtc);

    public static NameReadModel Name(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        Guid agencyId,
        string nameType,
        string lastOrBusinessName,
        string? firstName,
        string? middleName,
        Guid? sexId,
        Guid? raceId,
        DateTime? dateOfBirth,
        string? driversLicenseNumber,
        Guid? driversLicenseStateId,
        int? heightInches,
        int? weightLbs,
        Guid? hairColorId,
        Guid? eyeColorId,
        Guid? suffixId,
        string? placeOfBirth,
        string? fbiNumber,
        string? localNumber,
        string? socialSecurityNumber,
        bool isCitizen,
        DateTime? deceasedDate,
        DateTime createdAtUtc,
        Guid createdBy,
        string? primaryPhone = null,
        string? primaryPhoneExtension = null,
        string? workPhone = null,
        string? workPhoneExtension = null,
        string? otherPhone = null,
        string? otherPhoneExtension = null) =>
        Row.Of<NameReadModel>()
            .Set(r => r.Id, id)
            .Set(r => r.RecordNumber, recordNumber)
            .Set(r => r.JurisdictionId, jurisdictionId)
            .Set(r => r.AgencyId, agencyId)
            .Set(r => r.NameType, nameType)
            .Set(r => r.LastOrBusinessName, lastOrBusinessName)
            .Set(r => r.FirstName, firstName)
            .Set(r => r.MiddleName, middleName)
            .Set(r => r.SexId, sexId)
            .Set(r => r.RaceId, raceId)
            .Set(r => r.DateOfBirth, dateOfBirth)
            .Set(r => r.DriversLicenseNumber, driversLicenseNumber)
            .Set(r => r.DriversLicenseStateId, driversLicenseStateId)
            .Set(r => r.HeightInches, heightInches)
            .Set(r => r.WeightLbs, weightLbs)
            .Set(r => r.HairColorId, hairColorId)
            .Set(r => r.EyeColorId, eyeColorId)
            .Set(r => r.SuffixId, suffixId)
            .Set(r => r.PlaceOfBirth, placeOfBirth)
            .Set(r => r.FbiNumber, fbiNumber)
            .Set(r => r.LocalNumber, localNumber)
            .Set(r => r.PrimaryPhone, primaryPhone)
            .Set(r => r.PrimaryPhoneExtension, primaryPhoneExtension)
            .Set(r => r.WorkPhone, workPhone)
            .Set(r => r.WorkPhoneExtension, workPhoneExtension)
            .Set(r => r.OtherPhone, otherPhone)
            .Set(r => r.OtherPhoneExtension, otherPhoneExtension)
            .Set(r => r.SocialSecurityNumber, socialSecurityNumber)
            .Set(r => r.IsCitizen, isCitizen)
            .Set(r => r.DeceasedDate, deceasedDate)
            .Set(r => r.CreatedBy, createdBy)
            .Set(r => r.CreatedAtUtc, createdAtUtc)
            .Set(r => r.UpdatedAtUtc, createdAtUtc);

    public static ArrestReadModel Arrest(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        Guid agencyId,
        Guid? nameId,
        DateTime arrestedAt,
        DateTime createdAtUtc,
        Guid createdBy,
        string arrestNum = "",
        Guid? primaryIncidentId = null) =>
        Row.Of<ArrestReadModel>()
            .Set(r => r.Id, id)
            .Set(r => r.RecordNumber, recordNumber)
            .Set(r => r.JurisdictionId, jurisdictionId)
            .Set(r => r.AgencyId, agencyId)
            .Set(r => r.NameId, nameId)
            .Set(r => r.ArrestedAt, arrestedAt)
            .Set(r => r.Status, RecordStatus.Draft.ToString())
            .Set(r => r.CreatedBy, createdBy)
            .Set(r => r.CreatedAtUtc, createdAtUtc)
            .Set(r => r.UpdatedAtUtc, createdAtUtc)
            .Set(r => r.ArrestNum, arrestNum)
            .Set(r => r.PrimaryIncidentId, primaryIncidentId);

    public static CitationReadModel Citation(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        Guid agencyId,
        string description,
        DateTime issueDate,
        DateTime createdAtUtc,
        Guid createdBy,
        string citationNum = "") =>
        Row.Of<CitationReadModel>()
            .Set(r => r.Id, id)
            .Set(r => r.RecordNumber, recordNumber)
            .Set(r => r.JurisdictionId, jurisdictionId)
            .Set(r => r.AgencyId, agencyId)
            .Set(r => r.Description, description)
            .Set(r => r.IssueDate, issueDate)
            .Set(r => r.CreatedBy, createdBy)
            .Set(r => r.CreatedAtUtc, createdAtUtc)
            .Set(r => r.UpdatedAtUtc, createdAtUtc)
            .Set(r => r.CitationNum, citationNum);

    public static LocationReadModel Location(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        string? streetNumber,
        Guid? preDirectionId,
        string streetAddress,
        Guid? streetTypeId,
        Guid? postDirectionId,
        string city,
        Guid? stateId,
        Guid? countryId,
        string? zip,
        string? aptSuite,
        string? coordinates,
        string? commonPlaceName,
        string? comments,
        string? address,
        DateTime createdAtUtc,
        Guid createdBy) =>
        Row.Of<LocationReadModel>()
            .Set(r => r.Id, id)
            .Set(r => r.RecordNumber, recordNumber)
            .Set(r => r.JurisdictionId, jurisdictionId)
            .Set(r => r.StreetNumber, streetNumber)
            .Set(r => r.PreDirectionId, preDirectionId)
            .Set(r => r.StreetAddress, streetAddress)
            .Set(r => r.StreetTypeId, streetTypeId)
            .Set(r => r.PostDirectionId, postDirectionId)
            .Set(r => r.City, city)
            .Set(r => r.StateId, stateId)
            .Set(r => r.CountryId, countryId)
            .Set(r => r.Zip, zip)
            .Set(r => r.AptSuite, aptSuite)
            .Set(r => r.Coordinates, coordinates)
            .Set(r => r.CommonPlaceName, commonPlaceName)
            .Set(r => r.Comments, comments)
            .Set(r => r.Address, address)
            .Set(r => r.CreatedBy, createdBy)
            .Set(r => r.CreatedAtUtc, createdAtUtc)
            .Set(r => r.UpdatedAtUtc, createdAtUtc);

    public static IncidentArrestLinkReadModel IncidentArrestLink(
        Guid id,
        Guid jurisdictionId,
        Guid incidentId,
        long incidentRecordNumber,
        string incidentNum,
        Guid arrestId,
        DateTime linkedAtUtc) =>
        Row.Of<IncidentArrestLinkReadModel>()
            .Set(r => r.Id, id)
            .Set(r => r.JurisdictionId, jurisdictionId)
            .Set(r => r.IncidentId, incidentId)
            .Set(r => r.IncidentRecordNumber, incidentRecordNumber)
            .Set(r => r.IncidentNum, incidentNum)
            .Set(r => r.ArrestId, arrestId)
            .Set(r => r.LinkedAtUtc, linkedAtUtc);

    public static IncidentCitationLinkReadModel IncidentCitationLink(
        Guid id,
        Guid jurisdictionId,
        Guid incidentId,
        long incidentRecordNumber,
        string incidentNum,
        Guid citationId,
        DateTime linkedAtUtc) =>
        Row.Of<IncidentCitationLinkReadModel>()
            .Set(r => r.Id, id)
            .Set(r => r.JurisdictionId, jurisdictionId)
            .Set(r => r.IncidentId, incidentId)
            .Set(r => r.IncidentRecordNumber, incidentRecordNumber)
            .Set(r => r.IncidentNum, incidentNum)
            .Set(r => r.CitationId, citationId)
            .Set(r => r.LinkedAtUtc, linkedAtUtc);

    public static MugshotReadModel Mugshot(
        Guid id,
        Guid jurisdictionId,
        Guid agencyId,
        string fileName,
        string contentType,
        long fileSizeBytes,
        string storagePath,
        string publicUrl,
        DateTime capturedAtUtc,
        Guid createdBy,
        DateTime createdAtUtc) =>
        Row.Of<MugshotReadModel>()
            .Set(r => r.Id, id)
            .Set(r => r.JurisdictionId, jurisdictionId)
            .Set(r => r.AgencyId, agencyId)
            .Set(r => r.FileName, fileName)
            .Set(r => r.ContentType, contentType)
            .Set(r => r.FileSizeBytes, fileSizeBytes)
            .Set(r => r.StoragePath, storagePath)
            .Set(r => r.PublicUrl, publicUrl)
            .Set(r => r.CapturedAtUtc, capturedAtUtc)
            .Set(r => r.CreatedBy, createdBy)
            .Set(r => r.CreatedAtUtc, createdAtUtc)
            .Set(r => r.UpdatedAtUtc, createdAtUtc);

    public static InvolvementReadModel Involvement(
        Guid id,
        Guid jurisdictionId,
        Guid agencyId,
        string indexType,
        Guid indexEntryId,
        string ownerType,
        Guid ownerId,
        Guid roleId,
        DateTime? involvedOn,
        int sequenceNumber,
        DateTime linkedAtUtc,
        Guid linkedByUserId) =>
        Row.Of<InvolvementReadModel>()
            .Set(r => r.Id, id)
            .Set(r => r.JurisdictionId, jurisdictionId)
            .Set(r => r.AgencyId, agencyId)
            .Set(r => r.IndexType, indexType)
            .Set(r => r.IndexEntryId, indexEntryId)
            .Set(r => r.OwnerType, ownerType)
            .Set(r => r.OwnerId, ownerId)
            .Set(r => r.RoleId, roleId)
            .Set(r => r.InvolvedOn, involvedOn)
            .Set(r => r.SequenceNumber, sequenceNumber)
            .Set(r => r.LinkedAtUtc, linkedAtUtc)
            .Set(r => r.LinkedByUserId, linkedByUserId);

    // What an event's projection used to change on a row. An edit moved UpdatedAtUtc to now; a lock and the #134
    // time columns did not.

    public static void ApplyLocationChanged(this IncidentReadModel row, Guid? locationId) =>
        row.Set(r => r.LocationId, locationId).Set(r => r.UpdatedAtUtc, DateTime.UtcNow);

    public static void IncrementArrestCount(this IncidentReadModel row) =>
        row.Set(r => r.ArrestCount, row.ArrestCount + 1).Set(r => r.UpdatedAtUtc, DateTime.UtcNow);

    public static void ApplyLocationChanged(this NameReadModel row, Guid? primaryLocationId, Guid? secondaryLocationId) =>
        row.Set(r => r.PrimaryLocationId, primaryLocationId)
            .Set(r => r.SecondaryLocationId, secondaryLocationId)
            .Set(r => r.UpdatedAtUtc, DateTime.UtcNow);

    public static void ApplyPrimaryMugshot(this NameReadModel row, string? primaryMugshotUrl) =>
        row.Set(r => r.PrimaryMugshotUrl, primaryMugshotUrl).Set(r => r.UpdatedAtUtc, DateTime.UtcNow);

    public static void ApplyLocationChanged(this ArrestReadModel row, Guid? locationId) =>
        row.Set(r => r.LocationId, locationId).Set(r => r.UpdatedAtUtc, DateTime.UtcNow);

    public static void ApplyRecordedTime(
        this ArrestReadModel row, DateTime? arrestedAtUtc, short? arrestedAtOffsetMinutes, string? timeZoneId,
        bool arrestedAtTimeUnknown) =>
        row.Set(r => r.ArrestedAtUtc, arrestedAtUtc)
            .Set(r => r.ArrestedAtOffsetMinutes, arrestedAtOffsetMinutes)
            .Set(r => r.TimeZoneId, timeZoneId)
            .Set(r => r.ArrestedAtTimeUnknown, arrestedAtTimeUnknown);

    public static void ApplyPrimaryMugshot(this ArrestReadModel row, string? primaryMugshotUrl) =>
        row.Set(r => r.PrimaryMugshotUrl, primaryMugshotUrl).Set(r => r.UpdatedAtUtc, DateTime.UtcNow);

    public static void ApplyStatusChange(this ArrestReadModel row, string status) =>
        row.Set(r => r.Status, status).Set(r => r.UpdatedAtUtc, DateTime.UtcNow);

    public static void ApplyDetailsChanged(
        this CitationReadModel row, string description, DateTime issueDate, Guid? courtId, string citationNum,
        Guid? defendantNameId) =>
        row.Set(r => r.Description, description)
            .Set(r => r.IssueDate, issueDate)
            .Set(r => r.CourtId, courtId)
            .Set(r => r.CitationNum, citationNum)
            .Set(r => r.DefendantNameId, defendantNameId)
            .Set(r => r.UpdatedAtUtc, DateTime.UtcNow);

    public static void ApplyLocationChanged(this CitationReadModel row, Guid? locationId) =>
        row.Set(r => r.LocationId, locationId).Set(r => r.UpdatedAtUtc, DateTime.UtcNow);

    public static void ApplyRecordedTime(
        this CitationReadModel row, DateTime? issuedAtUtc, short? issuedAtOffsetMinutes, string? timeZoneId,
        string? courtAppearanceTimeZoneId, bool issuedAtTimeUnknown) =>
        row.Set(r => r.IssuedAtUtc, issuedAtUtc)
            .Set(r => r.IssuedAtOffsetMinutes, issuedAtOffsetMinutes)
            .Set(r => r.TimeZoneId, timeZoneId)
            .Set(r => r.CourtAppearanceTimeZoneId, courtAppearanceTimeZoneId)
            .Set(r => r.IssuedAtTimeUnknown, issuedAtTimeUnknown);

    public static void ApplyLockAcquired(this CitationReadModel row, Guid userId) =>
        row.Set(r => r.IsLocked, true).Set(r => r.LockedByUserId, userId);

    public static void ApplyLockAcquired(this LocationReadModel row, Guid userId) =>
        row.Set(r => r.IsLocked, true).Set(r => r.LockedByUserId, userId);
}

/// <summary>A row made with its private constructor, and its columns set past their private setters.</summary>
file static class Row
{
    public static T Of<T>() where T : class => (T)Activator.CreateInstance(typeof(T), nonPublic: true)!;

    public static T Set<T, TValue>(this T row, Expression<Func<T, TValue>> column, TValue value) where T : class
    {
        // Where the value's type is wider than the column's, the column arrives wrapped in a conversion to it.
        var body = column.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : column.Body;
        var property = (PropertyInfo)((MemberExpression)body).Member;
        property.SetValue(row, value);
        return row;
    }
}
