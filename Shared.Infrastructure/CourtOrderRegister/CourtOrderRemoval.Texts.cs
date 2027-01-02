using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// The texts of the records that stay and pointed at a removed one (roadmap 1.20 PR 5a, D23): no code can find a person in prose, so
/// a person reads each, and the order waits. What they marked is taken out here, in the order's own transaction, and only of the text
/// they read. A removal repeated after a restore takes the same parts out again where the journal can prove it is the same text.
/// </summary>
internal sealed partial class CourtOrderRemoval
{
    /// <summary>A text that holds something, in a row that stays.</summary>
    private sealed record HeldText(Guid Line, string Table, Guid Row, string Column, string Text, string Digest);

    private readonly CourtOrderProtectedTexts _kept = new(scopes);

    private static readonly CourtOrderKeyRule[] Holds = [CourtOrderKeyRule.GoesWith, CourtOrderKeyRule.Stops];

    /// <summary>The records a text is said to belong to. An evidence item has readers of its own beside the report's.</summary>
    private static readonly HashSet<string> Belonging =
        [.. CourtOrderGather.OpenedWhole, "EvidenceItems", .. CourtOrderGather.LearnedBesideIndex.Values.Select(of => of.Table)];

    private List<(string Table, Guid Id, Guid Line)> _textSeeds = [];
    private List<CourtOrderText>? _texts;

    /// <summary>The descriptions of the requests that go whole: listed with the texts, so that somebody can take the decision back.</summary>
    private readonly List<CourtOrderText> _requestsDecided = [];

    /// <summary>The digest each text has once this is done: asked again before the commit.</summary>
    private readonly Dictionary<(string Table, Guid Row, string Column), string> _textsAfter = [];

    private readonly List<(Guid Line, CourtOrderJournalText Text)> _textsJournaled = [];

    /// <summary>
    /// Every row that was asked for its texts, with its line, and the records they are parts of: one whose text was cleared has none to read, and what it said
    /// is in the trail (<see cref="AuditTombstoneRequest.Asked"/>).
    /// </summary>
    private readonly Dictionary<Guid, Guid> _asked = [];

    /// <summary>
    /// The rows that stay and change otherwise than by a pointer emptied, with the records they belong to: a text redacted, or a person taken
    /// out. Their earlier events carry what is taken away.
    /// </summary>
    private readonly Dictionary<(string Table, Guid Id), Guid> _changedByText = [];

    /// <summary>Of those, the ones with a text that was redacted.</summary>
    private readonly Dictionary<(string Table, Guid Id), Guid> _redacted = [];

    /// <summary>How many texts a removal repeated put back in the state the journal says.</summary>
    public int TextsRedactedAgain { get; private set; }

    /// <summary>
    /// The names in a chain of custody that say who holds the item now (roadmap 1.11, D25): the item says the same in a column of its own, which
    /// moves only with an event, and a chain that read otherwise than its item would count as failed. So such a name is confirmed and not
    /// redacted until the item is checked back in.
    /// </summary>
    private HashSet<(Guid Row, string Column)> _saysWhoHolds = [];

    private static readonly string[] PartyNames = ["FromPartyPersonName", "ToPartyPersonName"];

    internal static async Task<HashSet<(Guid Row, string Column)>> SayingWhoHoldsAsync(
        AppDbContext db, IEnumerable<(string Table, Guid Row, string Column, string Text)> texts, CancellationToken cancellationToken)
    {
        var says = new HashSet<(Guid Row, string Column)>();
        var parties = texts.Where(t => t.Table == "EvidenceCustodyEvents" && PartyNames.Contains(t.Column)).ToList();
        foreach (var chunk in parties.Select(t => t.Row).Distinct().Chunk(500))
        {
            var holders = await (from e in db.EvidenceCustodyEvents.IgnoreQueryFilters().AsNoTracking()
                join i in db.EvidenceItems.IgnoreQueryFilters().AsNoTracking() on e.EvidenceItemId equals i.Id
                where chunk.Contains(e.Id) && i.HolderPartyPersonName != null
                select new { e.Id, i.HolderPartyPersonName }).ToDictionaryAsync(x => x.Id, x => x.HolderPartyPersonName!, cancellationToken);
            foreach (var text in parties.Where(t => holders.TryGetValue(t.Row, out var holder) && string.Equals(holder, t.Text, StringComparison.Ordinal)))
                says.Add((text.Row, text.Column));
        }
        return says;
    }

