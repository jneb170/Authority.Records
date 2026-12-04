using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Modules.Records.Application.Reports.Public;

// What a prepared public output holds (roadmap 1.21, D38 to D43): for each blotter row, the record it is about (for its
// preparer, its issuer and the audit trail) and what prints, built from the allow-list (BlotterElements) only; for a table,
// every figure with how it prints. It is stored as JSON on the prepared output, and its fingerprint is the SHA-256 of what
// prints only (1.19 D20): never a suppressed value, which a fingerprint of a small number would give back.

/// <summary>How a blotter row is treated (D39).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BlotterTreatment>))]
public enum BlotterTreatment
{
    /// <summary>Printed with every element the allow-list gives it.</summary>
    Full,

    /// <summary>
    /// Printed reduced to the crime-against groups of its offenses or charges and the date, with no time, location, number,
    /// offense or charge name (D39(b)).
    /// </summary>
    Reduced,

    /// <summary>
    /// Held for the preparer (D39(c)): a person's age is unknown, or the row's protections could not be read. It prints only
    /// once each such person is confirmed "not under the age at the time".
    /// </summary>
    Held,

    /// <summary>A held row the preparer left out: listed for the preparer and the issuer, never printed.</summary>
    LeftOut,
}

/// <summary>
/// What one blotter row prints: only the elements of <see cref="BlotterElements"/>. Every value is formatted here, so the PDF
/// prints exactly this and nothing else about the record.
/// </summary>
/// <param name="Kind">"Incident" or "Arrest".</param>
/// <param name="Number">The incident number, on a full incident row only (D38: a reporter quotes it to ask for the basic information).</param>
/// <param name="When">When it occurred (an arrest: when it was made), at the agency's time precision; a reduced row, the date alone.</param>
/// <param name="What">The FBI offense names (an arrest: its most serious charge and level); a reduced row, the crime-against groups.</param>
/// <param name="Where">The masked location (D42), the area alone, or null where none prints.</param>
/// <param name="Status">An incident's status, Open or Closed only; null for an arrest and a reduced row.</param>
/// <param name="LinkedIncident">An arrest's linked incident number, where that incident has a full row on this blotter.</param>
public sealed record BlotterPrintedRow(
    string Kind, string? Number, string When, string What, string? Where, string? Status, string? LinkedIncident);

/// <summary>A person whose age the preparer must confirm before a held row prints (D39(c)), by a key that never names them.</summary>
public sealed record BlotterHeldPerson(string Key, string Label, bool Confirmed);

/// <summary>One row of a prepared blotter: the record it is about, its treatment, and what it prints.</summary>
/// <param name="Key">The row's key: <c>incident.{id}</c> or <c>arrest.{id}</c>.</param>
/// <param name="Reference">The record's number as the agency writes it, for the preparer and the issuer; printed only where <see cref="BlotterPrintedRow.Number"/> says.</param>
/// <param name="Unreadable">The row's protections could not be read: it stays held until it is left out (fails closed).</param>
public sealed record BlotterRowContent(
    string Key, string RecordType, Guid RecordId, string Reference, BlotterTreatment Treatment,
    IReadOnlyList<BlotterHeldPerson> HeldPeople, bool Unreadable, BlotterPrintedRow Printed)
{
    /// <summary>The row prints: a full or reduced row, a held row only once every age on it is confirmed.</summary>
    [JsonIgnore]
    public bool Prints => Treatment is BlotterTreatment.Full or BlotterTreatment.Reduced;
}

/// <summary>A prepared media blotter (D38): its date, its rows in print order, the agency's marking and what the blotter says about itself.</summary>
/// <param name="Marking">The agency's <c>BlotterMarking</c>, printed on every page (D41); empty for none.</param>
public sealed record BlotterContent(DateOnly Date, IReadOnlyList<BlotterRowContent> Rows, string Marking, IReadOnlyList<string> Notes);

