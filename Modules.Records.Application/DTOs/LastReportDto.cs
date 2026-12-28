namespace Modules.Records.Application.DTOs;

/// <summary>
/// The newest report of the caller's agency that a person, a vehicle or an item of property is on, among those the caller may
/// open (roadmap 4.13). A report left out because the caller may not open it, or because it withholds who the person or whose the
/// vehicle is, is not told of: null reads the same with one and without.
/// </summary>
/// <param name="ReportType"><c>Incident</c>, <c>Arrest</c> or <c>Citation</c>.</param>
/// <param name="Date">
/// The report's own date, in the zone it was entered in: when an incident occurred (or, not said, when it was reported, or
/// entered), when the arrest was made, when the citation was issued. Never the day somebody was added to the report.
/// </param>
/// <param name="IsVoided">The report was voided. It is named only when there is no other.</param>
public sealed record LastReportDto(
    string ReportType,
    Guid ReportId,
    long RecordNumber,
    string? ReportNumber,
    DateOnly Date,
    bool IsVoided);

/// <param name="LastReport">
/// Null when no report the caller may open names the person in a part they may read (its property needs <c>property.read</c> and its
/// vehicles <c>vehicle.read</c>) and by their name, not a pseudonym; it does not say whether another does.
/// </param>
/// <param name="WithheldReportTypes">
/// The report types left out because the caller cannot read them (<c>Incident</c>, <c>Arrest</c>, <c>Citation</c>), in that order,
/// whoever the person is; empty when nothing is withheld.
/// </param>
public sealed record NameLastReportDto(LastReportDto? LastReport, IReadOnlyList<string> WithheldReportTypes);
