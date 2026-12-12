using System.Security.Claims;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;
using Codes = Shared.Infrastructure.Identity.RecordsPasswordValidator.Codes;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// The password rules (roadmap 1.5 PR 6a, D13; CJIS IA-5(1)(a)) through the production Identity wiring,
/// <see cref="DependencyInjection.AddRecordsIdentity"/>, over in-memory SQLite: every rule and its message, the case and
/// Unicode forms they compare, and the demo exemption (D16), on only while the host runs the demo.
/// </summary>
public sealed class RecordsPasswordValidatorTests : IDisposable
{
    private static readonly Guid Agency = Guid.Parse("6b1c0d5e-2f3a-4b8c-9d7e-1a2b3c4d5e6f");

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;

    public RecordsPasswordValidatorTests() : this(demoEnabled: false) { }

    private RecordsPasswordValidatorTests(bool demoEnabled, Dictionary<string, string?>? settings = null)
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings ?? new()).Build());
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        services.AddSingleton<IAuditWriter>(new CapturingAuditWriter());
        services.Configure<DemoModeOptions>(o => o.Enabled = demoEnabled);
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        db.Database.EnsureCreated();
        db.Agencies.Add(Shared.Infrastructure.Identity.Agency.CreateWithId(Agency, Guid.NewGuid(), "Riverton Police Department", "RVPD"));
        db.SaveChanges();
    }

    [Fact]
    public void The_records_validator_is_the_only_one_and_identity_asks_for_no_composition()
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.IsType<RecordsPasswordValidator>(Assert.Single(users.PasswordValidators));

        var password = scope.ServiceProvider.GetRequiredService<IOptions<IdentityOptions>>().Value.Password;
        Assert.Equal((8, false, false, false, false, 1),
            (password.RequiredLength, password.RequireDigit, password.RequireLowercase, password.RequireUppercase,
                password.RequireNonAlphanumeric, password.RequiredUniqueChars));
    }

    [Theory]
    [InlineData("quiet harbor lantern")]   // lower case and spaces only
    [InlineData("QUIETHARBORLANTERN")]     // upper case only
    [InlineData("418529063711")]           // digits only, twelve of them
    [InlineData("élan vital ñandú café")]  // letters outside ASCII
    public async Task No_composition_rule_applies(string password)
    {
        Assert.True((await ValidateAsync(Officer(), password)).Succeeded);
    }

    [Fact]
    public async Task A_hundred_character_passphrase_with_spaces_is_accepted_and_kept_whole()
    {
        var passphrase = string.Join(' ', Enumerable.Repeat("the quiet harbor lantern glows", 4))[..100];
        Assert.Equal(100, passphrase.Length);
        Assert.True((await ValidateAsync(Officer(), passphrase)).Succeeded);

        // Never truncated (IA-5(1)(a)(7)): the stored password is all of it, so a shorter one does not match.
        var user = await CreateAsync(Officer(), passphrase);
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var stored = (await users.FindByIdAsync(user.Id))!;
        Assert.True(await users.CheckPasswordAsync(stored, passphrase));
        Assert.False(await users.CheckPasswordAsync(stored, passphrase[..99]));
    }

    [Fact]
    public async Task Shorter_than_the_minimum_is_refused_once_with_the_length_that_applies()
    {
        var accepted = await ValidateAsync(Officer(), "harbor light");  // 12 characters: the default minimum
        Assert.True(accepted.Succeeded);

        var result = await ValidateAsync(Officer(), "harborlight");     // 11
        var error = Assert.Single(result.Errors);
        Assert.Equal(Codes.TooShort, error.Code);
        Assert.Contains("at least 12 characters", error.Description);
    }

    [Fact]
    public async Task Length_counts_characters_not_utf16_units()
    {
        // Eleven characters outside the Basic Multilingual Plane are 22 UTF-16 units, and still eleven characters.
        var eleven = string.Concat(Enumerable.Repeat("\U0001F332", 11));
        Assert.Equal(22, eleven.Length);
        Assert.Equal(Codes.TooShort, Assert.Single((await ValidateAsync(Officer(), eleven)).Errors).Code);
        Assert.True((await ValidateAsync(Officer(), eleven + "\U0001F332")).Succeeded);
    }

    [Fact]
    public async Task Up_to_256_characters_are_accepted_and_257_refused()
    {
        var longest = string.Concat(Enumerable.Repeat("harbor lantern ", 20))[..256];
        Assert.True((await ValidateAsync(Officer(), longest)).Succeeded);

        var error = Assert.Single((await ValidateAsync(Officer(), longest + "x")).Errors);
        Assert.Equal(Codes.TooLong, error.Code);
        Assert.Contains("at most 256 characters", error.Description);
    }

    [Fact]
    public async Task A_control_character_or_a_broken_one_is_refused()
    {
        // Built here, not in InlineData: xUnit's serialisation of test data turns a lone surrogate into U+FFFD.
        string[] passwords =
        [
            "quiet harbor\tlantern",
            "quiet harbor\nlantern",
            "quiet harbor " + (char)0xD800 + "lantern", // a high surrogate with no low one
            "quiet harbor lantern" + (char)0xDC00,      // a low surrogate alone
        ];
        foreach (var password in passwords)
            await RefusedAsControlAsync(password);
    }

    private async Task RefusedAsControlAsync(string password)
    {
        var error = Assert.Single((await ValidateAsync(Officer(), password)).Errors);
        Assert.Equal(Codes.ControlCharacter, error.Code);
    }

    [Theory]
    [InlineData("passwordpassword")]
    [InlineData("PasswordPassword")]
    [InlineData("ILOVEMYFAMILY")]
    [InlineData("ｉｌｏｖｅｍｙｆａｍｉｌｙ")]     // full-width letters, one NFKC step from the listed entry
    [InlineData("  ilovemyfamily  ")]           // surrounding spaces
    [InlineData("ilovemyfamily\u200B")]         // an invisible zero-width space
    public async Task A_listed_password_is_refused_whatever_its_case_or_unicode_form(string password)
    {
        var error = Assert.Single((await ValidateAsync(Officer(), password)).Errors);
        Assert.Equal(Codes.Listed, error.Code);
        Assert.Contains("list of common passwords", error.Description);
        Assert.DoesNotContain(password.Trim(), error.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("my name is Jordan okay", Codes.ContainsName)]           // first name
    [InlineData("BLAKE-HUGHES rocks 1999", Codes.ContainsName)]          // a hyphenated last name, in capitals
    [InlineData("blake hughes rocks 1999", Codes.ContainsName)]          // its parts with a space between
    [InlineData("jordan.blake was here!", Codes.ContainsUserName)]       // the e-mail address's name part
    [InlineData("Riverton Police Department 7", Codes.ContainsAgency)]   // the agency's name
    [InlineData("our rvpd unit is great", Codes.ContainsAgency)]         // the agency's code
    [InlineData("Authority.Records 2026!", Codes.ContainsProductName)]   // the product, with a dot between
    [InlineData("authorityrecords rules", Codes.ContainsProductName)]
    public async Task A_context_word_is_refused_with_its_reason_and_never_the_word(string password, string code)
    {
        var errors = (await ValidateAsync(Officer(), password)).Errors.ToList();

        var error = Assert.Single(errors, e => e.Code == code);
        Assert.StartsWith("The password can't contain", error.Description);
        Assert.All(errors, e => Assert.DoesNotContain("jordan", e.Description, StringComparison.OrdinalIgnoreCase));
        Assert.All(errors, e => Assert.DoesNotContain("blake", e.Description, StringComparison.OrdinalIgnoreCase));
        Assert.All(errors, e => Assert.DoesNotContain("riverton", e.Description, StringComparison.OrdinalIgnoreCase));
        Assert.All(errors, e => Assert.DoesNotContain("rvpd", e.Description, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Mary Ann", "Blake-Hughes", "mary had a lamb 1")]        // a part of a first name with a space
    [InlineData("Jordan", "Smith-Jones", "smith family 2024")]          // a part of a hyphenated last name
    [InlineData("Jordan", "De La Cruz", "cruz control 1999")]           // the last part of a last name in three
    public async Task A_part_of_a_compound_name_is_a_context_word(string first, string last, string password)
    {
        var user = Officer();
        user.FirstName = first;
        user.LastName = last;
        Assert.Contains((await ValidateAsync(user, password)).Errors, e => e.Code == Codes.ContainsName);
    }

    [Fact]
    public async Task A_part_of_the_e_mail_name_is_a_context_word_and_the_agency_name_counts_whole()
    {
        // "jordan.blake": "blake" alone is refused as part of the e-mail name (and of the last name).
        Assert.Contains((await ValidateAsync(Officer(), "harbor blake 77")).Errors, e => e.Code == Codes.ContainsUserName);

        // The agency's name counts whole: its words ("police", "department") are not context words.
        Assert.True((await ValidateAsync(Officer(), "police department 7")).Succeeded);
    }

    [Theory]
    [InlineData("            ")]   // twelve spaces
    [InlineData("\u00A0\u2003\u3000\u00A0\u2003\u3000\u00A0\u2003\u3000\u00A0\u2003\u3000")] // other spaces
    public async Task A_password_of_only_spaces_is_refused(string password)
    {
        Assert.Contains((await ValidateAsync(Officer(), password)).Errors, e => e.Code == Codes.OnlySpaces);
    }

    [Fact]
    public async Task Invisible_characters_count_for_nothing()
    {
        // D13: any printable character and spaces. A zero-width space or a word joiner shows nothing, so it neither makes up
        // the length nor turns a password of spaces into something else.
        var twelveInvisible = new string('\u200B', 12);
        Assert.Contains((await ValidateAsync(Officer(), twelveInvisible)).Errors, e => e.Code == Codes.TooShort);

        var spacesBehindInvisible = new string('\u200B', 6) + new string(' ', 12);
        Assert.Contains((await ValidateAsync(Officer(), spacesBehindInvisible)).Errors, e => e.Code == Codes.OnlySpaces);

        var fourShowing = "gale" + new string('\u2060', 8) + char.ConvertFromUtf32(0xE0020);
        var error = Assert.Single((await ValidateAsync(Officer(), fourShowing)).Errors, e => e.Code == Codes.TooShort);
        Assert.Contains("at least 12 characters", error.Description);

        // A character made of two UTF-16 units that shows counts once, and is accepted.
        Assert.True((await ValidateAsync(Officer(), "quiet harbor " + char.ConvertFromUtf32(0x1F332))).Succeeded);
    }

    [Theory]
    [InlineData("Change-Me-1!")]
    [InlineData("DemoAdmin@1234")]
    [InlineData("Local-Super-1!")]
    [InlineData("Local-Auditor-1!")]
    public async Task A_password_this_repository_published_is_refused_for_every_account(string password)
    {
        // Public in the repository's history (a configuration example or an old default), though not in the bundled list.
        var nameless = Officer();
        nameless.FirstName = nameless.LastName = string.Empty;
        nameless.UserName = nameless.Email = "x@example.com";
        nameless.AgencyId = Guid.Empty;
        Assert.Equal(Codes.Listed, Assert.Single((await ValidateAsync(nameless, password)).Errors).Code);
    }

    [Fact]
    public async Task A_word_shorter_than_four_characters_is_not_a_context_word()
    {
        var user = Officer();
        user.FirstName = "Al";
        user.LastName = "Ng";
        Assert.True((await ValidateAsync(user, "al ng quiet harbor")).Succeeded);
    }

    [Theory]
    [InlineData("müller garden 21")]   // decomposed: u and a combining diaeresis
    [InlineData("MÜLLER garden 21")]
    [InlineData("ｍüｌｌｅｒ garden 21")]
    public async Task A_context_word_matches_in_any_case_or_unicode_form(string password)
    {
        var user = Officer();
        user.LastName = "Müller";
        Assert.Contains((await ValidateAsync(user, password)).Errors, e => e.Code == Codes.ContainsName);
    }

    [Fact]
    public async Task Every_reason_is_given_at_once()
    {
        var codes = (await ValidateAsync(Officer(), "jordan")).Errors.Select(e => e.Code).ToHashSet();
        Assert.Contains(Codes.TooShort, codes);
        Assert.Contains(Codes.ContainsName, codes);
    }

    [Fact]
    public async Task With_the_demo_off_a_demo_account_is_an_ordinary_account()
    {
        // D16: an agency server that forgot Demo:Enabled must not keep a public account with a weak password.
        var codes = (await ValidateAsync(SharedDemoAccount(), "Demo@1234")).Errors.Select(e => e.Code).ToHashSet();
        Assert.Contains(Codes.TooShort, codes);
        Assert.Contains(Codes.ContainsName, codes);
    }

    [Fact]
    public async Task With_the_demo_on_the_shared_account_and_a_visitor_keep_only_the_floor()
    {
        using var demo = new RecordsPasswordValidatorTests(demoEnabled: true);

        Assert.True((await demo.ValidateAsync(SharedDemoAccount(), "Demo@1234")).Succeeded);
        Assert.True((await demo.ValidateAsync(SharedDemoAccount(), "passwordpassword")).Succeeded);
        // The floor, the maximum and the control characters still apply.
        Assert.Contains("at least 8 characters",
            Assert.Single((await demo.ValidateAsync(SharedDemoAccount(), "Demo@12")).Errors, e => e.Code == Codes.TooShort).Description);
        Assert.Equal(Codes.ControlCharacter, Assert.Single((await demo.ValidateAsync(SharedDemoAccount(), "Demo@1234\n")).Errors).Code);

        // A visitor's account is known by its claim.
        var visitor = await demo.CreateVisitorAsync();
        Assert.True((await demo.ValidateAsync(visitor, "Demo@1234")).Succeeded);

        // The demo administrator is a real account.
        var admin = Officer();
        admin.UserName = admin.Email = "admin@demo.authorityrecords.dev";
        Assert.False((await demo.ValidateAsync(admin, "Demo@1234")).Succeeded);
    }

    [Fact]
    public async Task The_shared_demo_account_is_the_one_the_host_configures()
    {
        using var demo = new RecordsPasswordValidatorTests(demoEnabled: true,
            new() { [DemoUserMatching.LoginEmailConfigKey] = "public@demo.example" });

        var configured = Officer();
        configured.UserName = configured.Email = "public@demo.example";
        Assert.True((await demo.ValidateAsync(configured, "Demo@1234")).Succeeded);
        Assert.False((await demo.ValidateAsync(SharedDemoAccount(), "Demo@1234")).Succeeded);
    }

    // ---------------------------------------------------------------------------------------------

    private static ApplicationUser Officer() => new()
    {
        Id = Guid.NewGuid().ToString(),
        UserName = "jordan.blake@example.com",
        Email = "jordan.blake@example.com",
        FirstName = "Jordan",
        LastName = "Blake-Hughes",
        IsActive = true,
        JurisdictionId = Guid.NewGuid(),
        AgencyId = Agency,
    };

    private static ApplicationUser SharedDemoAccount()
    {
        var user = Officer();
        user.UserName = user.Email = DemoUserMatching.DefaultDemoEmail;
        user.FirstName = "Demo";
        user.LastName = "User";
        return user;
    }

    private async Task<IdentityResult> ValidateAsync(ApplicationUser user, string password)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await Assert.Single(users.PasswordValidators).ValidateAsync(users, user, password);
    }

    private async Task<ApplicationUser> CreateAsync(ApplicationUser user, string password)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var result = await users.CreateAsync(user, password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Code)));
        return user;
    }

    private async Task<ApplicationUser> CreateVisitorAsync()
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var visitor = Officer();
        visitor.UserName = visitor.Email = "visitor-1@visitors.demo.authorityrecords.dev";
        visitor.FirstName = "Demo";
        visitor.LastName = "Visitor 1";
        Assert.True((await users.CreateAsync(visitor)).Succeeded);
        Assert.True((await users.AddClaimAsync(visitor, new Claim(DemoUserMatching.DemoVisitorClaimType, "2026-12-01T00:00:00Z"))).Succeeded);
        return visitor;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
