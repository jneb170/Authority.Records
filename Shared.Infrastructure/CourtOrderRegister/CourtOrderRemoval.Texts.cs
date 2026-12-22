using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// The texts of the records that stay and pointed at a removed one (roadmap 1.20 PR 5a, D23): no code can find a person in prose, so
/// a person reads each, and the order waits. What they marked is taken out here, in the order's own transaction, and only of the text
/// they read. A removal repeated after a restore takes the same parts out again where the journal can prove it is the same text.
/// </summary>
internal sealed partial class CourtOrderRemoval
{
    /// <summary>A text that holds something, in a row that stays.</summary>
    private sealed record HeldText(Guid Line, string Table, Guid Row, string Column, string Text);

    private static readonly CourtOrderKeyRule[] Holds = [CourtOrderKeyRule.GoesWith, CourtOrderKeyRule.Stops];

    /// <summary>The records a reader opens as one: who may open them is who may read the texts of what belongs to them.</summary>
    private static readonly HashSet<string> OpenedWhole =
        ["Incidents", "Arrests", "Citations", "Cases", "Warrants", "ProtectionOrders", "FieldContacts", "ReleaseRequests", "CallsForService"];

    private List<(string Table, Guid Id, Guid Line)> _textSeeds = [];
    private List<CourtOrderText>? _texts;

    /// <summary>The digest each text has once this is done: asked again before the commit.</summary>
    private readonly Dictionary<(string Table, Guid Row, string Column), string> _textsAfter = [];

    private readonly List<(Guid Line, CourtOrderJournalText Text)> _textsJournaled = [];

    /// <summary>The rows whose text changed and the records they belong to, whose earlier events carry the text as it was.</summary>
    private readonly Dictionary<(string Table, Guid Id), Guid> _changedByText = [];

    /// <summary>How many texts a removal repeated put back in the state the journal says.</summary>
    public int TextsRedactedAgain { get; private set; }

    /// <summary>
    /// The texts: of the rows that stay and were joined to a removed one, through their children, a report's narratives and the requests
    /// about it. A name record and an index entry did not point at the record, and what each learned from it is deleted; the state's
    /// reports are cut by their own rule.
    /// </summary>
    private async Task ReadTextsAsync(List<(string Table, Guid Id, Guid Line)> neighbours, CancellationToken cancellationToken)
    {
        _textSeeds = neighbours.Where(n => n.Table != "Names" && CourtOrderStoreCatalog.Find(n.Table) is
            { Class: not (CourtOrderStoreClass.Index or CourtOrderStoreClass.Register or CourtOrderStoreClass.NoPersonData) }).ToList();
        var texts = await GatherTextsAsync(hold: !order.OnlyLook, cancellationToken);
        if (order.Again)
        {
            await RedactAgainAsync(texts, cancellationToken);
            return;
        }

        _texts = [];
        var decided = await ReviewsAsync(cancellationToken);
        var above = await AboveAsync(texts.Select(t => (t.Table, t.Row)), cancellationToken);
        foreach (var text in texts)
        {
            var table = _tables[text.Table];
            var reviewed = decided.GetValueOrDefault(CourtOrderTextReview.IdOf(order.OrderId, text.Table, text.Row, text.Column)) is { } review
                           && review.Answers(order.ScopeVersion, text.Text)
                           && await TakeDecisionAsync(text, review, above[(text.Table, text.Row)], cancellationToken);
            _texts.Add(new CourtOrderText(
                text.Line, text.Table, text.Row, text.Column, text.Text,
                table.MaxLengths.TryGetValue(text.Column, out var length) ? length : null,
                CanRedact: !table.IsAppendOnly,
                CanDeleteRequest: text is { Table: "ReleaseRequests", Column: nameof(ReleaseRequest.Description) } && await IsOnlyAboutRemovedAsync(text.Row, cancellationToken),
                above[(text.Table, text.Row)].Where(r => OpenedWhole.Contains(r.Table)).ToList(),
                reviewed));
        }
    }

    private Task<Dictionary<Guid, CourtOrderTextReview>> ReviewsAsync(CancellationToken cancellationToken) =>
        db.CourtOrderTextReviews.AsNoTracking().Where(r => r.OrderId == order.OrderId && r.ScopeVersion == order.ScopeVersion)
            .ToDictionaryAsync(r => r.Id, cancellationToken);

