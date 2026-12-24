using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Calls;

/// <summary>
/// Applies a mapped <c>call-for-service</c> message to the agency's calls (roadmap 1G.0 PR 5a, D10): adds the call, or replaces
/// it by the newer message, and names it on the message (D36). The only writer of a call. It never saves an incident, a link
/// to one or any other record (D24), and makes no report from a call that needs one: it makes a suggestion (<see cref="CallSuggestionWriter"/>,
/// PR 5b), which a person accepts, or the engine's draft maker where the agency has chosen that (<see cref="CallDraftMaker"/>, D17).
/// </summary>
/// <remarks>
/// The inbound worker calls it inside the message's own save, so the call and the message's outcome are kept together or not
/// at all. The worker works in no agency, so every read here names the message's jurisdiction and agency.
/// </remarks>
public static class CallForServiceWriter
{
    /// <summary>
    /// Adds or replaces the call <paramref name="item"/> tells of, and the caller and remarks kept apart from it, without
    /// saving. Answers <see cref="InterfaceMessageOutcome.Stored"/>, <see cref="InterfaceMessageOutcome.Suggested"/> when it also made
    /// a suggestion or changed what one proposes (D13), or <see cref="InterfaceMessageOutcome.Superseded"/> when a newer message of
    /// the call was applied already.
    /// </summary>
    /// <exception cref="CallFieldMissingException">A field a call needs held nothing a call can keep.</exception>
    public static async Task<InterfaceMessageOutcome> ApplyAsync(
        IApplicationDbContext db, IFieldProtector protector, InterfaceMessage message, InterfaceMappedItem item, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (message.TestMode)
            throw new InvalidOperationException("A test message is never applied (D4).");
        var (details, apart) = CallForServiceMessage.Read(item);
        var stamp = CallForServiceMessage.Stamp(item, message);
        var key = CallForService.KeyOf(details.SourceCallId, details.CallNumber);

        var sameKey = await db.CallsForService.IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(c => c.JurisdictionId == message.JurisdictionId && c.AgencyId == message.AgencyId
                        && c.ConnectionId == message.ConnectionId && c.SourceKey == key)
            .ToListAsync(cancellationToken);
        var call = CallForService.Match(sameKey, details)
                   ?? CallForService.MatchAcrossKeys(await SameNumberAsync(db, message, details, cancellationToken), details);
        var before = call is null ? null : CallAsHeld.Of(call);
        if (call is null)
        {
            var use = sameKey.Count == 0 ? 1 : sameKey.Max(c => c.SourceKeyUse) + 1;
            call = CallForService.Receive(message.JurisdictionId, message.AgencyId, message.ConnectionId, use, details, stamp, nowUtc);
            db.CallsForService.Add(call);
        }
        else if (!call.Update(details, stamp, nowUtc))
        {
            db.InterfaceMessageRecords.Add(InterfaceMessageRecord.For(message, InterfaceMessageRecord.CallForServiceType, call.Id));
            return InterfaceMessageOutcome.Superseded;
        }

        await KeepApartAsync(db, protector, call, apart, nowUtc, cancellationToken);
        db.InterfaceMessageRecords.Add(InterfaceMessageRecord.For(message, InterfaceMessageRecord.CallForServiceType, call.Id));
        return await CallSuggestionWriter.ApplyAsync(db, message, call, before, nowUtc, cancellationToken)
            ? InterfaceMessageOutcome.Suggested
            : InterfaceMessageOutcome.Stored;
    }

    /// <summary>
    /// The connection's calls of the message's number, whatever its letters' case, received about when it was: what a message of a call held before the mapping began, or
    /// stopped, reading dispatch's own identifier is compared with. Without it that call would be held twice, the second with
    /// no link to the first's reports, so shown to who may not see them (D11).
    /// </summary>
    private static Task<List<CallForService>> SameNumberAsync(
        IApplicationDbContext db, InterfaceMessage message, CallForServiceDetails details, CancellationToken cancellationToken)
    {
        var from = details.CallReceivedUtc - CallForService.SameCallAcrossKeysWithin;
        var to = details.CallReceivedUtc + CallForService.SameCallAcrossKeysWithin;
        var number = details.CallNumber.ToUpperInvariant();
        return db.CallsForService.IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(c => c.JurisdictionId == message.JurisdictionId && c.AgencyId == message.AgencyId && c.ConnectionId == message.ConnectionId
                        && c.CallNumber.ToUpper() == number && c.CallReceivedUtc >= from && c.CallReceivedUtc <= to)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Whether the call <paramref name="messageId"/> added or replaced still stands as that message left it: no other message
    /// changed it since. A repeat of the message then changes nothing.
    /// </summary>
    public static Task<bool> StandsAsLeftByAsync(IApplicationDbContext db, InterfaceMessage repeat, Guid messageId, CancellationToken cancellationToken) =>
        db.InterfaceMessages.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(m => m.Id == messageId && m.JurisdictionId == repeat.JurisdictionId && m.AgencyId == repeat.AgencyId)
            .AnyAsync(m => db.InterfaceMessageRecords.Any(r =>
                    r.MessageId == m.Id && r.RecordType == InterfaceMessageRecord.CallForServiceType
                    && db.CallsForService.Any(c => c.Id == r.RecordId && c.AgencyId == m.AgencyId && c.LastMessageReceivedUtc == (m.FileFirstReceivedUtc ?? m.ReceivedUtc)
                                                   && c.LastMessagePosition == (m.BatchPosition ?? 0))),
                cancellationToken);

    /// <summary>The caller and the remarks, encrypted in a row of their own, bound to the call (D11); no row when dispatch sent neither.</summary>
    private static async Task KeepApartAsync(
        IApplicationDbContext db, IFieldProtector protector, CallForService call, CallRemarksContent apart, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var held = await db.CallRemarks.SingleOrDefaultAsync(r => r.CallId == call.Id, cancellationToken);
        call.SetHeldApart(apart.HasCaller, apart.Remarks is not null);
        if (!apart.HasCaller && apart.Remarks is null)
        {
            if (held is not null)
                db.CallRemarks.Remove(held);
            return;
        }

        var json = apart.ToJson();
        try
        {
            var protectedContent = await protector.ProtectAsync(json, CallRemarks.ProtectionContext(call.Id), cancellationToken);
            if (held is null)
                db.CallRemarks.Add(CallRemarks.For(call, protectedContent, nowUtc));
            else
                held.Replace(protectedContent, nowUtc);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
        }
    }
}
