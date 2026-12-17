using System.Globalization;

namespace Modules.Records.Application.Relationships.Queries.GetRecordRelationships;

/// <summary>
/// A related record's address in the React app (classic retirement B3): the record type's <c>by-number</c> route, which
/// reads the record by its number and replaces itself with the record's own screen. The classic record pages these
/// addresses named until B3 are going one by one; their old addresses redirect where a page has gone
/// (<c>ClassicRedirects</c>).
/// </summary>
public static class RecordRelationshipAddresses
{
    /// <summary>The React app's path (<c>WebAppEndpoints.BasePath</c> in the UI host).</summary>
    private const string App = "/app";

    /// <summary><c>/app/{area}/by-number/{number}</c> for one of <see cref="RecordRelationshipRecordTypes"/>.</summary>
    public static string Of(string recordType, long recordNumber) =>
        $"{App}/{AreaOf(recordType)}/by-number/{recordNumber.ToString(CultureInfo.InvariantCulture)}";

    private static string AreaOf(string recordType) => recordType switch
    {
        RecordRelationshipRecordTypes.Incident => "incidents",
        RecordRelationshipRecordTypes.Arrest => "arrests",
        RecordRelationshipRecordTypes.Citation => "citations",
        RecordRelationshipRecordTypes.Name => "names",
        RecordRelationshipRecordTypes.Location => "locations",
        _ => throw new ArgumentOutOfRangeException(nameof(recordType), recordType, "Not a record type the graph shows."),
    };
}
