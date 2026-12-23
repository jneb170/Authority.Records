using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using MediatR;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Interfaces.Keys;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.UI.Api;
using Modules.Records.UI.Api.Systems;
using Shared.Infrastructure.Interfaces.Simulators;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The keys the simulated dispatch system holds (roadmap 1G.0 PR 11), one for each Northline connection and mode, in memory only:
/// our side keeps a hash, so after a restart it holds none until a new one is made (<see cref="DemoInterfaces"/> replaces the demo
/// agency's at each start). A real vendor's engineer is sent the key once; the simulator is given it the same moment
/// (<see cref="NorthlineCadKeyHandover{TRequest}"/>).
/// </summary>
public sealed class NorthlineCadKeys
{
    private readonly ConcurrentDictionary<(Guid Connection, InterfaceKeyMode Mode), string> _held = new();

    internal string? For(Guid connectionId, InterfaceKeyMode mode) => _held.GetValueOrDefault((connectionId, mode));

    internal void Hold(Guid connectionId, InterfaceKeyMode mode, string key) => _held[(connectionId, mode)] = key;

    /// <summary>Drops <paramref name="key"/>, which was refused, unless another took its place meanwhile.</summary>
    internal void Forget(Guid connectionId, InterfaceKeyMode mode, string key) => _held.TryRemove(new((connectionId, mode), key));
}

/// <summary>
/// Gives the simulator the key an administrator just made or replaced for a Northline connection, wherever they did it: nobody is on
/// the other side of an invented vendor to send it to. Registered only where the demo is on, for those two requests; no other
/// connection's key is looked at.
/// </summary>
internal sealed class NorthlineCadKeyHandover<TRequest>(AppDbContext db, NorthlineCadKeys keys, Func<TRequest, Guid> connectionOf)
    : IPipelineBehavior<TRequest, InterfaceKeyMadeDto> where TRequest : IRequest<InterfaceKeyMadeDto>
{
    public async Task<InterfaceKeyMadeDto> Handle(TRequest request, RequestHandlerDelegate<InterfaceKeyMadeDto> next, CancellationToken cancellationToken)
    {
        var made = await next(cancellationToken);
        var connectionId = connectionOf(request);
        if (await db.InterfaceConnections.AsNoTracking()
                .AnyAsync(c => c.Id == connectionId && c.ConnectorKey == NorthlineCadConnector.ConnectorKey, CancellationToken.None))
            keys.Hold(connectionId, made.Key.Mode, made.Secret);
        return made;
    }
}

/// <summary>
/// The line from the simulated dispatch system to this server (roadmap 1G.0 PR 11): an ordinary HTTP client calling the systems
/// routes at the server's own address with a connection's key, so the demo runs what a real dispatch system would. The call never
/// leaves this machine, which is why it may be plain http:// (<see cref="InterfaceKeyAuthenticationHandler"/>).
/// </summary>
public sealed class NorthlineCadLine : IDisposable
{
    private readonly HttpClient _client;
    private readonly Func<Uri?> _address;

    public NorthlineCadLine(IServer server)
        // No proxy and no redirect: the key goes to this server and nowhere else.
        : this(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false },
            () => AddressOf(server.Features.Get<IServerAddressesFeature>()?.Addresses))
    {
    }

    internal NorthlineCadLine(HttpMessageHandler handler, Func<Uri?> address)
    {
        _client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        _address = address;
    }

    /// <summary>Hands one message in. Answers the status, or null while the server listens nowhere it can be called.</summary>
    internal async Task<HttpStatusCode?> SendAsync(
        string key, string messageType, string sourceMessageId, byte[] message, CancellationToken cancellationToken)
    {
        if (_address() is not { } address)
            return null;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address, $"{ApiRoutes.Systems}/messages/{messageType}"))
        {
            Content = new ByteArrayContent(message) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } },
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Add(SystemsApi.SourceMessageIdHeader, sourceMessageId);
        using var answer = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        return answer.StatusCode;
    }

    /// <summary>
    /// Where this machine reaches a server listening on <paramref name="addresses"/>: a plain http:// one first (the container's), any
    /// address of the machine (<c>+</c>, <c>*</c>, <c>[::]</c>, <c>0.0.0.0</c>) being its loopback one.
    /// </summary>
    internal static Uri? AddressOf(IEnumerable<string>? addresses) => (addresses ?? [])
        .Select(BindingAddress.Parse)
        .Where(a => !a.IsUnixPipe && !a.IsNamedPipe && a.Port > 0)
        .OrderBy(a => a.Scheme == Uri.UriSchemeHttp ? 0 : 1)
        .Select(a => new Uri($"{a.Scheme}://{(IsAnyAddress(a.Host) ? "127.0.0.1" : a.Host)}:{a.Port}"))
        .FirstOrDefault();

    private static bool IsAnyAddress(string host) =>
        host is "+" or "*" || (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)));

    public void Dispose() => _client.Dispose();
}

/// <summary>Registers what plays the simulated dispatch system. Only a host that shows the demo adds it.</summary>
public static class NorthlineCadSimulatorRegistration
{
    public static IServiceCollection AddNorthlineCadSimulator(this IServiceCollection services)
    {
        services.AddSingleton<NorthlineCadKeys>();
        services.AddSingleton<NorthlineCadLine>();
        services.AddTransient<IPipelineBehavior<MakeInterfaceKeyCommand, InterfaceKeyMadeDto>>(sp =>
            new NorthlineCadKeyHandover<MakeInterfaceKeyCommand>(
                sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<NorthlineCadKeys>(), made => made.ConnectionId));
        services.AddTransient<IPipelineBehavior<ReplaceInterfaceKeyCommand, InterfaceKeyMadeDto>>(sp =>
            new NorthlineCadKeyHandover<ReplaceInterfaceKeyCommand>(
                sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<NorthlineCadKeys>(), replaced => replaced.ConnectionId));
        return services.AddHostedService<NorthlineCadSimulator>();
    }
}
