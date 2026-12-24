using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>What the interface engine knows of a record that stays while a person on it goes (roadmap 1G.0 PR 13b, D24).</summary>
internal sealed partial class CourtOrderRemoval
{
    private const string SendStates = "InterfaceSendStates";

    /// <summary>The records and connections whose send state forgets what was sent.</summary>
    private readonly HashSet<(Guid Record, Guid Connection)> _sendsForgotten = [];

    /// <summary>
    /// Has the send state of a record that stays forget the message the other system has, where that message named the person who goes. The other system is not told of the
    /// order (D23), so what it says of the record from now on is still of them, and nothing of it is put beside the record (<c>OutsideReferences</c>) until it has a message
    /// about the record as it is then. A try on its way is let go: its answer is of them too. What it calls the message goes, because that can be what it calls them.
    /// </summary>
    private async Task ForgetSendsAsync(CancellationToken cancellationToken)
    {
        var (people, arrests) = (_taken.Ids("InterfaceLedgerPeople"), _identities.Values.Where(i => i.Table == "Arrests").ToDictionary(i => i.Record, i => i.Line.Id));
        var records = arrests.Keys.ToList();
        var named = await db.InterfaceLedgerEntries.IgnoreQueryFilters().AsNoTracking().Where(e => e.MessageId != null)
            .SelectMany(e => e.People, (e, p) => new { e.RecordId, e.ConnectionId, e.MessageId, PersonId = p.Id })
            .Where(x => people.Contains(x.PersonId)).ToListAsync(cancellationToken);
        var naming = named.GroupBy(x => (x.RecordId, x.ConnectionId, x.MessageId)).ToDictionary(g => g.Key, g => _taken.LineOf("InterfaceLedgerPeople", g.First().PersonId));
        var sentOf = named.Select(x => x.RecordId).Distinct().ToList();
        foreach (var state in await db.InterfaceSendStates.IgnoreQueryFilters().AsNoTracking().Where(s => s.Messages > 0 && (records.Contains(s.RecordId) || sentOf.Contains(s.RecordId)))
                     .Select(s => new { s.Id, s.RecordId, s.ConnectionId, s.SentMessageId, s.PendingMessageId, s.SentReference }).ToListAsync(cancellationToken))
        {
            if (_taken.Has(SendStates, state.Id))
                continue;
            // A wrongly named person is on whatever was sent, whether or not the ledger could say who they were.
            if (!arrests.TryGetValue(state.RecordId, out var line)
                && !new[] { state.SentMessageId, state.PendingMessageId }.Any(m => m is not null && naming.TryGetValue((state.RecordId, state.ConnectionId, m), out line)))
                continue;
            _sendsForgotten.Add((state.RecordId, state.ConnectionId));
            if (state.SentReference is not null)
                Edit(SendStates, state.Id, line, new() { [nameof(InterfaceSendState.SentReference)] = null });
            var set = new[]
                {
                    nameof(InterfaceSendState.SentMessageId), nameof(InterfaceSendState.SentDigest), nameof(InterfaceSendState.PendingMessageId), nameof(InterfaceSendState.PendingDigest),
                    nameof(InterfaceSendState.TryId), nameof(InterfaceSendState.TryingSinceUtc),
                }
                .ToDictionary(c => _tables[SendStates].Column(c), _ => (object?)null, StringComparer.Ordinal);
            set[_tables[SendStates].Column(nameof(InterfaceSendState.RowVersion))] = Guid.NewGuid().ToByteArray();
            _edits.Add(new CourtOrderEdit(SendStates, state.Id, line, [], set));
        }
    }

    /// <summary>
    /// Whether the other system said something of such a record since the order was planned. Asked before the commit: whoever writes that saves the send state with it, which this order holds
    /// from when it had it forget, so nothing comes after this.
    /// </summary>
    private async Task<bool> WasSomethingSaidAsync(CancellationToken cancellationToken)
    {
        var records = _sendsForgotten.Select(s => s.Record).Distinct().ToList();
        return records.Count > 0 && (await db.InterfaceOutsideReferences.IgnoreQueryFilters().AsNoTracking().Where(r => records.Contains(r.RecordId))
            .Select(r => new { r.RecordId, r.ConnectionId }).ToListAsync(cancellationToken)).Exists(r => _sendsForgotten.Contains((r.RecordId, r.ConnectionId)));
    }
}