    /// <summary>Whether a text can only be confirmed: it is fixed, or it says who holds an item now.</summary>
    private bool CannotRedact(string table, Guid row, string column) => _tables[table].Fixed.Contains(column) || _saysWhoHolds.Contains((row, column));

    /// <summary>
    /// The texts: of the rows that stay and were joined to a removed one, through their children, a report's narratives, the requests
    /// about it and its dispatch calls. A name record and an index entry did not point at the record, and what each learned from it is deleted; the state's
    /// reports are cut by their own rule. An agency's row beside an index entry that says what was learned from the record stays, and what was typed on it is read
    /// (PR 10d); not beside a seal, which closes the row with its report.
    /// </summary>
    private async Task ReadTextsAsync(List<(string Table, Guid Id, Guid Line)> neighbours, CancellationToken cancellationToken)
    {
        _textSeeds = neighbours.Concat(await JoinedToClearedAsync(cancellationToken)).Concat(_returnedTo).DistinctBy(n => (n.Table, n.Id)).Where(n => n.Table != "Names"
            && ((!order.BesideSeal && CourtOrderGather.LearnedBesideIndex.ContainsKey(n.Table)) || CourtOrderStoreCatalog.Find(n.Table) is
                { Class: not (CourtOrderStoreClass.Index or CourtOrderStoreClass.Register or CourtOrderStoreClass.NoPersonData) })).ToList();
        var texts = await GatherTextsAsync(hold: !order.OnlyLook, cancellationToken);
        _saysWhoHolds = await SayingWhoHoldsAsync(db, texts.Select(t => (t.Table, t.Row, t.Column, t.Text)), cancellationToken);
        if (order.Again)
        {
            await RedactAgainAsync(texts, cancellationToken);
            return;
        }

        _texts = [.. _requestsDecided, .. _fileDecisions];
        var decided = await ReviewsAsync(cancellationToken);
        var above = await AboveAsync(texts.Select(t => (t.Table, t.Row)), cancellationToken);
        var learned = await LearnedFromAsync(texts.Select(t => (t.Table, t.Row)), cancellationToken);
        foreach (var text in texts)
        {
            var records = learned.GetValueOrDefault((text.Table, text.Row)) ?? above[(text.Table, text.Row)];
            var table = _tables[text.Table];
            var reviewed = decided.GetValueOrDefault(CourtOrderTextReview.IdOf(order.OrderId, text.Table, text.Row, text.Column)) is { } review
                           && review.Answers(order.ScopeVersion, text.Digest)
                           && await TakeDecisionAsync(text, review, above[(text.Table, text.Row)].Stay, cancellationToken);
            _texts.Add(new CourtOrderText(
                text.Line, text.Table, text.Row, text.Column, text.Text, text.Digest,
                table.MaxLengths.TryGetValue(text.Column, out var length) ? length : null,
                CanRedact: !order.BesideSeal && !CannotRedact(text.Table, text.Row, text.Column),
                CanDeleteRequest: !order.BesideSeal && text is { Table: "ReleaseRequests", Column: nameof(ReleaseRequest.Description) } && await IsOnlyAboutRemovedAsync(text.Row, cancellationToken),
                records.Stay.Where(r => Belonging.Contains(r.Table)).ToList(),
                records.Go.Where(r => Belonging.Contains(r.Table)).ToList(),
                reviewed));
        }
    }

