using System.Security.Claims;
using Infrastructure.IntegrationTests.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.6D, PR 4: the demo's accounts move once from its SQLite <c>auth.db</c> into PostgreSQL, so the cutover
/// looks like a nightly reset to anyone with an account: same password, same second factor, same roles.
/// </summary>
public sealed class LegacyAuthImportTests : IDisposable
{
    private const string Password = "Import-Test-Pass-1!";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "authority-import-" + Guid.NewGuid().ToString("N"));
    private readonly string _file;

    public LegacyAuthImportTests()
    {
        Directory.CreateDirectory(_directory);
        _file = Path.Combine(_directory, "auth.db");
    }

    [PostgresFact]
    public async Task Accounts_SignInOnPostgres_WithTheSamePasswordSecondFactorAndRoles()
    {
        // Signing in takes the password, an account that is not locked out, and a code from the authenticator app.
        var seeded = await SeedSqliteAsync();
        using var target = new PostgresTestDatabase();
        var log = new ListLogger();

        await ImportAsync(target, log);

        await using var services = Identity(o => o.UseNpgsql(target.ConnectionString));
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByEmailAsync(seeded.Email);
        Assert.NotNull(user);
        Assert.Equal(seeded.UserId, user.Id);
        Assert.True(await users.CheckPasswordAsync(user, Password));
        Assert.False(await users.IsLockedOutAsync(user));
        Assert.Equal(seeded.AuthenticatorKey, await users.GetAuthenticatorKeyAsync(user));
        Assert.True(await users.GetTwoFactorEnabledAsync(user));
        Assert.True(await users.VerifyTwoFactorTokenAsync(
            user, users.Options.Tokens.AuthenticatorTokenProvider, Totp.Code(seeded.AuthenticatorKey)));
        Assert.Equal(new[] { RoleNames.Admin }, await users.GetRolesAsync(user));
        Assert.Contains(await users.GetClaimsAsync(user), c => c.Type == "test-claim" && c.Value == "kept");
        Assert.Equal(seeded.LockoutEnd, await users.GetLockoutEndDateAsync(user));
        Assert.Equal(seeded.JurisdictionId, user.JurisdictionId);
        Assert.Equal(seeded.AgencyId, user.AgencyId);

        await using var db = target.CreateAuthContext();
        Assert.Equal(seeded.JurisdictionId, (await db.Jurisdictions.SingleAsync()).Id);
        Assert.Equal(seeded.AgencyId, (await db.Agencies.SingleAsync()).Id);
        Assert.Single(await db.UserAgencies.ToListAsync());

        // Counts per table, and nothing else: no hash, no key, no address.
        Assert.Contains(log.Messages, m => m.Contains("into auth.AspNetUsers", StringComparison.Ordinal) && m.Contains("1 row", StringComparison.Ordinal));
        Assert.Contains(log.Messages, m => m.Contains("SHA-256", StringComparison.Ordinal));
        Assert.Contains(log.Messages, m => m.Contains("committed", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Messages, m => m.Contains(user.PasswordHash!, StringComparison.Ordinal)
                                                 || m.Contains(seeded.AuthenticatorKey, StringComparison.Ordinal)
                                                 || m.Contains(seeded.Email, StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task AfterTheImport_NewAccountsAndClaimsAreAdded_WithoutCollidingWithImportedIds()
    {
        await SeedSqliteAsync(extraClaims: 5);
        using var target = new PostgresTestDatabase();
        await ImportAsync(target, new ListLogger());

        // What "Explore the live demo" does: a new account and a claim on it. Identity ids copied from the file do not
        // move the claim table's sequence; the import does.
        await using var services = Identity(o => o.UseNpgsql(target.ConnectionString));
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var visitor = new ApplicationUser { UserName = "visitor@example.test", Email = "visitor@example.test" };
        Assert.True((await users.CreateAsync(visitor)).Succeeded);
        Assert.True((await users.AddClaimAsync(visitor, new Claim("demo-visitor", "true"))).Succeeded);
    }

    [PostgresFact]
    public async Task AFileFromAnOlderSchema_Imports_AndTheMissingColumnsTakeDefaults()
    {
        var seeded = await SeedSqliteAsync();
        // As if the file came from before two columns existed: one that may be null, one that may not.
        await ExecuteOnFileAsync("ALTER TABLE AspNetUsers DROP COLUMN PhoneNumber; ALTER TABLE AspNetUsers DROP COLUMN LastName;");
        using var target = new PostgresTestDatabase();

        await ImportAsync(target, new ListLogger());

        await using var db = target.CreateAuthContext();
        var user = await db.Users.SingleAsync(u => u.Id == seeded.UserId);
        Assert.Null(user.PhoneNumber);
        Assert.Equal(string.Empty, user.LastName);
        Assert.Equal("Import", user.FirstName);
    }

    [PostgresFact]
    public async Task ASecondStart_ImportsNothing()
    {
        await SeedSqliteAsync();
        using var target = new PostgresTestDatabase();
        await ImportAsync(target, new ListLogger());

        // The databases are there from the first start, so this start did not build them.
        var log = new ListLogger();
        await ImportAsync(target, log, databasesAreNew: false);

        Assert.Contains(log.Messages, m => m.Contains("only into databases this start builds", StringComparison.Ordinal));
        await using var db = target.CreateAuthContext();
        Assert.Equal(1, await db.Users.CountAsync());
    }

    /// <summary>
    /// An accounts database emptied after the cutover (dropped, or every account deleted) beside a records database that
    /// was already there: the file would bring back the accounts as they were on the day of the cutover.
    /// </summary>
    [PostgresFact]
    public async Task AnEmptyAccountsDatabase_ThisStartDidNotBuild_IsNotFilledFromTheFile()
    {
        await SeedSqliteAsync();
        using var target = new PostgresTestDatabase();

        var log = new ListLogger();
        await ImportAsync(target, log, databasesAreNew: false);

        await using var db = target.CreateAuthContext();
        Assert.Equal(0, await db.Users.CountAsync());
        Assert.DoesNotContain(log.Messages, m => m.Contains("Copied", StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task AnAccountsDatabaseWithUsers_IsNotImportedInto()
    {
        await SeedSqliteAsync();
        using var target = new PostgresTestDatabase();
        await ImportAsync(target, new ListLogger());

        var log = new ListLogger();
        await ImportAsync(target, log, databasesAreNew: true);

        Assert.Contains(log.Messages, m => m.Contains("already has users", StringComparison.Ordinal));
        await using var db = target.CreateAuthContext();
        Assert.Equal(1, await db.Users.CountAsync());
    }

    /// <summary>Roles but no users, as a start leaves that creates the standard roles and no account.</summary>
    [PostgresFact]
    public async Task AnAccountsDatabaseWithRowsButNoUsers_IsLeftAlone_RatherThanCollidingWithThem()
    {
        await SeedSqliteAsync();
        using var target = new PostgresTestDatabase();
        await using (var built = target.CreateAuthContext())
        {
            await built.Database.EnsureCreatedAsync();
            built.Roles.Add(new IdentityRole("Bootstrap") { NormalizedName = "BOOTSTRAP" });
            await built.SaveChangesAsync();
        }

        var log = new ListLogger();
        await ImportAsync(target, log);

        Assert.Contains(log.Messages, m => m.Contains("has no users but has rows in auth.AspNetRoles", StringComparison.Ordinal));
        await using var db = target.CreateAuthContext();
        Assert.Equal(0, await db.Users.CountAsync());
        Assert.Equal("Bootstrap", (await db.Roles.SingleAsync()).Name);
    }

    /// <summary>The setting pointed at the wrong file (the records' app.db, an empty file): never "import" nothing and go on.</summary>
    [PostgresFact]
    public async Task AFileWithoutTheUsersTable_FailsClosed()
    {
        await ExecuteOnFileAsync("CREATE TABLE \"Incidents\" (\"Id\" TEXT PRIMARY KEY);");
        using var target = new PostgresTestDatabase();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ImportAsync(target, new ListLogger()));

        Assert.Contains("no AspNetUsers table", error.Message);
        AssertEveryAccountsTableIsEmpty(target);
    }

    [PostgresFact]
    public async Task ACopyThatFails_LeavesPostgresEmpty_AndNamesTheColumnNotTheValue()
    {
        await SeedSqliteAsync();
        // SQLite never enforced text lengths; PostgreSQL does. The value is long enough to be recognisable.
        var tooLong = "too-long-" + new string('x', 300);
        await ExecuteOnFileAsync($"UPDATE AspNetUsers SET UserName = '{tooLong}';");
        using var target = new PostgresTestDatabase();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ImportAsync(target, new ListLogger()));

        Assert.Contains("auth.AspNetUsers.UserName", error.Message);
        Assert.DoesNotContain("too-long-", error.ToString());
        // The tables copied before the failing one (Agencies and AspNetRoles come first) are rolled back with it.
        AssertEveryAccountsTableIsEmpty(target);
    }

    /// <summary>PostgreSQL would log the whole row beside a NOT NULL error, password hash included, so the import refuses it first.</summary>
    [PostgresFact]
    public async Task AnEmptyValueForARequiredColumn_IsRefusedBeforePostgresSeesIt()
    {
        await SeedSqliteAsync();
        // As if the file's column allowed NULL: FirstName is required in PostgreSQL.
        await ExecuteOnFileAsync("ALTER TABLE AspNetUsers DROP COLUMN FirstName; ALTER TABLE AspNetUsers ADD COLUMN FirstName TEXT NULL;");
        using var target = new PostgresTestDatabase();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ImportAsync(target, new ListLogger()));

        Assert.Contains("auth.AspNetUsers.FirstName is empty", error.Message);
        Assert.IsNotType<Npgsql.PostgresException>(error.InnerException);
        AssertEveryAccountsTableIsEmpty(target);
    }

    /// <summary>A refusal by PostgreSQL itself (here a foreign key) names the table, never the values.</summary>
    [PostgresFact]
    public async Task ARefusalByPostgres_NamesTheTable_AndNoValue()
    {
        var seeded = await SeedSqliteAsync();
        const string missingRole = "missing-role-0042";
        // SQLite checks foreign keys only when asked, so a file can hold such a row.
        await ExecuteOnFileAsync($"PRAGMA foreign_keys = OFF; INSERT INTO AspNetUserRoles (UserId, RoleId) VALUES ('{seeded.UserId}', '{missingRole}');");
        using var target = new PostgresTestDatabase();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ImportAsync(target, new ListLogger()));

        Assert.Contains("auth.AspNetUserRoles", error.Message);
        Assert.IsType<Npgsql.PostgresException>(error.InnerException);
        Assert.DoesNotContain(missingRole, error.ToString());
        Assert.DoesNotContain(seeded.UserId, error.ToString());
        Assert.DoesNotContain(seeded.Email, error.ToString());
        AssertEveryAccountsTableIsEmpty(target);
    }

    [Fact]
    public void TheFileIsOpenedReadOnly_AndNotKeptInAPool()
    {
        var builder = new SqliteConnectionStringBuilder(LegacyAuthImport.SourceConnectionString(_file));

        Assert.Equal(SqliteOpenMode.ReadOnly, builder.Mode);
        Assert.False(builder.Pooling);
    }

    [PostgresFact]
    public async Task TheFileIsLeftUnchanged()
    {
        await SeedSqliteAsync();
        SqliteConnection.ClearAllPools();
        var before = await File.ReadAllBytesAsync(_file);
        using var target = new PostgresTestDatabase();

        await ImportAsync(target, new ListLogger());

        SqliteConnection.ClearAllPools();
        Assert.Equal(before, await File.ReadAllBytesAsync(_file));
    }

    [Fact]
    public async Task WithoutTheSetting_OrWithoutTheFile_NothingHappens()
    {
        // No server needed: both return before connecting. The context is never opened.
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=none").Options);
        await LegacyAuthImport.RunIfNeededAsync(Configuration(null), db, databasesAreNew: true, new ListLogger());
        await LegacyAuthImport.RunIfNeededAsync(Configuration(Path.Combine(_directory, "missing.db")), db, databasesAreNew: true, new ListLogger());
    }

    [Fact]
    public void TheTablesAreCopied_PrincipalsFirst()
    {
        using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=none").Options);
        var order = LegacyAuthImport.TablesInCopyOrder(db.Model).Select(t => t.Name).ToList();

        Assert.True(order.IndexOf("AspNetUsers") < order.IndexOf("AspNetUserClaims"));
        Assert.True(order.IndexOf("AspNetUsers") < order.IndexOf("AspNetUserRoles"));
        Assert.True(order.IndexOf("AspNetRoles") < order.IndexOf("AspNetUserRoles"));
        Assert.True(order.IndexOf("AspNetUsers") < order.IndexOf("AspNetUserTokens"));
        Assert.Contains("Jurisdictions", order);
        Assert.Contains("UserAgencies", order);
    }

    private sealed record Seeded(string UserId, string Email, string AuthenticatorKey, DateTimeOffset LockoutEnd, Guid JurisdictionId, Guid AgencyId);

    /// <summary>A SQLite accounts file like the demo's: a jurisdiction, an agency, a role and a user with all of it.</summary>
    private async Task<Seeded> SeedSqliteAsync(int extraClaims = 0)
    {
        await using var services = Identity(o => o.UseSqlite($"Data Source={_file}"));
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await db.Database.EnsureCreatedAsync();

        var jurisdiction = Jurisdiction.Create("Import County", "TX", "IMP");
        var agency = Agency.Create(jurisdiction.Id, "Import Police Department", "IPD");
        db.Jurisdictions.Add(jurisdiction);
        db.Agencies.Add(agency);
        await db.SaveChangesAsync();

        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        Assert.True((await roles.CreateAsync(new IdentityRole(RoleNames.Admin))).Succeeded);

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"imported-{Guid.NewGuid():N}@example.test";
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = "Import",
            LastName = "Tester",
            PhoneNumber = "555-0100",
            JurisdictionId = jurisdiction.Id,
            AgencyId = agency.Id,
        };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, RoleNames.Admin)).Succeeded);
        Assert.True((await users.AddClaimAsync(user, new Claim("test-claim", "kept"))).Succeeded);
        for (var i = 0; i < extraClaims; i++)
            Assert.True((await users.AddClaimAsync(user, new Claim("extra", i.ToString()))).Succeeded);
        Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
        // A lockout that has ended: kept, and the account can sign in.
        var lockoutEnd = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);
        Assert.True((await users.SetLockoutEndDateAsync(user, lockoutEnd)).Succeeded);
        db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, agency.Id));
        await db.SaveChangesAsync();

        var key = await users.GetAuthenticatorKeyAsync(user);
        return new Seeded(user.Id, email, key!, lockoutEnd, jurisdiction.Id, agency.Id);
    }

    private async Task ExecuteOnFileAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={_file};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task ImportAsync(PostgresTestDatabase target, ILogger log, bool databasesAreNew = true)
    {
        SqliteConnection.ClearAllPools();
        await using var db = target.CreateAuthContext();
        await db.Database.EnsureCreatedAsync();
        await LegacyAuthImport.RunIfNeededAsync(Configuration(_file), db, databasesAreNew, log);
    }

    private static void AssertEveryAccountsTableIsEmpty(PostgresTestDatabase target)
    {
        using var db = target.CreateAuthContext();
        db.Database.EnsureCreated();
        foreach (var table in LegacyAuthImport.TablesInCopyOrder(db.Model))
            Assert.True(target.Query($"SELECT count(*) FROM {table.Quoted}").Single() == "0", $"{table.Display} is not empty");
    }

    private static IConfiguration Configuration(string? path) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [LegacyAuthImport.SqlitePathKey] = path })
        .Build();

    private static ServiceProvider Identity(Action<DbContextOptionsBuilder> database)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddDbContext<AuthDbContext>(database);
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AuthDbContext>()
            .AddDefaultTokenProviders();
        return services.BuildServiceProvider();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class ListLogger : ILogger
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
