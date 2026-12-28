using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>What a request to set a rule says, gathered by the handler from the kind's declaration, the agency and the connection's mappings.</summary>
/// <param name="Kind">The kind's key (<see cref="InterfaceAcceptanceKinds"/>).</param>
/// <param name="KindName">The kind's name, for the history and the audit row.</param>
/// <param name="OptionsJson">The options in the form the kind's declaration makes of them, every option present.</param>
/// <param name="DefaultOptionsJson">The same with every option at its default: what a kind with no rule has.</param>
/// <param name="OptionsAcceptMore">Whether an option is looser than it stands now, by the kind's own word on which direction that is.</param>
/// <param name="OptionsInWords">The options as the history says them; empty for a kind with none.</param>
/// <param name="ExpectedRevision">The rule's revision as its maker read it; 0 for a kind with no rule.</param>
/// <param name="SecondPersonRequired">The agency's setting (D35, A13).</param>
/// <param name="LiveMappingId">The mapping that is live for the kind's message type; null when none is.</param>
public sealed record InterfaceAcceptanceSetting(
    string Kind, string KindName, InterfaceAcceptancePosition Position, string OptionsJson, string DefaultOptionsJson, bool OptionsAcceptMore,
    string OptionsInWords, int ExpectedRevision, bool SecondPersonRequired, Guid? LiveMappingId);

// The rules by kind of incoming data (roadmap 1G.0 PR 22, A2, A12, A13; Documents/specs/1G.0-automatic-acceptance.md). The callers give
// the connection's rules they loaded, all of them, as they give its keys; a rule that is new is added to that list for them to save.
public sealed partial class InterfaceConnection
{
    public const string SecondPersonCode = "interface.second-person";
    public const string NoProposalCode = "interface.acceptance.no-proposal";
    public const string ProposalStaleCode = "interface.acceptance.proposal-stale";

    /// <summary>
    /// Sets the rule of one kind (A2): its position and options. A change that accepts more (on from another position, a looser option) is, where
    /// the agency requires a second person, only proposed: the rule stands as it was until someone else confirms it
    /// (<see cref="ConfirmAcceptance"/>). Anything else takes effect at once and clears a proposal that waited; so does a lower position that
    /// comes with a looser option, of which only the option waits. The connection is not paused for any of it, whatever its status; a retired
    /// one takes no rule. A request that changes nothing records nothing.
    /// </summary>
    /// <exception cref="RecordVersionConflictException">The rule was changed since <see cref="InterfaceAcceptanceSetting.ExpectedRevision"/>.</exception>
    public InterfaceAcceptanceChange SetAcceptance(
        List<InterfaceConnectionAcceptance> rules, InterfaceAcceptanceSetting setting, Guid byUserId, DateTime atUtc)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(setting);
        if (byUserId == Guid.Empty)
            throw new ArgumentException("A person sets a rule.", nameof(byUserId));
        EnsureNotRetired();
        var rule = RuleOf(rules, setting.Kind);
        if ((rule?.Revision ?? 0) != setting.ExpectedRevision)
            throw new RecordVersionConflictException("rule");
        if (!Enum.IsDefined(setting.Position))
            throw new DomainException("interface.acceptance.position", "Choose that a person decides, a trial, or that clean ones are accepted.");

        // A trial accepts nothing, so it is set like "a person decides", from either side (A12): only "on" is a higher position.
        var now = rule?.PositionNow ?? InterfaceAcceptancePosition.Off;
        var acceptsMore = (setting.Position == InterfaceAcceptancePosition.On && now != InterfaceAcceptancePosition.On) || setting.OptionsAcceptMore;
        if (acceptsMore && setting.SecondPersonRequired)
        {
            // Accepting less never waits for anybody: the lower position holds from now, at the options as they stand.
            if (rule is not null && setting.Position < now)
            {
                rule.Set(setting.Position, rule.OptionsJson, byUserId, atUtc);
                KeepTheCheckboxTrue(rules);
                Say($"{setting.KindName}: set to {InWords(setting.Position)}", byUserId, atUtc);
            }
            rule ??= Added(rules, setting, atUtc);
            rule.Propose(setting.Position, setting.OptionsJson, byUserId, setting.LiveMappingId, atUtc);
            Say($"{setting.KindName}: {InWords(setting.Position)}{Options(setting)} proposed; it waits for a second person", byUserId, atUtc);
            return InterfaceAcceptanceChange.Proposed;
        }

