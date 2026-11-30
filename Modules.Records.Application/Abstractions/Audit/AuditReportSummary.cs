using System.Text.Json.Serialization;

namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// Implemented by the response of every <see cref="AuditKind.Report"/> request (roadmap 1.21, D30), so its audit row can
/// say what the run was. <c>RequestAuditCoverageTests</c> fails for a Report request whose response does not. A method,
/// not a property, so it is never serialized into the response.
/// </summary>
public interface IAuditReportSummary
{
    AuditReportSummary GetAuditReportSummary();
}

/// <summary>Who a report's figures are for (1.21, "Two audiences"). A string on the audit row and in the API.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportAudience>))]
public enum ReportAudience
{
    /// <summary>The agency's own people: counts follow the reader's visibility (D10).</summary>
    Internal,

    /// <summary>Outside the agency: the media blotter and public statistics, under the public rules (D37 to D43).</summary>
    Public,
}

/// <summary>
/// What a report run's audit row records beside the request's own parameters (D30). It names no record: a run reads
/// thousands and shows none, and a drill-down that shows some is audited as a list of them.
/// </summary>
/// <param name="DefinitionKey">
/// The key of the built-in definition that ran (a standard report, the analytics summary, a public table); null for a saved
/// report or a builder definition sent with the request, which the row's criteria hold.
/// </param>
/// <param name="SavedReportId">The saved report that ran; null for any other.</param>
/// <param name="DefinitionVersion">The built-in definition's version, or the saved report's version, at the run.</param>
/// <param name="Audience">Who the figures are for.</param>
/// <param name="From">The first day of the period as applied (a relative period resolved), an agency-local date; null for none.</param>
/// <param name="To">The last day of the period as applied, included.</param>
/// <param name="AsOfUtc">The moment the figures are as of.</param>
/// <param name="RecordsCounted">How many records the figures count: the row's <c>ResultCount</c>.</param>
/// <param name="Cells">How many cells the result shows, totals included.</param>
/// <param name="CellsSuppressed">How many of those were suppressed under the small-number rules (D43); 0 internally.</param>
public sealed record AuditReportSummary(
    string? DefinitionKey,
    Guid? SavedReportId,
    int? DefinitionVersion,
    ReportAudience Audience,
    DateOnly? From,
    DateOnly? To,
    DateTime AsOfUtc,
    int RecordsCounted,
    int Cells,
    int CellsSuppressed);