    /// <summary>Plans what somebody decided about the text; false when nothing they said can be done, and it has to be read again.</summary>
    private async Task<bool> TakeDecisionAsync(
        HeldText text, CourtOrderTextReview review, IReadOnlyCollection<(string Table, Guid Id)> above, CancellationToken cancellationToken)
    {
        var after = text.Text;
        if (review.Decision == CourtOrderTexts.Redact)
        {
            if (_tables[text.Table].IsAppendOnly || CourtOrderTexts.Read(review.Spans) is not { Count: > 0 } spans
                || CourtOrderTexts.Apply(text.Text, spans) is not { } redacted)
                return false;
            after = redacted;
            CourtOrderTexts.EnsureStorable(text.Text, after, _tables[text.Table].MaxLengths.TryGetValue(text.Column, out var length) ? length : null);
            await RedactAsync(text, after, above, cancellationToken);
        }
        else if (review.Decision != CourtOrderTexts.NoReference)
            return false; // a request to delete whole is among the rows taken, unless something kept it
        _textsAfter[(text.Table, text.Row, text.Column)] = CourtOrderTexts.Digest(after);
        _textsJournaled.Add((text.Line, new CourtOrderJournalText(text.Table, text.Column, text.Row.ToString("D"), review.Spans, CourtOrderTexts.Digest(after))));
        return true;
    }

    /// <summary>
    /// Writes the text without what was taken out. The versions of the row and of the records it belongs to move with it, so that somebody
    /// who has the text open cannot save it back as it was.
    /// </summary>
    private async Task RedactAsync(
        HeldText text, string after, IReadOnlyCollection<(string Table, Guid Id)> above, CancellationToken cancellationToken)
    {
        _edits.Add(new CourtOrderEdit(text.Table, text.Row, text.Line, [text.Column],
            new Dictionary<string, object?>(StringComparer.Ordinal) { [text.Column] = await StoredAsync(text, after, cancellationToken) }, IsRedaction: true));
        foreach (var record in above)
        {
            if (!_changedByText.TryAdd(record, text.Line))
                continue;
            var set = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (_tables[record.Table].Columns("ContentVersion").Count > 0)
                set[_tables[record.Table].Column("ContentVersion")] = Guid.NewGuid();
            if (_tables[record.Table].Columns("RowVersion").Count > 0)
                set[_tables[record.Table].Column("RowVersion")] = Guid.NewGuid().ToByteArray();
            if (set.Count > 0)
                _edits.Add(new CourtOrderEdit(record.Table, record.Id, text.Line, [], set));
        }
    }

    /// <param name="hold">Keeps other writers from the rows until the end: a text changed while the order is carried out is not the one that was read.</param>
    private async Task<List<HeldText>> GatherTextsAsync(bool hold, CancellationToken cancellationToken)
    {
        var texts = new List<HeldText>();
        if (_textSeeds.Count == 0)
            return texts;
        var held = new CourtOrderRows();
        await _walk.FollowAsync(held, _textSeeds, _taken, Holds, cancellationToken);
        // Through a link the walk reaches the link's row, not what it links to: a report's narratives, and the requests about it.
        foreach (var link in new[] { "NarrativeLinks", "ReleaseRequestRecordLinks" })
            await _walk.FollowAsync(held,
                (await _walk.NamedByAsync(link, held.In(link).Values.ToList(), cancellationToken))
                    .Where(n => n.Table is "Narratives" or "ReleaseRequests" && !_taken.Has(n.Table, n.Id)).ToList(),
                _taken, Holds, cancellationToken);

        foreach (var name in held.Tables.Order(StringComparer.Ordinal).ToList())
        {
            var store = CourtOrderStoreCatalog.Find(name)!;
            if (store.FreeText.Length == 0 || name.StartsWith("Nibrs", StringComparison.Ordinal))
                continue;
            var table = _tables[name];
            var columns = store.FreeText.SelectMany(table.Columns).Distinct().ToList();
            foreach (var row in await _tables.SelectAsync(table, table.KeyColumns[0], held.Ids(name), columns, cancellationToken, forUpdate: hold))
            {
                var id = CourtOrderTables.ToGuid(row[0]);
                for (var i = 0; i < columns.Count; i++)
                    if (await PlainAsync(name, id, held.LineOf(name, id), row[table.KeyColumns.Count + i], cancellationToken) is { } text
                        && !string.IsNullOrWhiteSpace(text))
                        texts.Add(new HeldText(held.LineOf(name, id), name, id, columns[i], text));
            }
        }
        return texts;
    }

