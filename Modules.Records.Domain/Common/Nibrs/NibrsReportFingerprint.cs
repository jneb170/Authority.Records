using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The fingerprint of a reportable projection (roadmap 1.2, specification section 5): SHA-256 over a canonical
/// serialization (fixed field order, invariant culture, segments in sequence order), prefixed with the projection
/// version. The ORI and the submission month and year are not part of it: an ORI change is an agency-level event the
/// records staff resolve with the state program, and must not mark every report changed at once. The same record gives
/// the same fingerprint on every run, machine, culture and time zone: every value is a code, a number or a date already
/// taken in the record's own zone, and is written without the current culture.
/// </summary>
public static class NibrsReportFingerprint
{
    /// <summary>The longest fingerprint: "v", up to five digits of version, ":" and 64 hexadecimal digits.</summary>
    public const int MaxLength = 80;

    /// <summary>The segment groups of a Group A report, in sequence order, as <see cref="Segments"/> names them.</summary>
    public const string Administrative = "Administrative";
    public const string Offense = "Offense";
    public const string Property = "Property";
    public const string Victim = "Victim";
    public const string Offender = "Offender";
    public const string Arrestee = "Arrestee";
    public const string TexasFamilyViolence = "TexasFamilyViolence";
    public const string TexasSexualAssault = "TexasSexualAssault";

    /// <summary>Segment 8's drug seizure part (roadmap 1.10N), a group written only when the report has it (D13).</summary>
    public const string TexasDrugSeizure = "TexasDrugSeizure";

    /// <summary>The one segment of a Group B report.</summary>
    public const string GroupBArrest = "GroupBArrest";

    /// <summary>"v1:" and the SHA-256 of the canonical serialization, in lower-case hexadecimal.</summary>
    public static string Of(INibrsReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var text = new StringBuilder()
            .Append("NIBRS ").Append(report.ReportType.ToString()).Append(" projection ")
            .Append(report.Version.ToString(CultureInfo.InvariantCulture)).Append('\n');
        foreach (var (segment, canonical) in Segments(report))
            text.Append('[').Append(segment).Append("]\n").Append(canonical);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
        return "v" + report.Version.ToString(CultureInfo.InvariantCulture) + ":" + Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// The canonical serialization of each segment group, in sequence order. Two reports whose group is written the
    /// same report it the same; <see cref="ChangedSegments"/> compares them.
    /// </summary>
    public static IReadOnlyList<(string Segment, string Canonical)> Segments(INibrsReport report) => report switch
    {
        NibrsIncidentReport incident => IncidentSegments(incident),
        NibrsGroupBArrestReport groupB => [(GroupBArrest, Canonical(w => Write(w, groupB.Arrestee)))],
        _ => throw new ArgumentException($"Unknown NIBRS report {report.GetType().Name}.", nameof(report)),
    };

    /// <summary>
    /// The segment groups that differ between what the state accepted and what the record reports now, in sequence
    /// order: those of either report, so a group the accepted report had and the current one lacks is named too
    /// (specification 1.10N, D13). Every group of both differs when the two were built by different projection versions
    /// or are different kinds of report, since their canonical forms are not comparable.
    /// </summary>
    public static IReadOnlyList<string> ChangedSegments(INibrsReport accepted, INibrsReport current)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        ArgumentNullException.ThrowIfNull(current);
        var before = Segments(accepted).ToDictionary(s => s.Segment, s => s.Canonical, StringComparer.Ordinal);
        var now = Segments(current).ToDictionary(s => s.Segment, s => s.Canonical, StringComparer.Ordinal);
        var comparable = accepted.Version == current.Version && accepted.ReportType == current.ReportType;

        return before.Keys.Union(now.Keys, StringComparer.Ordinal)
            .Where(segment => !comparable
                              || !before.TryGetValue(segment, out var was)
                              || !now.TryGetValue(segment, out var isNow)
                              || was != isNow)
            .OrderBy(SequenceOrder)
            .ToList();
    }

