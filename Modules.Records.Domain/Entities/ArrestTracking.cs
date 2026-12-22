using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The numbers that tie an arrest to the jail, the state's criminal history file, the prosecutor and the court (post-MVP
/// item 5, D4 to D9 of <c>Documents/specs/arrest-to-court.md</c>): the jail's booking number, the state tracking number
/// (the TRN in Texas), the person's state ID number, and the number of each charge within it (the TRS). They are typed from
/// the jail's or the Livescan station's paper, often after the report is approved or closed, so they stand beside the arrest
/// and are no part of what its report says: no lock, no amendment and no new approval. One row per arrest, made by the
/// first save that has a number.
/// </summary>
public sealed class ArrestTracking : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const string SuffixTwiceCode = "arrest.tracking.suffix-twice";
    public const string TooManySuffixesCode = "arrest.tracking.suffix-count";
    public const string StaleCode = "arrest.tracking.stale";

    public const string BookingNumberField = "Booking number";
    public const string NumberField = "State tracking number";
    public const string StateIdField = "State ID number";
    public const string SuffixesField = "Charge tracking numbers";

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ArrestId { get; private set; }

    /// <summary>The jail's number for this booking.</summary>
    public string? BookingNumber { get; private set; }

    /// <summary>The state's number for this arrest: the TRN in Texas.</summary>
    public string? StateTrackingNumber { get; private set; }

    /// <summary>The arrested person's number in the state's criminal history file (SID), as this arrest's fingerprints returned it.</summary>
    public string? StateIdNumber { get; private set; }

    private readonly List<ArrestChargeSuffix> _suffixes = [];

    /// <summary>The number of each charge, or of each count of one, within the arrest's.</summary>
    public IReadOnlyList<ArrestChargeSuffix> Suffixes => _suffixes.AsReadOnly();

    /// <summary>What a save names to say which numbers it read, so that a save over newer ones is refused.</summary>
    public Guid NumbersVersion { get; private set; }

    private ArrestTracking() { } // EF

    public ArrestTracking(Guid jurisdictionId, Guid agencyId, Guid arrestId)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        ArrestId = arrestId;
    }

    /// <summary>Refuses a save made from other numbers than these.</summary>
    public static void EnsureVersion(ArrestTracking? stored, Guid? expected)
    {
        if (stored?.NumbersVersion != expected)
            throw new DomainException(StaleCode, "Someone else changed this arrest's numbers since you opened them. Read them again, then make your change.");
    }

    /// <summary>Sets every number, as the state's <paramref name="rules"/> read what was typed.</summary>
    /// <param name="lines">The arrest's charge lines, which the suffixes must name.</param>
    /// <param name="suffixes">Each line's suffixes; null leaves them as they are.</param>
    /// <returns>False when nothing changed.</returns>
    public bool Set(
        string? bookingNumber, string? stateTrackingNumber, string? stateIdNumber,
        IReadOnlyCollection<ArrestChargeLink> lines, IReadOnlyCollection<(Guid LineId, IReadOnlyList<string> Suffixes)>? suffixes,
        ArrestTrackingRules rules, Guid userId)
    {
        var booking = rules.ReadBookingNumber(bookingNumber);
        var number = rules.ReadNumber(stateTrackingNumber);
        var stateId = rules.ReadStateId(stateIdNumber);
        var read = suffixes is null ? null : ReadSuffixes(lines, suffixes, rules);

        var changed = new List<string>();
        if (booking != BookingNumber)
            changed.Add(BookingNumberField);
        if (number != StateTrackingNumber)
            changed.Add(NumberField);
        if (stateId != StateIdNumber)
            changed.Add(StateIdField);
        if (read is not null && !read.ToHashSet().SetEquals(_suffixes.Select(s => (s.ArrestChargeLinkId, s.Suffix))))
            changed.Add(SuffixesField);
        if (changed.Count == 0)
            return false;

        BookingNumber = booking;
        StateTrackingNumber = number;
        StateIdNumber = stateId;
        if (read is not null)
        {
            _suffixes.RemoveAll(s => !read.Contains((s.ArrestChargeLinkId, s.Suffix)));
            _suffixes.AddRange(read.Where(r => !_suffixes.Any(s => s.ArrestChargeLinkId == r.LineId && s.Suffix == r.Suffix))
                .Select(r => new ArrestChargeSuffix(Id, r.LineId, r.Suffix)).ToList());
        }

        NumbersVersion = Guid.NewGuid();
        AddDomainEvent(new ArrestTrackingUpdatedDomainEvent(Id, ArrestId, JurisdictionId, AgencyId, changed, userId));
        return true;
    }

    private static List<(Guid LineId, string Suffix)> ReadSuffixes(
        IReadOnlyCollection<ArrestChargeLink> lines, IReadOnlyCollection<(Guid LineId, IReadOnlyList<string> Suffixes)> suffixes, ArrestTrackingRules rules)
    {
        var read = new List<(Guid LineId, string Suffix)>();
        foreach (var group in suffixes.GroupBy(s => s.LineId))
        {
            var line = lines.FirstOrDefault(l => l.Id == group.Key)
                ?? throw new DomainException(ArrestTrackingRules.SuffixCode, "That charge is no longer on this arrest. Read the arrest again.");
            var numbers = group.SelectMany(g => g.Suffixes).Select(rules.ReadSuffix).OfType<string>().ToList();
            if (numbers.Count > line.Counts)
                throw new DomainException(TooManySuffixesCode,
                    line.Counts == 1 ? $"A charge of one count has one {rules.ShortSuffixLabel}." : $"A charge of {line.Counts} counts has at most {line.Counts} {rules.ShortSuffixLabel} numbers.");
            read.AddRange(numbers.Select(n => (line.Id, n)));
        }

        if (read.GroupBy(r => r.Suffix).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new DomainException(SuffixTwiceCode, $"{twice.Key} is on this arrest twice. Each charge has its own.");
        return read;
    }
}

/// <summary>A charge's number within the arrest's state tracking number (a TRS in Texas, such as A001). Goes with its charge line.</summary>
public sealed class ArrestChargeSuffix
{
    public Guid Id { get; private set; }
    public Guid ArrestTrackingId { get; private set; }
    public Guid ArrestChargeLinkId { get; private set; }
    public string Suffix { get; private set; } = string.Empty;

    private ArrestChargeSuffix() { } // EF

    internal ArrestChargeSuffix(Guid arrestTrackingId, Guid arrestChargeLinkId, string suffix)
    {
        Id = Guid.NewGuid();
        ArrestTrackingId = arrestTrackingId;
        ArrestChargeLinkId = arrestChargeLinkId;
        Suffix = suffix;
    }
}
