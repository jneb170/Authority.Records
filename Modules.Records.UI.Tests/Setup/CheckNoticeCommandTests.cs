using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Modules.Records.UI.Setup;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Setup;

/// <summary>
/// <c>check-notice</c> (roadmap 1.6, D32): the release gate reads its exit code, so each outcome has its own, and it answers from the
/// accounts database alone, opened here so that a write fails.
/// </summary>
public sealed class CheckNoticeCommandTests : IDisposable
{
    private static readonly DateTime Window = new(2027, 1, 10, 4, 0, 0, DateTimeKind.Utc);
    private readonly string _directory = Directory.CreateTempSubdirectory("check-notice-").FullName;

    private string AccountsFile => Path.Combine(_directory, "accounts.db");
    // No records database is named: a command that reached for one would fail.
    private Dictionary<string, string?> Settings => new()
    {
        ["DefaultDatabaseProvider"] = "Sqlite",
        ["ConnectionStrings:SqliteAuthConnection"] = $"Data Source={AccountsFile};Mode=ReadOnly;Pooling=False",
    };

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private void Store(params InstallationNotice[] notices)
    {
        using var accounts = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite($"Data Source={AccountsFile};Pooling=False").Options);
        accounts.Database.EnsureCreated();
        accounts.Database.ExecuteSqlRaw("PRAGMA journal_mode=DELETE"); // one file: a reader of a write-ahead log makes two more
        accounts.InstallationNotices.AddRange(notices);
        accounts.SaveChanges();
    }

    private static InstallationNotice Notice(DateTime atUtc, DateTime setAtUtc) =>
        InstallationNotice.Create("Restart for an update.", atUtc, Guid.NewGuid(), setAtUtc);

    private async Task<(int Code, string Output, string Errors)> RunAsync(params string[] options)
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var code = await CheckNoticeCommand.RunAsync(
            [CheckNoticeCommand.Name, .. options], new ConfigurationBuilder().AddInMemoryCollection(Settings).Build(), output, errors);
        return (code, output.ToString(), errors.ToString());
    }

    private static readonly string[] AskedADayAhead = ["--time", "2027-01-10T04:00:00Z", "--lead-hours", "24"];

    [Fact]
    public async Task A_notice_set_a_day_ahead_covers_its_time()
    {
        Store(Notice(Window, Window.AddHours(-24)));
        var (code, output, errors) = await RunAsync(AskedADayAhead);

        Assert.Equal(0, code);
        Assert.Equal("Covered: the installation's notice is for 2027-01-10T04:00:00Z and was set at 2027-01-09T04:00:00Z, at least 24 hours before.",
            output.Trim());
        Assert.Empty(errors);
        // The same instant said with an offset, and the options the other way round.
        Assert.Equal(0, (await RunAsync("--lead-hours", "24", "--time", "2027-01-09T22:00:00-06:00")).Code);
    }

    [Fact]
    public async Task Each_other_answer_has_an_exit_code_of_its_own()
    {
        Store();
        Assert.Equal(3, (await RunAsync(AskedADayAhead)).Code);

        Store(Notice(Window, Window.AddHours(-23)));
        var late = await RunAsync(AskedADayAhead);
        Assert.Equal(5, late.Code);
        Assert.Contains("less than 24 hours before", late.Output, StringComparison.Ordinal);
        Assert.Equal(0, (await RunAsync("--time", "2027-01-10T04:00:00Z", "--lead-hours", "23")).Code);

        var other = await RunAsync("--time", "2027-01-10T05:00:00Z", "--lead-hours", "1");
        Assert.Equal(4, other.Code);
        Assert.Contains("is for 2027-01-10T04:00:00Z, not 2027-01-10T05:00:00Z", other.Output, StringComparison.Ordinal);
        // Nothing it prints repeats the message, which is for users and not for a release's log.
        Assert.DoesNotContain("Restart for an update.", late.Output + other.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("--time", "2027-01-10T04:00:00Z")]
    [InlineData("--time", "2027-01-10T04:00:00", "--lead-hours", "24")] // no zone
    [InlineData("--time", "2027-01-10T04:00:00Z", "--lead-hours", "-1")]
    [InlineData("--time", "2027-01-10T04:00:00Z", "--lead-hours", "1.5")]
    [InlineData("--time", "2027-01-10T04:00:00Z", "--lead-hours", "99999999")]
    [InlineData("--time", "2027-01-10T04:00:00Z", "--lead", "24")]
    [InlineData("--time", "2027-01-10T04:00:00Z", "--time", "2027-01-10T04:00:00Z")]
    [InlineData("--time", "2027-01-10T04:00:00Z", "--lead-hours", "24", "--force")]
    public async Task Arguments_it_does_not_know_are_refused_before_anything_is_read(params string[] options)
    {
        var (code, output, errors) = await RunAsync(options); // there is no database: reading it would be exit code 1
        Assert.Equal(2, code);
        Assert.Empty(output);
        Assert.StartsWith("Usage: check-notice --time", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_database_that_cannot_be_read_is_no_answer_and_so_not_a_yes()
    {
        var (code, output, errors) = await RunAsync(AskedADayAhead);
        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("could not be read, so nothing was checked. SqliteException: ", errors, StringComparison.Ordinal);
    }

    [Theory]
    // Nothing listens there: what is said is the cause, not the wrapper that calls every such failure "transient".
    [InlineData("Host=127.0.0.1;Port=1;Username=app;Password=kept-secret;Database=accounts;Timeout=5", "SocketException: ")]
    // A password with a semicolon in it and no quotes: the parser would repeat what follows the semicolon.
    [InlineData("Host=127.0.0.1;Username=app;Password=kept;secret=1;Database=accounts", "The accounts database's connection string cannot be used.")]
    public async Task What_went_wrong_is_said_and_no_part_of_a_password(string connection, string said)
    {
        var errors = new StringWriter();
        var settings = new Dictionary<string, string?>
        {
            ["DefaultDatabaseProvider"] = "Postgres",
            ["ConnectionStrings:PostgresAuthConnection"] = connection,
        };
        var code = await CheckNoticeCommand.RunAsync(
            [CheckNoticeCommand.Name, .. AskedADayAhead], new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), new StringWriter(), errors);

        Assert.Equal(1, code);
        Assert.Contains(said, errors.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret", errors.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The application itself, started as the release workflow starts it: it answers, writes nothing and exits.</summary>
    [Fact]
    public async Task The_application_started_with_the_command_answers_and_exits_without_starting()
    {
        Store(Notice(Window, Window.AddHours(-30)));
        var before = await File.ReadAllBytesAsync(AccountsFile);
        var start = new ProcessStartInfo(Environment.ProcessPath is { } path && Path.GetFileNameWithoutExtension(path) == "dotnet" ? path : "dotnet")
        {
            WorkingDirectory = _directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in (string[])[Path.Combine(AppContext.BaseDirectory, "Modules.Records.UI.dll"), CheckNoticeCommand.Name, .. AskedADayAhead])
            start.ArgumentList.Add(argument);
        foreach (var (key, value) in Settings)
            start.Environment[key.Replace(":", "__", StringComparison.Ordinal)] = value;
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";

        using var process = Process.Start(start)!;
        using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(guard.Token);
            var errors = process.StandardError.ReadToEndAsync(guard.Token);
            await process.WaitForExitAsync(guard.Token);

            Assert.Equal((0, ""), (process.ExitCode, await errors));
            Assert.StartsWith("Covered: ", Assert.Single((await output).Split('\n', StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }

        Assert.Equal(before, await File.ReadAllBytesAsync(AccountsFile));
        Assert.Equal([AccountsFile], Directory.GetFileSystemEntries(_directory)); // no keys, photos or databases of a started host
    }
}