    /// <summary>The segment groups in sequence order, which <see cref="ChangedSegments"/> lists them in.</summary>
    private static readonly string[] SegmentOrder =
        [Administrative, Offense, Property, Victim, Offender, Arrestee, TexasFamilyViolence, TexasDrugSeizure, TexasSexualAssault, GroupBArrest];

    private static int SequenceOrder(string segment)
    {
        var index = Array.IndexOf(SegmentOrder, segment);
        return index < 0 ? SegmentOrder.Length : index;
    }

    /// <summary>How a segment group is named to records staff.</summary>
    public static string Describe(string segment) => segment switch
    {
        Administrative => "Administrative",
        Offense => "Offense",
        Property => "Property",
        Victim => "Victim",
        Offender => "Offender",
        Arrestee => "Arrestee",
        TexasFamilyViolence => "Texas family violence (Segment 8)",
        TexasDrugSeizure => "Texas drug seizure (Segment 8)",
        TexasSexualAssault => "Texas sexual assault (Segment 9)",
        GroupBArrest => "Group B arrest",
        _ => segment,
    };

    private static IReadOnlyList<(string, string)> IncidentSegments(NibrsIncidentReport report)
    {
        var a = report.Administrative;
        List<(string, string)> segments =
        [
            // DE 1 (the ORI) is left out on purpose: see the class summary.
            (Administrative, Canonical(w => w
                .Field("DE2", a.IncidentNumber)
                .Field("DE2A", a.CargoTheft)
                .Field("DE3", a.IncidentDate)
                .Field("DE3R", a.ReportDateIndicator)
                .Field("DE3H", a.IncidentHour)
                .Field("DE4", a.ExceptionalClearance)
                .Field("DE5", a.ExceptionalClearanceDate))),
            (Offense, Canonical(w =>
            {
                foreach (var o in report.Offenses)
                {
                    w.Item()
                        .Field("DE6", o.OffenseCode)
                        .Field("DE7", o.AttemptedCompleted)
                        .Field("DE8", o.OffenderSuspectedOfUsing)
                        .Field("DE8A", o.BiasMotivations)
                        .Field("DE9", o.LocationType)
                        .Field("DE10", o.PremisesEntered)
                        .Field("DE11", o.MethodOfEntry)
                        .Field("DE12", o.CriminalActivities)
                        .Field("DE13", o.Weapons);
                }
            })),
            // Roadmap 1.10N, D13: with no segment the group is exactly "count=0", the form every report had before the
            // Property Segment was built, so a report that needs none keeps its fingerprint.
            (Property, Canonical(w =>
            {
                w.Field("count", report.Property.Count);
                foreach (var p in report.Property)
                {
                    w.Item()
                        .Field("DE14", p.LossType)
                        .Field("descriptions", p.Descriptions.Count);
                    foreach (var d in p.Descriptions)
                        w.Field("DE15", d.Code).Field("DE16", d.Value).Field("DE17", d.DateRecovered);
                    w.Field("DE18", p.StolenVehicles)
                        .Field("DE19", p.RecoveredVehicles)
                        .Field("drugs", p.Drugs.Count);
                    foreach (var drug in p.Drugs)
                    {
                        w.Field("DE20", drug.DrugType)
                            .Field("DE21", drug.Quantity?.ToString("0.000", CultureInfo.InvariantCulture))
                            .Field("DE22", drug.Measurement);
                    }
                }
            })),
            (Victim, Canonical(w =>
            {
                foreach (var v in report.Victims)
                {
                    w.Item()
                        .Field("DE23", v.SequenceNumber)
                        .Field("DE24", v.OffenseCodes)
                        .Field("DE25", v.VictimType)
                        .Field("DE25A", v.OfficerActivity)
                        .Field("DE25B", v.OfficerAssignment)
                        .Field("DE25C", v.OfficerOtherOri)
                        .Field("DE26", v.Age)
                        .Field("DE27", v.Sex)
                        .Field("DE28", v.Race)
                        .Field("DE29", v.Ethnicity)
                        .Field("DE30", v.ResidentStatus)
                        .Field("DE31", v.Circumstances)
                        .Field("DE32", v.JustifiableHomicideCircumstance)
                        .Field("DE33", v.Injuries)
                        .Field("DE34-35", v.Relationships.Select(r => r.ToString()).ToList());
                }
            })),
            (Offender, Canonical(w =>
            {
                foreach (var o in report.Offenders)
                {
                    w.Item()
                        .Field("DE36", o.SequenceNumber)
                        .Field("DE37", o.Age)
                        .Field("DE38", o.Sex)
                        .Field("DE39", o.Race)
                        .Field("DE39A", o.Ethnicity);
                }
            })),
            (Arrestee, Canonical(w =>
            {
                foreach (var arrestee in report.Arrestees)
                    Write(w.Item(), arrestee);
            })),
            (TexasFamilyViolence, Canonical(w => w
                .Field("present", report.TexasFamilyViolence is not null ? "Y" : "N")
                .Field("T2", report.TexasFamilyViolence?.FamilyViolence))),
            (TexasSexualAssault, Canonical(w =>
            {
                foreach (var line in report.TexasSexualAssault)
                {
                    w.Item()
                        .Field("victim", line.VictimSequenceNumber)
                        .Field("offender", line.OffenderSequenceNumber)
                        .Field("codes", line.Codes)
                        .Field("atn", line.ArrestTransactionNumber)
                        .Field("arrestee", line.ArresteeSequenceNumber)
                        .Field("extended", line.Extended is not null ? "Y" : "N");
                    if (line.Extended is { } e)
                    {
                        w.Field("victimAge", e.VictimAge).Field("victimSex", e.VictimSex).Field("victimRace", e.VictimRace)
                            .Field("victimEthnicity", e.VictimEthnicity)
                            .Field("offenderAge", e.OffenderAge).Field("offenderSex", e.OffenderSex).Field("offenderRace", e.OffenderRace)
                            .Field("offenderEthnicity", e.OffenderEthnicity)
                            .Field("relationship", e.Relationship)
                            .Field("weapons", e.Weapons)
                            .Field("injuries", e.Injuries)
                            .Field("location", e.LocationType)
                            .Field("using", e.OffenderSuspectedOfUsing)
                            .Field("bias", e.BiasMotivations);
                    }
                }
            })),
        ];

        // Roadmap 1.10N, D13: appended after Segment 9 and only when present, so a report without it keeps the bytes it had.
        if (report.TexasDrugSeizure is { } seizure)
        {
            segments.Add((TexasDrugSeizure, Canonical(w =>
            {
                w.Field("drugs", seizure.Drugs.Count);
                foreach (var drug in seizure.Drugs)
                {
                    w.Field("DE20", drug.DrugType)
                        .Field("DE21", drug.Quantity?.ToString("0.000", CultureInfo.InvariantCulture))
                        .Field("DE22", drug.Measurement);
                }

                w.Field("T4", seizure.MarijuanaFieldType)
                    .Field("T5", seizure.MarijuanaFieldCount)
                    .Field("labs", seizure.Labs.Count);
                foreach (var labs in seizure.Labs)
                    w.Field("T6", labs);
                w.Field("precursors", seizure.Precursors.Count);
                foreach (var precursor in seizure.Precursors)
                    w.Field("T8", precursor.Quantity).Field("T9", precursor.Measurement);
            })));
        }

        return segments;
    }

