namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>Where a NIBRS submission stands (roadmap 1.15, D1; <c>Documents/specs/1.15-nibrs-submission.md</c>).</summary>
public enum NibrsSubmissionStatus
{
    /// <summary>Asked for; the background worker is building its items and file (D18).</summary>
    Preparing,

    /// <summary>Built: its file can be downloaded, sent, or the submission discarded.</summary>
    Prepared,

    /// <summary>The build failed; discarded, or prepared again.</summary>
    Failed,

    /// <summary>Never sent: replaced by a newer preparation, or discarded by the clerk (D17).</summary>
    Discarded,

    /// <summary>Recorded as sent to the state program; waits for its responses.</summary>
    Sent,

    /// <summary>Sent, but the state never received or processed it (D16): its reports are due again.</summary>
    Withdrawn,

    /// <summary>Every item it sent has an outcome.</summary>
    Closed,
}

/// <summary>What a submission does with one report (roadmap 1.15, D4).</summary>
public enum NibrsSubmissionAction
{
    /// <summary>A first report: Group A action I, Group B action A.</summary>
    Report,

    /// <summary>A report the state accepted that changed: a D with the accepted keys, then the whole report again.</summary>
    Replace,

    /// <summary>A report the state holds that is no longer reported: a D with the accepted keys.</summary>
    Delete,

    /// <summary>The Level 0 zero report for the month (D20); no record.</summary>
    ZeroReport,
}

/// <summary>What the state did with one item of a sent submission (roadmap 1.15, D13 to D16).</summary>
public enum NibrsSubmissionOutcome
{
    /// <summary>Not sent: the submission is not sent yet, or the item is held.</summary>
    None,

    /// <summary>Sent; no outcome yet.</summary>
    Pending,

    Accepted,
    AcceptedWithWarnings,
    Rejected,

    /// <summary>The submission was withdrawn before any outcome (D16): the report is due again.</summary>
    Withdrawn,

    /// <summary>A rejection the clerk marked resolved with no change needed (D15).</summary>
    Resolved,
}

/// <summary>Where an item's outcome came from (roadmap 1.15, D13).</summary>
public enum NibrsOutcomeSource
{
    /// <summary>A response file loaded against the submission.</summary>
    Response,

    /// <summary>Recorded by the clerk, for a response not in the FBI's layout, or one that cannot say which half failed.</summary>
    Clerk,
}

/// <summary>A line the state returned (roadmap 1.15, D13).</summary>
public enum NibrsSubmissionResultKind
{
    Error,
    Warning,
}

/// <summary>The kind of a response file, by its longest line (roadmap 1.15, "Responses").</summary>
public enum NibrsSubmissionResponseKind
{
    /// <summary>The FBI's Error Data Set: 146-character records.</summary>
    ErrorDataSet,

    /// <summary>The FBI's Warning Data Set: 149-character records.</summary>
    WarningDataSet,

    /// <summary>Neither: kept, matches nothing; the clerk records outcomes by hand.</summary>
    Other,
}

/// <summary>
/// The file formats a submission is written in (roadmap 1.15, D7), as stored. The writer's own enum
/// (<c>NibrsSubmissionFormat</c>, PR 2) carries the same names; the column holds the name, so either reads it.
/// </summary>
public static class NibrsSubmissionFormats
{
    /// <summary>The FBI's flat file: Levels 0 to 7, never a Texas segment.</summary>
    public const string FbiFlatFile = "FbiFlatFile";

    /// <summary>The FBI's Levels 0 to 7 with Texas DPS Segment Levels 8 and 9.</summary>
    public const string TexasDpsFlatFile = "TexasDpsFlatFile";

    public const int MaxLength = 30;

    public static readonly IReadOnlyList<string> All = [FbiFlatFile, TexasDpsFlatFile];
}

/// <summary>An arrest or citation behind one of a report's arrestees, which the file's download names in its audit (D23).</summary>
public sealed record NibrsContributingRecord(NibrsReportSourceKind Kind, Guid Id)
{
    /// <summary>The stored form: <c>Arrest:id</c> or <c>Citation:id</c>, joined by spaces.</summary>
    public static string Join(IEnumerable<NibrsContributingRecord> records) =>
        string.Join(' ', records.Distinct().Select(r => $"{r.Kind}:{r.Id:D}"));

    /// <summary>Reads <see cref="Join"/>'s form back; a part it cannot read is skipped.</summary>
    public static IReadOnlyList<NibrsContributingRecord> Split(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return [];
        var records = new List<NibrsContributingRecord>();
        foreach (var part in stored.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = part.IndexOf(':');
            if (colon > 0
                && Enum.TryParse<NibrsReportSourceKind>(part[..colon], ignoreCase: false, out var kind)
                && kind != NibrsReportSourceKind.Incident
                && Guid.TryParse(part[(colon + 1)..], out var id))
            {
                records.Add(new NibrsContributingRecord(kind, id));
            }
        }
        return records;
    }
}
