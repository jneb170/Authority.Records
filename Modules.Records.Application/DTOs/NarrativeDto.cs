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

    /// <summary>
    /// For a caller who sees a victim's true name: the title, and the text, with the details of each victim with a
    /// pseudonym on a record the narrative is on replaced by the pseudonym, as others are shown them, to save in their
    /// place (roadmap 1.27, the correction of free text that names a victim). Each null when it holds none, or for anyone
    /// else.
    /// </summary>
    public string? TitleWithPseudonym { get; init; }

    /// <inheritdoc cref="TitleWithPseudonym"/>
    public string? ContentWithPseudonym { get; init; }

    /// <summary>The narrative as a screen shows it under <paramref name="screen"/> (roadmap 1.27).</summary>
    internal NarrativeDto Screened(Release.Pseudonyms.ScreenSubstitution screen)
    {
        if (screen.IsNothing)
            return this;
        var title = screen.Text(Title) ?? Title;
        var content = screen.Text(Content) ?? Content;
        var correctedTitle = screen.Corrected(Title);
        var correctedContent = screen.Corrected(Content);
        return this with
        {
            Title = title,
            Content = content,
            TextWithheld = !string.Equals(title, Title, StringComparison.Ordinal) || !string.Equals(content, Content, StringComparison.Ordinal),
            // Both, or neither: the correction replaces the title and the text together.
            TitleWithPseudonym = correctedTitle is null && correctedContent is null ? null : correctedTitle ?? Title,
            ContentWithPseudonym = correctedTitle is null && correctedContent is null ? null : correctedContent ?? Content,
        };
    }
}
