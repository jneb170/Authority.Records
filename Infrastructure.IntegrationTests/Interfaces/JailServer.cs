using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// An HTTPS server on this machine's own address (roadmap 1G.0 PR 13), so that the line to an approved address is tested as it runs: its certificate, its name, the address it leads to. It
/// reads one request from each connection, hands it to <paramref name="answer"/>, writes what comes back and closes; where that throws, it closes with no answer.
/// </summary>
internal sealed class JailServer : IDisposable
{
    public const string Name = "jail.example.test";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly X509Certificate2 _certificate;
    private readonly Func<HttpRequestMessage, HttpMessageHandler> _answer;
    private int _calls;

    public JailServer(Func<HttpRequestMessage, HttpMessageHandler> answer, string name = Name)
    {
        _answer = answer;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        // Its days are the machine's, as the certificate check's are.
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        _certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
        _listener.Start();
        _ = ListenAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public X509Certificate2Collection Trusted => [_certificate];

    /// <summary>How many connections reached it.</summary>
    public int Calls => Volatile.Read(ref _calls);

    private async Task ListenAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
                _ = ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token));
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
            // Stopped.
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        Interlocked.Increment(ref _calls);
        using (client)
        {
            try
            {
                await using var tls = new SslStream(client.GetStream());
                await tls.AuthenticateAsServerAsync(_certificate);
                using var request = await ReadAsync(tls);
                using var invoker = new HttpMessageInvoker(_answer(request));
                using var response = await invoker.SendAsync(request, _stop.Token);
                var body = await response.Content.ReadAsByteArrayAsync(_stop.Token);
                var head = new StringBuilder($"HTTP/1.1 {(int)response.StatusCode} Answer\r\nContent-Length: {body.Length}\r\nConnection: close\r\n");
                foreach (var (name, values) in response.Headers)
                    head.Append($"{name}: {string.Join(", ", values)}\r\n");
                await tls.WriteAsync(Encoding.ASCII.GetBytes(head.Append("\r\n").ToString()), _stop.Token);
                await tls.WriteAsync(body, _stop.Token);
            }
            catch (Exception)
            {
                // The other side refused the certificate, or the answer is no answer.
            }
        }
    }

    private static async Task<HttpRequestMessage> ReadAsync(Stream stream)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (head.Count < 4 || Encoding.ASCII.GetString(head.TakeLast(4).ToArray()) != "\r\n\r\n")
        {
            await stream.ReadExactlyAsync(one);
            head.Add(one[0]);
        }
        var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var headers = lines.Skip(1).Select(l => l.Split(": ", 2)).ToList();
        string Of(string name) => headers.Single(h => h[0].Equals(name, StringComparison.OrdinalIgnoreCase))[1];
        var content = new byte[int.Parse(Of("Content-Length"))];
        await stream.ReadExactlyAsync(content);
        var request = new HttpRequestMessage(new HttpMethod(lines[0].Split(' ')[0]), $"https://{Of("Host")}{lines[0].Split(' ')[1]}") { Content = new ByteArrayContent(content) };
        foreach (var header in headers)
            if (!request.Headers.TryAddWithoutValidation(header[0], header[1]))
                request.Content.Headers.TryAddWithoutValidation(header[0], header[1]);
        return request;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
        _certificate.Dispose();
    }
}
