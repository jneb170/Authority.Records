using System.IO.Compression;
using System.IO.Pipelines;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shared.Infrastructure.DemoVisits;

namespace Infrastructure.IntegrationTests.DemoVisits;

/// <summary>Where an address roughly is (roadmap 0.1), from a file on this server that the server fetches by itself and keeps up to date.</summary>
public sealed class IpPlacesTests : IDisposable
{
    private static readonly byte[] December = TinyPlaceDatabase.Of(
        ("8.8.8.0/24", "Dallas (Downtown)", "Texas", "United States"),
        ("9.9.0.0/16", null, null, "Switzerland"),
        ("2600:1700::/28", "Austin", "Texas", "United States"));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"ip-places-{Guid.NewGuid():N}");
    private readonly Site _site = new();
    private readonly Clock _clock = new(new DateTimeOffset(2026, 12, 27, 15, 0, 0, TimeSpan.Zero));

    public IpPlacesTests() => _site.Files["2026-12"] = December;

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private IpPlaceDatabase Database(bool findPlaces = true) => new(
        _site, Options.Create(new DemoVisitOptions { PlacesPath = _directory, FindPlaces = findPlaces }), _clock, NullLogger<IpPlaceDatabase>.Instance);

    private static Task<IpPlace?> FindAsync(IpPlaceDatabase places, string address) => places.FindAsync(IPAddress.Parse(address));

    [Theory]
    [InlineData("8.8.8.8", "Dallas (Downtown)", "Texas", "United States")]
    [InlineData("::ffff:8.8.8.8", "Dallas (Downtown)", "Texas", "United States")]
    [InlineData("2600:1700:1::5", "Austin", "Texas", "United States")]
    [InlineData("9.9.9.9", null, null, "Switzerland")]
    [InlineData("8.8.9.1", null, null, null)]
    public async Task It_gives_what_the_file_says_and_no_more(string address, string? city, string? region, string? country)
    {
        using var places = Database();

        Assert.Equal(new IpPlace(city, region, country), await FindAsync(places, address));
    }

    [Fact]
    public async Task The_file_is_fetched_once_kept_for_the_next_start_and_fetched_again_in_a_new_month()
    {
        using (var places = Database())
        {
            await FindAsync(places, "8.8.8.8");
            await FindAsync(places, "9.9.9.9");
        }
        using var next = Database();
        Assert.Equal("Dallas (Downtown)", (await FindAsync(next, "8.8.8.8"))!.City);
        Assert.Equal(["2026-12"], _site.Asked);

        // Not there yet on the first of the month: the one held goes on, and it is asked for again hours later, not at each visit.
        _clock.Now = new DateTimeOffset(2027, 1, 1, 1, 0, 0, TimeSpan.Zero);
        Assert.Equal("Dallas (Downtown)", (await FindAsync(next, "8.8.8.8"))!.City);
        Assert.Equal("Dallas (Downtown)", (await FindAsync(next, "8.8.8.8"))!.City);
        Assert.Equal(["2026-12", "2027-01"], _site.Asked);

        _site.Files["2027-01"] = TinyPlaceDatabase.Of(("8.8.8.0/24", "Plano", "Texas", "United States"));
        _clock.Now = _clock.Now.AddHours(7);
        Assert.Equal("Plano", (await FindAsync(next, "8.8.8.8"))!.City);
        Assert.Equal(["2026-12", "2027-01", "2027-01"], _site.Asked);
        Assert.Equal(["dbip-city-lite-2027-01.mmdb"], Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Last_month_s_file_does_while_this_month_s_is_not_there()
    {
        _clock.Now = new DateTimeOffset(2027, 1, 1, 1, 0, 0, TimeSpan.Zero);
        using var places = Database();

        Assert.Equal("Austin", (await FindAsync(places, "2600:1700::1"))!.City);
        Assert.Equal(["2027-01", "2026-12"], _site.Asked);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("down")]
    [InlineData("not packed")]
    [InlineData("not a database")]
    public async Task Without_a_file_nobody_can_say_yet_and_the_site_is_left_alone_for_hours(string trouble)
    {
        _site.Files.Clear();
        _site.Down = trouble == "down";
        _site.Raw = trouble == "not packed" ? "<html>Sorry</html>"u8.ToArray() : null;
        if (trouble == "not a database")
            _site.Files["2026-12"] = _site.Files["2026-11"] = "Sorry"u8.ToArray();
        using var places = Database();

        Assert.Null(await FindAsync(places, "8.8.8.8"));
        Assert.Null(await FindAsync(places, "8.8.8.8"));
        Assert.Equal(["2026-12", "2026-11"], _site.Asked);

        (_site.Down, _site.Raw, _site.Files["2026-12"]) = (false, null, December);
        _clock.Now = _clock.Now.AddHours(7);
        Assert.Equal("Texas", (await FindAsync(places, "8.8.8.8"))!.Region);
    }

    /// <summary>One whose description of itself says nothing, one where it breaks off, and one that is cut short.</summary>
    [Theory]
    [InlineData(new byte[] { 0xE1, 0x41, (byte)'a', 0x41, (byte)'a' })]
    [InlineData(new byte[] { 0xE2, 0x41 })]
    [InlineData(null)]
    public async Task A_damaged_file_is_thrown_away_and_a_good_one_fetched_in_its_place(byte[]? description)
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllBytesAsync(Path.Combine(_directory, "dbip-city-lite-2026-12.mmdb"),
            description is null ? December[..(December.Length / 2)] : [.. new byte[64], 0xAB, 0xCD, 0xEF, .. "MaxMind.com"u8, .. description]);
        using var places = Database();

        Assert.Equal("Austin", (await FindAsync(places, "2600:1700::1"))!.City);
        Assert.Equal(["2026-12"], _site.Asked);
    }

    [Fact]
    public async Task An_entry_that_is_damaged_leaves_its_address_unknown_and_the_others_found()
    {
        var damaged = December.ToArray();
        // The length of the city's name: far more than the file holds.
        var name = damaged.AsSpan().IndexOf("Dallas"u8);
        damaged[name - 1] = 0x5F;
        (damaged[name], damaged[name + 1], damaged[name + 2]) = (0xFF, 0xFF, 0xFF);
        _site.Files["2026-12"] = damaged;
        using var places = Database();

        Assert.Equal(IpPlace.Unknown, await FindAsync(places, "8.8.8.8"));
        Assert.Equal("Austin", (await FindAsync(places, "2600:1700::1"))!.City);
    }

    /// <summary>What waits for it is also what deletes the visits past their year, so it must end.</summary>
    [Fact]
    public async Task A_download_that_stops_half_way_is_given_up()
    {
        _site.Stalls = true;
        _clock.TimersRingAtOnce = true;
        using var places = Database();

        Assert.Null(await FindAsync(places, "8.8.8.8").WaitAsync(TimeSpan.FromMinutes(2)));
        Assert.Equal(["2026-12", "2026-11"], _site.Asked);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    /// <summary>The disk is the databases' too, and may be what ran out: what a download that broke off had written goes.</summary>
    [Fact]
    public async Task A_download_that_breaks_off_leaves_nothing_on_the_disk()
    {
        _site.BreaksOff = true;
        using var places = Database();

        Assert.Null(await FindAsync(places, "8.8.8.8"));
        Assert.Equal(["2026-12", "2026-11"], _site.Asked);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Switched_off_it_fetches_nothing()
    {
        using var places = Database(findPlaces: false);

        Assert.Null(await FindAsync(places, "8.8.8.8"));
        Assert.Empty(_site.Asked);
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("2600:1700::1", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("::ffff:10.1.2.3", false)]
    [InlineData("172.18.0.1", false)] // the gateway of a container network
    [InlineData("192.168.1.20", false)]
    [InlineData("100.64.0.9", false)]
    [InlineData("169.254.1.1", false)]
    [InlineData("203.0.113.7", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("2001:db8::1", false)]
    public void Only_an_address_of_the_public_internet_is_somewhere(string address, bool isPublic) =>
        Assert.Equal(isPublic, PublicAddresses.Contains(IPAddress.Parse(address)));

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public bool TimersRingAtOnce { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, TimersRingAtOnce && dueTime > TimeSpan.Zero ? TimeSpan.FromMilliseconds(50) : dueTime, period);
    }

    /// <summary>An answer whose body never comes.</summary>
    private sealed class Stalled : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new Pipe().Reader.AsStream());
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();
        protected override bool TryComputeLength(out long length) => (length = 0) != 0;
    }

    /// <summary>The publisher's site: the months it has, packed as it packs them, and the months it was asked for.</summary>
    private sealed class Site : HttpMessageHandler, IHttpClientFactory
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public List<string> Asked { get; } = [];
        public bool Down { get; set; }
        public bool Stalls { get; set; }

        /// <summary>The connection is lost once most of the file has come.</summary>
        public bool BreaksOff { get; set; }

        public byte[]? Raw { get; set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // The month and nothing else: no address is ever part of what is asked.
            const string start = "https://download.db-ip.com/free/dbip-city-lite-", end = ".mmdb.gz";
            var address = request.RequestUri!.AbsoluteUri;
            Assert.StartsWith(start, address);
            Assert.EndsWith(end, address);
            var month = address[start.Length..^end.Length];
            Asked.Add(month);
            if (Down)
                throw new HttpRequestException("No such host is known.");
            if (Stalls)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new Stalled() });
            if (BreaksOff)
            {
                // Bytes that do not pack, so that much of them comes out before the end is missed.
                var noise = new byte[400_000];
                new Random(1).NextBytes(noise);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Packed(noise)[..300_000]) });
            }
            if (Raw is null && !Files.ContainsKey(month))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Raw ?? Packed(Files[month])) });
        }

        private static byte[] Packed(byte[] content)
        {
            var packed = new MemoryStream();
            using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true))
                gzip.Write(content);
            return packed.ToArray();
        }
    }
}
