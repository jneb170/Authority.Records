using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// Who a crosswalk belongs to (roadmap 1G.0, "Mapping and crosswalks"; 3.2 D9). One store serves both: an interface
/// connection now, a legacy import project when roadmap 3.2 is built. Each kind has its own list of answers
/// (<see cref="InterfaceCrosswalkDispositions.For"/>).
/// </summary>
public enum InterfaceCrosswalkOwnerKind
{
    Unspecified = 0,

    /// <summary>An interface connection (1G.0): its crosswalks translate what its system sends.</summary>
    Connection,

    /// <summary>A legacy import project (3.2, D9): reserved; nothing makes one yet.</summary>
    ImportProject,
}

/// <summary>
/// The answer an administrator gave for one of their values (D9). <see cref="NoneYet"/> is no answer: it holds what carried
/// the value and lists the value as unmatched. Nothing falls back to "other": a value becomes one of ours only by
/// <see cref="MapTo"/>.
/// </summary>
public enum InterfaceCrosswalkDisposition
{
    /// <summary>Not answered yet: the message (or row) is held, and the value is on the unmatched list.</summary>
    NoneYet = 0,

    /// <summary>Their value is one of ours.</summary>
    MapTo,

    /// <summary>Unknown, on purpose: the field is answered as unknown.</summary>
    Unknown,

    /// <summary>Not recorded, on purpose: the field is answered as not recorded.</summary>
    NotRecorded,

    /// <summary>A connection's only: skip the whole message (a test call).</summary>
    SkipMessage,

    /// <summary>An import project's only (3.2, D9): reject the row.</summary>
    RejectRow,
}

/// <summary>Which answers each kind of owner may give (D9; 3.2 D9).</summary>
public static class InterfaceCrosswalkDispositions
{
    private static readonly IReadOnlyList<InterfaceCrosswalkDisposition> ForConnection =
    [
        InterfaceCrosswalkDisposition.NoneYet, InterfaceCrosswalkDisposition.MapTo, InterfaceCrosswalkDisposition.Unknown,
        InterfaceCrosswalkDisposition.NotRecorded, InterfaceCrosswalkDisposition.SkipMessage,
    ];

    private static readonly IReadOnlyList<InterfaceCrosswalkDisposition> ForImportProject =
    [
        InterfaceCrosswalkDisposition.NoneYet, InterfaceCrosswalkDisposition.MapTo, InterfaceCrosswalkDisposition.Unknown,
        InterfaceCrosswalkDisposition.NotRecorded, InterfaceCrosswalkDisposition.RejectRow,
    ];

    /// <summary>The answers an owner of <paramref name="kind"/> may give; empty for no owner.</summary>
    public static IReadOnlyList<InterfaceCrosswalkDisposition> For(InterfaceCrosswalkOwnerKind kind) => kind switch
    {
        InterfaceCrosswalkOwnerKind.Connection => ForConnection,
        InterfaceCrosswalkOwnerKind.ImportProject => ForImportProject,
        _ => [],
    };
}

