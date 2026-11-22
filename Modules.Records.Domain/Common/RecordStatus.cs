namespace Modules.Records.Domain.Common;

public enum RecordStatus
{
    Draft = 0,
    Open = 1,
    Closed = 2,
    Archived = 3,

    /// <summary>
    /// The record was opened in error (a duplicate, a wrong call, a test entry) after it became
    /// part of the record. It keeps its number and stays visible, read-only, with the reason it
    /// was voided. Final: a voided record can't move to any other status (issue #122).
    /// </summary>
    Voided = 4
}


