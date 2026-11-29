namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Recomputes every record's restrictions and access grants from the records as they stand (roadmap 1.3, D14): the
/// read-model rebuild and the start-up backfill call it, so a restriction a save missed, or one from before 1.3, is
/// repaired. Runs in system mode, in one transaction.
/// </summary>
public interface IRecordRestrictionMaintenance
{
    /// <summary>Recomputes the records of <paramref name="jurisdictionId"/>, or of every jurisdiction when null.</summary>
    Task RecomputeAsync(Guid? jurisdictionId, CancellationToken cancellationToken);
}