/// <summary>How a figure of a public table is shown (D43).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PublicSuppression>))]
public enum PublicSuppression
{
    /// <summary>Shown as counted, zeros included.</summary>
    None,

    /// <summary>Under the agency's smallest count: prints "fewer than" it.</summary>
    Small,

    /// <summary>Withheld so another figure, a total or an earlier issue cannot give a small one back.</summary>
    Complementary,
}

/// <summary>A column of a public table.</summary>
public sealed record PublicHeading(string Key, string Label);

/// <summary>One figure of a public table: its count, and how it is shown.</summary>
public sealed record PublicTableCell(string Column, int Value, PublicSuppression Suppression)
{
    [JsonIgnore]
    public bool Suppressed => Suppression != PublicSuppression.None;

    /// <summary>The figure as it prints: the count, "fewer than 5", or "withheld".</summary>
    public string Printed(int minimum) => Suppression switch
    {
        PublicSuppression.Small => $"fewer than {minimum}",
        PublicSuppression.Complementary => "withheld",
        _ => Value.ToString("#,##0", System.Globalization.CultureInfo.InvariantCulture),
    };
}

/// <summary>A row of a public table.</summary>
public sealed record PublicTableRow(string Key, string Label, IReadOnlyList<PublicTableCell> Cells);

/// <summary>A prepared table of public statistics (D41): its shape, every figure, and the lines every page carries.</summary>
/// <param name="Marking">The agency's <c>BlotterMarking</c>, printed on every page (D41); empty for none.</param>
/// <param name="Notes">"Preliminary as of …", the small-number rule, and how it stands to the NIBRS submission.</param>
/// <param name="Counting">"How this is counted": the table's definitions.</param>
/// <param name="Minimum">The smallest count it prints (<c>PublicMinimumCellCount</c>), for "fewer than".</param>
/// <param name="RecordsCounted">The records counted, each once, for the audit row (D30); never printed.</param>
public sealed record PublicTableContent(
    string Table, string Title, string Period, DateOnly From, DateOnly To, string Unit, string RowHeading,
    IReadOnlyList<PublicHeading> Columns, IReadOnlyList<PublicTableRow> Rows, PublicTableRow? Total, string Marking,
    IReadOnlyList<string> Notes, string Counting, int Minimum, int RecordsCounted)
{
    /// <summary>Every figure, the total row's included.</summary>
    [JsonIgnore]
    public IEnumerable<(string Row, PublicTableCell Cell)> AllCells =>
        Rows.Append(Total).OfType<PublicTableRow>().SelectMany(r => r.Cells.Select(c => (r.Key, c)));
}

/// <summary>Stores and fingerprints prepared content.</summary>
public static class PublicOutputContent
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static string Serialize<T>(T content) => JsonSerializer.Serialize(content, Json);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Json) ?? throw new InvalidOperationException("A prepared output's content could not be read.");

    /// <summary>
    /// The fingerprint of a blotter (1.19 D20): its date, the rows that print in their order, and the lines every page carries.
    /// A held row that does not print, a left-out row and every internal reference are outside it.
    /// </summary>
    public static string Fingerprint(BlotterContent content) => Hash(new
    {
        content.Date,
        Rows = content.Rows.Where(r => r.Prints).Select(r => r.Printed).ToList(),
        content.Marking,
        content.Notes,
    });

    /// <summary>The fingerprint of a public table: its shape and every figure as it prints, never a suppressed value.</summary>
    public static string Fingerprint(PublicTableContent content) => Hash(new
    {
        content.Table, content.Title, content.Period, content.From, content.To, content.Unit, content.RowHeading, content.Columns,
        Rows = content.Rows.Append(content.Total).OfType<PublicTableRow>()
            .Select(r => new { r.Key, r.Label, Cells = r.Cells.Select(c => new { c.Column, Shown = c.Printed(content.Minimum) }).ToList() })
            .ToList(),
        content.Marking,
        content.Notes,
        content.Counting,
    });

    private static string Hash(object printed) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(printed, Json))));
}
