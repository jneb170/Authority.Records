namespace Modules.Records.Domain.Common;

/// <summary>
/// The supplied items of the <see cref="PicklistTypes.NarrativeKind"/> list, by their <c>Value</c> (post-MVP item 12). An agency
/// relabels them, switches them off and adds its own; a narrative stores the item's id. A value is what names a kind across
/// agencies: a region's narrative template serves many, each with items of its own, so a template names a kind by value.
/// </summary>
public static class NarrativeKinds
{
    public const string Report = "Report";
    public const string ArrestNarrative = "ArrestNarrative";
    public const string Statement = "Statement";
    public const string FollowUp = "FollowUp";
    public const string Other = "Other";

    /// <summary>The longest value, which is a picklist item's (<c>CreatePicklistItemCommandValidator</c>).</summary>
    public const int ValueMaxLength = 100;

    /// <summary>
    /// The value a new narrative's form starts with, which the writer can change or clear: a report on an incident, an arrest
    /// narrative on an arrest, a follow-up for a supplement, and nothing on a citation. Only a form proposes it, and only while
    /// the agency has that item switched on: a narrative saved with no kind keeps none.
    /// </summary>
    public static string? StartingValue(string ownerType, bool isSupplement) => ownerType switch
    {
        NarrativeOwnerTypes.Incident => isSupplement ? FollowUp : Report,
        NarrativeOwnerTypes.Arrest => ArrestNarrative,
        _ => null,
    };
}
