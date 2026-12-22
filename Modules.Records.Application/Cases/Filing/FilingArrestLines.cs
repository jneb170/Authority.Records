using System.Globalization;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// What a filing packet says of its arrest's numbers and charge lines (post-MVP item 5, D10): the prosecutor reports its
/// action to the state under the arrest's own tracking numbers.
/// </summary>
internal static class FilingArrestLines
{
    /// <summary>The numbers the arrest has, each with its state's name for it; null when it has none.</summary>
    public static IReadOnlyList<FilingPacketNumber>? Numbers(ArrestTracking? numbers, ArrestTrackingRules rules)
    {
        var named = new (string Label, string? Value)[]
            {
                ("Booking number", numbers?.BookingNumber),
                (rules.NumberLabel, numbers?.StateTrackingNumber),
                (rules.StateIdLabel, numbers?.StateIdNumber),
            }
            .Where(n => n.Value is not null).Select(n => new FilingPacketNumber(n.Label, n.Value!)).ToList();
        return named.Count > 0 ? named : null;
    }

    /// <summary>
    /// A line for each the charge stands on, such as "Offense date 12/03/2026, 2 counts, TRS A001 and A002, family violence". A line
    /// that says only its counts is left out, as the filing's own counts stand beside it. Null when none says more.
    /// </summary>
    public static IReadOnlyList<string>? Describe(IEnumerable<ArrestChargeLink> lines, ArrestTracking? numbers, ArrestTrackingRules rules)
    {
        var said = new List<string>();
        foreach (var line in lines)
        {
            var suffixes = (numbers?.Suffixes ?? []).Where(s => s.ArrestChargeLinkId == line.Id).Select(s => s.Suffix).Order(StringComparer.Ordinal).ToList();
            var parts = new List<string>();
            if (line.OffenseDate is { } on)
                parts.Add($"offense date {on.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)}");
            if (suffixes.Count > 0)
                parts.Add($"{rules.ShortSuffixLabel} {string.Join(", ", suffixes)}");
            if (line.FamilyViolence is true)
                parts.Add("family violence");
            if (parts.Count == 0)
                continue;
            parts.Insert(0, line.Counts == 1 ? "1 count" : $"{line.Counts} counts");
            said.Add("Arrested for " + string.Join(", ", parts));
        }
        return said.Count > 0 ? said : null;
    }
}