    /// <summary>
    /// The texts beside an order that seals (amendment B8): what a removal of the same records would list, found the same way. The records the order
    /// seals are taken with everything that is closed with them, and what stays and was joined to one of them is read. A record that is gone is the
    /// seal's own refusal (<see cref="CourtOrderMarking"/>); here nothing stands beside it. Nothing that would stop a removal stops the look.
    /// The evidence taken in on such a record is closed with it, and what was typed on a request to dispose of it is kept from whoever the seal is closed to
    /// (<c>EvidenceRecipients.WithSealedItemAsync</c>): the look does not go through it.
    /// </summary>
    private async Task ReadTextsBesideSealAsync(CancellationToken cancellationToken)
    {
        await _walk.FollowAsync(_taken, _lines.Select(l => (CourtOrderMarking.TableOf(l.RecordType), l.RecordId, l.Id)), null, Follows, cancellationToken,
            CourtOrderStoreCatalog.GoesOnceItsReportIsGone);
        while (await CourtOrderGather.TakeSharedAsync(db, _walk, _taken, _keptNarratives, cancellationToken))
        {
        }
        await ReadTextsAsync(await NeighboursAsync(await EmptyPointersAsync(cancellationToken), cancellationToken), cancellationToken);
    }

    private Task<Dictionary<Guid, CourtOrderTextReview>> ReviewsAsync(CancellationToken cancellationToken) =>
        db.CourtOrderTextReviews.AsNoTracking().Where(r => r.OrderId == order.OrderId && r.ScopeVersion == order.ScopeVersion)
            .ToDictionaryAsync(r => r.Id, cancellationToken);

    /// <summary>Plans what somebody decided about the text; false when nothing they said can be done, and it has to be read again.</summary>
    private async Task<bool> TakeDecisionAsync(
        HeldText text, CourtOrderTextReview review, IReadOnlyCollection<(string Table, Guid Id)> above, CancellationToken cancellationToken)
    {
        // Beside a seal nothing is changed and the journal says nothing of a text: it was read, or it is left.
        if (order.BesideSeal)
            return CourtOrderTexts.AnswersBesideSeal(review.Decision);
        var left = text.Digest;
        if (review.Decision == CourtOrderTexts.Redact)
        {
            if (CannotRedact(text.Table, text.Row, text.Column) || CourtOrderTexts.Read(review.Spans) is not { Count: > 0 } spans
                || CourtOrderTexts.Apply(text.Text, spans) is not { } redacted
                // Marking a mark again leaves the text as it is, and the database takes no write of a custody row that changes nothing.
                || (redacted == text.Text && EvidenceCourtOrderRedaction.IsWatched(text.Table)))
                return false;
            CourtOrderTexts.EnsureStorable(text.Text, redacted, _tables[text.Table].MaxLengths.TryGetValue(text.Column, out var length) ? length : null);
            await RedactAsync(text, redacted, above, cancellationToken);
            left = await _kept.DigestAsync(text.Table, text.Row, redacted, cancellationToken);
        }
        else if (review.Decision != CourtOrderTexts.NoReference)
            return false; // a request to delete whole is among the rows taken, unless something kept it
        _textsAfter[(text.Table, text.Row, text.Column)] = left;
        _textsJournaled.Add((text.Line, new CourtOrderJournalText(text.Table, text.Column, text.Row.ToString("D"), review.Spans, left)));
        return true;
    }

    /// <summary>
    /// Writes the text without what was taken out. Every version of the row and of the records it belongs to moves with it, so that a form
    /// that has the text open, and says which version it read, cannot save it back as it was.
    /// </summary>
    private async Task RedactAsync(
        HeldText text, string after, IReadOnlyCollection<(string Table, Guid Id)> above, CancellationToken cancellationToken)
    {
        _edits.Add(new CourtOrderEdit(text.Table, text.Row, text.Line, [text.Column],
            new Dictionary<string, object?>(StringComparer.Ordinal) { [text.Column] = await _kept.StoredAsync(text.Table, text.Row, after, cancellationToken) }, IsRedaction: true));
        foreach (var record in above)
        {
            _redacted.TryAdd(record, text.Line);
            MoveVersions(record, text.Line);
        }
    }

