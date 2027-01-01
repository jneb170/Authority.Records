using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Carries out the lines of a court order that take a record away (roadmap 1.20 PR 4b, D31), or mark one (PR 6b): the only code that deletes a
/// record for good. It walks <c>CourtOrderStoreCatalog</c>, table by table, in one transaction on the handler's own context,
/// writes the tables directly, so that nothing it touches raises an event, and refuses whatever it cannot finish.
/// </summary>
public interface ICourtOrderExecutor
{
    /// <summary>
    /// Opens the transaction and holds the records the lines name against other writers. Disposed without
    /// <see cref="ICourtOrderRemoval.CommitAsync"/>, everything is undone.
    /// </summary>
    /// <param name="db">The handler's context: the re-sync of the records that stay and the order's own save run in the same transaction.</param>
    /// <param name="order">The order, tracked by <paramref name="db"/>.</param>
    /// <param name="onlyLook">
    /// Nothing will be deleted: the plan is made for the review of the texts, and no record is held against anybody. An order that seals is only ever looked
    /// at here (amendment B8): its plan lists the texts beside the records it seals, as a removal of the same records would, and no obstacle of a removal.
    /// </param>
    /// <param name="besideClosed">
    /// With <paramref name="onlyLook"/>, for an order to destroy that lets the agency keep a record closed (D16, PR 7b-3): the plan lists the texts beside the
    /// closed records as beside a seal, with the records the order removes read as gone. The caller keeps those the removal's own plan does not list.
    /// </param>
    Task<ICourtOrderRemoval> BeginAsync(IApplicationDbContext db, CourtOrder order, bool onlyLook, CancellationToken cancellationToken, bool besideClosed = false);

    /// <summary>
    /// The same for an order that marks its records and deletes nothing (PR 6b, D15): the transaction in which the marks go on, or come off when the
    /// order is lifted (D20). Disposed without <see cref="ICourtOrderMarking.CommitAsync"/>, everything is undone.
    /// </summary>
    Task<ICourtOrderMarking> BeginMarkingAsync(IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the journal of carried-out orders says that a line of the order was carried out (D29), in either of its homes. The register can say
    /// otherwise after a restored backup: an order it has from before its scope was confirmed reads as one nobody carried out, and withdrawing it would
    /// end it with its records back and nothing left to remove them (roadmap 1.20 PR 4d-2). Null when the journal cannot be read, or an entry of it that may be the
    /// order's cannot: nobody can tell.
    /// </summary>
    Task<bool?> WasCarriedOutAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>
    /// Saves an order after a step that can have ended it. Where the register has forgotten the person (D28), the carried-out journal says so before the
    /// commit, or nothing is saved: a restored backup has the order whole, and nothing else would know that it ended. Otherwise it is a save like any other.
    /// </summary>
    /// <param name="db">The handler's context, with everything of the step in it.</param>
    /// <param name="order">The order, tracked by <paramref name="db"/>.</param>
    /// <param name="byUserId">Who took the step: of an order that found no records the register does not say who ended it.</param>
    Task SaveEndingAsync(IApplicationDbContext db, CourtOrder order, Guid byUserId, DateTime nowUtc, CancellationToken cancellationToken);
}

/// <summary>
/// One order whose records are being marked, or whose marks are being taken off: an order of nondisclosure (PR 6b), or one that seals (PR 7b-1b). It
/// raises no event of a record (D31).
/// </summary>
public interface ICourtOrderMarking : IAsyncDisposable
{
    /// <summary>Holds the records the lines name against other writers, and answers what stands in the way of a line.</summary>
    /// <param name="onlyLine">The one line whose record is held: a record retained and closed whose line ends (PR 7b-3).</param>
    Task<IReadOnlyList<CourtOrderObstacle>> HoldRecordsAsync(CancellationToken cancellationToken, Guid? onlyLine = null);

    /// <summary>Marks the records. The caller saves, with the order.</summary>
    Task<CourtOrderMarkingResult> PutOnAsync(CancellationToken cancellationToken);

