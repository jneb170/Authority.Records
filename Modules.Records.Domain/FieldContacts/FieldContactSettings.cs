using System.Globalization;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.FieldContacts;

/// <summary>
/// A setting that lists values of one of the item's fixed enums and always keeps a legal floor, whatever is stored: as
/// <see cref="ConfigurationKeys.JuvenileRestrictionRolesFrom"/> does for reports. Matched without regard to case and written
/// in the enum's order.
/// </summary>
public sealed class FieldContactValueList<TValue> where TValue : struct, Enum
{
    /// <summary>What the settings page stores when nothing is chosen: the floor alone.</summary>
    public const string None = "None";

    internal FieldContactValueList(IReadOnlyList<TValue> floor, IReadOnlyList<TValue> defaults)
    {
        Floor = floor;
        Default = WithFloor(defaults);
    }

    /// <summary>The values every agency has, chosen or not.</summary>
    public IReadOnlyList<TValue> Floor { get; }

    public IReadOnlyList<TValue> Default { get; }

    /// <summary>The values an agency's stored value stands for: the default when it is unset or cannot be read, and always the floor.</summary>
    public IReadOnlyList<TValue> FromSetting(string? stored) =>
        stored is not null && TryParse(stored, out var values, out _) ? values : Default;

    /// <summary>Parses a comma-separated list, or <see cref="None"/>. The floor is added to what is read.</summary>
    public bool TryParse(string value, out IReadOnlyList<TValue> values, out string? error)
    {
        values = Default;
        error = null;
        var trimmed = value.Trim();
        var parsed = new List<TValue>();
        if (!string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
        {
            var parts = trimmed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            // By name only: Enum.TryParse would take "3", or any other number, for a value.
            foreach (var part in parts)
            {
                var match = Enum.GetValues<TValue>().Where(v => string.Equals(v.ToString(), part, StringComparison.OrdinalIgnoreCase)).ToList();
                if (match.Count == 0)
                {
                    error = $"'{part}' is not one of {string.Join(", ", Enum.GetNames<TValue>())}.";
                    return false;
                }
                parsed.Add(match[0]);
            }
            if (parts.Length == 0)
            {
                error = $"give a comma-separated list of {string.Join(", ", Enum.GetNames<TValue>())}, or {None}.";
                return false;
            }
        }
        values = WithFloor(parsed);
        return true;
    }

    public static string Write(IEnumerable<TValue> values) => string.Join(",", values);

    private IReadOnlyList<TValue> WithFloor(IEnumerable<TValue> values)
    {
        var all = values.Concat(Floor).ToHashSet();
        return Enum.GetValues<TValue>().Where(all.Contains).ToList();
    }
}

/// <summary>
/// What an agency's stored field contact settings stand for (roadmap 1.17, Settings): a value the setting accepts, otherwise
/// the default. The settings catalog resolves through these, so the page and every reader agree.
/// </summary>
public static class FieldContactSettings
{
    public const int MinRetentionMonths = 12;
    public const int MaxRetentionMonths = 60;
    public const int MinJuvenileRetentionMonths = 6;
    public const int MaxJuvenileRetentionMonths = 60;

    /// <summary>
    /// The kinds whose legal basis is asked for (D7, <see cref="ConfigurationKeys.FieldContactBasisRequiredKinds"/>). A
    /// detention or a stop is a seizure, so it always is.
    /// </summary>
    public static readonly FieldContactValueList<FieldContactKind> BasisRequiredKinds = new(
        floor: [FieldContactKind.Detention, FieldContactKind.MotorVehicleStop],
        defaults: [FieldContactKind.Detention, FieldContactKind.MotorVehicleStop]);

    /// <summary>
    /// The roles whose person, under the adult criminal age on the contact's date, makes the contact a juvenile's (D15,
    /// <see cref="ConfigurationKeys.FieldContactJuvenileRestrictionRoles"/>). The persons the contact is about always do.
    /// </summary>
    public static readonly FieldContactValueList<FieldContactPersonRole> JuvenileRestrictionRoles = new(
        floor: [FieldContactPersonRole.Contacted, FieldContactPersonRole.Driver],
        defaults: Enum.GetValues<FieldContactPersonRole>());

