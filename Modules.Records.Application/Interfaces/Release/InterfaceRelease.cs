using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>
/// What the release decision asks about one record (roadmap 1G.0 PR 12a, D18), read in system mode by the reader of its kind
/// (<see cref="ArrestForBookingReader"/>). Every fact must be given: one a reader cannot answer is given as the answer that withholds.
/// </summary>
public sealed record InterfaceReleaseFacts
{
    /// <summary>As <see cref="Domain.Common.RestrictableRecordTypes"/> names it.</summary>
    public required string RecordType { get; init; }

    public required Guid RecordId { get; init; }

    public required bool Deleted { get; init; }

    /// <summary>The person the message is about was a child at the conduct, by the agency's age, which is never below the state's.</summary>
    public required bool AboutAChild { get; init; }

    /// <summary>A date of birth is known for that person. Without one nobody can say that they are not a child.</summary>
    public required bool AgeKnown { get; init; }

    /// <summary>
    /// The date of birth the message would carry shows by itself that the person is a child. It can be missing or say otherwise where
    /// <see cref="AboutAChild"/> comes from the name record, and then whoever receives the message could not know.
    /// </summary>
    public required bool BirthDateTellsAChild { get; init; }

    /// <summary>The record itself names a child beside the person the message is about.</summary>
    public required bool NamesAnotherChild { get; init; }

    /// <summary>The agency marked it Sensitive or Internal.</summary>
    public required bool RestrictedByAgency { get; init; }

    /// <summary>A court sealed it.</summary>
    public required bool Sealed { get; init; }

    /// <summary>It carries the mark that it is held for a court order, which hides it from everyone but who carries orders out.</summary>
    public required bool HeldForCourtOrder { get; init; }

    /// <summary>
    /// An order in the register is taking it away, or closing it, and is not finished. Unlike <see cref="HeldForCourtOrder"/> it is no
    /// mark: people still see the record, and only the register's readers may learn of the order.
    /// </summary>
    public required bool OrderedAway { get; init; }

    /// <summary>
    /// Every such order is one to destroy a record that was kept closed (1.20 PR 7b-4), which a custodian of records alone finds in the register. It decides
    /// nothing: only who may be told that the record is <see cref="OrderedAway"/>. True as well where no order is.
    /// </summary>
    public bool OrderedAwayByCustodiansAlone { get; init; }

    /// <summary>
    /// It is under an order of nondisclosure: it carries the mark, or an order that is not carried out yet names it, which, as
    /// <see cref="OrderedAway"/>, only the register says.
    /// </summary>
    public required bool UnderNondisclosure { get; init; }

    /// <summary>
    /// It carries the mark of an order of nondisclosure (3.3, D15), which hides it from readers without the permission where the agency
    /// has it so.
    /// </summary>
    public required bool MarkedNondisclosed { get; init; }

    /// <summary>It names a victim who has a pseudonym in force.</summary>
    public required bool NamesVictimWithPseudonym { get; init; }

    /// <summary>It names a victim who is a child.</summary>
    public required bool NamesChildVictim { get; init; }

    /// <summary>The report is approved, or needed no approval when it was opened.</summary>
    public required bool Approved { get; init; }
}

/// <summary>What the destination is, for the decision: what its connector declares, never what an agency typed.</summary>
public sealed record InterfaceDestination(InterfaceDestinationKind Kind, bool KeepsChildrensRecordsApart, bool CarriesOrderMark)
{
    public static InterfaceDestination Of(InterfaceConnectorDescriptor connector) =>
        new(connector.DestinationKind, connector.KeepsChildrensRecordsApart, connector.CarriesOrderMark);
}

