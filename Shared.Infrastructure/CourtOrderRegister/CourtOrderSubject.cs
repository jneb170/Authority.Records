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

    public static CourtOrderSubject Of(CourtOrder order, bool onlyLook) => new(
        order.Id, order.JurisdictionId, order.AgencyId,
        order.ScopeLines.Where(l => CourtOrders.TakesAway(l.Disposition)).OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id)
            .Select(l => new CourtOrderSubjectLine(l.Id, l.RecordType, l.RecordId, l.Disposition, null)
            {
                Involvements = l.Involvements.Select(i => i.InvolvementId).ToList(),
            }).ToList(),
        order.ScopeLines.Where(l => !CourtOrders.TakesAway(l.Disposition)).Select(l => (l.RecordType, l.RecordId))
            .Concat(order.SetAsides.Select(s => (s.RecordType, s.RecordId))).ToList(),
        Again: false)
    {
        ScopeVersion = order.ScopeVersion, ConfirmedAtUtc = order.ConfirmedAtUtc, OnlyLook = onlyLook, SetAside = order.SetAsides.Select(s => s.RecordId).ToHashSet(),
    };
}

/// <param name="Disposition"><c>Remove</c>: the record goes whole. <c>Obliterate</c>: it stays, and a person is taken out of it (D14).</param>
/// <param name="Journaled">For a removal repeated: what the journal says went with the line.</param>
internal sealed record CourtOrderSubjectLine(Guid Id, string RecordType, Guid RecordId, string Disposition, CourtOrderJournaledLine? Journaled)
{
    public bool TakesPersonOut => Disposition == CourtOrders.Obliterate;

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
    /// Again, a report whose person no row of the journal's names: they had no entry and no offender row there, and only an arrest or a citation
    /// that the same order removed says who they were. It goes with those, or none of them does.
    /// </summary>
    public bool IsNamedByOthers =>
        TakesPersonOut && RecordType == CourtOrders.IncidentRecord && Journaled is { } went
        && !went.Rows.Any(r => r.Table is "NameInvolvements" or "IncidentOffenders");
}

/// <summary>What the journal says went with one line.</summary>
/// <param name="EntryId">The entry that says so; the latest, of a line carried out twice with a restore in between.</param>
internal sealed record CourtOrderJournaledLine(Guid EntryId, IReadOnlyList<CourtOrderJournalContent> Contents)
{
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
