using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>What a removal takes away: the lines of an order being carried out, or what the journal says an order already took.</summary>
/// <param name="Kept">Records the order keeps, or that were set aside from it: one of them reached by the walk refuses the order.</param>
/// <param name="Again">
/// The removal is repeated because a restored backup brought its records back (D29). What needed a person's answer was answered
/// before it was carried out the first time, so it is not asked again; a doubt about anything the journal does not name still is.
/// </param>
internal sealed record CourtOrderSubject(
    Guid OrderId, Guid JurisdictionId, Guid AgencyId, IReadOnlyList<CourtOrderSubjectLine> Lines,
    IReadOnlyList<(string RecordType, Guid RecordId)> Kept, bool Again)
{
    /// <summary>The confirmed scope, which a decision about a text was made against. Empty for a removal repeated, which asks nobody.</summary>
    public Guid ScopeVersion { get; private init; }

    /// <summary>When the scope was confirmed: an entry put on or ended since is one nobody decided on. Null for a removal repeated.</summary>
    public DateTime? ConfirmedAtUtc { get; private init; }

    /// <summary>The plan is only read, for the review of the texts: no record is held.</summary>
    public bool OnlyLook { get; private init; }

    /// <summary>Of <see cref="Kept"/>, the records somebody set aside as not covered by the order.</summary>
    public IReadOnlySet<Guid> SetAside { get; private init; } = new HashSet<Guid>();

    /// <summary>The order itself, whose lines of a mistaken identity are asked about again. Null for a removal repeated, which asks nobody.</summary>
    public CourtOrder? Asked { get; private init; }

    /// <summary>
    /// The plan is the look at the texts beside an order that seals (amendment B8): its lines are the records the order seals, read as a removal of the
    /// same records would be to find what stays and points at them, and no more of a removal is asked. Nothing is deleted, redacted or stopped.
    /// </summary>
    public bool BesideSeal { get; private init; }

    /// <summary>
    /// Of a removal repeated: the records the journal says were sealed when the order was carried out. The backup can be from before the seal, and whom such a record
    /// was of stays closed all the same (PR 7b-4).
    /// </summary>
    public IReadOnlySet<Guid> WereSealed { get; init; } = new HashSet<Guid>();

    /// <param name="besideClosed">
    /// The look at the texts beside the records an order to destroy lets the agency keep closed (D16, B8; PR 7b-3): <see cref="BesideClosedOf"/>.
    /// </param>
    public static CourtOrderSubject Of(CourtOrder order, bool onlyLook, bool besideClosed = false) =>
        besideClosed ? BesideClosedOf(order, onlyLook) : order.Effect == CourtOrders.Seal ? BesideSealOf(order, onlyLook) : new(
        order.Id, order.JurisdictionId, order.AgencyId,
        order.ScopeLines.Where(l => CourtOrders.TakesAway(l.Disposition)).OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id)
            .Select(l => new CourtOrderSubjectLine(l.Id, l.RecordType, l.RecordId, l.Disposition, null)
            {
                Involvements = l.Involvements.Select(i => i.InvolvementId).ToList(),
                Identity = l.Disposition == CourtOrders.ReIdentify
                    ? new CourtOrderSubjectIdentity(l.IdentityBasis, l.SubstituteNameId, l.ProtectionOrderNamedWrongPerson == true)
                    : null,
            }).ToList(),
        order.ScopeLines.Where(l => !CourtOrders.TakesAway(l.Disposition)).Select(l => (l.RecordType, l.RecordId))
            .Concat(order.SetAsides.Select(s => (s.RecordType, s.RecordId))).ToList(),
        Again: false)
    {
        ScopeVersion = order.ScopeVersion, ConfirmedAtUtc = order.ConfirmedAtUtc, OnlyLook = onlyLook, SetAside = order.SetAsides.Select(s => s.RecordId).ToHashSet(),
        Asked = order,
    };

    /// <summary>An order that seals is carried out by its marking, never by a removal: this is only ever a look.</summary>
    private static CourtOrderSubject BesideSealOf(CourtOrder order, bool onlyLook) => !onlyLook
        ? throw new InvalidOperationException("An order that seals removes nothing.")
        : new(
            order.Id, order.JurisdictionId, order.AgencyId,
            order.ScopeLines.Where(l => l.Disposition == CourtOrders.Seal).OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id)
                .Select(l => new CourtOrderSubjectLine(l.Id, l.RecordType, l.RecordId, CourtOrders.Remove, null)).ToList(),
            Kept: [], Again: false)
        {
            ScopeVersion = order.ScopeVersion, ConfirmedAtUtc = order.ConfirmedAtUtc, OnlyLook = true, BesideSeal = true, Asked = order,
        };

    /// <summary>
    /// The second look of an order to destroy that keeps a record closed (D16, B8): its lines are the records the order removes whole and those it keeps
    /// closed, all read as removed, so that what goes with the order is not listed as standing beside the closed record. The caller keeps the texts found
    /// through a closed line that the removal's own plan does not list: those are answered as beside a seal, and never redacted. Only ever a look.
    /// </summary>
    private static CourtOrderSubject BesideClosedOf(CourtOrder order, bool onlyLook) => !onlyLook || order.Effect != CourtOrders.Remove
        ? throw new InvalidOperationException("Only an order to destroy is looked at so, and nothing is removed by the look.")
        : new(
            order.Id, order.JurisdictionId, order.AgencyId,
            order.ScopeLines.Where(l => l.Disposition == CourtOrders.Remove || l.IsRetainedClosed).OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id)
                .Select(l => new CourtOrderSubjectLine(l.Id, l.RecordType, l.RecordId, CourtOrders.Remove, null)).ToList(),
            Kept: [], Again: false)
        {
            ScopeVersion = order.ScopeVersion, ConfirmedAtUtc = order.ConfirmedAtUtc, OnlyLook = true, BesideSeal = true, Asked = order,
        };
}