/// <summary>
/// Whether one record may go to one destination, and what of it (roadmap 1G.0, D18): the only way to an outbound message. A
/// message's builder takes one of these, and only <see cref="Decide"/> makes one.
/// </summary>
/// <remarks>
/// Three limits, each stricter (D19): the state's release table, the connector's maximum, and what the agency holds back beside
/// them. It fails closed: with no table for the state, no column for the kind of destination, no cell, or a cell nobody has read
/// against the statute, a fact the law speaks to withholds (D20). It answers with every reason, not the first, so a person who
/// clears one is not surprised by the next.
/// </remarks>
public sealed class InterfaceRelease
{
    private InterfaceRelease(
        InterfaceMessageType messageType, InterfaceReleaseFacts facts, string? table, IReadOnlyList<InterfaceWithheldReason> withheld,
        IReadOnlyList<InterfaceReleaseSubject> changes, IReadOnlySet<string> fields)
    {
        MessageType = messageType;
        RecordType = facts.RecordType;
        RecordId = facts.RecordId;
        Table = table;
        Withheld = withheld;
        Changes = changes;
        Fields = fields;
    }

    public InterfaceMessageType MessageType { get; }
    public string RecordType { get; }
    public Guid RecordId { get; }

    /// <summary>The table that decided, by state and version ("TX-1"); null in a state with none.</summary>
    public string? Table { get; }

    /// <summary>Why nothing is sent, every reason, in a fixed order; empty when it may go.</summary>
    public IReadOnlyList<InterfaceWithheldReason> Withheld { get; }

    /// <summary>What the message must leave out or replace: whose part, by the table's row. Empty when it goes as it is.</summary>
    public IReadOnlyList<InterfaceReleaseSubject> Changes { get; }

    /// <summary>The fields of the message type that may go; empty when nothing is sent.</summary>
    public IReadOnlySet<string> Fields { get; }

    public bool Sends => Withheld.Count == 0;

    /// <summary>Refuses a builder that was handed another record's decision, another type's, or one that withholds.</summary>
    /// <exception cref="InvalidOperationException">Always a fault of ours: nothing may be built from it.</exception>
    public void Require(InterfaceMessageType messageType, string recordType, Guid recordId)
    {
        if (!Sends || MessageType != messageType || RecordType != recordType || RecordId != recordId)
            throw new InvalidOperationException($"No release decision lets a {messageType.Key} message be built for this {recordType.ToLowerInvariant()}.");
    }

