using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Modules.Records.Application.Interfaces.Sending;

namespace Shared.Infrastructure.Interfaces.Https;

/// <summary>The host name of an approved address led only to places that may not be called (roadmap 1G.0 PR 13).</summary>
public sealed class AddressNotApprovedException() : IOException("The name leads to no address that is approved.");

/// <summary>
/// Makes the line to an approved address (roadmap 1G.0 PR 13; the specification's "Outbound addresses"; CJIS SC-7, SC-8): a handler for one message and one address,
/// so that nothing of one connection's is used for another's.
/// </summary>
/// <remarks>
/// <para>
/// The address the host name leads to is looked at as the connection is made, and that very address is connected to: a name that leads elsewhere a moment later changes nothing.
/// No redirect is followed, no proxy asked, no cookie kept, no header of our own tracing added.
/// </para>
/// <para>
/// TLS 1.2 or later, and the certificate must be one this host trusts, for that name. A certificate can name addresses to fetch others from, or to ask whether it was revoked; neither is
/// called, since the operator approved neither: the other system sends its whole chain.
/// </para>
/// </remarks>
/// <param name="resolve">Leads a host name to its addresses; the host's own name service when left out. For the tests.</param>
/// <param name="trusted">Certificates to trust in the place of the host's; the host's when left out. For the tests.</param>
public sealed class ApprovedAddressHandlers(
    Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null, X509Certificate2Collection? trusted = null)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";

    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve = resolve ?? Dns.GetHostAddressesAsync;

    public HttpMessageHandler For(InterfaceApprovedAddress approved) => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        ActivityHeadersPropagator = null,
        ConnectTimeout = ConnectTimeout,
        MaxResponseHeadersLength = 32, // KB
        MaxResponseDrainSize = 0,
        PooledConnectionLifetime = TimeSpan.Zero,
        SslOptions = new SslClientAuthenticationOptions
        {
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateChainPolicy = ChainPolicy(),
        },
        ConnectCallback = (context, cancellationToken) => ConnectAsync(approved, context.DnsEndPoint, cancellationToken),
    };

    private async ValueTask<Stream> ConnectAsync(InterfaceApprovedAddress approved, DnsEndPoint to, CancellationToken cancellationToken)
    {
        var addresses = (await _resolve(to.Host, cancellationToken)).Where(approved.Allows).ToArray();
        if (addresses.Length == 0)
            throw new AddressNotApprovedException();
        // One after another, by hand: a socket given a mixed list would need one family for all of it.
        for (var i = 0; ; i++)
        {
            var socket = new Socket(addresses[i].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(addresses[i], to.Port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) when (i < addresses.Length - 1)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }

    private X509ChainPolicy ChainPolicy()
    {
        var policy = new X509ChainPolicy { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck };
        policy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid(ServerAuthentication));
        if (trusted is not null)
        {
            policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            policy.CustomTrustStore.AddRange(trusted);
        }
        return policy;
    }
}
