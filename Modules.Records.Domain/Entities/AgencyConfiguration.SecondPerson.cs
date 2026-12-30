using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Entities;

// The end of the agency's second-person requirement for its interfaces needs a second person too (roadmap 1G.0 PR 23, automatic acceptance, A13): one who
// could switch it off alone could turn a kind on alone and switch it back. Held here, by the row, so that no way of changing a setting (saving it,
// resetting it, an imported file) goes round it.
public sealed partial class AgencyConfiguration
{
    public const string SecondPersonCode = "configuration.second-person";
    public const string NoEndProposalCode = "configuration.no-proposal";

    /// <summary>What a request that would end the requirement alone is told.</summary>
    public const string EndNeedsSecondPerson =
        "Your agency requires a second person to put interface changes live, so switching that off takes two people as well. Propose it on the Interfaces page; someone else confirms it.";

    /// <summary>Who proposed to end the requirement this row holds, and when; null while nobody has.</summary>
    public Guid? EndProposedByUserId { get; private set; }
    public DateTime? EndProposedAtUtc { get; private set; }

    /// <summary>True when changing this setting's value to <paramref name="value"/> (null: its default, which is off) ends a requirement for a second person.</summary>
    public static bool EndsSecondPerson(string key, string? current, string? value) =>
        key == ConfigurationKeys.InterfaceSecondPersonActivates && IsOn(current) && !IsOn(value);

    /// <summary>The proposal that waits at <paramref name="nowUtc"/>, with when it lapses; null when there is none.</summary>
    public (Guid ByUserId, DateTime AtUtc, DateTime LapsesUtc)? EndProposalAt(DateTime nowUtc) =>
        HoldsRequirement && EndProposedByUserId is { } by && EndProposedAtUtc is { } at && nowUtc - at < InterfaceConnectionAcceptance.ProposalLasts
            ? (by, at, at + InterfaceConnectionAcceptance.ProposalLasts)
            : null;

    /// <summary>Proposes to end the requirement: it stands until someone else confirms (<see cref="ConfirmEnd"/>). A newer proposal takes the place of the one that waited.</summary>
    public void ProposeEnd(Guid byUserId, DateTime atUtc)
    {
        if (byUserId == Guid.Empty)
            throw new ArgumentException("A person proposes this.", nameof(byUserId));
        if (!HoldsRequirement)
            throw new DomainException(NoEndProposalCode, "Your agency does not require a second person for its interfaces, so there is nothing to switch off.");
        EndProposedByUserId = byUserId;
        EndProposedAtUtc = atUtc;
    }

    /// <summary>The second person's confirmation: the requirement ends now. Refused to the proposer, and once the proposal lapsed.</summary>
    /// <param name="proposedAtUtc">When the proposal the confirmer read was made: another one since is a conflict to read again.</param>
    public void ConfirmEnd(DateTime proposedAtUtc, Guid byUserId, DateTime nowUtc)
    {
        if (byUserId == Guid.Empty)
            throw new ArgumentException("A person confirms this.", nameof(byUserId));
        if (EndProposalAt(nowUtc) is not { } proposal)
            throw new DomainException(NoEndProposalCode, "Nothing waits to be confirmed. A proposal lapses after 7 days.");
        if (proposal.AtUtc != proposedAtUtc)
            throw new RecordVersionConflictException("proposal");
        if (proposal.ByUserId == byUserId)
            throw new DomainException(SecondPersonCode, "You proposed this. Someone else confirms it.");
        _confirmedBySecondPerson = true;
        Update("Off");
        _confirmedBySecondPerson = false;
    }

    /// <summary>Takes the proposal back, by the proposer or anyone else who may make one.</summary>
    public void TakeBackEndProposal()
    {
        if (EndProposedByUserId is null)
            throw new DomainException(NoEndProposalCode, "Nothing waits to be confirmed.");
        ClearEndProposal();
    }

    private bool _confirmedBySecondPerson;

    private bool HoldsRequirement => !IsDeleted && EndsSecondPerson(Key, Value, null);

    private void EnsureOnePersonMayChangeTo(string? value)
    {
        if (!_confirmedBySecondPerson && !IsDeleted && EndsSecondPerson(Key, Value, value))
            throw new DomainException(SecondPersonCode, EndNeedsSecondPerson);
    }

    private void ClearEndProposal()
    {
        EndProposedByUserId = null;
        EndProposedAtUtc = null;
    }

    private static bool IsOn(string? value) => string.Equals(value?.Trim(), "On", StringComparison.OrdinalIgnoreCase);
}