    /// <summary>
    /// Makes a row that stays another version of itself, once: whoever has it open has to open it again before they save. A row of a chain of
    /// custody that is written once has no form that could save it, and the database lets nothing of it change but the words taken out: a hold
    /// and a release have the columns of a version, which stay as they are (<see cref="EvidenceCourtOrderRedaction"/>).
    /// </summary>
    private void MoveVersions((string Table, Guid Id) record, Guid line)
    {
        if (!_changedByText.TryAdd(record, line) || EvidenceCourtOrderRedaction.IsWatched(record.Table))
            return;
        if (AnotherVersion(record.Table) is { Count: > 0 } set)
            _edits.Add(new CourtOrderEdit(record.Table, record.Id, line, [], set));
    }

    /// <summary>What makes a row another version of itself, by column.</summary>
    private Dictionary<string, object?> AnotherVersion(string of)
    {
        var (table, set) = (_tables[of], new Dictionary<string, object?>(StringComparer.Ordinal));
        if (table.Columns("ContentVersion").Count > 0)
            set[table.Column("ContentVersion")] = Guid.NewGuid();
        if (table.Columns("SectionVersion").Count > 0)
            set[table.Column("SectionVersion")] = Guid.NewGuid();
        if (table.Columns("RowVersion").Count > 0)
            set[table.Column("RowVersion")] = Guid.NewGuid().ToByteArray();
        if (table.VersionColumn is { } version)
            set[version] = CourtOrderTables.OneMore;
        return set;
    }

    /// <param name="hold">Keeps other writers from the rows until the end: a text changed while the order is carried out is not the one that was read.</param>
    private async Task<List<HeldText>> GatherTextsAsync(bool hold, CancellationToken cancellationToken)
    {
        var texts = new List<HeldText>();
        if (_textSeeds.Count == 0)
            return texts;
        var held = new CourtOrderRows();
        await _walk.FollowAsync(held, _textSeeds, _taken, Holds, cancellationToken);
        // Through a link the walk reaches the link's row, not what it links to: a report's narratives, the requests about it, and the dispatch
        // calls it was written from, which tell of the same event.
        foreach (var link in new[] { "NarrativeLinks", "ReleaseRequestRecordLinks", "CallIncidentLinks" })
            await _walk.FollowAsync(held,
                (await _walk.NamedByAsync(link, held.In(link).Values.ToList(), cancellationToken))
                    .Where(n => n.Table is "Narratives" or "ReleaseRequests" or "CallsForService" && !_taken.Has(n.Table, n.Id)).ToList(),
                _taken, Holds, cancellationToken);
        // A request to dispose of evidence names no report (roadmap 1.11, D14): its words are read with those of every item that has a place on
        // it, and so are the acts recorded for it. What it says of whom the items went back to is among them.
        await _walk.FollowAsync(held,
            (await _walk.NamedByAsync(CourtOrderGather.EvidenceRequestItems, held.In(CourtOrderGather.EvidenceRequestItems).Values.ToList(), cancellationToken))
                .Where(n => n.Table == CourtOrderGather.EvidenceRequests && !_taken.Has(n.Table, n.Id)).ToList(),
            _taken, Holds, cancellationToken);

        foreach (var row in held.Tables.SelectMany(name => held.In(name).Values))
            if (row.Id is { } asked)
                _asked.TryAdd(asked, row.Line);
        foreach (var name in held.Tables.Where(CourtOrderTrail.HoldsReadTexts).Order(StringComparer.Ordinal).ToList())
        {
            var store = CourtOrderStoreCatalog.Find(name)!;
            var table = _tables[name];
            var columns = store.FreeText.SelectMany(table.Columns).Distinct().ToList();
            foreach (var row in await _tables.SelectAsync(table, table.KeyColumns[0], held.Ids(name), columns, cancellationToken, forUpdate: hold))
            {
                var id = CourtOrderTables.ToGuid(row[0]);
                for (var i = 0; i < columns.Count; i++)
                    if (await PlainAsync(name, id, held.LineOf(name, id), row[table.KeyColumns.Count + i], cancellationToken) is { } text
                        && !string.IsNullOrWhiteSpace(text))
                        texts.Add(new HeldText(held.LineOf(name, id), name, id, columns[i], text, await _kept.DigestAsync(name, id, text, cancellationToken)));
            }
        }
        return texts;
    }

