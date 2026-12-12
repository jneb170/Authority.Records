using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Identity.BannedPasswords;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// The bundled banned password list (roadmap 1.5 PR 6a, D13; CJIS IA-5(1)(a)(1), (10) to (13)): big enough, versioned as the
/// settings page says, compared case-insensitively in NFKC, and read once per process however many hosts ask.
/// </summary>
public sealed class BannedPasswordListTests
{
    [Fact]
    public void The_list_has_at_least_a_hundred_thousand_entries_and_its_version_is_the_one_the_settings_page_shows()
    {
        var list = BannedPasswordList.Instance;
        Assert.True(list.Count >= 100_000, $"{list.Count} entries");

        // The quarterly refresh (scripts/refresh-banned-passwords.py) rewrites version.txt; the settings page's copy of the
        // date is ConfigurationKeys.BannedPasswordListVersion, set by hand.
        Assert.Equal(ConfigurationKeys.BannedPasswordListVersion, list.Version);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", list.Version);

        var version = VersionFile();
        Assert.Contains($"Entries: {list.Count}\n", version.ReplaceLineEndings("\n"));
        Assert.Contains("Source: SecLists", version);
        Assert.Contains("Licence: MIT", version);
    }

    [Fact]
    public void Every_entry_is_already_in_the_form_a_password_is_compared_in()
    {
        // scripts/refresh-banned-passwords.py builds the entries as Normalise compares a password; an entry it wrote in
        // another form (a case mapping .NET does not make) could never match.
        var drifted = BannedPasswordList.Instance.Entries.Where(e => BannedPasswordList.Normalise(e) != e).Take(5).ToList();
        Assert.True(drifted.Count == 0, "Entries Normalise would change: " + string.Join(", ", drifted.Select(e => $"U+{string.Join(" U+", e.Select(c => ((int)c).ToString("X4")))}")));
    }

    [Theory]
    [InlineData("passwordpassword")]
    [InlineData("PASSWORDPASSWORD")]
    [InlineData("ｐａｓｓｗｏｒｄｐａｓｓｗｏｒｄ")]
    [InlineData(" passwordpassword ")]
    [InlineData("password\u200Bpassword")] // an invisible zero-width space does not hide it
    [InlineData("\uFEFFpasswordpassword\u2060")]
    public void A_listed_password_is_found_in_any_case_or_unicode_form(string password)
    {
        Assert.True(BannedPasswordList.Instance.Contains(password));
    }

    [Fact]
    public void A_format_character_outside_the_basic_plane_does_not_hide_a_listed_password()
    {
        // A tag character is a surrogate pair: dropped by code point, not left behind as two halves.
        Assert.True(BannedPasswordList.Instance.Contains("ilovemyfamily" + char.ConvertFromUtf32(0xE0020)));
        Assert.True(BannedPasswordList.Instance.Contains(char.ConvertFromUtf32(0xE0041) + "ilovemyfamily" + char.ConvertFromUtf32(0xE007F)));
    }

    [Fact]
    public void Every_password_this_repository_published_is_refused()
    {
        Assert.All(BannedPasswordList.PublishedHere, p => Assert.True(BannedPasswordList.Instance.Contains(p), p));
        // The configuration example's old value, which neither the bundled list nor the context words would catch.
        Assert.Contains("Change-Me-1!", BannedPasswordList.PublishedHere);
    }

    [Theory]
    [InlineData("quiet harbor lantern")]
    [InlineData("password password")] // an entry's words with a space between are a different password
    public void A_password_not_on_the_list_is_not_found(string password)
    {
        Assert.False(BannedPasswordList.Instance.Contains(password));
    }

    [Fact]
    public async Task The_list_is_read_once_however_many_hosts_and_checks_ask_for_it()
    {
        // Two hosts, as two test classes or a host and its tests might build, each validating several passwords.
        var lists = new List<BannedPasswordList>();
        for (var host = 0; host < 2; host++)
        {
            using var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<AuthDbContext>(o => o.UseSqlite(connection));
            services.AddRecordsIdentity();
            services.AddSingleton<IAuditWriter>(new CapturingAuditWriter());
            await using var provider = services.BuildServiceProvider();
            using (var scope = provider.CreateScope())
                scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();

            foreach (var password in new[] { "passwordpassword", "quiet harbor lantern", "ilovemyfamily" })
            {
                using var scope = provider.CreateScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                await users.PasswordValidators.Single().ValidateAsync(users, new ApplicationUser { Id = Guid.NewGuid().ToString() }, password);
            }

            lists.Add(provider.GetRequiredService<BannedPasswordList>());
        }

        Assert.All(lists, l => Assert.Same(BannedPasswordList.Instance, l));
        Assert.Equal(1, BannedPasswordList.Loads);
    }

    [Fact]
    public void The_version_line_is_read_from_the_file()
    {
        Assert.Equal("2027-03-12", BannedPasswordList.ReadVersion("Version: 2027-03-12\nEntries: 1\n"));
        Assert.Throws<InvalidOperationException>(() => BannedPasswordList.ReadVersion("Entries: 1\n"));
    }

    private static string VersionFile()
    {
        using var stream = typeof(BannedPasswordList).Assembly
            .GetManifestResourceStream("Shared.Infrastructure.Identity.BannedPasswords.version.txt")!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