    private static void Write(CanonicalWriter w, NibrsArresteeSegment a) => w
        .Field("DE40", a.SequenceNumber)
        .Field("DE41", a.TransactionNumber)
        .Field("DE42", a.ArrestDate)
        .Field("DE43", a.TypeOfArrest)
        .Field("DE44", a.MultipleArresteeIndicator)
        .Field("DE45", a.ArrestOffenseCode)
        .Field("DE46", a.ArmedWith)
        .Field("DE47", a.Age)
        .Field("DE48", a.Sex)
        .Field("DE49", a.Race)
        .Field("DE50", a.Ethnicity)
        .Field("DE51", a.ResidentStatus)
        .Field("DE52", a.JuvenileDisposition);

    private static string Canonical(Action<CanonicalWriter> write)
    {
        var writer = new CanonicalWriter();
        write(writer);
        return writer.ToString();
    }

    /// <summary>
    /// Writes one field per line as <c>name=value</c>, where a value is "-" for blank or its length, a colon and its
    /// text, so no value can be mistaken for a separator. Numbers and dates are written in the invariant culture.
    /// </summary>
    private sealed class CanonicalWriter
    {
        private readonly StringBuilder _text = new();

        public CanonicalWriter Item()
        {
            _text.Append("--\n");
            return this;
        }

