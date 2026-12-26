using System.Net;
using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure.Identity;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.5 PR 7a (D17): the limits on wrong passwords and codes from one place, what gives a try back, and the audit trail's one
/// row for each address and minute in which tries were refused. <c>WebSignInThrottleTests</c> has the pages.
/// </summary>
public sealed class SignInThrottleTests
{
    private const string Station = "198.51.100.7";
    private const string Elsewhere = "203.0.113.9";

    private readonly Clock _clock = new();
    private readonly SignInThrottle _throttle;

    public SignInThrottleTests() => _throttle = new(_clock, NullLogger<SignInThrottle>.Instance);

    private SignInTry Try(string? account, string address = Station, SignInTryKind kind = SignInTryKind.SignIn, string path = "/account/login")
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse(address);
        http.Request.Path = path;
        return _throttle.Begin(http, kind, account);
    }

    private void Wrong(int times, Func<int, string?> account, string address = Station, SignInTryKind kind = SignInTryKind.SignIn)
    {
        for (var i = 0; i < times; i++)
        {
            using var attempt = Try(account(i), address, kind);
            Assert.False(attempt.IsRefused, $"Try {i + 1} was refused.");
        }
    }

    [Fact]
    public void Two_ways_to_write_one_name_are_one_count()
    {
        // The Kelvin sign and a decomposed letter: Identity's normalizer finds the same account for either.
        var names = new UpperInvariantLookupNormalizer();
        foreach (var (name, other) in new[] { ("mike@example.test", "mi\u212Ae@example.test"), ("jos\u00E9@example.test", "jose\u0301@example.test") })
        {
            Assert.Equal(names.NormalizeEmail(name), names.NormalizeEmail(other));
            Wrong(SignInThrottle.TriesPerAccount, _ => name);
            Assert.True(Try(other).IsRefused, name);
        }
    }

    [Fact]
    public void Ten_wrong_tries_for_one_account_from_one_address_are_allowed_a_minute()
    {
        Wrong(SignInThrottle.TriesPerAccount, _ => "officer@example.test");
        _clock.Advance(TimeSpan.FromSeconds(20));

        var refused = Try("officer@example.test");
        Assert.True(refused.IsRefused);
        Assert.Equal(TimeSpan.FromSeconds(40), refused.RetryAfter);
        // The name Identity would find: the case and the spaces round it are no way out.
        Assert.True(Try(" Officer@Example.TEST ").IsRefused);

        // A colleague there, and the officer anywhere else, are not held up by it.
        Assert.False(Try("colleague@example.test").IsRefused);
        Assert.False(Try("officer@example.test", Elsewhere).IsRefused);

        _clock.Advance(TimeSpan.FromSeconds(40));
        Assert.False(Try("officer@example.test").IsRefused);
    }

    [Fact]
    public void Sixty_wrong_tries_from_one_address_are_allowed_a_minute_whatever_the_accounts()
    {
        Wrong(SignInThrottle.TriesPerAddress, i => i % 2 == 0 ? $"guess-{i}@example.test" : null);

        Assert.True(Try("somebody-else@example.test").IsRefused);
        Assert.True(Try(null).IsRefused);
        Assert.False(Try("somebody-else@example.test", Elsewhere).IsRefused);
    }

    [Fact]
    public void A_right_password_gives_its_try_back_so_a_whole_station_signs_in_from_one_address()
    {
        // 500 people, two steps each, within one minute, and one account signing in again and again.
        for (var i = 0; i < 1_000; i++)
        {
            var step = Try($"officer-{i / 2}@example.test");
            Assert.False(step.IsRefused);
            step.GiveBack();
            var same = Try("kiosk@example.test");
            Assert.False(same.IsRefused);
            same.GiveBack();
        }

        // Nothing is left of them: the whole of both limits is there for wrong tries.
        Wrong(SignInThrottle.TriesPerAccount, _ => "kiosk@example.test");
        Wrong(SignInThrottle.TriesPerAddress - SignInThrottle.TriesPerAccount, i => $"guess-{i}@example.test");
        Assert.True(Try("last@example.test").IsRefused);
    }

    [Fact]
    public void Right_tries_between_wrong_ones_take_none_of_them_off()
    {
        for (var i = 0; i < SignInThrottle.TriesPerAccount; i++)
        {
            using var wrong = Try("officer@example.test");
            Assert.False(wrong.IsRefused);
            using var own = Try("intruder@example.test");
            own.GiveBack();
            own.GiveBack(); // Twice changes nothing, nor does the end of it.
        }

        Assert.True(Try("officer@example.test").IsRefused);
    }

    [Fact]
    public void Tries_sent_at_once_are_counted_while_they_are_being_checked()
    {
        var refused = 0;
        Parallel.For(0, 200, _ =>
        {
            if (Try("officer@example.test").IsRefused)
                Interlocked.Increment(ref refused);
        });

        Assert.Equal(200 - SignInThrottle.TriesPerAccount, refused);
    }

    /// <summary>
    /// A shift that signs in at the same moment (review round 2): the sixty-first is told to come back in a moment, not that wrong
    /// passwords came from there, and gets in as soon as one before it has been checked and was right.
    /// </summary>
    [Fact]
    public async Task A_try_that_finds_only_others_being_checked_comes_back_in_a_moment()
    {
        var (recorder, audit) = Recorder();
        var shift = Enumerable.Range(0, SignInThrottle.TriesPerAddress).Select(i => Try($"officer-{i}@example.test")).ToList();
        Assert.All(shift, t => Assert.False(t.IsRefused));

        var early = Try("officer-60@example.test");
        Assert.Equal((true, true, SignInThrottle.AtOnceWait), (early.IsRefused, early.IsAtOnce, early.RetryAfter));
        shift[0].GiveBack();
        var again = Try("officer-60@example.test");
        Assert.False(again.IsRefused);
        again.GiveBack();

        // Those left turn out wrong, or were never told right: the next waits for the minute.
        shift.ForEach(t => t.Dispose());
        Wrong(1, _ => null);
        var late = Try("officer-61@example.test");
        Assert.Equal((true, false, SignInThrottle.Window), (late.IsRefused, late.IsAtOnce, late.RetryAfter));

        // Refusals of the first sort alone are recorded as what they were.
        for (var i = 0; i < SignInThrottle.TriesPerAddress; i++)
            Try(null, Elsewhere);
        Assert.True(Try(null, Elsewhere).IsAtOnce);
        await recorder.WriteAsync(all: true);
        Assert.Contains("too many wrong passwords or codes had come from this address", Assert.Single(audit.Entries, e => e.ClientAddress == Station).Message);
        Assert.Contains("too many from this address were being checked at the same moment", Assert.Single(audit.Entries, e => e.ClientAddress == Elsewhere).Message);
    }

    /// <summary>Only a right password or code is refused for want of its row, so a trail that takes none holds up no station.</summary>
    [Fact]
    public async Task A_right_password_whose_sign_in_could_not_be_recorded_gives_its_try_back()
    {
        async Task CheckAsync(Exception exception)
        {
            using var attempt = Try("officer@example.test");
            Assert.False(attempt.IsRefused);
            await Assert.ThrowsAsync(exception.GetType(), () => attempt.WatchAsync(Task.FromException<bool>(exception)));
        }

        for (var i = 0; i < SignInThrottle.TriesPerAccount + 1; i++)
            await CheckAsync(new AuditUnavailableException(new IOException("no disk")));
        // Anything else that stops a check says nothing about the password.
        for (var i = 0; i < SignInThrottle.TriesPerAccount; i++)
            await CheckAsync(new IOException("no database"));
        Assert.True(Try("officer@example.test").IsRefused);
    }

    /// <summary>A name with a character no name can hold (review round 2): one nobody has, counted, where Identity's normalizer throws.</summary>
    [Fact]
    public void A_name_that_is_no_text_is_counted_as_nobody_s()
    {
        string[] names = ["a\uFFFEb@example.test", "\uD800@example.test", "a\0b@example.test"];
        var normalizer = new AccountNameNormalizer();
        Assert.All(names, name => Assert.Equal(("\uFFFD", "\uFFFD"), (normalizer.NormalizeName(name), normalizer.NormalizeEmail(name))));

        Wrong(SignInThrottle.TriesPerAccount, i => names[i % names.Length]);
        Assert.All(names, name => Assert.True(Try(name).IsRefused));
    }

    [Theory]
    [InlineData("Officer@Example.TEST")]
    [InlineData("jose\u0301@example.test")]
    [InlineData("\u00DFtra\u00DFe\u0131\u0130@example.test")]
    [InlineData(null)]
    public void Any_other_name_is_looked_up_as_Identity_does(string? name)
    {
        var (own, identity) = (new AccountNameNormalizer(), new UpperInvariantLookupNormalizer());

        Assert.Equal((identity.NormalizeName(name), identity.NormalizeEmail(name)), (own.NormalizeName(name), own.NormalizeEmail(name)));
    }

    [Fact]
    public void A_flood_on_the_sign_in_page_never_holds_up_an_unlock()
    {
        Wrong(SignInThrottle.TriesPerAddress, i => $"guess-{i}@example.test");
        Assert.True(Try("officer").IsRefused);

        Wrong(SignInThrottle.TriesPerAccount, _ => "officer", kind: SignInTryKind.Reauthentication);
        Assert.True(Try("officer", kind: SignInTryKind.Reauthentication).IsRefused);
    }

    [Fact]
    public void One_machine_s_IPv6_addresses_are_one_and_an_IPv4_address_is_the_same_however_it_is_written()
    {
        Wrong(SignInThrottle.TriesPerAccount, i => "officer@example.test", "2001:db8:1:2::1");
        Assert.True(Try("officer@example.test", "2001:db8:1:2:ffff::9").IsRefused);
        Assert.False(Try("officer@example.test", "2001:db8:1:3::1").IsRefused);

        Wrong(SignInThrottle.TriesPerAccount, i => "officer@example.test");
        Assert.True(Try("officer@example.test", "::ffff:" + Station).IsRefused);
    }

    /// <summary>
    /// The one line at a minute's first refusal blames the proxy only for a header nobody read. A proxy that adds to the header leaves
    /// what the client claimed in it, after the middleware has taken the address and written <c>X-Original-For</c>.
    /// </summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void A_refusal_is_logged_once_and_blames_a_proxy_only_when_its_header_was_not_read(bool forwarded, bool read, bool blamed)
    {
        var lines = new List<(LogLevel Level, string Message)>();
        var throttle = new SignInThrottle(_clock, new CourtOrderRegister.CourtOrderExecutorServices.RecordingLogger<SignInThrottle>(lines));
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse(Station);
        if (forwarded)
            http.Request.Headers["X-Forwarded-For"] = "192.0.2.1";
        if (read)
            http.Request.Headers["X-Original-For"] = "[::ffff:172.18.0.2]:40000";

        for (var i = 0; i < SignInThrottle.TriesPerAccount + 2; i++)
        {
            using var attempt = throttle.Begin(http, SignInTryKind.SignIn, "officer@example.test");
        }

        var line = Assert.Single(lines);
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.Contains($"Tries to sign in from {Station} are refused for 60 seconds", line.Message);
        Assert.Equal(blamed, line.Message.Contains("X-Forwarded-For this server did not read"));
    }

    [Fact]
    public void Past_the_most_addresses_a_new_one_is_let_through_uncounted_and_a_counted_one_stays_counted()
    {
        Wrong(SignInThrottle.TriesPerAccount, _ => "officer@example.test");
        var http = new DefaultHttpContext();
        for (var i = 1; i < SignInThrottle.MostAddresses; i++)
        {
            http.Connection.RemoteIpAddress = new IPAddress([10, (byte)(i >> 16), (byte)(i >> 8), (byte)i]);
            using var attempt = _throttle.Begin(http, SignInTryKind.SignIn, null);
        }

        Wrong(SignInThrottle.TriesPerAddress + 1, _ => "officer@example.test", Elsewhere);
        Assert.True(Try("officer@example.test").IsRefused);

        // A minute on, the old ones are gone and everybody is counted again.
        _clock.Advance(SignInThrottle.Window);
        Wrong(SignInThrottle.TriesPerAccount, _ => "officer@example.test", Elsewhere);
        Assert.True(Try("officer@example.test", Elsewhere).IsRefused);
    }

    [Fact]
    public async Task The_refusals_of_one_address_and_minute_are_one_row_that_names_nobody()
    {
        var (recorder, audit) = Recorder();
        Wrong(SignInThrottle.TriesPerAccount, _ => "officer@example.test");
        _clock.Advance(TimeSpan.FromSeconds(5));
        var firstRefused = _clock.GetUtcNow().UtcDateTime;
        for (var i = 0; i < 25; i++)
            Assert.True(Try("officer@example.test").IsRefused);

        await recorder.WriteAsync();
        Assert.Empty(audit.Entries); // The minute is not over.
        _clock.Advance(SignInThrottle.Window);
        await recorder.WriteAsync();
        await recorder.WriteAsync();

        var row = Assert.Single(audit.Entries);
        Assert.Equal((AuditCategories.Authentication, AuthenticationActions.SignInThrottled, "SignIn", AuditOutcomes.Denied, "Warning"),
            (row.Category, row.ActionType, row.EventType, row.Outcome, row.Severity));
        Assert.Equal((firstRefused, Station, AuditSources.Web), (row.OccurredOnUtc, row.ClientAddress, row.Source));
        Assert.Equal((null, null, null), (row.JurisdictionId, row.AgencyId, row.UserId));
        Assert.Equal(25, JsonDocument.Parse(row.Payload!).RootElement.GetProperty("refused").GetInt32());
        Assert.StartsWith("25 tries to sign in refused within a minute", row.Message);
        Assert.DoesNotContain("officer", row.Message + row.Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Each_address_minute_and_kind_has_its_own_row_and_a_minute_with_no_refusal_has_none()
    {
        var (recorder, audit) = Recorder();
        void Refuse(string address, SignInTryKind kind, string path)
        {
            Wrong(SignInThrottle.TriesPerAccount, _ => "a", address, kind);
            Assert.True(Try("a", address, kind, path).IsRefused);
        }

        Refuse(Station, SignInTryKind.SignIn, "/account/login");
        Refuse(Station, SignInTryKind.Reauthentication, "/api/v1/auth/reauthenticate");
        Refuse(Elsewhere, SignInTryKind.SignIn, "/account/login-mfa");
        Try("b", "192.0.2.1");
        _clock.Advance(SignInThrottle.Window);
        // The next minute's own, met before the first was written.
        Refuse(Station, SignInTryKind.SignIn, "/account/login");

        // The host stops: the minute that is not over is written too.
        await recorder.WriteAsync(all: true);

        Assert.Equal(
            [(Elsewhere, "SignIn", AuditSources.Web), (Station, "Reauthentication", AuditSources.Api), (Station, "SignIn", AuditSources.Web), (Station, "SignIn", AuditSources.Web)],
            audit.Entries.Select(e => (e.ClientAddress!, e.EventType, e.Source!)).OrderBy(e => e.Item1 == Station).ThenBy(e => e.EventType));
        Assert.Contains(audit.Entries, e => e.Message!.StartsWith("1 try to unlock a session or confirm a password refused", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_row_that_cannot_be_written_stops_no_other()
    {
        var (recorder, audit) = Recorder();
        foreach (var address in new[] { Station, Elsewhere })
        {
            Wrong(SignInThrottle.TriesPerAccount, _ => "a", address);
            Try("a", address);
        }
        audit.Fail = entry => entry.ClientAddress == Station ? new IOException("no disk") : null;

        await recorder.WriteAsync(all: true);

        Assert.Equal(Elsewhere, Assert.Single(audit.Entries).ClientAddress);
    }

    /// <summary>
    /// A trail that does not answer: the stop waits once, not once for each address, and says which rows it lost, those of the pass
    /// it came in the middle of too.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_host_that_stops_waits_for_its_rows_no_longer_than_it_is_given(bool midPass)
    {
        for (var i = 1; i <= 20; i++)
        {
            Wrong(SignInThrottle.TriesPerAccount, _ => "a", $"192.0.2.{i}");
            Assert.True(Try("a", $"192.0.2.{i}").IsRefused);
        }
        var lines = new List<(LogLevel Level, string Message)>();
        var silent = new SilentAuditWriter();
        var services = new ServiceCollection().AddSingleton<IAuditWriter>(silent).BuildServiceProvider();
        var recorder = new SignInThrottleRecorder(services.GetRequiredService<IServiceScopeFactory>(), _throttle, _clock,
            new CourtOrderRegister.CourtOrderExecutorServices.RecordingLogger<SignInThrottleRecorder>(lines));
        using var shutdown = new CancellationTokenSource();
        var pass = midPass ? recorder.WriteAsync(all: true) : Task.CompletedTask;
        silent.Asked = shutdown.Cancel;
        if (midPass)
            shutdown.Cancel();

        await Task.WhenAll(recorder.StopAsync(shutdown.Token), pass).WaitAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(20, lines.Count(l => l.Level == LogLevel.Error));
    }

    /// <summary>Takes no row, and waits until it is told to stop trying.</summary>
    private sealed class SilentAuditWriter : IAuditWriter
    {
        public Action? Asked;

        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            Asked?.Invoke();
            return Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }

    private (SignInThrottleRecorder Recorder, CapturingAuditWriter Audit) Recorder()
    {
        var audit = new CapturingAuditWriter();
        var services = new ServiceCollection().AddSingleton<IAuditWriter>(audit).BuildServiceProvider();
        return (new(services.GetRequiredService<IServiceScopeFactory>(), _throttle, _clock, NullLogger<SignInThrottleRecorder>.Instance), audit);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 1, 14, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