    /// <summary>
    /// For an order that seals (PR 7b-1b, D18): holds the name records on the records it seals against other writers, so that what a custodian decided of
    /// their own fields (B7) is checked against what they hold now, and stays so until the seal is saved.
    /// </summary>
    Task HoldNamesAsync(IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken);

    /// <summary>
    /// Seals the records of the lines that say so (under an order to destroy, the records it lets the agency keep closed: D16, PR 7b-3): the mark of each, what the names on them keep (B7), their descriptions that a sealed record gave, and the
    /// locks anybody but a custodian holds on them (B15 d). A line that exempts its record does nothing to it. The caller writes the read models of
    /// <see cref="CourtOrderSealResult.Touched"/> again and saves, with the order.
    /// </summary>
    Task<CourtOrderSealResult> SealAsync(CourtOrderSealWork work, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the order's marks off, but for a record that another order keeps under one. A record that is gone since is passed over. The caller saves,
    /// with the order.
    /// </summary>
    /// <returns>The entry of the carried-out journal that will say so.</returns>
    Task<Guid> TakeOffAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Lifts an order that sealed (PR 7b-2, D20, B11): the seal comes off each of its records but one that another order in force still seals, the names get
    /// back what <paramref name="work"/> says, where the field is still empty, and each name shows again the newest description that no record still sealed
    /// gave. The locks are left alone. A record that is gone since is passed over. The caller holds the records and the names first, writes the read models
    /// of <see cref="CourtOrderUnsealResult.Touched"/> again and saves, with the order. With <see cref="CourtOrderUnsealWork.OnlyLine"/>, the same for the
    /// one record retained and closed whose line ends as lifted (D16, PR 7b-3); the order's other lines go on holding their seals.
    /// </summary>
    Task<CourtOrderUnsealResult> LiftSealAsync(CourtOrderUnsealWork work, CancellationToken cancellationToken);

    /// <summary>Writes the journal's intents outside the records database, commits, and marks them complete. Call it last, once the order itself is saved.</summary>
    Task CommitAsync(CancellationToken cancellationToken);
}

/// <param name="Names">Every name on a record the order sealed, or that one described, and each a line kept a value of, as held.</param>
/// <param name="PutBack">What the order's lines kept that goes back on its name, where the field holds nothing now (B7).</param>
/// <param name="OnlyLine">The retained line that ends, of an order to destroy (PR 7b-3). Null for the lift of an order that sealed, which is lifted whole.</param>
public sealed record CourtOrderUnsealWork(IReadOnlyCollection<Guid> Names, IReadOnlyCollection<CourtOrderKeptNameField> PutBack, Guid? OnlyLine = null);

/// <summary>A value that a seal took off a name record and the order's line kept.</summary>
/// <param name="Field">One of <see cref="Domain.Common.CourtOrders.NameFields"/>.</param>
public sealed record CourtOrderKeptNameField(Guid NameId, string Field, string Value);

/// <param name="JournalEntryId">The entry of the carried-out journal that will say the order was lifted.</param>
/// <param name="Unsealed">How many records carried the seal and do not any more.</param>
/// <param name="Touched">The names whose rows were written directly: their read models are written again.</param>
public sealed record CourtOrderUnsealResult(Guid JournalEntryId, int Unsealed, CourtOrderSurvivors Touched);

/// <param name="Counts">For each line whose record carries the mark now, that it does (D27).</param>
/// <param name="Lines">For each line, the journal entry that will say so.</param>
public sealed record CourtOrderMarkingResult(
    IReadOnlyList<CourtOrderStoreCount> Counts, IReadOnlyDictionary<Guid, CourtOrderLineRemoval> Lines);

/// <param name="Names">Every name on a record the order seals, or that one described, as <see cref="ICourtOrderMarking.HoldNamesAsync"/> held them.</param>
/// <param name="Clear">The fields a custodian decided to empty, by the line that says so.</param>
/// <param name="Custodians">The agency's custodians of records: a lock of theirs on a sealed record stands.</param>
public sealed record CourtOrderSealWork(
    IReadOnlyCollection<Guid> Names, IReadOnlyCollection<CourtOrderNameFieldToClear> Clear, IReadOnlyCollection<Guid> Custodians);

/// <param name="Field">One of <see cref="Domain.Common.CourtOrders.NameFields"/>.</param>
public sealed record CourtOrderNameFieldToClear(Guid LineId, Guid NameId, string Field);

/// <param name="Counts">For each line whose record carries the seal now, that it does, and the fields emptied for it (D27).</param>
/// <param name="Lines">For each line that sealed, the journal entry that will say so, and what was cleared for it.</param>
/// <param name="Touched">The records whose rows were written directly: their read models are written again.</param>
public sealed record CourtOrderSealResult(
    IReadOnlyList<CourtOrderStoreCount> Counts, IReadOnlyDictionary<Guid, CourtOrderLineRemoval> Lines, CourtOrderSurvivors Touched);

/// <summary>One order being carried out: planned, deleted, and committed, in that order.</summary>
public interface ICourtOrderRemoval : IAsyncDisposable
{
    /// <summary>
    /// The seal of the records the order lets the agency keep closed (D16, PR 7b-3), in the removal's own transaction (D31): hold them, hold their names, and
    /// seal them once the others are deleted. Its <see cref="ICourtOrderMarking.CommitAsync"/> is never called: <see cref="CommitAsync"/> writes the
    /// journal's entries of both and commits. Null when the order keeps no record closed, or is only looked at.
    /// </summary>
    ICourtOrderMarking? Closed { get; }