    /// <summary>The text as a person reads it. One nobody can open stops the order, and is counted when the check repeats it.</summary>
    private Task<string?> PlainAsync(string table, Guid row, Guid line, object? stored, CancellationToken cancellationToken) =>
        _kept.ReadAsync(table, row, stored, closed: () =>
        {
            if (order.Again)
                TextsToRead++;
            else
                Refuse(line, "A text of a record that stays cannot be opened, so nobody can read whether it speaks of the person.");
        }, cancellationToken);

    /// <summary>What a row belongs to, itself included: the rows that stay, and those the order takes.</summary>
    private sealed record Owners(IReadOnlyCollection<(string Table, Guid Id)> Stay, IReadOnlyCollection<(string Table, Guid Id)> Go);

    /// <summary>
    /// For each row beside an index entry (<see cref="CourtOrderGather.LearnedBesideIndex"/>): the entry it is of, and the report it was learned from, which the order
    /// takes or leaves without the person. Whoever may open both has read it on the entry's page.
    /// </summary>
    private async Task<Dictionary<(string Table, Guid Id), Owners>> LearnedFromAsync(
        IEnumerable<(string Table, Guid Id)> rows, CancellationToken cancellationToken)
    {
        var found = new Dictionary<(string Table, Guid Id), Owners>();
        foreach (var group in rows.Distinct().Where(r => CourtOrderGather.LearnedBesideIndex.ContainsKey(r.Table)).GroupBy(r => r.Table, r => r.Id))
        {
            var (column, entry) = CourtOrderGather.LearnedBesideIndex[group.Key];
            foreach (var row in await _tables.SelectAsync(_tables[group.Key], _tables[group.Key].KeyColumns[0], group.ToList(),
                         [column, nameof(VehicleStatusEntry.SourceOwnerType), nameof(VehicleStatusEntry.SourceOwnerId)], cancellationToken))
            {
                (string Table, Guid Id)[] of = row[^2] is string type && FindTableOf(type) is { } table ? [(table, CourtOrderTables.ToGuid(row[^1]))] : [];
                found[(group.Key, CourtOrderTables.ToGuid(row[0]))] = new Owners(
                    [(entry, CourtOrderTables.ToGuid(row[^3])), .. of.Where(r => !_taken.Has(r.Table, r.Id))], of.Where(r => _taken.Has(r.Table, r.Id)).ToList());
            }
        }
        return found;
    }

    /// <summary>For each row, what it belongs to, up to the records a reader opens as one.</summary>
    private async Task<Dictionary<(string Table, Guid Id), Owners>> AboveAsync(
        IEnumerable<(string Table, Guid Id)> rows, CancellationToken cancellationToken)
    {
        var asked = rows.Distinct().ToList();
        var owners = await CourtOrderGather.OwnersAsync(db, _walk, asked, cancellationToken);

        HashSet<(string Table, Guid Id)> Reach((string Table, Guid Id) row, Func<(string Table, Guid Id), bool> through)
        {
            var reached = new HashSet<(string Table, Guid Id)> { row };
            var queue = new Queue<(string Table, Guid Id)>([row]);
            while (queue.TryDequeue(out var at))
                foreach (var owner in owners[at].Where(o => through(o) && reached.Add(o)))
                    queue.Enqueue(owner);
            return reached;
        }
        return asked.ToDictionary(row => row, row =>
        {
            var stay = Reach(row, o => !_taken.Has(o.Table, o.Id));
            var all = Reach(row, _ => true);
            all.ExceptWith(stay);
            return new Owners(stay, all);
        });
    }

