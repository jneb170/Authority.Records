using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Systems;

namespace Shared.Infrastructure.Interfaces.Keys;

/// <summary>
/// The audit trail of the systems routes' door (roadmap 1G.0 PR 3, D28, D29; CJIS AU-2 c, AU-3): the keys that let calls in and
/// the calls that were refused. A system signs on with every call, so rows are coalesced: an accepted key is one row for each
/// address and hour, and refused calls are counted by address and minute (<see cref="InterfaceRefusedCalls"/>, where an IPv6
/// address counts as its /64, which one machine can hold whole). A row is the
/// agency's of the key it names; a call that named none of ours is no agency's. What a caller presented is never written.
/// </summary>
/// <remarks>
/// An accepted key's row is required, as a sign-in's is: when it cannot be written, the call is not let in. A refusal stands
/// whether or not its row could be written.
/// </remarks>
public sealed class InterfaceKeyCallLog(
    IServiceScopeFactory scopes, IOptions<InterfaceSystemsOptions> options, TimeProvider clock, ILogger<InterfaceKeyCallLog> logger)
{
    /// <summary>The step that wrote the row, in its <c>EventType</c>.</summary>
    public const string Step = "InterfaceKey";

    /// <summary>How long one accepted row covers a key's calls from one address.</summary>
    public static readonly TimeSpan AcceptedWindow = TimeSpan.FromHours(1);

    /// <summary>
    /// The most addresses one key's accepted calls are told apart by in an hour. A dispatch system has a few; past this the key
    /// is all over the place, one more row says so, and neither the trail nor the memory grows with it.
    /// </summary>
    public const int MostAddressesPerKey = 100;

    /// <summary>The name under which a key's addresses past <see cref="MostAddressesPerKey"/> are held: no address reads so.</summary>
    private const string TheRest = "";

    private readonly InterfaceRefusedCalls _refused = new(options.Value.RefusedPerMinute, clock);
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Dictionary<string, Accepted>> _accepted = [];

    /// <summary>
    /// Records that <paramref name="call"/>'s key was accepted, unless a row says so for its address in the last hour. Calls
    /// that arrive while the row is being written wait for it.
    /// </summary>
    /// <exception cref="AuditUnavailableException">The row could not be written; the call must not go on.</exception>
    public async Task AcceptedAsync(InterfaceCall call, IPAddress? address)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var from = InterfaceRefusedCalls.AddressOf(address);
        Accepted accepted;
        lock (_gate)
        {
            if (!_accepted.TryGetValue(call.KeyId, out var addresses))
                _accepted[call.KeyId] = addresses = [];
            if (!IsHeld(from, out var held))
            {
                foreach (var (old, _) in addresses.Where(a => a.Value.AtUtc + AcceptedWindow <= now).ToList())
                    addresses.Remove(old);
                if (addresses.Count >= MostAddressesPerKey)
                    from = TheRest;
                if (from != TheRest || !IsHeld(from, out held))
                    addresses[from] = held = new Accepted(now, new Lazy<Task>(() => WriteAsync(AcceptedRow(call, AddressText(address), from, now))));
            }
            accepted = held;

            bool IsHeld(string address, [NotNullWhen(true)] out Accepted? row) =>
                addresses.TryGetValue(address, out row) && row.AtUtc + AcceptedWindow > now;
        }

        try
        {
            await accepted.Row.Value;
        }
        catch (Exception exception)
        {
            // The next call tries again, whoever wrote this one's row.
            lock (_gate)
            {
                if (_accepted.TryGetValue(call.KeyId, out var addresses) && addresses.TryGetValue(from, out var held) && ReferenceEquals(held, accepted))
                    addresses.Remove(from);
            }
            logger.LogError(exception, "The audit row for a call with interface key {Key} could not be written, so the call was not let in.",
                call.KeyIdentifier);
            throw new AuditUnavailableException(exception);
        }
    }

    /// <summary>
    /// Counts and records a refused call. Answers how long until the address may ask again, once it is past its limit for the
    /// minute; null while it is told that its key is not valid.
    /// </summary>
    public async Task<TimeSpan?> RefusedAsync(InterfaceKeyRefusal refusal, IPAddress? address)
    {
        var (rows, retryAfter) = _refused.Count(address, refusal);
        await WriteRefusedAsync(rows, AddressText(address));
        return retryAfter;
    }

    /// <summary>Records a call turned away because its key, a good one, is past its own limit for the minute.</summary>
    public Task LimitedAsync(InterfaceCall call, IPAddress? address, InterfaceKeyRefusalReason reason = InterfaceKeyRefusalReason.TooManyCalls) =>
        RefusedAsync(new InterfaceKeyRefusal(reason, InterfaceKeyNamed.Of(call)), address);

    /// <summary>Writes the counts of the minutes that are over, or of every one as the host stops.</summary>
    public Task WriteCountsAsync(bool all = false) => WriteRefusedAsync(_refused.Take(all));

    /// <param name="address">The address in full of the call being refused now, the one a first row is about.</param>
    private async Task WriteRefusedAsync(IReadOnlyList<InterfaceRefusedCallsRow> rows, string? address = null)
    {
        foreach (var row in rows)
        {
            try
            {
                await WriteAsync(RefusedRow(row, row.First ? address : row.Address, clock.GetUtcNow().UtcDateTime));
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "The audit row for {Calls} refused interface call(s) could not be written.", row.Calls);
            }
        }
    }

    private static AuditAccessEntry AcceptedRow(InterfaceCall call, string? address, string from, DateTime now) => new()
    {
        Category = AuditCategories.Authentication,
        ActionType = AuthenticationActions.KeyAccepted,
        EventType = Step,
        Outcome = AuditOutcomes.Succeeded,
        Severity = "Information",
        OccurredOnUtc = now,
        JurisdictionId = call.JurisdictionId,
        AgencyId = call.AgencyId,
        Source = AuditSources.Interface,
        ClientAddress = address,
        SessionId = call.KeyIdentifier,
        Message = from == TheRest
            ? $"An outside system called with key {call.KeyIdentifier} from more than {MostAddressesPerKey} addresses within an hour. "
              + "Its calls from others in the next hour are not listed."
            : $"An outside system called with key {call.KeyIdentifier}. Its other calls from "
              + $"{(from.Contains('/', StringComparison.Ordinal) ? $"the network {from}" : "this address")} in the next hour are not listed.",
        Payload = JsonSerializer.Serialize(new { call.ConnectionId, call.KeyId, call.KeyIdentifier, Mode = call.Mode.ToString() }),
    };

    private static AuditAccessEntry RefusedRow(InterfaceRefusedCallsRow row, string? address, DateTime now)
    {
        var why = string.Join("; ", row.Reasons.Select(InterfaceKeyRefusal.Words));
        var with = row.Key is null ? "" : $" with key {row.Key.Identifier}";
        return new AuditAccessEntry
        {
            Category = AuditCategories.Authentication,
            ActionType = AuthenticationActions.KeyRefused,
            EventType = Step,
            Outcome = AuditOutcomes.Denied,
            Severity = "Warning",
            OccurredOnUtc = row.First ? row.FromUtc : now,
            JurisdictionId = row.Key?.JurisdictionId,
            AgencyId = row.Key?.AgencyId,
            Source = AuditSources.Interface,
            ClientAddress = address,
            SessionId = row.Key?.Identifier,
            Message = row.First
                ? $"An outside system's call{with} was refused: {why}."
                : $"{row.Calls} more {(row.Calls == 1 ? "call" : "calls")}{with} refused from {(row.Address is null ? "many addresses" : "this address")} within a minute: {why}.",
            Payload = JsonSerializer.Serialize(new
            {
                row.Key?.ConnectionId,
                row.Key?.KeyId,
                KeyIdentifier = row.Key?.Identifier,
                row.Calls,
                Why = row.Reasons.Select(r => r.ToString()),
                row.FromUtc,
            }),
        };
    }

    private async Task WriteAsync(AuditAccessEntry entry)
    {
        await using var scope = scopes.CreateAsyncScope();
        // The trail's own bound, and not the call's: a caller that hangs up does not skip its row.
        using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
        await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(entry, timeout.Token);
    }

    private static string? AddressText(IPAddress? address) =>
        address is null ? null : address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString() : address.ToString();

    private sealed record Accepted(DateTime AtUtc, Lazy<Task> Row);
}
