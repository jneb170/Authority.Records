namespace Modules.Records.Application.ReadModels;

/// <summary>
/// A record's read model as far as its creation goes: its id and number, and who created it and when. Lets one query
/// read the user's own records of several types alike.
/// </summary>
public interface IStampedReadModel
{
    Guid Id { get; }
    long RecordNumber { get; }
    Guid CreatedBy { get; }
    DateTime CreatedAtUtc { get; }
}