    /// <summary>Which submitted contacts go to the review queue: one of <see cref="FieldContactReviewModes.Modes"/>.</summary>
    public static string Review(string? stored) => OneOf(FieldContactReviewModes.Modes, stored, FieldContactReviewModes.Default);

    /// <summary>
    /// Months from a contact's date to its expiry (D19). A juvenile's contact expires after the shorter of this and
    /// <see cref="JuvenileRetentionMonths"/>.
    /// </summary>
    public static int RetentionMonths(string? stored) =>
        Months(stored, MinRetentionMonths, MaxRetentionMonths, ConfigurationKeys.DefaultFieldContactRetentionMonths);

    public static int JuvenileRetentionMonths(string? stored) =>
        Months(stored, MinJuvenileRetentionMonths, MaxJuvenileRetentionMonths, ConfigurationKeys.DefaultFieldContactJuvenileRetentionMonths);

    /// <summary>Who may confirm a disposal (D20): one of <see cref="FieldContactDisposalConfirmations.All"/>.</summary>
    public static string DisposalConfirmation(string? stored) =>
        OneOf(FieldContactDisposalConfirmations.All, stored, FieldContactDisposalConfirmations.AnotherUser);

    /// <summary>Whether a search of the contacts asks for its purpose (D21): one of <see cref="FieldContactSearchPurposes.All"/>.</summary>
    public static string SearchPurpose(string? stored) => OneOf(FieldContactSearchPurposes.All, stored, FieldContactSearchPurposes.Off);

    private static string OneOf(IReadOnlyList<string> all, string? stored, string otherwise) =>
        stored?.Trim() is { } value && all.Contains(value, StringComparer.Ordinal) ? value : otherwise;

    private static int Months(string? stored, int min, int max, int otherwise) =>
        int.TryParse(stored?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var months) && months >= min && months <= max
            ? months
            : otherwise;
}

/// <summary>Values for <see cref="ConfigurationKeys.FieldContactReview"/> (D11, and the owner's ruling of 20 December 2026, A7 c).</summary>
public static class FieldContactReviewModes
{
    public const string None = "None";

    /// <summary>Detentions, and stops with a search, force or an arrest. The default.</summary>
    public const string DetentionsAndNotableStops = "DetentionsAndNotableStops";

    /// <summary>Detentions and every motor vehicle stop.</summary>
    public const string DetentionsAndStops = "DetentionsAndStops";

    /// <summary>Every submitted contact.</summary>
    public const string AllContacts = "All";

    public const string Default = DetentionsAndNotableStops;

    public static readonly IReadOnlyList<string> Modes = [None, DetentionsAndNotableStops, DetentionsAndStops, AllContacts];

    /// <summary>
    /// Whether a submitted contact of <paramref name="kind"/> goes to the reviewers' queue under <paramref name="mode"/>.
    /// </summary>
    /// <param name="notableStop">A stop with a search, force or an arrest (<see cref="FieldContactStopData.IsNotable"/>).</param>
    public static bool GoesToReview(string mode, FieldContactKind kind, bool notableStop) => mode switch
    {
        AllContacts => true,
        DetentionsAndStops => kind is FieldContactKind.Detention or FieldContactKind.MotorVehicleStop,
        DetentionsAndNotableStops => kind is FieldContactKind.Detention || (kind is FieldContactKind.MotorVehicleStop && notableStop),
        _ => false,
    };
}

/// <summary>Values for <see cref="ConfigurationKeys.FieldContactDisposalConfirmation"/> (D20).</summary>
public static class FieldContactDisposalConfirmations
{
    public const string AnotherUser = "AnotherUser";
    public const string SameUserMayConfirm = "SameUserMayConfirm";

    public static readonly IReadOnlyList<string> All = [AnotherUser, SameUserMayConfirm];
}

/// <summary>Values for <see cref="ConfigurationKeys.FieldContactSearchPurpose"/> (D21).</summary>
public static class FieldContactSearchPurposes
{
    public const string Off = "Off";
    public const string Required = "Required";

    public static readonly IReadOnlyList<string> All = [Off, Required];
}
