using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// How a person or business was described on a report, copied from the master name record when
/// the name is put on the report (rms-data-entry: "a report is a legal record of what was known
/// at the time"). Later changes to the name record, and a merge or relink of the involvement,
/// leave it as it was; only an explicit refresh replaces it.
/// <para>
/// Holds what a report needs to identify and describe the person: name, date of birth,
/// demographics, physical description, address and phone as given. The Social Security Number,
/// licence and other identifiers stay on the name record only, so a report never carries a copy.
/// </para>
/// </summary>
public sealed class ReportPersonSnapshot
{
    public string NameType { get; private set; } = string.Empty;
    public string LastOrBusinessName { get; private set; } = string.Empty;
    public string? FirstName { get; private set; }
    public string? MiddleName { get; private set; }
    public Guid? SuffixId { get; private set; }
    public Guid? SexId { get; private set; }
    public Guid? RaceId { get; private set; }
    public Guid? EthnicityId { get; private set; }
    public DateTime? DateOfBirth { get; private set; }
    public int? HeightInches { get; private set; }
    public int? WeightLbs { get; private set; }
    public Guid? HairColorId { get; private set; }
    public Guid? EyeColorId { get; private set; }
    public Guid? SkinToneId { get; private set; }
    public bool IsUnidentified { get; private set; }
    public string? Address { get; private set; }
    public string? Phone { get; private set; }
    public string? PhoneExtension { get; private set; }

    /// <summary>The name record's number when copied, so the report shows where it came from.</summary>
    public long SourceNameRecordNumber { get; private set; }
    public DateTime CapturedAtUtc { get; private set; }
    public Guid CapturedByUserId { get; private set; }

    private ReportPersonSnapshot()
    {
    }

    /// <summary>
    /// The person as a citation's own copy of its defendant has them, for a stop recorded from it with no name record to copy
    /// (roadmap 1.17, A5).
    /// </summary>
    public static ReportPersonSnapshot Of(CitationNameSnapshot s, Guid capturedByUserId)
    {
        ArgumentNullException.ThrowIfNull(s);
        return Copied(s.NameType, s.LastOrBusinessName, (s.FirstName, s.MiddleName, s.SuffixId), (s.SexId, s.RaceId, s.EthnicityId, s.DateOfBirth),
            (s.HeightInches, s.WeightLbs, s.HairColorId, s.EyeColorId), s.PrimaryLocationAddress, (s.PrimaryPhone, s.PrimaryPhoneExtension),
            s.SourceNameRecordNumber, capturedByUserId);
    }

    /// <summary>As <see cref="Of(CitationNameSnapshot, Guid)"/>, from an arrest's copy of its arrestee.</summary>
    public static ReportPersonSnapshot Of(ArrestNameSnapshot s, Guid capturedByUserId)
    {
        ArgumentNullException.ThrowIfNull(s);
        return Copied(s.NameType, s.LastOrBusinessName, (s.FirstName, s.MiddleName, s.SuffixId), (s.SexId, s.RaceId, s.EthnicityId, s.DateOfBirth),
            (s.HeightInches, s.WeightLbs, s.HairColorId, s.EyeColorId), s.PrimaryLocationAddress, (s.PrimaryPhone, s.PrimaryPhoneExtension),
            s.SourceNameRecordNumber, capturedByUserId);
    }

    /// <summary>A copy of a copy: the name record's number is what that one kept, 0 when it was typed with none.</summary>
    private static ReportPersonSnapshot Copied(
        string nameType, string last, (string? First, string? Middle, Guid? Suffix) name, (Guid? Sex, Guid? Race, Guid? Ethnicity, DateTime? Born) person,
        (int? Height, int? Weight, Guid? Hair, Guid? Eyes) looks, string? address, (string? Number, string? Extension) phone, long? sourceRecordNumber,
        Guid capturedByUserId) => new()
        {
            NameType = nameType,
            LastOrBusinessName = last,
            FirstName = name.First,
            MiddleName = name.Middle,
            SuffixId = name.Suffix,
            SexId = person.Sex,
            RaceId = person.Race,
            EthnicityId = person.Ethnicity,
            DateOfBirth = person.Born?.Date,
            HeightInches = looks.Height,
            WeightLbs = looks.Weight,
            HairColorId = looks.Hair,
            EyeColorId = looks.Eyes,
            Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim(),
            Phone = phone.Number,
            PhoneExtension = phone.Extension,
            SourceNameRecordNumber = sourceRecordNumber ?? 0,
            CapturedAtUtc = DateTime.UtcNow,
            CapturedByUserId = capturedByUserId
        };

    /// <summary>Copies a name record as it is now. <paramref name="address"/> is the primary address, formatted.</summary>
    public static ReportPersonSnapshot Of(Name name, string? address, Guid capturedByUserId)
    {
        ArgumentNullException.ThrowIfNull(name);
        var person = name.NameType == NameTypes.Person;
        return new ReportPersonSnapshot
        {
            NameType = name.NameType,
            LastOrBusinessName = name.LastOrBusinessName,
            FirstName = person ? name.FirstName : null,
            MiddleName = person ? name.MiddleName : null,
            SuffixId = person ? name.SuffixId : null,
            SexId = person ? name.SexId : null,
            RaceId = person ? name.RaceId : null,
            EthnicityId = person ? name.EthnicityId : null,
            DateOfBirth = person ? name.DateOfBirth?.Date : null,
            HeightInches = person ? name.HeightInches : null,
            WeightLbs = person ? name.WeightLbs : null,
            HairColorId = person ? name.HairColorId : null,
            EyeColorId = person ? name.EyeColorId : null,
            SkinToneId = person ? name.SkinToneId : null,
            IsUnidentified = person && name.IsUnidentified,
            Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim(),
            Phone = name.PrimaryPhone,
            PhoneExtension = name.PrimaryPhoneExtension,
            SourceNameRecordNumber = name.RecordNumber,
            CapturedAtUtc = DateTime.UtcNow,
            CapturedByUserId = capturedByUserId
        };
    }

    /// <summary>A copy for the same person in another role on the report (the capture stamp is kept).</summary>
    internal ReportPersonSnapshot Copy() => (ReportPersonSnapshot)MemberwiseClone();

    public bool IsBusiness => NameType == NameTypes.Business;

    /// <summary>True when both copies hold the same values, whenever and by whom they were taken.</summary>
    public bool HasSameValuesAs(ReportPersonSnapshot other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return NameType == other.NameType
               && LastOrBusinessName == other.LastOrBusinessName
               && FirstName == other.FirstName
               && MiddleName == other.MiddleName
               && SuffixId == other.SuffixId
               && SexId == other.SexId
               && RaceId == other.RaceId
               && EthnicityId == other.EthnicityId
               && DateOfBirth == other.DateOfBirth
               && HeightInches == other.HeightInches
               && WeightLbs == other.WeightLbs
               && HairColorId == other.HairColorId
               && EyeColorId == other.EyeColorId
               && SkinToneId == other.SkinToneId
               && IsUnidentified == other.IsUnidentified
               && Address == other.Address
               && Phone == other.Phone
               && PhoneExtension == other.PhoneExtension;
    }
}
