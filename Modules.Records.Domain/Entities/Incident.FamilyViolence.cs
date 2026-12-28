using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The first answer of the incident's family violence section (post-MVP item 7): on the incident itself, because the state's indicator
/// (<see cref="TexasFamilyViolence"/>), the figures and the media blotter are worked out from the incident alone. The rest of the section is
/// <see cref="IncidentFamilyViolence"/>, read only where the section is shown.
/// </summary>
public sealed partial class Incident
{
    /// <summary>One of <see cref="FamilyViolenceAnswers"/>; null while nobody has said.</summary>
    public string? FamilyViolenceAnswer { get; private set; }

    /// <summary>The section is part of what the report says, so its edit rules are the NIBRS segments': the lock, the lifecycle, the amendment.</summary>
    public void EnsureFamilyViolenceEditable(IModificationContext context) => EnsureCanEditNibrs(context);

    /// <summary>Takes the section's answer and says which parts of the section changed. Called by <see cref="IncidentFamilyViolence.Set"/> alone.</summary>
    internal void NoteFamilyViolence(string? answer, IReadOnlyList<string> changedParts, IModificationContext context)
    {
        FamilyViolenceAnswer = answer;
        AddDomainEvent(new IncidentFamilyViolenceUpdatedDomainEvent(Id, changedParts, context.UserId));
    }
}
