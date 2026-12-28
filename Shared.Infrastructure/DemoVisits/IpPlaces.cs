using System.IO.Compression;
using System.Net;
using MaxMind.Db;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Shared.Infrastructure.DemoVisits;

/// <summary>Roughly where an address is; each part null when it is not known.</summary>
public sealed record IpPlace(string? City, string? Region, string? Country)
{
    public static readonly IpPlace Unknown = new(null, null, null);
}

/// <summary>Says roughly where an address of the public internet is, without telling anybody the address.</summary>
public interface IIpPlaces
{
    /// <summary>The place, <see cref="IpPlace.Unknown"/> for an address nothing is known of, or null when nobody can say yet: ask again later.</summary>
    Task<IpPlace?> FindAsync(IPAddress address, CancellationToken cancellationToken = default);
}

/// <summary>Settings of the demo's visits (<c>Demo:Visits</c>; environment variables <c>Demo__Visits__*</c>).</summary>
public sealed class DemoVisitOptions
{
    public const string SectionName = "Demo:Visits";

    /// <summary>False: no database of places is downloaded, and every place stays unknown.</summary>
    public bool FindPlaces { get; set; } = true;

    /// <summary>Where the database is kept. It can be lost at any time: it is downloaded again when it is next needed.</summary>
    public string PlacesPath { get; set; } = Path.Combine(Path.GetTempPath(), "authority-records-ip-places");
}