    /// <summary>The text as a person reads it. A call's remarks are kept under the field key.</summary>
    private async Task<string?> PlainAsync(string table, Guid row, Guid line, object? stored, CancellationToken cancellationToken)
    {
        switch (stored)
        {
            case null:
                return null;
            case string text:
                return text;
            case byte[] bytes when table == "CallRemarks":
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    return Encoding.UTF8.GetString(await scope.ServiceProvider.GetRequiredService<IFieldProtector>()
                        .RevealAsync(bytes, CallRemarks.ProtectionContext(row), cancellationToken));
                }
                catch (FieldProtectionException)
                {
                    break;
                }
        }
        if (order.Again)
            TextsToRead++;
        else
            Refuse(line, "A text of a record that stays cannot be opened, so nobody can read whether it speaks of the person.");
        return null;
    }

    private async Task<object> StoredAsync(HeldText text, string after, CancellationToken cancellationToken)
    {
        if (text.Table != "CallRemarks")
            return after;
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IFieldProtector>()
            .ProtectAsync(Encoding.UTF8.GetBytes(after), CallRemarks.ProtectionContext(text.Row), cancellationToken);
    }

    /// <summary>For each row: itself, and every row that stays which it belongs to, up to the records a reader opens as one.</summary>
    private async Task<Dictionary<(string Table, Guid Id), IReadOnlyCollection<(string Table, Guid Id)>>> AboveAsync(
        IEnumerable<(string Table, Guid Id)> rows, CancellationToken cancellationToken)
    {
        var asked = rows.Distinct().ToList();
        var owners = asked.ToDictionary(r => r, _ => new List<(string Table, Guid Id)>());
        var next = asked;
        while (next.Count > 0)
        {
            var found = new List<(string Table, Guid Id)>();
            foreach (var group in next.Where(r => !OpenedWhole.Contains(r.Table)).GroupBy(r => r.Table).ToList())
            {
                var ids = group.Select(r => r.Id).ToList();
                // A narrative belongs to the reports that link to it.
                var links = group.Key == "Narratives"
                    ? (await db.NarrativeLinks.IgnoreQueryFilters().AsNoTracking().Where(l => ids.Contains(l.NarrativeId))
                        .Select(l => new { l.NarrativeId, l.Id }).ToListAsync(cancellationToken)).Select(l => (Id: l.NarrativeId, Of: "NarrativeLinks", OfId: l.Id)).ToList()
                    : await _walk.OwnersAsync(group.Key, ids, cancellationToken);
                foreach (var (id, of, ofId) in links.Where(l => !_taken.Has(l.Of, l.OfId)))
                {
                    owners[(group.Key, id)].Add((of, ofId));
                    if (owners.TryAdd((of, ofId), []))
                        found.Add((of, ofId));
                }
            }
            next = found;
        }

        var above = new Dictionary<(string, Guid), IReadOnlyCollection<(string, Guid)>>();
        foreach (var row in asked)
        {
            var reached = new HashSet<(string Table, Guid Id)> { row };
            var queue = new Queue<(string Table, Guid Id)>([row]);
            while (queue.TryDequeue(out var at))
                foreach (var owner in owners[at].Where(reached.Add))
                    queue.Enqueue(owner);
            above[row] = reached;
        }
        return above;
    }

    /// <summary>
    /// The records requests somebody decided should go whole (D23): made by the person about a removed record. One that is also about a
    /// record that stays, or under which a copy of one left, is not only theirs to forget.
    /// </summary>
    private async Task TakeRequestsAsync(CancellationToken cancellationToken)
    {
        if (order.Again)
            return; // the journal names those that went
        var requests = new List<(string, Guid, Guid)>();
        foreach (var review in (await ReviewsAsync(cancellationToken)).Values.Where(r => r.Decision == CourtOrderTexts.DeleteRequest))
        {
            var description = await db.ReleaseRequests.IgnoreQueryFilters().AsNoTracking()
                .Where(r => r.Id == review.RowId && r.AgencyId == order.AgencyId).Select(r => r.Description).FirstOrDefaultAsync(cancellationToken);
            // One that has changed, or has come to be about a record that stays, is listed again as a text to read.
            if (description is not null && review.Answers(order.ScopeVersion, description) && await IsOnlyAboutRemovedAsync(review.RowId, cancellationToken))
                requests.Add(("ReleaseRequests", review.RowId, review.LineId));
        }
        await _walk.FollowAsync(_taken, requests, null, Follows, cancellationToken);
    }

    private async Task<bool> IsOnlyAboutRemovedAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var about = await db.ReleaseRequests.IgnoreQueryFilters().AsNoTracking().Where(r => r.Id == requestId)
            .SelectMany(r => r.RecordLinks, (_, l) => l.RecordId).ToListAsync(cancellationToken);
        var copied = await db.ReleaseCopies.IgnoreQueryFilters().AsNoTracking().Where(c => c.RequestId == requestId).Select(c => c.RecordId)
            .ToListAsync(cancellationToken);
        return about.Count > 0 && about.Concat(copied).All(id => _taken.Has("Arrests", id) || _taken.Has("Citations", id) || _taken.Has("Incidents", id));
    }

    /// <summary>
    /// What was decided about the text of a row that is gone, on another order that waits: it names the row, and answers nothing any more.
    /// It is no part of what this order removed, so neither the counts nor the journal says it.
    /// </summary>
    private async Task ForgetReviewsAsync(CancellationToken cancellationToken)
    {
        foreach (var table in _taken.Tables.Where(t => CourtOrderStoreCatalog.Find(t) is { FreeText.Length: > 0 }).ToList())
        {
            var ids = _taken.Ids(table);
            await db.CourtOrderTextReviews.Where(r => r.Store == table && ids.Contains(r.RowId)).ExecuteDeleteAsync(cancellationToken);
        }
    }

    /// <summary>
    /// After a restore: a text the journal names is as the order left it, or is the one that was read, and is redacted again. Any other
    /// is an older state of it, and is counted for a person to read, as one nobody read then is.
    /// </summary>
    private async Task RedactAgainAsync(List<HeldText> texts, CancellationToken cancellationToken)
    {
        var known = new HashSet<(string Table, Guid Row, string Column)>();
        foreach (var line in _lines)
            foreach (var (text, spans, was) in await JournaledTextsAsync(
                         _tables, line.Journaled?.Texts ?? [], (table, id, value) => PlainAsync(table, id, line.Id, value, cancellationToken), cancellationToken))
            {
                var at = (text.Table, Row: Guid.Parse(text.Id), text.Column);
                if (_taken.Has(at.Table, at.Row))
                    continue;
                if (CourtOrderTexts.Digest(was) == text.Sha256)
                    known.Add(at);
                else if (CanRedactAgain(text, spans, was, out var after))
                {
                    known.Add(at);
                    TextsRedactedAgain++;
                    await RedactAsync(new HeldText(line.Id, at.Table, at.Row, at.Column, was), after,
                        (await AboveAsync([(at.Table, at.Row)], cancellationToken))[(at.Table, at.Row)], cancellationToken);
                }
            }
        TextsToRead += texts.Where(t => !known.Contains((t.Table, t.Row, t.Column))).DistinctBy(t => (t.Table, t.Row)).Count();
    }

    /// <summary>Whether taking the same parts out of the text gives what the journal says was left: then it is the text that was read.</summary>
    internal static bool CanRedactAgain(CourtOrderJournalText text, IReadOnlyList<CourtOrderTextSpan> spans, string was, out string after)
    {
        after = spans.Count == 0 ? was : CourtOrderTexts.Apply(was, spans) ?? was;
        return spans.Count > 0 && CourtOrderTexts.Digest(after) == text.Sha256;
    }

    /// <summary>The texts the journal names that are there, each with its spans and as it reads now.</summary>
    internal static async Task<List<(CourtOrderJournalText Text, IReadOnlyList<CourtOrderTextSpan> Spans, string Was)>> JournaledTextsAsync(
        CourtOrderTables tables, IEnumerable<CourtOrderJournalText> texts, Func<string, Guid, object?, Task<string?>> plain, CancellationToken cancellationToken)
    {
        var there = new List<(CourtOrderJournalText, IReadOnlyList<CourtOrderTextSpan>, string)>();
        foreach (var by in texts.GroupBy(t => (t.Table, t.Column)))
        {
            var table = tables[by.Key.Table];
            var named = by.ToDictionary(t => Guid.Parse(t.Id));
            foreach (var row in await tables.SelectAsync(table, table.KeyColumns[0], named.Keys, [table.Column(by.Key.Column)], cancellationToken))
            {
                var id = CourtOrderTables.ToGuid(row[0]);
                if (await plain(by.Key.Table, id, row[^1]) is { } was && CourtOrderTexts.Read(named[id].Spans) is { } spans)
                    there.Add((named[id], spans, was));
            }
        }
        return there;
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
            if (!_textsAfter.TryGetValue((text.Table, text.Row, text.Column), out var digest) || digest != CourtOrderTexts.Digest(text.Text))
                throw Moved();
    }
}
