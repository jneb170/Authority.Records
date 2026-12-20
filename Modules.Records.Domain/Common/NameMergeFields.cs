namespace Modules.Records.Domain.Common;

/// <summary>A field of a master name record that a merge can take from the retired record.</summary>
/// <param name="Key">The property name on <see cref="Entities.Name"/>.</param>
/// <param name="Label">How the field is shown to the reviewer.</param>
/// <param name="PersonOnly">True when a business record does not have the field.</param>
/// <param name="ValueKind">How the value is held. See <see cref="NameMergeFieldKinds"/>.</param>
/// <param name="PicklistType">The picklist a picklist value comes from, for showing its label.</param>
/// <param name="OrganizationOnly">True when a person record does not have the field (roadmap 1.13, D14).</param>
public sealed record NameMergeField(
    string Key, string Label, bool PersonOnly, string ValueKind, string? PicklistType = null, bool OrganizationOnly = false);

public static class NameMergeFieldKinds
{
    public const string Text = "Text";
    public const string Picklist = "Picklist";
    public const string Date = "Date";
    public const string Number = "Number";
    public const string Flag = "Flag";
    public const string Location = "Location";

    /// <summary>The Social Security Number: shown masked and never written to events or logs.</summary>
    public const string Protected = "Protected";

    /// <summary>One of <see cref="OrganizationTypes"/>, shown by its fixed label.</summary>
    public const string OrganizationType = "OrganizationType";
}

/// <summary>
/// The fields a reviewer resolves one by one when merging two names (LEITSC section 2: "field
/// conflicts are resolved by the user per field"). The survivor keeps its own value unless the
/// reviewer picks the retired record's; the retired record keeps all of its values either way.
/// Repeating detail (aliases, identifiers, addresses ...) is not listed: it moves.
/// </summary>
public static class NameMergeFields
{
    public const string LastOrBusinessName = "LastOrBusinessName";
    public const string FirstName = "FirstName";
    public const string MiddleName = "MiddleName";
    public const string SuffixId = "SuffixId";
    public const string SexId = "SexId";
    public const string RaceId = "RaceId";
    public const string EthnicityId = "EthnicityId";
    public const string DateOfBirth = "DateOfBirth";
    public const string PlaceOfBirth = "PlaceOfBirth";
    public const string IsCitizen = "IsCitizen";
    public const string DeceasedDate = "DeceasedDate";
    public const string IsUnidentified = "IsUnidentified";
    public const string DriversLicenseNumber = "DriversLicenseNumber";
    public const string DriversLicenseStateId = "DriversLicenseStateId";
    public const string SocialSecurityNumber = "SocialSecurityNumber";
    public const string FbiNumber = "FbiNumber";
    public const string LocalNumber = "LocalNumber";
    public const string FingerprintClassification = "FingerprintClassification";
    public const string HeightInches = "HeightInches";
    public const string WeightLbs = "WeightLbs";
    public const string HairColorId = "HairColorId";
    public const string EyeColorId = "EyeColorId";
    public const string SkinToneId = "SkinToneId";
    public const string PrimaryPhone = "PrimaryPhone";
    public const string PrimaryPhoneExtension = "PrimaryPhoneExtension";
    public const string WorkPhone = "WorkPhone";
    public const string WorkPhoneExtension = "WorkPhoneExtension";
    public const string OtherPhone = "OtherPhone";
    public const string OtherPhoneExtension = "OtherPhoneExtension";
    public const string PrimaryLocationId = "PrimaryLocationId";
    public const string SecondaryLocationId = "SecondaryLocationId";
    public const string ModusOperandi = "ModusOperandi";
    public const string OrganizationTypeCode = "OrganizationTypeCode";
    public const string ClosedOn = "ClosedOn";

