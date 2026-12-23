using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// What became of the arrested person (post-MVP item 5, D11 to D20 of <c>Documents/specs/arrest-to-court.md</c>): where they went, the
/// jail, when a magistrate saw them, when and how they were released, and what was done about their consulate. Most of it is known
/// hours after the report and from the jail, so it stands beside the arrest as <see cref="ArrestTracking"/> does and is no part of
/// what the report says: no lock, no amendment and no new approval. One row per arrest, made by the first save that answers where the
/// person went. The clocks that run from the arrest are worked out from it and never stored (<see cref="ArrestCustodyClocks"/>).
/// </summary>
public sealed class ArrestCustody : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const string CodePrefix = "arrest.custody.";

    public const int MaxPlaceLength = 200;
    public const int MaxMagistrateNameLength = 100;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ArrestId { get; private set; }

    /// <summary>One of <see cref="ArrestCustodyAnswers"/>; null once a save took the answer, and with it the whole record, back.</summary>
    public string? Answer { get; private set; }

    /// <summary>The jail, an item of the agency's <see cref="PicklistTypes.BookingFacility"/> list.</summary>
    public Guid? FacilityId { get; private set; }

    /// <summary>The hospital, or the agency the person was turned over to.</summary>
    public string? PlaceName { get; private set; }

    public DateTime? BookedAtUtc { get; private set; }

    /// <summary>When a hospital let the person go, where they were taken to one before a magistrate saw them.</summary>
    public DateTime? MedicalReleaseAtUtc { get; private set; }

    public DateTime? MagistrateAtUtc { get; private set; }
    public string? MagistrateName { get; private set; }

    /// <summary>When a magistrate found probable cause: on the papers before the person is seen, or before the arrest, on a warrant.</summary>
    public DateTime? ProbableCauseAtUtc { get; private set; }

    /// <summary>When the person left the agency's custody: released, or turned over to another agency.</summary>
    public DateTime? ReleasedAtUtc { get; private set; }

    /// <summary>How they were released, an item of the agency's <see cref="PicklistTypes.CustodyReleaseMethod"/> list.</summary>
    public Guid? ReleaseMethodId { get; private set; }

    public bool AffidavitWritten { get; private set; }

    /// <summary>Whether the person is a foreign national; null while nobody has answered.</summary>
    public bool? ForeignNational { get; private set; }

    /// <summary>Of which country, an item of the agency's <see cref="PicklistTypes.Country"/> list.</summary>
    public Guid? CountryId { get; private set; }

    /// <summary>When the person was told that their consulate can be told of the arrest.</summary>
    public DateTime? ConsularRightsAtUtc { get; private set; }

    public DateTime? ConsulateToldAtUtc { get; private set; }

    /// <summary>What a save names to say which record it read, so that a save over a newer one is refused.</summary>
    public Guid CustodyVersion { get; private set; }

    private ArrestCustody() { } // EF

    public ArrestCustody(Guid jurisdictionId, Guid agencyId, Guid arrestId)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        ArrestId = arrestId;
    }

    /// <summary>Refuses a save made from another record than this; null is the version of an arrest that has none.</summary>
    public static void EnsureVersion(ArrestCustody? stored, Guid? expected)
    {
        if (stored?.CustodyVersion != expected)
            throw new RecordVersionConflictException("arrest's custody record");
    }

    /// <summary>What the record says now, as a save gives it.</summary>
    public ArrestCustodyEntry Entry => new(
        Answer, FacilityId, PlaceName, Utc(BookedAtUtc), Utc(MedicalReleaseAtUtc), Utc(MagistrateAtUtc), MagistrateName, Utc(ProbableCauseAtUtc),
        Utc(ReleasedAtUtc), ReleaseMethodId, AffidavitWritten, ForeignNational, CountryId, Utc(ConsularRightsAtUtc), Utc(ConsulateToldAtUtc));

    /// <summary>Sets the whole record.</summary>
    /// <param name="arrestedAtUtc">The arrest, or the start of its day where its time is not known: nothing here came before it.</param>
    /// <returns>False when nothing changed.</returns>
    public bool Set(ArrestCustodyEntry typed, DateTime arrestedAtUtc, DateTime nowUtc, Guid userId)
    {
        var entry = typed with { PlaceName = Text(typed.PlaceName), MagistrateName = Text(typed.MagistrateName) };
        var before = Entry;
        var changed = Changes(before, entry);
        if (changed.Count == 0)
            return false;
        Check(entry, changed, arrestedAtUtc, nowUtc);

        Answer = entry.Answer;
        FacilityId = entry.FacilityId;
        PlaceName = entry.PlaceName;
        BookedAtUtc = entry.BookedAtUtc;
        MedicalReleaseAtUtc = entry.MedicalReleaseAtUtc;
        MagistrateAtUtc = entry.MagistrateAtUtc;
        MagistrateName = entry.MagistrateName;
        ProbableCauseAtUtc = entry.ProbableCauseAtUtc;
        ReleasedAtUtc = entry.ReleasedAtUtc;
        ReleaseMethodId = entry.ReleaseMethodId;
        AffidavitWritten = entry.AffidavitWritten;
        ForeignNational = entry.ForeignNational;
        CountryId = entry.CountryId;
        ConsularRightsAtUtc = entry.ConsularRightsAtUtc;
        ConsulateToldAtUtc = entry.ConsulateToldAtUtc;

        CustodyVersion = Guid.NewGuid();
        AddDomainEvent(new ArrestCustodyUpdatedDomainEvent(
            Id, ArrestId, JurisdictionId, AgencyId, before.Answer, Answer, changed.Select(ArrestCustodyFields.ChangeLabel).Distinct().ToList(), userId));
        return true;
    }

    private static void Check(ArrestCustodyEntry entry, IReadOnlyList<string> changed, DateTime arrestedAtUtc, DateTime nowUtc)
    {
        if (entry.Answer is null)
        {
            // Taking the answer back takes the record back, so a record always says where the person went.
            if (Changes(ArrestCustodyEntry.Empty, entry).Count > 0)
                throw Refused(ArrestCustodyFields.Answer, "Say where the arrested person went first.");
            return;
        }
        if (!ArrestCustodyAnswers.IsKnown(entry.Answer))
            throw Refused(ArrestCustodyFields.Answer, "Where the arrested person went is not one of the answers.");

        var asked = ArrestCustodyAnswers.FieldsOf(entry.Answer);
        var label = ArrestCustodyAnswers.Label(entry.Answer);
        foreach (var field in Changes(ArrestCustodyEntry.Empty, entry))
            if (field != ArrestCustodyFields.Answer && !ArrestCustodyFields.Always.Contains(field) && !asked.Contains(field))
                throw Refused(field, $"\"{ArrestCustodyFields.Label(field)}\" is not asked for a person \"{label}\". Clear it, or change where they went.");

        if (entry.PlaceName?.Length > MaxPlaceLength)
            throw Refused(ArrestCustodyFields.Place, $"The hospital or agency takes at most {MaxPlaceLength} characters.");
        if (entry.MagistrateName?.Length > MaxMagistrateNameLength)
            throw Refused(ArrestCustodyFields.MagistrateName, $"The magistrate's name takes at most {MaxMagistrateNameLength} characters.");
        if (entry.MagistrateName is not null && entry.MagistrateAtUtc is null)
            throw Refused(ArrestCustodyFields.MagistrateAt, "Say when the magistrate saw the person.");
        if (entry.ReleaseMethodId is not null && entry.ReleasedAtUtc is null)
            throw Refused(ArrestCustodyFields.ReleasedAt, "Say when the person was released.");
        if (entry.ForeignNational != true)
        {
            foreach (var (field, given) in ((string, bool)[])
                [
                    (ArrestCustodyFields.Country, entry.CountryId is not null),
                    (ArrestCustodyFields.ConsularRightsAt, entry.ConsularRightsAtUtc is not null),
                    (ArrestCustodyFields.ConsulateToldAt, entry.ConsulateToldAtUtc is not null),
                ])
                if (given)
                    throw Refused(field, $"\"{ArrestCustodyFields.Label(field)}\" is for a foreign national only.");
        }

        // A time saved before is not measured again: the arrest's own time may have been corrected since, and a save of something
        // else must not be stopped by it.
        foreach (var (field, at) in Times(entry))
        {
            if (at is not { } time || !changed.Contains(field))
                continue;
            if (time > nowUtc)
                throw Refused(field, $"\"{ArrestCustodyFields.Label(field)}\" cannot be in the future.");
            // A warrant is given on probable cause found before the arrest, and a person may turn themself in on one.
            if (time < arrestedAtUtc && field != ArrestCustodyFields.ProbableCauseAt)
                throw Refused(field, $"\"{ArrestCustodyFields.Label(field)}\" cannot be before the arrest.");
        }
        if (entry.BookedAtUtc is { } booked && entry.ReleasedAtUtc is { } released && released < booked
            && (changed.Contains(ArrestCustodyFields.BookedAt) || changed.Contains(ArrestCustodyFields.ReleasedAt)))
            throw Refused(ArrestCustodyFields.ReleasedAt, "The person cannot be released before they were booked.");
    }

    private static (string Field, DateTime? At)[] Times(ArrestCustodyEntry entry) =>
    [
        (ArrestCustodyFields.BookedAt, entry.BookedAtUtc),
        (ArrestCustodyFields.MedicalReleaseAt, entry.MedicalReleaseAtUtc),
        (ArrestCustodyFields.MagistrateAt, entry.MagistrateAtUtc),
        (ArrestCustodyFields.ProbableCauseAt, entry.ProbableCauseAtUtc),
        (ArrestCustodyFields.ReleasedAt, entry.ReleasedAtUtc),
        (ArrestCustodyFields.ConsularRightsAt, entry.ConsularRightsAtUtc),
        (ArrestCustodyFields.ConsulateToldAt, entry.ConsulateToldAtUtc),
    ];

    private static List<string> Changes(ArrestCustodyEntry before, ArrestCustodyEntry after)
    {
        var changed = new List<string>();
        void Compare<T>(string field, T was, T now)
        {
            if (!EqualityComparer<T>.Default.Equals(was, now))
                changed.Add(field);
        }
        Compare(ArrestCustodyFields.Answer, before.Answer, after.Answer);
        Compare(ArrestCustodyFields.Facility, before.FacilityId, after.FacilityId);
        Compare(ArrestCustodyFields.Place, before.PlaceName, after.PlaceName);
        foreach (var (was, now) in Times(before).Zip(Times(after)))
            Compare(was.Field, was.At, now.At);
        Compare(ArrestCustodyFields.MagistrateName, before.MagistrateName, after.MagistrateName);
        Compare(ArrestCustodyFields.ReleaseMethod, before.ReleaseMethodId, after.ReleaseMethodId);
        Compare(ArrestCustodyFields.Affidavit, before.AffidavitWritten, after.AffidavitWritten);
        Compare(ArrestCustodyFields.ForeignNational, before.ForeignNational, after.ForeignNational);
        Compare(ArrestCustodyFields.Country, before.CountryId, after.CountryId);
        return changed;
    }

    private static DomainException Refused(string field, string message) => new(CodePrefix + field, message);

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static DateTime? Utc(DateTime? value) => value is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null;
}

/// <summary>A whole custody record, as a save gives it: a part left out is cleared.</summary>
public sealed record ArrestCustodyEntry(
    string? Answer = null,
    Guid? FacilityId = null,
    string? PlaceName = null,
    DateTime? BookedAtUtc = null,
    DateTime? MedicalReleaseAtUtc = null,
    DateTime? MagistrateAtUtc = null,
    string? MagistrateName = null,
    DateTime? ProbableCauseAtUtc = null,
    DateTime? ReleasedAtUtc = null,
    Guid? ReleaseMethodId = null,
    bool AffidavitWritten = false,
    bool? ForeignNational = null,
    Guid? CountryId = null,
    DateTime? ConsularRightsAtUtc = null,
    DateTime? ConsulateToldAtUtc = null)
{
    public static ArrestCustodyEntry Empty { get; } = new();
}
