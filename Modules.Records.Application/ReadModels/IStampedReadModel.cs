namespace Modules.Records.Application.ReadModels;

/// <summary>
/// A record's read model as far as its own stamps go: its id and number, who created it and when, and who last edited it
/// and when (<see cref="RecordEdits"/>). Lets one query read the user's own records of several types alike.
/// </summary>
public interface IStampedReadModel
{
    Guid Id { get; }
    long RecordNumber { get; }
    Guid CreatedBy { get; }

    /// <summary>Who last edited the record after its creation; null until someone does.</summary>
    Guid? ModifiedBy { get; }

    DateTime CreatedAtUtc { get; }
    DateTime UpdatedAtUtc { get; }
}
