namespace Modules.Records.Domain.Common;

/// <summary>
/// The restrictions an agency record carries (roadmap 1.3, D11). A record can carry several; a user must qualify for
/// each to see it. Stored as an integer of these flags, so the values never change.
/// </summary>
[Flags]
public enum RecordRestrictions
{
    None = 0,

    /// <summary>A subject was under the juvenile age on the conduct date. Computed, never set by hand (D12).</summary>
    Juvenile = 1,

    /// <summary>Sealed by court order (roadmap 1.20; 3.3 D18): open to the custodian of records alone.</summary>
    Sealed = 2,

    /// <summary>Applied by a person with <c>record.restrict</c>, with a reason (PR 4c).</summary>
    Sensitive = 4,

    /// <summary>Applied by a person, or the owning unit's default at creation (PR 4c).</summary>
    Internal = 8,

    /// <summary>
    /// Held for a court order (roadmap 1.20, D29): a restored backup brought back a record the order had taken away, and the
    /// system could not take it away again by itself. Set and lifted by the restore check alone. Beside whatever else the record
    /// carries, it hides the record from everyone but a holder of <c>court-order.carry-out</c>, its writer and those on its access
    /// list included. The one mark a case or a name record can carry as well.
    /// </summary>
    HeldForCourtOrder = 16,

    /// <summary>
    /// Restricted from the public by an order of nondisclosure (roadmap 1.20; 3.3 D15). The record stays in use inside the agency,
    /// and whoever could read it still can, unless the agency's <c>NondisclosureAccess</c> is <c>PermissionOnly</c>; every output
    /// for the public is closed to it (<c>PublicOutputRestrictions</c>). Set and lifted by a carried out court order alone, never
    /// by a person's mark. A case carries its incident's.
    /// </summary>
    Nondisclosed = 32,
}

/// <summary>Why a user qualifies to see a restricted record through their part in it (roadmap 1.3, D20, D21).</summary>
public enum RecordAccessReason
{
    /// <summary>The user who created the record.</summary>
    Author = 1,

    /// <summary>A user who saved the record, wrote a narrative on it, or linked a person, arrest or citation to it.</summary>
    Contributor = 2,

    /// <summary>The primary investigator of the incident's case, for the incident and the arrests and citations linked to it.</summary>
    Investigator = 3,

    /// <summary>The assignee of an open task on the incident's case, for the same records.</summary>
    TaskAssignee = 4,

    /// <summary>Named on the record's access list (PR 4c).</summary>
    AccessList = 5,

    /// <summary>
    /// Named the record's officer of record who answers for it (post-MVP item 1): an incident's or a field contact's reporting officer, an arrest's arresting officer (PR 2). Counts as
    /// <see cref="Author"/> does, at own scope and wider, so an officer can finish a report someone else started for them;
    /// ends when someone else is named in their place.
    /// </summary>
    OfficerOfRecord = 6,
}

/// <summary>The record types a restriction or an access grant can be about.</summary>
public static class RestrictableRecordTypes
{
    public const string Incident = "Incident";
    public const string Arrest = "Arrest";
    public const string Citation = "Citation";

    /// <summary>A field contact (roadmap 1.17, D18), called what its events, links and officers call it.</summary>
    public const string FieldContact = Entities.FieldContact.RecordType;

    public static readonly IReadOnlyList<string> All = [Incident, Arrest, Citation, FieldContact];

    /// <summary>The type as a sentence starts with it: "Incident", "Arrest", "Citation", "Field contact"; any other name as it is.</summary>
    public static string Title(string recordType) => recordType == FieldContact ? "Field contact" : recordType;

    /// <summary>The type inside a sentence: "incident", "arrest", "citation", "field contact".</summary>
    public static string Noun(string recordType) => Title(recordType).ToLowerInvariant();

    /// <summary>What a request that names a record of no restrictable type is told.</summary>
    public const string ChooseOne = "Choose an incident, an arrest, a citation or a field contact.";
}

/// <summary>
/// Whether a subject was a juvenile on the conduct date (roadmap 1.3, D12, D13). Age comes from a known date of birth;
/// without one, from an estimated or reported age, where the high end under the juvenile age is juvenile. Unknown age
/// is not juvenile, since restricting every report with an unknown suspect would hide most reports.
/// </summary>
public static class JuvenileRule
{
    /// <param name="datesOfBirth">Every date of birth known for the person (the name index and the report's copy).</param>
    /// <param name="ageHigh">The oldest the person was estimated or reported to be, when no date of birth is known.</param>
    /// <param name="conductDates">The dates of the conduct; the earliest decides, since a person is youngest then.</param>
    /// <param name="juvenileAge">The first age at which a person is an adult for criminal conduct.</param>
    /// <returns>
    /// True when a known date of birth makes the person younger than <paramref name="juvenileAge"/> on a conduct date, or
    /// puts a conduct date before the birth (bad data about a known person: restricted rather than shown), or, with no
    /// date of birth, when <paramref name="ageHigh"/> is under it. False when nothing is known.
    /// </returns>
    public static bool IsJuvenile(IEnumerable<DateTime?> datesOfBirth, int? ageHigh, IEnumerable<DateTime?> conductDates, int juvenileAge)
    {
        var dates = conductDates.OfType<DateTime>().Select(d => d.Date).ToList();
        if (dates.Count == 0)
            return false;
        var conduct = dates.Min();

        var births = datesOfBirth.OfType<DateTime>().Select(d => d.Date).Distinct().ToList();
        if (births.Count > 0)
            return births.Any(birth => conduct < birth || PersonAge.On(birth, conduct) is not { } age || age < juvenileAge);

        return ageHigh is { } high && high < juvenileAge;
    }

    /// <summary>The age from which a person is held as an adult whatever their age when they did it, where the state sets no later one.</summary>
    public const int HeldAsAdultFrom = 18;

    /// <summary>
    /// Whether the person was taken into custody as a juvenile (post-MVP item 6, D2): a juvenile for the conduct, and not grown up since.
    /// A person arrested at eighteen or older for what they did as a child is still a matter for the juvenile court, and their record is
    /// still restricted, but no rule on a child in custody (a parent told, the processing office) is about them.
    /// </summary>
    public static bool IsInCustodyAsOne(IEnumerable<DateTime?> datesOfBirth, IEnumerable<DateTime?> conductDates, DateTime arrestedOn, int juvenileAge)
    {
        var births = datesOfBirth.OfType<DateTime>().ToList();
        return IsJuvenile(births.Cast<DateTime?>(), null, [arrestedOn, .. conductDates], juvenileAge)
            // The youngest they can be decides, as it does for the conduct; an arrest before the birth is bad data about a known juvenile.
            && births.Any(birth => PersonAge.On(birth, arrestedOn) is not { } age || age < Math.Max(HeldAsAdultFrom, juvenileAge));
    }
}