    /// <summary>
    /// The records requests somebody decided should go whole (D23): made by the person about a removed record, or a report they are taken out of. One that is also about a
    /// record that stays, or under which a copy of one left, is not only theirs to forget.
    /// </summary>
    private async Task TakeRequestsAsync(CancellationToken cancellationToken)
    {
        if (order.Again)
            return; // the journal names those that went
        var requests = new List<(string, Guid, Guid)>();
        var table = _tables["ReleaseRequests"];
        var decided = (await ReviewsAsync(cancellationToken)).Values.Where(r => r.Decision == CourtOrderTexts.DeleteRequest).ToDictionary(r => r.RowId);
        // Held until the end, as the texts are: the request that goes is the one somebody decided on, made by the same person.
        foreach (var row in await _tables.SelectAsync(table, "Id", decided.Keys,
                     [nameof(ReleaseRequest.AgencyId), nameof(ReleaseRequest.RequesterName), nameof(ReleaseRequest.Description)], cancellationToken, forUpdate: !order.OnlyLook))
        {
            var review = decided[CourtOrderTables.ToGuid(row[0])];
            // One that has changed, or has come to be about a record that stays, is listed again as a text to read.
            if (CourtOrderTables.ToGuid(row[^3]) != order.AgencyId || row[^2] is not string requester || row[^1] is not string description
                || !review.Answers(order.ScopeVersion, CourtOrderTexts.DigestOfRequest(requester, description))
                || !await IsOnlyAboutRemovedAsync(review.RowId, cancellationToken))
                continue;
            requests.Add((table.Name, review.RowId, review.LineId));
            _requestsDecided.Add(new CourtOrderText(
                review.LineId, table.Name, review.RowId, nameof(ReleaseRequest.Description), description, CourtOrderTexts.Digest(description),
                table.MaxLengths.TryGetValue(nameof(ReleaseRequest.Description), out var length) ? length : null,
                CanRedact: true, CanDeleteRequest: true, [(table.Name, review.RowId)], AlsoOn: [], Reviewed: true));
        }
        await _walk.FollowAsync(_taken, requests, null, Follows, cancellationToken);
    }

