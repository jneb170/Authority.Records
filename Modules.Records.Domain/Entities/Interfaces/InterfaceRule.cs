using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>Where one version of a rule stands. Stored by name.</summary>
public enum InterfaceRuleStatus
{
    /// <summary>Being written: it sends nothing.</summary>
    Draft = 0,

    /// <summary>It decides what its connection is sent, while the connection is live.</summary>
    Live,

    /// <summary>A later version took its place.</summary>
    Earlier,

    /// <summary>A draft given up.</summary>
    Discarded,

    /// <summary>Turned off with nothing in its place: its connection is sent nothing more of that message.</summary>
    TurnedOff,
}

/// <summary>What a rule says, beside its connection and its message.</summary>
/// <param name="Trigger">When: one of the message type's triggers, by its key.</param>
/// <param name="FacilityId">Only if: the booking facility (an item of the agency's list) the person is taken to; null for any.</param>
/// <param name="HeldBackFields">What the agency holds back beside the release table and the connector (D19's third limit): fields of the message type, by key.</param>
public sealed record InterfaceRuleTerms(string Trigger, Guid? FacilityId, IReadOnlyCollection<string> HeldBackFields);

/// <summary>
/// One version of a rule (roadmap 1G.0 PR 12b, D26; "Outbound, step by step"): <em>when</em> one trigger of a message type happens,
/// <em>only if</em> its condition is met, <em>send</em> the message to one connection, less what the agency holds back. A connection has a
/// numbered series of versions for each message type it is sent: one <see cref="InterfaceRuleStatus.Live"/> at most, which the
/// delivery worker goes by, and one <see cref="InterfaceRuleStatus.Draft"/> at most, which changes nothing until it is put live.
/// </summary>
/// <remarks>
/// A rule never decides that a restricted record may go: the release decision is asked about each record it matches (D18). It is never
/// deleted, so the ledger's reader can be told what the rule said then. Its connection's row version is touched by every change of its rules,
/// so two changes at once are a conflict, and with the agency's second-person setting on the last editor of a draft cannot put it live (D35).
/// </remarks>
public sealed class InterfaceRule : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int StatusMaxLength = 16;
    public const int TriggerMaxLength = 40;
    public const int FieldsMaxLength = 2000;

    private const char Separator = ',';

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public string MessageTypeKey { get; private set; } = string.Empty;
    public int MessageTypeVersion { get; private set; }

    /// <summary>Its number in its connection's series for its message type, from 1. Never used again.</summary>
    public int Number { get; private set; }

    public InterfaceRuleStatus Status { get; private set; }
    public string Trigger { get; private set; } = string.Empty;
    public Guid? FacilityId { get; private set; }

    /// <summary>The fields held back, joined. Read <see cref="HeldBackFields"/>.</summary>
    public string? HeldBackFieldKeys { get; private set; }

    /// <summary>How many times it was changed: the editor's version check.</summary>
    public long Revision { get; private set; }

    /// <summary>Who made the draft or last saved it: the person D35 keeps from putting it live.</summary>
    public Guid LastEditedByUserId { get; private set; }

    public DateTime LastEditedUtc { get; private set; }
    public Guid? WentLiveByUserId { get; private set; }
    public DateTime? WentLiveUtc { get; private set; }

    /// <summary>When it stopped being live or was discarded, and who did that.</summary>
    public DateTime? EndedUtc { get; private set; }

    public Guid? EndedByUserId { get; private set; }

    public IReadOnlySet<string> HeldBackFields =>
        (HeldBackFieldKeys?.Split(Separator, StringSplitOptions.RemoveEmptyEntries) ?? []).ToHashSet(StringComparer.Ordinal);

    private InterfaceRule() { } // EF Core materialization.

    /// <summary>A new draft, numbered <paramref name="number"/> in its connection's series. The caller has checked the terms against the message type.</summary>
    public static InterfaceRule Draft(
        InterfaceConnection connection, string messageTypeKey, int messageTypeVersion, int number, InterfaceRuleTerms terms, Guid byUserId, DateTime atUtc)
    {
        if (string.IsNullOrWhiteSpace(messageTypeKey) || messageTypeKey.Length > InterfaceMessage.MessageTypeKeyMaxLength || messageTypeVersion < 1)
            throw new ArgumentException("A rule sends one message type and version.", nameof(messageTypeKey));
        if (number < 1)
            throw new ArgumentException("A rule's number follows the versions before it.", nameof(number));
        var rule = new InterfaceRule
        {
            Id = Guid.NewGuid(),
            JurisdictionId = connection.JurisdictionId,
            AgencyId = connection.AgencyId,
            ConnectionId = connection.Id,
            MessageTypeKey = messageTypeKey,
            MessageTypeVersion = messageTypeVersion,
            Number = number,
            Status = InterfaceRuleStatus.Draft,
        };
        rule.Take(terms, byUserId, atUtc);
        return rule;
    }

    /// <summary>Replaces what a draft says. A version that went live never changes.</summary>
    public void Save(InterfaceRuleTerms terms, Guid byUserId, DateTime atUtc)
    {
        EnsureDraft("changed");
        Take(terms, byUserId, atUtc);
        Revision++;
    }

    /// <summary>Puts a draft live (D35). The caller ends the version live before (<see cref="Supersede"/>).</summary>
    public void PutLive(bool secondPersonRequired, Guid byUserId, DateTime atUtc)
    {
        EnsureDraft("put live");
        if (secondPersonRequired && LastEditedByUserId == byUserId)
            throw new DomainException("interface.second-person",
                "Your agency requires a second person to put a change live, and you made the last change to this rule.");
        Status = InterfaceRuleStatus.Live;
        Revision++;
        WentLiveByUserId = byUserId;
        WentLiveUtc = atUtc;
    }

    /// <summary>The live version gives way to a later one.</summary>
    public void Supersede(Guid byUserId, DateTime atUtc) => EndLive(InterfaceRuleStatus.Earlier, byUserId, atUtc);

    /// <summary>Turns the live version off with nothing in its place: what waits is not sent.</summary>
    public void TurnOff(Guid byUserId, DateTime atUtc) => EndLive(InterfaceRuleStatus.TurnedOff, byUserId, atUtc);

    /// <summary>Gives a draft up. It is kept, so its number is never used again.</summary>
    public void Discard(Guid byUserId, DateTime atUtc)
    {
        EnsureDraft("discarded");
        End(InterfaceRuleStatus.Discarded, byUserId, atUtc);
    }

    /// <summary>A rule is never deleted: a draft is discarded, a live one turned off.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("interface.rule.never-deleted", "A rule is never deleted. Discard a draft, or turn a live rule off.");

    private void EndLive(InterfaceRuleStatus status, Guid byUserId, DateTime atUtc)
    {
        if (Status != InterfaceRuleStatus.Live)
            throw new DomainException("interface.rule.not-live", "This rule is not live.");
        End(status, byUserId, atUtc);
    }

    private void End(InterfaceRuleStatus status, Guid byUserId, DateTime atUtc)
    {
        Status = status;
        Revision++;
        EndedByUserId = byUserId;
        EndedUtc = atUtc;
    }

    private void Take(InterfaceRuleTerms terms, Guid byUserId, DateTime atUtc)
    {
        if (string.IsNullOrWhiteSpace(terms.Trigger) || terms.Trigger.Length > TriggerMaxLength)
            throw new DomainException("interface.rule.trigger", "Choose when the message is sent.");
        if (terms.FacilityId == Guid.Empty)
            throw new DomainException("interface.rule.facility", "Choose the jail, or leave it out for any.");
        var held = string.Join(Separator, terms.HeldBackFields.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        if (held.Length > FieldsMaxLength)
            throw new DomainException("interface.rule.fields", "The rule holds back more fields than it can keep.");
        Trigger = terms.Trigger;
        FacilityId = terms.FacilityId;
        HeldBackFieldKeys = held.Length == 0 ? null : held;
        LastEditedByUserId = byUserId;
        LastEditedUtc = atUtc;
    }

    private void EnsureDraft(string what)
    {
        if (Status != InterfaceRuleStatus.Draft)
            throw new DomainException("interface.rule.not-draft", $"Only a draft can be {what}. Start a new draft instead.");
    }
}
