using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.References;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Simulators;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Plays the part of the invented jail that calls us (roadmap 1G.0 PR 15; what it is sent, it takes in <see cref="CountyJail"/>): it books
/// each person whose arrest it took <see cref="BookedAfter"/> before, and tells us so on the systems routes with the connection's key, as a
/// real jail would: the booking number, and that the person is in custody. The inbound worker puts it beside the arrest.
/// </summary>
/// <remarks>
/// The person is booked once we have the message, so an arrest voided before then is cancelled at the jail and nobody is said to be held
/// for it. It tells us of an arrest once, however often a correction of it is sent. A jail told not to answer calls nobody either.
/// It remembers arrests as <see cref="CountyJail"/> does, until the server restarts: one corrected after that is booked again, under the
/// number it had. It sends nothing on a connection that has no key.
/// </remarks>
public sealed class CountyJailSimulator(
    IServiceScopeFactory scopes, CountyJailConnector connector, SimulatedSystemKeys keys, SimulatedSystemLine line, IHostApplicationLifetime lifetime,
    TimeProvider time, ILogger<CountyJailSimulator> logger) : SimulatedSystem(scopes, lifetime, time, logger)
{
    /// <summary>How long booking somebody takes here: long enough to see the arrest without a booking status first.</summary>
    internal static readonly TimeSpan BookedAfter = TimeSpan.FromSeconds(15);

    protected override string ConnectorKey => CountyJailConnector.ConnectorKey;

    protected override string What => "jail";

    protected override InterfaceConnectionStatus[] Served => [InterfaceConnectionStatus.Live];

    protected override async Task<int> SendAsync(InterfaceConnection connection, CancellationToken cancellationToken)
    {
        var now = Time.GetUtcNow();
        var toBook = connector.Jail.ToBook(connection.Id).Where(a => a.TakenAt <= now - BookedAfter).ToList();
        if (toBook.Count == 0 || keys.For(connection.Id, InterfaceKeyMode.Live) is not { } key)
            return 0;
        await using (var scope = Scopes.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            if (!sp.GetRequiredService<IAgencyModules>().IsEnabled(connection.AgencyId, ModuleCatalog.Interfaces))
                return 0; // Switched off, no connection moves anything (ModuleCatalog).
            // A jail that is down, by the secret stored for it, calls nobody: what it took before then it books once it is back.
            var setUp = await InterfaceSending.ReadAsync(
                sp.GetRequiredService<AppDbContext>().InterfaceSigningSecrets.IgnoreQueryFilters().Where(s => s.JurisdictionId == connection.JurisdictionId),
                sp.GetRequiredService<IFieldProtector>(),
                sp.GetRequiredService<IOptionsMonitor<InterfaceHostOptions>>().CurrentValue, connector.Descriptor, connection.Id, connection.AgencyId,
                now.UtcDateTime, cancellationToken);
            if (CountyJail.IsSilent(setUp.Secret))
                return 0;
        }

        var sent = 0;
        foreach (var arrest in toBook)
        {
            var answer = await line.SendAsync(key, CustodyStatusMessage.Key, Guid.NewGuid().ToString("N"), Booked(arrest, now), cancellationToken);
            if (answer is not (HttpStatusCode.Accepted or HttpStatusCode.OK))
            {
                // As the contract asks: a key refused is not tried again, and anything else is, at the next look.
                if (answer == HttpStatusCode.Unauthorized)
                    keys.Forget(connection.Id, InterfaceKeyMode.Live, key);
                Logger.LogInformation("The simulated jail stopped sending to connection {ConnectionId}: it was answered {Status}.", connection.Id, answer);
                break;
            }
            connector.Jail.Book(connection.Id, arrest.Record);
            sent++;
        }
        if (sent > 0)
            Logger.LogInformation("The simulated jail told connection {ConnectionId} of {Count} bookings.", connection.Id, sent);
        return sent;
    }

    /// <summary>The message as the contract has it (<c>Documents/interface-contracts/signed-https.md</c>).</summary>
    private static byte[] Booked(CountyJailArrest arrest, DateTimeOffset now) => JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
    {
        [CustodyStatusMessage.Record] = arrest.Record,
        [CustodyStatusMessage.AsOf] = now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture),
        [CustodyStatusMessage.BookingNumber] = arrest.BookingNumber,
        [CustodyStatusMessage.Status] = JailCustodyStatuses.InCustody,
    });
}
