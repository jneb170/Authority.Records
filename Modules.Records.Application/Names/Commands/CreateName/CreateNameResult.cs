namespace Modules.Records.Application.Names.Commands.CreateName;

/// <summary>
/// The outcome of <see cref="CreateNameCommand"/>.
/// </summary>
/// <param name="RecordNumber">The record number of the name to use: the new one, or the existing one it was linked to.</param>
/// <param name="LinkedToExisting">
/// True when automatic linking is switched on for the jurisdiction and the entry's FBI number
/// matched exactly one existing person, so no new record was created.
/// </param>
public sealed record CreateNameResult(long RecordNumber, bool LinkedToExisting);