/// <summary>
/// One value of theirs in one crosswalk (roadmap 1G.0, D9, "Mapping and crosswalks"; 3.2 D9's "code translation"): the
/// owner, the code list (our field's), their value, the answer and, for <see cref="InterfaceCrosswalkDisposition.MapTo"/>,
/// our value. A value met with no row is added with no answer by the inbound worker, which holds the message that carried
/// it: that row is the unmatched list.
/// </summary>
/// <remarks>
/// <para>
/// Their value is matched trimmed and without regard to case (<see cref="MatchKeyOf"/>): one row per value of theirs in
/// each list, by a unique index. Our value is checked against our list by the application, which knows the lists.
/// </para>
/// <para>
/// An answer takes effect for the next message processed, with no draft and no second person: the crosswalk is the
/// administrator's working list (<c>interface.configure</c>). A held message is processed again by a person (PR 9's
/// "process again"), with the answers in force then. Nothing of a record and no person is here: codes, and for an officer
/// list (a later message type's) a user as other reference data names one. Never deleted.
/// </para>
/// </remarks>
public sealed class InterfaceCrosswalkEntry : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int ListKeyMaxLength = 64;
    public const int OwnerKindMaxLength = 16;
    public const int DispositionMaxLength = 16;

    /// <summary>The longest value of theirs kept: a code, not text. A longer one is not listed (it would be text, perhaps a person's).</summary>
    public const int TheirValueMaxLength = 100;

    /// <summary>The longest value of ours.</summary>
    public const int OurValueMaxLength = 100;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public InterfaceCrosswalkOwnerKind OwnerKind { get; private set; }
    /// <summary>
    /// The connection (or, later, the import project) whose answer this is, by <see cref="OwnerKind"/>. Not named OwnerId: the
    /// court-order register and the save guard read that name as a pointer at a record, and this points at none.
    /// </summary>
    public Guid ConnectionOrProjectId { get; private set; }

    /// <summary>The code list it translates into: our field's (a message type's code list key).</summary>
    public string ListKey { get; private set; } = string.Empty;

    /// <summary>Their value as first met or typed, trimmed.</summary>
    public string TheirValue { get; private set; } = string.Empty;

    /// <summary>Their value as matched: trimmed, upper case (invariant). Unique per owner and list.</summary>
    public string MatchKey { get; private set; } = string.Empty;

    public InterfaceCrosswalkDisposition Disposition { get; private set; }

    /// <summary>Ours, for <see cref="InterfaceCrosswalkDisposition.MapTo"/> only.</summary>
    public string? OurValue { get; private set; }

    /// <summary>How many held messages carried it while it had no answer.</summary>
    public int TimesHeld { get; private set; }

    public DateTime? FirstHeldUtc { get; private set; }
    public DateTime? LastHeldUtc { get; private set; }
    public Guid? AnsweredByUserId { get; private set; }
    public DateTime? AnsweredUtc { get; private set; }

    /// <summary>How many times it was answered: the editor's version check.</summary>
    public long Revision { get; private set; }

    private InterfaceCrosswalkEntry() { } // EF Core materialization.

    /// <summary>Their value as matched: trimmed and in upper case (invariant), or null when it is empty or too long to be a code.</summary>
    public static string? MatchKeyOf(string? theirValue)
    {
        var trimmed = theirValue?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > TheirValueMaxLength || trimmed.Any(char.IsControl)
            ? null
            : trimmed.ToUpperInvariant();
    }

    /// <summary>A value the inbound worker met with no row: no answer yet, so it is on the unmatched list.</summary>
    public static InterfaceCrosswalkEntry Unmatched(
        Guid jurisdictionId, Guid agencyId, InterfaceCrosswalkOwnerKind ownerKind, Guid connectionOrProjectId, string listKey, string theirValue, DateTime atUtc)
    {
        var entry = New(jurisdictionId, agencyId, ownerKind, connectionOrProjectId, listKey, theirValue);
        entry.Held(atUtc);
        return entry;
    }

    /// <summary>A value an administrator answers before any message carried it.</summary>
    public static InterfaceCrosswalkEntry Answered(
        Guid jurisdictionId, Guid agencyId, InterfaceCrosswalkOwnerKind ownerKind, Guid connectionOrProjectId, string listKey, string theirValue,
        InterfaceCrosswalkDisposition disposition, string? ourValue, Guid byUserId, DateTime atUtc)
    {
        var entry = New(jurisdictionId, agencyId, ownerKind, connectionOrProjectId, listKey, theirValue);
        entry.Answer(disposition, ourValue, byUserId, atUtc);
        return entry;
    }

    /// <summary>
    /// Gives it <paramref name="disposition"/>, one its owner's kind allows; <paramref name="ourValue"/> with
    /// <see cref="InterfaceCrosswalkDisposition.MapTo"/> and only then. Answering it "none yet" puts it back on the unmatched list.
    /// </summary>
    public void Answer(InterfaceCrosswalkDisposition disposition, string? ourValue, Guid byUserId, DateTime atUtc)
    {
        if (!InterfaceCrosswalkDispositions.For(OwnerKind).Contains(disposition))
            throw new DomainException("interface.crosswalk.disposition", "That answer is not one this crosswalk can give.");
        var ours = ourValue?.Trim();
        if (disposition == InterfaceCrosswalkDisposition.MapTo)
        {
            if (string.IsNullOrEmpty(ours) || ours.Length > OurValueMaxLength)
                throw new DomainException("interface.crosswalk.our-value", "Choose the value of ours it maps to.");
        }
        else if (!string.IsNullOrEmpty(ours))
            throw new DomainException("interface.crosswalk.our-value", "Only an answer that maps to a value of ours names one.");

        Disposition = disposition;
        OurValue = disposition == InterfaceCrosswalkDisposition.MapTo ? ours : null;
        AnsweredByUserId = byUserId;
        AnsweredUtc = atUtc;
        Revision++;
    }

    /// <summary>
    /// A message carrying it was held because it has no answer yet. One that only repeats a message held before
    /// (<paramref name="repeat"/>) keeps the value listed (<see cref="LastHeldUtc"/>, which never goes back) and is not counted again.
    /// </summary>
    public void Held(DateTime atUtc, bool repeat = false)
    {
        if (Disposition != InterfaceCrosswalkDisposition.NoneYet)
            throw new InvalidOperationException("Only a value with no answer holds a message.");
        if (!repeat && TimesHeld < int.MaxValue)
            TimesHeld++;
        FirstHeldUtc ??= atUtc;
        if (LastHeldUtc is not { } last || last < atUtc)
            LastHeldUtc = atUtc;
    }

    /// <summary>
    /// A person never deletes a crosswalk entry: they answer it instead. (The content cleaner deletes a value no one has
    /// answered once the content of the messages that carried it is gone, D32.)
    /// </summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("interface.crosswalk.never-deleted", "A crosswalk entry is never deleted. Answer it instead.");

    private static InterfaceCrosswalkEntry New(
        Guid jurisdictionId, Guid agencyId, InterfaceCrosswalkOwnerKind ownerKind, Guid connectionOrProjectId, string listKey, string theirValue)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty || connectionOrProjectId == Guid.Empty)
            throw new ArgumentException("A crosswalk belongs to an owner of an agency.");
        if (ownerKind == InterfaceCrosswalkOwnerKind.Unspecified || !Enum.IsDefined(ownerKind))
            throw new ArgumentException("A crosswalk's owner is a connection or an import project.", nameof(ownerKind));
        if (string.IsNullOrWhiteSpace(listKey) || listKey.Length > ListKeyMaxLength)
            throw new ArgumentException("A crosswalk translates into one of our code lists.", nameof(listKey));
        var matchKey = MatchKeyOf(theirValue)
            ?? throw new DomainException("interface.crosswalk.their-value",
                $"A value of theirs is 1 to {TheirValueMaxLength} characters, none of them a control character.");
        return new InterfaceCrosswalkEntry
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            OwnerKind = ownerKind,
            ConnectionOrProjectId = connectionOrProjectId,
            ListKey = listKey,
            TheirValue = theirValue.Trim(),
            MatchKey = matchKey,
            Disposition = InterfaceCrosswalkDisposition.NoneYet,
        };
    }
}
