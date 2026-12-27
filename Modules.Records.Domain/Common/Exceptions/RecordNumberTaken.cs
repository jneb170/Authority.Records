namespace Modules.Records.Domain.Common.Exceptions;

/// <summary>
/// The refusal of a number that another record of its type in the agency has (roadmap 3.10): <c>incident.number.taken</c>, <c>arrest.number.taken</c>
/// or <c>citation.number.taken</c>. The same words whichever record has it, a deleted one or one the user may not open included, so it says nothing of
/// that record.
/// </summary>
public static class RecordNumberTaken
{
    /// <param name="recordType">One of <see cref="InvolvementOwnerTypes"/>, or null when it is not known.</param>
    /// <param name="number">The number as it was typed, or null when it is not known.</param>
    /// <param name="cause">The database's own refusal, when that is what found it.</param>
    public static DomainException Refusal(string? recordType, string? number, Exception? cause = null) =>
        new($"{Noun(recordType)}.number.taken", Sentence(recordType, number), cause!);

    /// <summary>What the user is told.</summary>
    public static string Sentence(string? recordType, string? number) =>
        $"Another {Noun(recordType)} in your agency already has {(number is null ? "this number" : $"the number {number}")}.";

    private static string Noun(string? recordType) => recordType switch
    {
        InvolvementOwnerTypes.Incident => "incident",
        InvolvementOwnerTypes.Arrest => "arrest",
        InvolvementOwnerTypes.Citation => "citation",
        _ => "record",
    };
}