    private async Task<bool> IsOnlyAboutRemovedAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var about = await db.ReleaseRequests.IgnoreQueryFilters().AsNoTracking().Where(r => r.Id == requestId)
            .SelectMany(r => r.RecordLinks, (_, l) => l.RecordId).ToListAsync(cancellationToken);
        var copied = await db.ReleaseCopies.IgnoreQueryFilters().AsNoTracking().Where(c => c.RequestId == requestId).Select(c => c.RecordId)
            .ToListAsync(cancellationToken);
        return about.Count > 0 && about.Concat(copied)
            .All(id => _taken.Has("Arrests", id) || _taken.Has("Citations", id) || _taken.Has("Incidents", id) || _reportsCleared.ContainsKey(id)
                       || _identities.ContainsKey(id));
    }

    /// <summary>
    /// What was decided about the text of a row that is gone, on another order that waits: it names the row, and answers nothing any more.
    /// It is no part of what this order removed, so neither the counts nor the journal says it.
    /// </summary>
    private async Task ForgetReviewsAsync(CancellationToken cancellationToken)
    {
        var reviews = _tables["CourtOrderTextReviews"];
        foreach (var table in _taken.Tables.Where(t => CourtOrderStoreCatalog.Find(t) is { FreeText.Length: > 0 }).ToList())
        {
            var ids = _taken.Ids(table);
            var answered = await db.CourtOrderTextReviews.AsNoTracking().Where(r => r.Store == table && ids.Contains(r.RowId)).Select(r => r.Id).ToListAsync(cancellationToken);
            await _tables.DeleteAsync(reviews, reviews.KeyColumns[0], answered, cancellationToken);
        }
    }

    /// <summary>
    /// After a restore: a text the journal names is as the order left it, or is the one that was read, and is redacted again. Any other
    /// is an older state of it, and is counted for a person to read, as one nobody read then is.
    /// </summary>
    private async Task RedactAgainAsync(List<HeldText> texts, CancellationToken cancellationToken)
    {
        var known = new HashSet<(string Table, Guid Row, string Column)>();
        // Each text the journal names is left as its own entry says.
        var named = _lines.SelectMany(l => l.Journaled?.Texts ?? []).Select(t => (t.Table, Row: Guid.Parse(t.Id), t.Column)).ToHashSet();
        foreach (var line in _lines)
            foreach (var (text, row, spans, was) in await JournaledTextsAsync(
                         _tables, line.Journaled?.Texts ?? [], (table, id, value) => PlainAsync(table, id, line.Id, value, cancellationToken), cancellationToken))
            {
                var at = (text.Table, Row: row, text.Column);
                if (_taken.Has(at.Table, at.Row))
                    continue;
                var digest = await _kept.DigestAsync(at.Table, at.Row, was, cancellationToken);
                if (digest == text.Digest)
                    known.Add(at);
                else if (!_saysWhoHolds.Contains((at.Row, at.Column)) && await RedactedAgainAsync(_kept, text, row, spans, was, cancellationToken) is { } after)
                {
                    var copies = (await SameNameInChainAsync(at, was, cancellationToken))
                        .Where(c => !named.Contains((at.Table, c.Row, c.Column)) && !_saysWhoHolds.Contains(c));
                    foreach (var (id, column) in copies.Prepend((at.Row, at.Column)))
                    {
                        if (!known.Add((at.Table, id, column)))
                            continue;
                        TextsRedactedAgain++;
                        await RedactAsync(new HeldText(line.Id, at.Table, id, column, was, await _kept.DigestAsync(at.Table, id, was, cancellationToken)), after,
                            (await AboveAsync([(at.Table, id)], cancellationToken))[(at.Table, id)].Stay, cancellationToken);
                    }
                }
            }
        TextsToRead += texts.Where(t => !known.Contains((t.Table, t.Row, t.Column))).DistinctBy(t => (t.Table, t.Row)).Count();
    }

    /// <summary>
    /// Where else a chain of custody says the name of whoever an act gave the item to, or took it from: an act recorded after the restore, while
    /// the item was still out, copied it from the one before, and the journal names none of it.
    /// </summary>
    private async Task<List<(Guid Row, string Column)>> SameNameInChainAsync(
        (string Table, Guid Row, string Column) at, string name, CancellationToken cancellationToken)
    {
        if (at.Table != "EvidenceCustodyEvents" || !PartyNames.Contains(at.Column))
            return [];
        var acts = await db.EvidenceCustodyEvents.IgnoreQueryFilters().AsNoTracking()
            .Where(e => db.EvidenceCustodyEvents.IgnoreQueryFilters().Any(o => o.Id == at.Row && o.EvidenceItemId == e.EvidenceItemId)
                        && (e.FromPartyPersonName == name || e.ToPartyPersonName == name))
            .Select(e => new { e.Id, e.FromPartyPersonName, e.ToPartyPersonName }).ToListAsync(cancellationToken);
        return acts.SelectMany(e => new[] { (e.Id, Column: PartyNames[0], Name: e.FromPartyPersonName), (e.Id, Column: PartyNames[1], Name: e.ToPartyPersonName) })
            .Where(e => string.Equals(e.Name, name, StringComparison.Ordinal)).Select(e => (e.Id, e.Column)).ToList();
    }

    /// <summary>The text without the same parts, when that is what the journal says was left: then it is the text that was read. Null otherwise.</summary>
    internal static async Task<string?> RedactedAgainAsync(
        CourtOrderProtectedTexts kept, CourtOrderJournalText text, Guid row, IReadOnlyList<CourtOrderTextSpan> spans, string was, CancellationToken cancellationToken) =>
        spans.Count > 0 && CourtOrderTexts.Apply(was, spans) is { } after && await kept.DigestAsync(text.Table, row, after, cancellationToken) == text.Digest
            ? after
            : null;

    /// <summary>The texts the journal names that are there, each with its spans and as it reads now.</summary>
    internal static async Task<List<(CourtOrderJournalText Text, Guid Row, IReadOnlyList<CourtOrderTextSpan> Spans, string Was)>> JournaledTextsAsync(
        CourtOrderTables tables, IEnumerable<CourtOrderJournalText> texts, Func<string, Guid, object?, Task<string?>> plain, CancellationToken cancellationToken)
    {
        var there = new List<(CourtOrderJournalText, Guid, IReadOnlyList<CourtOrderTextSpan>, string)>();
        foreach (var by in texts.GroupBy(t => (t.Table, t.Column)))
        {
            var table = tables[by.Key.Table];
            var named = by.ToDictionary(t => Guid.Parse(t.Id));
            foreach (var row in await tables.SelectAsync(table, table.KeyColumns[0], named.Keys, [table.Column(by.Key.Column)], cancellationToken))
            {
                var id = CourtOrderTables.ToGuid(row[0]);
                if (await plain(by.Key.Table, id, row[^1]) is { } was && CourtOrderTexts.Read(named[id].Spans) is { } spans)
                    there.Add((named[id], id, spans, was));
            }
        }
        return there;
    }

    /// <summary>
    /// What still has a record as it was before it changed. What we sent another system of it is taken here; the line that says it was sent
    /// stays. What dispatch sent is not reached: its own retention deletes it, and it is counted as found and not cleared.
    /// </summary>
    private async Task CountCopiesOfTextsAsync(CancellationToken cancellationToken)
    {
        var lines = _changedByText.GroupBy(c => c.Key.Id).ToDictionary(g => g.Key, g => g.First().Value);
        var ids = lines.Keys.ToList();
        if (ids.Count == 0)
            return;
        var messages = await (from named in db.Set<InterfaceMessageRecord>().IgnoreQueryFilters().AsNoTracking()
                              where ids.Contains(named.RecordId)
                              join content in db.InterfaceMessageContents.IgnoreQueryFilters() on named.MessageId equals content.MessageId
                              select new { named.MessageId, named.RecordId }).ToListAsync(cancellationToken);
        foreach (var message in messages.DistinctBy(m => m.MessageId))
            NotCleared("InterfaceMessageContents", lines[message.RecordId], 1);
        foreach (var sent in await db.InterfaceSentContents.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.RecordId))
                     .Select(c => new { c.Id, c.RecordId }).ToListAsync(cancellationToken))
            _taken.Add("InterfaceSentContents", sent.Id, lines[sent.RecordId]);
    }

    /// <summary>
    /// Reads every text again before the commit: one that was typed or changed since the plan was read by nobody, and is not what this
    /// order leaves behind.
    /// </summary>
    private async Task CheckTextsStandAsync(CancellationToken cancellationToken)
    {
        if (order.Again)
            return;
        foreach (var text in await GatherTextsAsync(hold: false, cancellationToken))
            if (!_textsAfter.TryGetValue((text.Table, text.Row, text.Column), out var digest) || digest != text.Digest)
                throw Moved();
        if ((await FilesOfCopiesAsync(_redacted.Keys.Select(r => r.Id).ToList(), cancellationToken)).Count > 0)
            throw Moved();
    }
}