/// <param name="Disposition">
/// <c>Remove</c>: the record goes whole. <c>Obliterate</c>: it stays, and a person is taken out of it (D14). <c>ReIdentify</c>: the same of a
/// person it named by mistake, and somebody else may take their place (D17).
/// </param>
/// <param name="Journaled">For a removal repeated: what the journal says went with the line.</param>
internal sealed record CourtOrderSubjectLine(Guid Id, string RecordType, Guid RecordId, string Disposition, CourtOrderJournaledLine? Journaled)
{
    public bool TakesPersonOut => CourtOrders.TakesPersonOut(Disposition);

    /// <summary>For a mistaken identity: what the line says of it.</summary>
    public CourtOrderSubjectIdentity? Identity { get; init; }

    /// <summary>False for a line that is only repeated with the others of its order: nothing it took has come back.</summary>
    public bool IsBack { get; init; } = true;

    /// <summary>
    /// False as well where no more than a file is there again, or cannot be asked for: the records were not restored, and what the audit trail says
    /// of one that stays is what was done to it since.
    /// </summary>
    public bool AreRowsBack { get; init; } = true;

    /// <summary>For a report a person is taken out of: which of their entries go. Again, the journal's rows say it.</summary>
    public IReadOnlyList<Guid> Involvements { get; init; } = [];

    /// <summary>
    /// Again, a report whose person no row of the journal's names: they had no entry and no offender row there, so only an arrest or a citation
    /// that the same order removed can say who they were, unless they only drove or owned something there. It goes with those, or none of them does.
    /// </summary>
    public bool IsNamedByOthers =>
        TakesPersonOut && RecordType == CourtOrders.IncidentRecord && Journaled is { } went
        && !went.Rows.Any(r => r.Table is "NameInvolvements" or "IncidentOffenders");
}

/// <param name="Basis">How the person came to be named (<see cref="CourtOrders.IdentityBases"/>). Null where the order was confirmed before a line could say it.</param>
/// <param name="SubstituteNameId">Whoever takes their place, or null: nobody is known.</param>
/// <param name="ProtectionOrderNamedWrongPerson">The protection order that arose from the arrest names the wrong person too, so it stops pointing at the arrest.</param>
internal sealed record CourtOrderSubjectIdentity(string? Basis, Guid? SubstituteNameId, bool ProtectionOrderNamedWrongPerson)
{
    /// <summary>
    /// Again: the rows that went to whoever took the person's place, by table and by the id each had until then. Empty for an order carried out the first
    /// time, which finds them.
    /// </summary>
    public IReadOnlySet<(string Table, Guid Id)> Moved { get; init; } = new HashSet<(string Table, Guid Id)>();

    /// <summary>The police took somebody else's details for theirs (55A.006(1)): the photographs of the arrest are of the person who was named.</summary>
    public bool IsClericalError => Basis == CourtOrders.ClericalError;
}

/// <summary>What the journal says went with one line.</summary>
/// <param name="EntryId">The entry that says so; the latest, of a line carried out twice with a restore in between.</param>
/// <param name="Entries">What each entry of the line says, with when it was written, the latest last.</param>
internal sealed record CourtOrderJournaledLine(Guid EntryId, IReadOnlyList<(DateTime WrittenAtUtc, CourtOrderJournalContent Content)> Entries)
{
    /// <summary>When the latest entry was written: everything that belonged to the line's record then went with it, and is in the journal.</summary>
    public DateTime WrittenAtUtc => Entries[^1].WrittenAtUtc;

    public IReadOnlyList<CourtOrderJournalContent> Contents { get; } = Entries.Select(e => e.Content).ToList();

    /// <summary>The rows, by table: the id of each, or where the table's rows have none, the column and the id each was found by.</summary>
    public IEnumerable<(string Table, string? Column, Guid Id)> Rows =>
        Contents.SelectMany(c => c.Rows.SelectMany(t => t.Value.Select(row => Read(t.Key, row)))).Distinct();

    /// <summary>The texts, each as the latest entry left it.</summary>
    public IEnumerable<CourtOrderJournalText> Texts =>
        Contents.SelectMany(c => c.Texts ?? []).GroupBy(t => (t.Table, t.Column, t.Id)).Select(g => g.Last());

    /// <summary>One row as the journal writes it: an id, or <c>Column=id</c>.</summary>
    /// <exception cref="FormatException">It is neither.</exception>
    public static (string Table, string? Column, Guid Id) Read(string table, string row) =>
        row.IndexOf('=', StringComparison.Ordinal) is var at and > 0
            ? (table, row[..at], Guid.Parse(row[(at + 1)..]))
            : (table, null, Guid.Parse(row));
}
