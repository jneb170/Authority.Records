using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Reports.Standard;

/// <summary>What a standard report's evaluation gives: its table, and what its metadata must say beside the figures.</summary>
internal sealed record ReportEvaluation
{
    public required ReportTable Table { get; init; }

    /// <summary>Every measure whose "How this is counted" the output states: those shown and a rate's terms.</summary>
    public required IReadOnlyList<string> Explained { get; init; }

    public IReadOnlyList<ReportWithheld> NotIncluded { get; init; } = [];
    public IReadOnlyList<string> Captions { get; init; } = [];
    public bool RowsOverlap { get; init; }

    /// <summary>Of the incidents counted, those dated by their reported (else entered) date because their occurrence is unknown (D3).</summary>
    public IReadOnlySet<Guid> DateEstimated { get; init; } = new HashSet<Guid>();

    /// <summary>Of the incidents counted, those reopened or amended and waiting for review again (D2).</summary>
    public IReadOnlySet<Guid> WaitingForReview { get; init; } = new HashSet<Guid>();
}

/// <summary>Headings and labels the reports share.</summary>
internal static class ReportLabels
{
    public const string NoLocation = "none";
    public const string UnreadableLocation = "unreadable";
    public const string NoArea = "unknown";
    public const string NoLocationLabel = "No location";
    public const string UnreadableLocationLabel = "Location not readable";
    public const string NotRecorded = "none";

    /// <summary>The line every internal output carries, for every reader (D10).</summary>
    public const string InternalLine = "Counts include only the records you may open.";

    public static readonly IReadOnlyList<ReportHeading> Categories =
    [
        new(NibrsOffenseGroups.Violent, "Violent crime"),
        new(NibrsOffenseGroups.Property, "Property crime (arson included)"),
        new(NibrsOffenseGroups.Other, "Other Group A offenses"),
    ];

    public static string CrimeAgainstLabel(string value) => value switch
    {
        "Person" => "Crimes against persons",
        "Property" => "Crimes against property",
        "Society" => "Crimes against society",
        _ => "Not a crime (justifiable homicide)",
    };

    public static string OffenseLabel(string code) => NibrsOffenses.Find(code) is { } offense ? $"{code} {offense.Name}" : code;

    public static bool IsGroupA(string? code) => NibrsOffenses.Find(code)?.Group == NibrsOffenseGroup.GroupA;

    /// <summary>
    /// A family violence offense (D5, Review PR 3 item 19): the incident is family violence by the state's rule, and the
    /// offense is a crime against a person or a robbery, so the incident's other offenses are not counted as such.
    /// </summary>
    public static bool IsFamilyViolenceOffense(bool incidentIsFamilyViolence, string offenseCode) =>
        incidentIsFamilyViolence && NibrsOffenseGroups.IsPersonCrimeOrRobbery(offenseCode);

    public static string FamilyViolenceRule(StateProfile state) => state.HasTexasNibrsAddendum
        ? "Family violence: the Texas NIBRS addendum's family violence indicator, for crimes against persons and robberies only."
        : "Family violence: crimes against persons and robberies that the report's family violence section says are family violence or, where it says neither yes nor no, where a victim is the offender's family member or current or former intimate partner (the FBI's domestic violence definition).";

    public static string AreaKey(Guid? locationId, string? area, IReadOnlySet<Guid> unreadable) =>
        locationId is not { } id ? NoLocation
        : unreadable.Contains(id) ? UnreadableLocation
        : area ?? NoArea;

    /// <summary>The areas found, in order, then the rows that keep area rows summing to the total (D6).</summary>
    public static IReadOnlyList<ReportHeading> Areas(IEnumerable<string> keys, string kind)
    {
        var found = keys.ToHashSet(StringComparer.Ordinal);
        var headings = found.Where(k => k is not (NoLocation or UnreadableLocation or NoArea))
            .Order(StringComparer.Ordinal)
            .Select(k => new ReportHeading(k, k))
            .ToList();
        if (found.Contains(NoArea))
            headings.Add(new ReportHeading(NoArea, kind == ReportDimensions.City ? "No city recorded" : "No ZIP code recorded"));
        if (found.Contains(UnreadableLocation))
            headings.Add(new ReportHeading(UnreadableLocation, UnreadableLocationLabel));
        headings.Add(new ReportHeading(NoLocation, NoLocationLabel));
        return headings;
    }

    /// <summary>
    /// The locations among <paramref name="ids"/> the reader cannot read (deleted, or outside what their access shows): their
    /// records count, on the "Location not readable" row (D6, D11).
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> UnreadableLocationsAsync(ReportRunContext run, IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        if (wanted.Count == 0)
            return new HashSet<Guid>();
        var readable = await run.Db.Locations.AsNoTracking().Where(l => wanted.Contains(l.Id)).Select(l => l.Id).ToListAsync(cancellationToken);
        return wanted.Except(readable).ToHashSet();
    }

    /// <summary>The headings of <paramref name="keys"/>, in order of their labels, with the "not recorded" row last.</summary>
    public static IReadOnlyList<ReportHeading> ByLabel(IEnumerable<string> keys, Func<string, string> label, string notRecorded) =>
        keys.Distinct(StringComparer.Ordinal)
            .Select(k => new ReportHeading(k, k == NotRecorded ? notRecorded : label(k)))
            .OrderBy(h => h.Key == NotRecorded ? 1 : 0)
            .ThenBy(h => h.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(h => h.Key, StringComparer.Ordinal)
            .ToList();

    /// <summary>The withheld part a reader without <paramref name="permission"/> is told of (D11).</summary>
    public static ReportWithheld Withheld(string what, string permission) => new(what, $"needs {permission}");

    public static ReportRecordKey Incident(Guid id, long number) => new(AuditSubjects.Incident, id, number);
    public static ReportRecordKey Arrest(Guid id, long number) => new(AuditSubjects.Arrest, id, number);
    public static ReportRecordKey Citation(Guid id, long number) => new(AuditSubjects.Citation, id, number);
    public static ReportRecordKey Case(Guid id, long incidentNumber) => new(AuditSubjects.Case, id, incidentNumber);

    public static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