/// <summary>
/// Looks addresses up in DB-IP's free "IP to City Lite" database (<c>THIRD-PARTY-NOTICES.md</c>), kept as a file on this server and
/// mapped into memory, so only the parts read take any. The server fetches it by itself, with no account, the first time there is an
/// address to look up, and again when a lookup finds that a new month's is due; no visitor's address ever leaves the server.
/// </summary>
/// <remarks>Used by <see cref="DemoVisitUpkeep"/> alone, one address at a time: it is not made for callers at once.</remarks>
public sealed class IpPlaceDatabase(
    IHttpClientFactory http, IOptions<DemoVisitOptions> options, TimeProvider clock, ILogger<IpPlaceDatabase> logger) : IIpPlaces, IDisposable
{
    public const string ClientName = "demo-ip-places";

    /// <summary>A month's file is about 60 MB as it comes and 120 MB unpacked (December 2026).</summary>
    internal const long MaxBytes = 600L * 1024 * 1024;

    private static readonly TimeSpan TryAgainAfter = TimeSpan.FromHours(6);

    /// <summary>For the whole file: the client's own limit ends once the answer's headers are in.</summary>
    private static readonly TimeSpan LongestFetch = TimeSpan.FromMinutes(10);

    private Reader? _reader;
    private DateOnly _month;
    private DateTime _lastTryUtc = DateTime.MinValue;

    public async Task<IpPlace?> FindAsync(IPAddress address, CancellationToken cancellationToken = default)
    {
        if (!options.Value.FindPlaces)
            return null;
        var now = clock.GetUtcNow().UtcDateTime;
        var month = new DateOnly(now.Year, now.Month, 1);
        if (_reader is null)
            OpenKept();
        if ((_reader is null || _month < month) && now - _lastTryUtc >= TryAgainAfter)
        {
            _lastTryUtc = now;
            // On the first days of a month the new file may not be there yet: then the last one's, unless that is the one held.
            if (!await FetchAsync(month, cancellationToken) && (_reader is null || _month < month.AddMonths(-1)))
                await FetchAsync(month.AddMonths(-1), cancellationToken);
        }
        if (_reader is null)
            return null;
        try
        {
            return PlaceOf(_reader.Find<Dictionary<string, object>>(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address));
        }
        catch (Exception exception)
        {
            // Damaged where this address is: the others go on.
            logger.LogWarning("The database of places could not be read for one address ({Error}).", exception.GetType().Name);
            return IpPlace.Unknown;
        }
    }

    public void Dispose() => _reader?.Dispose();

    private static IpPlace PlaceOf(Dictionary<string, object>? entry)
    {
        if (entry is null)
            return IpPlace.Unknown;
        var region = entry.GetValueOrDefault("subdivisions") is IEnumerable<object> all ? all.FirstOrDefault() : null;
        return new IpPlace(Name(entry.GetValueOrDefault("city")), Name(region), Name(entry.GetValueOrDefault("country")));

        static string? Name(object? part) =>
            (part as IReadOnlyDictionary<string, object>)?.GetValueOrDefault("names") is IReadOnlyDictionary<string, object> names
                ? names.GetValueOrDefault("en") as string
                : null;
    }

    private string FileOf(DateOnly month) => Path.Combine(options.Value.PlacesPath, $"dbip-city-lite-{month:yyyy-MM}.mmdb");

    /// <summary>Opens the newest file an earlier start of the app left, if there is one it can read.</summary>
    private void OpenKept()
    {
        if (!Directory.Exists(options.Value.PlacesPath))
            return;
        foreach (var file in Directory.GetFiles(options.Value.PlacesPath, "dbip-city-lite-*.mmdb").OrderDescending(StringComparer.Ordinal))
        {
            if (DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(file)["dbip-city-lite-".Length..], "yyyy-MM", out var month) && Open(file, month))
                return;
        }
    }

    /// <summary>
    /// Opens a file and takes it into use. One that is no database, whatever the reader says of it, is deleted: kept, it would be met again
    /// at every lookup.
    /// </summary>
    private bool Open(string file, DateOnly month)
    {
        try
        {
            var reader = new Reader(file, FileAccessMode.MemoryMapped);
            // The reader opens a file whose description of itself is damaged, and then knows no address.
            if (string.IsNullOrEmpty(reader.Metadata.DatabaseType))
            {
                reader.Dispose();
                throw new InvalidDatabaseException("It does not say what it holds.");
            }
            _reader?.Dispose();
            (_reader, _month) = (reader, month);
            return true;
        }
        catch (Exception exception)
        {
            logger.LogWarning("The database of places {File} could not be read ({Error}).", Path.GetFileName(file), exception.GetType().Name);
            Remove(file);
            return false;
        }
    }

    private static void Remove(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Left for a later file to replace.
        }
    }

    private async Task<bool> FetchAsync(DateOnly month, CancellationToken cancellationToken)
    {
        var file = FileOf(month);
        var partial = file + ".partial";
        using var tooLong = new CancellationTokenSource(LongestFetch, clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(tooLong.Token, cancellationToken);
        try
        {
            Directory.CreateDirectory(options.Value.PlacesPath);
            using var response = await http.CreateClient(ClientName).GetAsync(
                $"https://download.db-ip.com/free/dbip-city-lite-{month:yyyy-MM}.mmdb.gz", HttpCompletionOption.ResponseHeadersRead, either.Token);
            response.EnsureSuccessStatusCode();
            await using (var packed = await response.Content.ReadAsStreamAsync(either.Token))
            await using (var unpacked = new GZipStream(packed, CompressionMode.Decompress))
            await using (var target = File.Create(partial))
                await CopyAsync(unpacked, target, either.Token);
            File.Move(partial, file, overwrite: true);
            if (!Open(file, month))
                return false;
            foreach (var old in Directory.GetFiles(options.Value.PlacesPath, "dbip-city-lite-*").Where(f => f != file))
                Remove(old);
            logger.LogInformation("The database of places for {Month} is in use.", month.ToString("yyyy-MM"));
            return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.LogWarning("The database of places for {Month} could not be fetched: {Error}", month.ToString("yyyy-MM"), exception.Message);
            return false;
        }
        finally
        {
            // What a fetch that failed had written: the disk is the databases' too, and may be what ran out.
            Remove(partial);
        }
    }

    private static async Task CopyAsync(Stream from, Stream to, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long copied = 0;
        while (await from.ReadAsync(buffer, cancellationToken) is var read and > 0)
        {
            if ((copied += read) > MaxBytes)
                throw new InvalidDataException("The file is larger than a database of places is.");
            await to.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }
}