        public CanonicalWriter Field(string name, string? value)
        {
            _text.Append(name).Append('=');
            if (value is null)
                _text.Append('-');
            else
                _text.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
            _text.Append('\n');
            return this;
        }

        public CanonicalWriter Field(string name, int? value) =>
            Field(name, value?.ToString(CultureInfo.InvariantCulture));

        public CanonicalWriter Field(string name, long? value) =>
            Field(name, value?.ToString(CultureInfo.InvariantCulture));

        public CanonicalWriter Field(string name, DateOnly? value) =>
            Field(name, value?.ToString("yyyyMMdd", CultureInfo.InvariantCulture));

        public CanonicalWriter Field(string name, IReadOnlyList<string> values)
        {
            var list = new StringBuilder().Append(values.Count.ToString(CultureInfo.InvariantCulture)).Append('[');
            foreach (var value in values)
                list.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
            return Field(name, list.Append(']').ToString());
        }

        public override string ToString() => _text.ToString();
    }
}

/// <summary>
/// The JSON a report is kept in when the state accepts it (<c>NibrsReportState.AcceptedProjection</c>): the projection
/// version, the report type and the report. Read back to say which segments changed since.
/// </summary>
public static class NibrsReportJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed record Envelope(int Version, NibrsReportType ReportType, JsonElement Report);

    public static string Serialize(INibrsReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var body = report switch
        {
            NibrsIncidentReport incident => JsonSerializer.SerializeToElement(incident, Options),
            NibrsGroupBArrestReport groupB => JsonSerializer.SerializeToElement(groupB, Options),
            _ => throw new ArgumentException($"Unknown NIBRS report {report.GetType().Name}.", nameof(report)),
        };
        return JsonSerializer.Serialize(new Envelope(report.Version, report.ReportType, body), Options);
    }

    /// <summary>The report kept in <paramref name="json"/>, or null when it cannot be read as this projection version's.</summary>
    public static INibrsReport? TryRead(string? json) => Read(json, anyVersion: false);

    /// <summary>
    /// The report kept in <paramref name="json"/> read as this version's records whatever version it was kept with, or null
    /// when its shape cannot be read so. Only for what a version leaves alone (roadmap 1.15: whether the state holds a
    /// standalone Texas Segment 9, the dates property was recovered), never to compare segments or fingerprints.
    /// </summary>
    public static INibrsReport? TryReadAnyVersion(string? json) => Read(json, anyVersion: true);

    private static INibrsReport? Read(string? json, bool anyVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(json, Options);
            if (envelope is null || (!anyVersion && envelope.Version != NibrsReportProjection.ProjectionVersion))
                return null;
            return envelope.ReportType switch
            {
                NibrsReportType.GroupAIncident => envelope.Report.Deserialize<NibrsIncidentReport>(Options),
                NibrsReportType.GroupBArrest => envelope.Report.Deserialize<NibrsGroupBArrestReport>(Options),
                _ => null,
            };
        }
        // A projection kept by an older shape of this version's records cannot be compared segment by segment; the
        // caller then says only that the report changed. Never thrown on to the tracker.
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The projection version <paramref name="json"/> was kept with, or null when it cannot be read.</summary>
    public static int? VersionOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty(nameof(Envelope.Version), out var version) && version.TryGetInt32(out var value)
                ? value
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