        var same = rule is null
            ? setting.Position == InterfaceAcceptancePosition.Off && setting.OptionsJson == setting.DefaultOptionsJson
            : rule.Position == setting.Position.ToString() && rule.OptionsJson == setting.OptionsJson && rule.ProposedPosition is null;
        if (same)
            return InterfaceAcceptanceChange.Set;
        rule ??= Added(rules, setting, atUtc);
        rule.Set(setting.Position, setting.OptionsJson, byUserId, atUtc);
        KeepTheCheckboxTrue(rules);
        Say($"{setting.KindName}: set to {InWords(setting.Position)}{Options(setting)}", byUserId, atUtc);
        return InterfaceAcceptanceChange.Set;
    }

    /// <summary>
    /// The second person's confirmation of what was proposed for <paramref name="kind"/> (A13): it takes effect now. Refused to the proposer,
    /// once the proposal lapsed, and when the rule or the live mapping (<paramref name="liveMappingId"/>) is no longer what the proposal was
    /// made against: the second person would confirm something other than they read. Nothing else of the connection touches it.
    /// </summary>
    /// <param name="optionsJson">The proposed options in the form the kind's declaration makes of them, which is how the second person saw them:
    /// one a later release proposed outside this release's bounds was shown at its default, and is stored so.</param>
    public void ConfirmAcceptance(
        IReadOnlyCollection<InterfaceConnectionAcceptance> rules, string kind, string kindName, int expectedRevision, Guid? liveMappingId,
        string optionsJson, Guid byUserId, DateTime atUtc)
    {
        if (byUserId == Guid.Empty)
            throw new ArgumentException("A person confirms a rule.", nameof(byUserId));
        EnsureNotRetired();
        var rule = RuleOf(rules, kind);
        if (rule?.ProposalAt(atUtc) is not { } proposal)
            throw new DomainException(NoProposalCode, "Nothing waits to be confirmed for this kind of data. A proposal lapses after 7 days.");
        if (rule.Revision != expectedRevision)
            throw new RecordVersionConflictException("rule");
        if (proposal.ProposedByUserId == byUserId)
            throw new DomainException(SecondPersonCode, "Your agency requires a second person for this, and you proposed it. Someone else confirms it.");
        if (rule.Revision != rule.ProposedAtRevision || rule.ProposedAtMappingId != liveMappingId)
            throw new DomainException(ProposalStaleCode,
                "The connection's matching was changed since this was proposed, so the rule may bring in other data than was meant. Take the proposal back and make it again.");

        rule.Set(proposal.Position, optionsJson, byUserId, atUtc);
        KeepTheCheckboxTrue(rules);
        Say($"{kindName}: set to {InWords(proposal.Position)}, confirmed as it was proposed", byUserId, atUtc);
    }

    /// <summary>Takes back what was proposed for <paramref name="kind"/>, by its proposer or anyone else who may set rules. The rule stands as it was.</summary>
    public void TakeBackAcceptanceProposal(
        IReadOnlyCollection<InterfaceConnectionAcceptance> rules, string kind, string kindName, int expectedRevision, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        var rule = RuleOf(rules, kind);
        if (rule?.ProposedPosition is null)
            throw new DomainException(NoProposalCode, "Nothing waits to be confirmed for this kind of data.");
        if (rule.Revision != expectedRevision)
            throw new RecordVersionConflictException("rule");
        rule.TakeBackProposal();
        Say($"{kindName}: the proposal that waited for a second person was taken back", byUserId, atUtc);
    }

    /// <summary>
    /// Puts away the page's note on what became stricter for rules the migration carried over (A24): a person has read it. The rules stand as
    /// they are, their revisions too. Nothing is recorded where no rule carries the mark.
    /// </summary>
    public void PutCarriedOverNoteAway(IReadOnlyCollection<InterfaceConnectionAcceptance> rules, Guid byUserId, DateTime atUtc)
    {
        var marked = rules.Where(r => r.ConnectionId == Id && r.CarriedOverFrom is not null).ToList();
        if (marked.Count == 0)
            return;
        marked.ForEach(r => r.PutNoteAway());
        Say("the note on what changed for the rules carried over from before was read and put away", byUserId, atUtc);
    }

    /// <summary>
    /// For the start-up step of PR 22 (A27): the release before this one cleared the checkbox while both rules were on, which only it could
    /// have written. Its "off" is kept: both rules go to a person decides, by nobody, with a line in the history that says why. False, and
    /// nothing changed, when that is not how the connection stands.
    /// </summary>
    public bool TakeOlderReleasesOff(IReadOnlyCollection<InterfaceConnectionAcceptance> rules, DateTime atUtc)
    {
        if (Status == InterfaceConnectionStatus.Retired || AcceptsAutomatically || !BothOfTheCheckboxOn(rules))
            return false;
        foreach (var rule in rules.Where(r => r.ConnectionId == Id && InterfaceAcceptanceKinds.OfTheCheckbox.Contains(r.Kind)))
            rule.Set(InterfaceAcceptancePosition.Off, rule.OptionsJson, byUserId: null, atUtc);
        KeepTheCheckboxTrue(rules);
        Say("incoming data set to a person decides, for calls' draft reports and dispatch's corrections: "
            + "\"Accept incoming data automatically\" was cleared on the release before this one", InterfaceConnectionChange.TheSystem, atUtc);
        return true;
    }

    /// <summary>
    /// The other way round (A27): the checkbox says on while the two rules are not both on, or while acceptance is stopped, so somebody
    /// ticked it on the release before this one. Accepting more takes a person on this release: the column goes back to off, the rules and a
    /// stop stay, and the history says that the tick was not carried over. False, and nothing changed, when that is not how it stands.
    /// </summary>
    public bool RefuseOlderReleasesTick(IReadOnlyCollection<InterfaceConnectionAcceptance> rules, DateTime atUtc)
    {
        if (Status == InterfaceConnectionStatus.Retired || !AcceptsAutomatically || BothOfTheCheckboxOn(rules))
            return false;
        AcceptsAutomatically = false;
        Say("the tick of \"Accept incoming data automatically\" made on the release before this one was not carried over: "
            + "what is accepted without a person is set under Incoming data on this page. A drafts setting switched on there is not read either",
            InterfaceConnectionChange.TheSystem, atUtc);
        return true;
    }

    private InterfaceConnectionAcceptance? RuleOf(IEnumerable<InterfaceConnectionAcceptance> rules, string kind) =>
        rules.SingleOrDefault(r => r.ConnectionId == Id && r.Kind == kind);

    private InterfaceConnectionAcceptance Added(List<InterfaceConnectionAcceptance> rules, InterfaceAcceptanceSetting setting, DateTime atUtc)
    {
        var kind = setting.Kind?.Trim();
        if (string.IsNullOrEmpty(kind) || kind.Length > InterfaceConnectionAcceptance.KindMaxLength)
            throw new DomainException("interface.acceptance.kind", "Choose a kind of incoming data.");
        if (setting.OptionsJson.Length > InterfaceConnectionAcceptance.OptionsMaxLength)
            throw new DomainException("interface.acceptance.options", "The options of this kind are too long to keep.");
        var rule = InterfaceConnectionAcceptance.For(this, kind, atUtc);
        rules.Add(rule);
        return rule;
    }

    /// <summary>One change of a rule: the audit row and the history line say the same, the line with a capital and a full stop.</summary>
    /// <param name="turn">Set by a stop and by a start again, which the home page's notifications hear.</param>
    /// <param name="stoppedFor">Whose request a stop followed, when it followed one.</param>
    private void Say(string what, Guid byUserId, DateTime atUtc, InterfaceAcceptanceTurn? turn = null, Guid? stoppedFor = null)
    {
        AddDomainEvent(new InterfaceConnectionChangedDomainEvent(Id, AgencyId, Name, what, turn, stoppedFor));
        Record(InterfaceConnectionChangeKinds.AutomaticAcceptance, char.ToUpperInvariant(what[0]) + what[1..] + ".", byUserId, atUtc);
    }

    private static string InWords(InterfaceAcceptancePosition position) => position switch
    {
        InterfaceAcceptancePosition.On => "accept clean ones automatically",
        InterfaceAcceptancePosition.Trial => "a trial",
        _ => "a person decides",
    };

    private static string Options(InterfaceAcceptanceSetting setting) =>
        setting.OptionsInWords.Length == 0 ? string.Empty : $" ({setting.OptionsInWords})";
}
