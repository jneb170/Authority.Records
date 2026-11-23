namespace Modules.Records.Application.Names.Commands.CreateName;

/// <summary>The name record a create request ended on.</summary>
/// <param name="RecordNumber">The new record, or the existing one automatic linking used instead.</param>
/// <param name="LinkedToExisting">True when automatic linking used an existing record and created nothing.</param>
/// <param name="DetailsProposed">
/// When linked: the fields the request filled in that the existing record does not hold with the
/// same value, by display name ("Primary phone", "Height"). They were not written to the record;
/// they wait on it as a proposed update for someone who can edit it to copy in or dismiss.
/// Names only, never the values.
/// </param>
public sealed record CreateNameResult(long RecordNumber, bool LinkedToExisting, IReadOnlyList<string>? DetailsProposed = null);