    public static readonly IReadOnlyList<NameMergeField> All =
    [
        new(LastOrBusinessName, "Last or business name", false, NameMergeFieldKinds.Text),
        new(FirstName, "First name", true, NameMergeFieldKinds.Text),
        new(MiddleName, "Middle name", true, NameMergeFieldKinds.Text),
        new(SuffixId, "Suffix", true, NameMergeFieldKinds.Picklist, PicklistTypes.Suffix),
        new(SexId, "Sex", true, NameMergeFieldKinds.Picklist, PicklistTypes.Sex),
        new(RaceId, "Race", true, NameMergeFieldKinds.Picklist, PicklistTypes.Race),
        new(EthnicityId, "Ethnicity", true, NameMergeFieldKinds.Picklist, PicklistTypes.Ethnicity),
        new(DateOfBirth, "Date of birth", true, NameMergeFieldKinds.Date),
        new(PlaceOfBirth, "Place of birth", true, NameMergeFieldKinds.Text),
        new(IsCitizen, "US citizen", true, NameMergeFieldKinds.Flag),
        new(DeceasedDate, "Deceased date", true, NameMergeFieldKinds.Date),
        new(IsUnidentified, "Unidentified person", true, NameMergeFieldKinds.Flag),
        new(DriversLicenseNumber, "Driver licence number", true, NameMergeFieldKinds.Text),
        new(DriversLicenseStateId, "Driver licence state", true, NameMergeFieldKinds.Picklist, PicklistTypes.State),
        new(SocialSecurityNumber, "Social Security Number", true, NameMergeFieldKinds.Protected),
        new(FbiNumber, "FBI number", true, NameMergeFieldKinds.Text),
        new(LocalNumber, "Local number", true, NameMergeFieldKinds.Text),
        new(FingerprintClassification, "Fingerprint classification", true, NameMergeFieldKinds.Text),
        new(HeightInches, "Height", true, NameMergeFieldKinds.Number),
        new(WeightLbs, "Weight (lbs)", true, NameMergeFieldKinds.Number),
        new(HairColorId, "Hair colour", true, NameMergeFieldKinds.Picklist, PicklistTypes.HairColor),
        new(EyeColorId, "Eye colour", true, NameMergeFieldKinds.Picklist, PicklistTypes.EyeColor),
        new(SkinToneId, "Skin tone", true, NameMergeFieldKinds.Picklist, PicklistTypes.SkinTone),
        new(PrimaryPhone, "Primary phone", false, NameMergeFieldKinds.Text),
        new(PrimaryPhoneExtension, "Primary phone extension", false, NameMergeFieldKinds.Text),
        new(WorkPhone, "Work phone", false, NameMergeFieldKinds.Text),
        new(WorkPhoneExtension, "Work phone extension", false, NameMergeFieldKinds.Text),
        new(OtherPhone, "Other phone", false, NameMergeFieldKinds.Text),
        new(OtherPhoneExtension, "Other phone extension", false, NameMergeFieldKinds.Text),
        new(PrimaryLocationId, "Primary address", false, NameMergeFieldKinds.Location),
        new(SecondaryLocationId, "Secondary address", false, NameMergeFieldKinds.Location),
        new(ModusOperandi, "Modus operandi", false, NameMergeFieldKinds.Text),
        new(OrganizationTypeCode, "Organization type", false, NameMergeFieldKinds.OrganizationType, OrganizationOnly: true),
        new(ClosedOn, "Closed on", false, NameMergeFieldKinds.Date, OrganizationOnly: true),
    ];

    public static NameMergeField? Find(string? key) => All.FirstOrDefault(f => f.Key == key);

    /// <summary>The fields a record of this type has.</summary>
    public static IEnumerable<NameMergeField> For(string nameType) =>
        All.Where(f => nameType == NameTypes.Person ? !f.OrganizationOnly : !f.PersonOnly);

    /// <summary>Height, weight, hair, eyes and skin tone: changing one is recorded as dated description history.</summary>
    public static bool IsDescriptor(string key) =>
        key is HeightInches or WeightLbs or HairColorId or EyeColorId or SkinToneId;
}