    /// <param name="table">The agency's state's table, or null where none is written.</param>
    /// <param name="heldBackFields">The fields the agency holds back beside the other limits; never one the type cannot go without.</param>
    public static InterfaceRelease Decide(
        InterfaceReleaseTable? table, InterfaceDestination destination, InterfaceMaximum maximum, InterfaceMessageType messageType,
        InterfaceReleaseFacts facts, IReadOnlySet<string>? heldBackFields = null)
    {
        if (messageType.Direction != InterfaceDirection.Outbound || messageType.RecordKind is null)
            throw new ArgumentException("Only a message type we send about a record has a release decision.", nameof(messageType));
        if (messageType.RecordKind != facts.RecordType)
            throw new ArgumentException($"A {messageType.Key} message is not about a record of this kind.", nameof(facts));

        var withheld = new SortedSet<InterfaceWithheldReason>();
        var changes = new List<InterfaceReleaseSubject>();
        var fields = messageType.Fields.Where(f => maximum.Fields.Contains(f.Key) && heldBackFields?.Contains(f.Key) != true).ToList();

        // Ours, for every destination and in every state (D19, D22, D23): no table's cell opens these.
        if (facts.Deleted)
            withheld.Add(InterfaceWithheldReason.Deleted);
        if (facts.HeldForCourtOrder || facts.OrderedAway)
            withheld.Add(InterfaceWithheldReason.HeldForCourtOrder);
        // The one exception carries no names, and the state is still told of the crime (D19).
        if (facts.RestrictedByAgency && destination.Kind != InterfaceDestinationKind.StateCrimeReporting)
            withheld.Add(InterfaceWithheldReason.RestrictedByAgency);
        if (!Known(destination.Kind) || !maximum.RecordKinds.Contains(facts.RecordType))
            withheld.Add(InterfaceWithheldReason.NotCarried);

        // The state's.
        if (facts.Sealed)
            Ask(InterfaceReleaseSubject.Sealed, InterfaceWithheldReason.SealedByOrder);
        if (facts.AboutAChild)
            Ask(InterfaceReleaseSubject.Child, InterfaceWithheldReason.AboutAChild);
        // Nobody can say that the person is not a child, the system that receives it no more than we: it goes only where a child's
        // record goes with nothing asked.
        else if (!facts.AgeKnown
                 && table?.Cell(InterfaceReleaseSubject.Child, destination.Kind) is not { Decides: InterfaceReleaseAnswer.Send, Condition: InterfaceReleaseCondition.None })
            withheld.Add(InterfaceWithheldReason.AgeNotKnown);
        if (facts.NamesAnotherChild)
            Ask(InterfaceReleaseSubject.AdultBesideAChild, InterfaceWithheldReason.NamesAnotherChild);
        if (facts.UnderNondisclosure)
            Ask(InterfaceReleaseSubject.Nondisclosure, InterfaceWithheldReason.UnderNondisclosure);
        if (messageType.CarriesVictims && facts.NamesVictimWithPseudonym)
            Ask(InterfaceReleaseSubject.ProtectedVictim, InterfaceWithheldReason.ProtectedVictim);
        if (messageType.CarriesVictims && facts.NamesChildVictim)
            Ask(InterfaceReleaseSubject.ChildVictim, InterfaceWithheldReason.ChildVictim);
        if (!facts.Approved)
            Ask(InterfaceReleaseSubject.NotApproved, InterfaceWithheldReason.NotApproved);

        if (messageType.Fields.Any(f => f.Required && !fields.Contains(f)))
            withheld.Add(InterfaceWithheldReason.NotCarried);

        return new InterfaceRelease(messageType, facts, table?.Name, [.. withheld],
            withheld.Count == 0 ? changes : [],
            withheld.Count == 0 ? fields.Select(f => f.Key).ToHashSet(StringComparer.Ordinal) : new HashSet<string>());

        void Ask(InterfaceReleaseSubject subject, InterfaceWithheldReason reason)
        {
            switch (Answer(subject))
            {
                case InterfaceReleaseAnswer.Send:
                    break;
                case InterfaceReleaseAnswer.SendChanged:
                    changes.Add(subject);
                    break;
                default:
                    withheld.Add(reason);
                    break;
            }
        }

        InterfaceReleaseAnswer Answer(InterfaceReleaseSubject subject) =>
            // Approval is a rule of ours, the same in a state with no table: only a type that may go before it does (D26).
            subject == InterfaceReleaseSubject.NotApproved && table?.Cell(subject, destination.Kind) is null
                ? messageType.GoesBeforeApproval && destination.Kind is InterfaceDestinationKind.OwnSystem or InterfaceDestinationKind.Jail
                    ? InterfaceReleaseAnswer.Send
                    : InterfaceReleaseAnswer.Withhold
                : table?.Cell(subject, destination.Kind) is { } cell && Meets(cell.Condition)
                    ? cell.Decides
                    : InterfaceReleaseAnswer.Withhold;

        bool Meets(InterfaceReleaseCondition condition) => condition switch
        {
            InterfaceReleaseCondition.None => true,
            // It keeps a child's record apart only if the message lets it tell one: the date goes, and it is a child's.
            InterfaceReleaseCondition.KeepsChildrensRecordsApart =>
                destination.KeepsChildrensRecordsApart && Goes(messageType.BirthDateField) && facts.BirthDateTellsAChild,
            // The connector passes a mark on only if the message has one.
            InterfaceReleaseCondition.CarriesOrderMark => destination.CarriesOrderMark && Goes(messageType.OrderMarkField),
            InterfaceReleaseCondition.MessageTypeGoesBeforeApproval => messageType.GoesBeforeApproval,
            // TakesJuvenileReferrals and JuvenileReferralRecorded: nothing in the product records either yet.
            _ => false,
        };

        // The type has a field for it, and the connector's maximum and the agency let it through.
        bool Goes(string? field) => field is not null && fields.Any(f => f.Key == field);
    }

    private static bool Known(InterfaceDestinationKind kind) =>
        Enum.IsDefined(kind) && kind is not (InterfaceDestinationKind.Unspecified or InterfaceDestinationKind.ReceivesNothing);
}