    /// <summary>Finds everything that would go, and everything that stands in the way. Changes nothing.</summary>
    /// <param name="personNames">
    /// For each line of an arrest or a citation, the name records of the person it is about, merged ones included; of one that takes a person out of
    /// its record, of that person.
    /// </param>
    Task<CourtOrderRemovalPlan> PlanAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken);

    /// <summary>Deletes what the plan found. Refused when the plan had an obstacle.</summary>
    Task<CourtOrderRemovalResult> DeleteAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The agency's other orders that changed with what went. Of those that are left with no record and forgot their person (D28), <see cref="CommitAsync"/>
    /// says so in the journal, in the same write as the removal. Call it before the save: each such order names its entry.
    /// </summary>
    void NoteEndings(IReadOnlyCollection<CourtOrder> orders);

    /// <summary>
    /// Checks that nothing of the removed records is left, writes the journal's intents outside the records database, commits,
    /// and marks them complete. Call it last, once the order itself is saved.
    /// </summary>
    Task CommitAsync(CancellationToken cancellationToken);
}

/// <summary>Why a line cannot be carried out, in words that name no person, number or kind of record (D25).</summary>
/// <param name="LineId">The scope line.</param>
public sealed record CourtOrderObstacle(Guid LineId, string Reason)
{
    /// <summary>
    /// The records besides the line's own whose being there the reason tells of, by kind of scope line: it is said only to somebody who may open
    /// them all.
    /// </summary>
    public IReadOnlyList<(string RecordType, Guid RecordId)> About { get; init; } = [];
}

/// <param name="Obstacles">Empty when the order can be carried out whole.</param>
/// <param name="Survivors">The records that stay and had something to do with a removed one: their read models are written again.</param>
/// <param name="Texts">
/// Every text of a record that stays and pointed at a removed one (D23). The order waits while one is not <see cref="CourtOrderText.Reviewed"/>.
/// Null when the plan ended before the texts were looked for: an obstacle says why.
/// </param>
public sealed record CourtOrderRemovalPlan(
    IReadOnlyList<CourtOrderObstacle> Obstacles, CourtOrderSurvivors Survivors, IReadOnlyList<CourtOrderText>? Texts)
{
    /// <summary>
    /// The filings to the prosecutor that go, each with the line it goes under: as the plan has them, so that whoever asks what one of them holds
    /// (<c>CourtOrderEvidence.HeldByFilingsAsync</c>) never asks it of others than those that are deleted.
    /// </summary>
    public IReadOnlyList<(Guid FilingId, Guid LineId)> Filings { get; init; } = [];

    /// <summary>The filings that stay and are against somebody else from now on: whoever takes the place of a mistaken identity on the arrest or the citation.</summary>
    public IReadOnlyList<Guid> FilingsMoved { get; init; } = [];

    /// <summary>The victims' pseudonyms that go, with a report or with an entry taken off one: who they kept a name from is asked (<c>CourtOrderVictimNames</c>).</summary>
    public IReadOnlySet<Guid> Pseudonyms { get; init; } = new HashSet<Guid>();
}

/// <summary>One text of a record that stays, as it is now.</summary>
/// <param name="Field">The column of <paramref name="Store"/> it is in.</param>
/// <param name="Digest">By which a decision says which text it is about: the text's own, or a keyed one where the text is kept under the field key.</param>
/// <param name="MaxLength">How long the field can be; null when it has no limit.</param>
/// <param name="CanRedact">
/// False for a text of a chain of custody, or of what an item was at intake and who holds it, which nothing can change yet: it can only be confirmed.
/// </param>
/// <param name="CanDeleteRequest">It is the description of a records request that is about removed records and nothing else.</param>
/// <param name="Records">
/// The records it belongs to, by table: who may read it is who may open all of them. Empty when it belongs to none that has such a rule.
/// </param>
/// <param name="AlsoOn">
/// The records the order removes that it belongs to as well, as a narrative they share: it was read there too, so their rules hold for it.
/// </param>
/// <param name="IsFile">
/// A file on a report the person is taken out of: <paramref name="Text"/> is what it was called, and the order waits until somebody has opened it and
/// said whether it goes.
/// </param>
/// <param name="IsRemoved">A file that was taken off the report: only somebody who is shown such files can open it.</param>
/// <param name="Reviewed">Somebody has decided it, against this scope and as it is now. So is the description of a request that goes whole.</param>
public sealed record CourtOrderText(
    Guid LineId, string Store, Guid RowId, string Field, string Text, string Digest, int? MaxLength, bool CanRedact, bool CanDeleteRequest,
    IReadOnlyList<(string Table, Guid Id)> Records, IReadOnlyList<(string Table, Guid Id)> AlsoOn, bool Reviewed,
    bool IsFile = false, bool IsRemoved = false)
{
    /// <summary>Every record whose rules decide who may read it.</summary>
    public IEnumerable<(string Table, Guid Id)> Everywhere => Records.Concat(AlsoOn);
}

public sealed record CourtOrderSurvivors(
    IReadOnlyCollection<Guid> Incidents,
    IReadOnlyCollection<Guid> Arrests,
    IReadOnlyCollection<Guid> Citations,
    IReadOnlyCollection<Guid> Cases,
    IReadOnlyCollection<Guid> Names,
    IReadOnlyCollection<Guid> Vehicles,
    IReadOnlyCollection<Guid> FieldContacts,
    IReadOnlyCollection<Guid> Narratives)
{
    public static readonly CourtOrderSurvivors None = new([], [], [], [], [], [], [], []);

    /// <summary>The entries of a person on a record that took another's place there (D17): new rows, that no event tells of.</summary>
    public IReadOnlyCollection<Guid> NameInvolvements { get; init; } = [];

    /// <summary>
    /// The names that stay and lost a detail the duplicate scan matches on (3.3 D18), and those it was on before a merge moved it: what the
    /// duplicate queue and the merges say of them may rest on it.
    /// </summary>
    public IReadOnlyCollection<Guid> NamesThatLostADetail { get; init; } = [];

    /// <summary>An arrest or a citation that stays has another arrestee, so what it reports to the state is checked again (D24).</summary>
    public bool HasAnotherArrestee { get; init; }
}

/// <param name="Counts">What each line found and cleared, table by table (D27).</param>
/// <param name="Files">The files to delete once the transaction is committed.</param>
/// <param name="Lines">For each line that took a record, the journal entry that will say so.</param>
/// <param name="Gone">
/// Every whole record that went, those the lines name and those that went with one, such as a report's case: other orders of the agency can name them
/// (B11 (4), <c>CourtOrderRecordsRemoved</c>).
/// </param>
public sealed record CourtOrderRemovalResult(
    IReadOnlyList<CourtOrderStoreCount> Counts,
    IReadOnlyList<CourtOrderPendingFile> Files,
    IReadOnlyDictionary<Guid, CourtOrderLineRemoval> Lines,
    IReadOnlyList<CourtOrderGoneRecord> Gone);
