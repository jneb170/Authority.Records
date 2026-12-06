namespace Modules.Records.Application.DTOs;

public sealed record NarrativeDto(
    Guid Id,
    long RecordNumber,
    Guid JurisdictionId,
    string Title,
    string Content,
    bool IsLocked,
    Guid? LockedByUserId,
    Guid CreatedBy,
    Guid? ModifiedBy,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    bool IsSupplement = false)
{
    /// <summary>
    /// The record's content version (1.25 PR 5), to send back as <c>expectedVersion</c> with a save; a save over a
    /// newer one is refused. It is a version at which the record and this answer's content agreed: the read model's
    /// row carries the version it was copied with, and <c>RecordVersionBehavior</c> keeps it where it is still the
    /// record's, and gives one that matches nothing where a projection has left the row behind (so a save made from
    /// the older content is refused).
    /// </summary>
    public Guid Version { get; init; }

    /// <summary>
    /// A supplement's review state (1.1 PR 6), one of <c>ReviewStatuses</c>: NotRequired, NotSubmitted, Pending, Returned
    /// or Approved. Null for a report narrative, which is reviewed with its report.
    /// </summary>
    public string? SupplementReviewStatus { get; init; }

    /// <summary>
    /// The title or text names a victim who has a pseudonym and was shown with their name, phone, address or date of birth
    /// replaced, since the caller may not see them (roadmap 1.27). Only a user who may can change it.
    /// </summary>
    public bool TextWithheld { get; init; }

    /// <summary>The narrative as a screen shows it under <paramref name="screen"/> (roadmap 1.27).</summary>
    internal NarrativeDto Screened(Release.Pseudonyms.ScreenSubstitution screen)
    {
        var title = screen.Text(Title) ?? Title;
        var content = screen.Text(Content) ?? Content;
        return this with
        {
            Title = title,
            Content = content,
            TextWithheld = !string.Equals(title, Title, StringComparison.Ordinal) || !string.Equals(content, Content, StringComparison.Ordinal),
        };
    }
}
