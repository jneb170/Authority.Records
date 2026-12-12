using System.Buffers;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Identity.BannedPasswords;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The password rules (roadmap 1.5 PR 6a, D13; CJIS Security Policy IA-5(1)(a)), checked wherever a password is set: an
/// account's creation, an administrator's reset and the user's own change, each through <see cref="UserManager{TUser}"/>.
/// No composition rules. A password has at least the primary agency's <see cref="ConfigurationKeys.PasswordMinimumLength"/>
/// characters (Unicode code points that show, spaces included; never less than <see cref="PasswordOptions.RequiredLength"/>), at most
/// <see cref="ConfigurationKeys.MaxPasswordLength"/>, no control characters, and is never truncated. It is refused, with the
/// reason, when it is on the bundled <see cref="BannedPasswordList"/>, when it contains one of the account's context words of
/// four characters or more (<see cref="ContextWords"/>), or, when the host turned it on, when the Pwned Passwords range API
/// lists it (<see cref="PwnedPasswordsRangeCheck"/>).
/// </summary>
/// <remarks>
/// <para>This replaces Identity's own <see cref="PasswordValidator{TUser}"/>, whose only remaining rule would be the
/// eight-character floor, so a short password gets one reason, with the length that applies, rather than two.</para>
/// <para>The demo exemption (D16): while the host runs the public demo (<c>Demo:Enabled</c>) and only then, the shared demo
/// account and the visitors' accounts (<see cref="DemoUserMatching"/>) keep only the floor, the maximum and the control
/// characters, so the published <c>Demo@1234</c> still works; with the demo off they are ordinary accounts.</para>
/// <para>No message names the word that matched or echoes the password: the refusal's codes are written to the account's
/// audit row (<see cref="AuditingUserManager"/>).</para>
/// </remarks>
public sealed partial class RecordsPasswordValidator(
    IAccountRules rules,
    BannedPasswordList bannedList,
    PwnedPasswordsRangeCheck rangeCheck,
    IServiceScopeFactory scopes,
    IOptions<IdentityOptions> identity,
    IOptions<DemoModeOptions> demoMode,
    IServiceProvider services) : IPasswordValidator<ApplicationUser>
{
    /// <summary>The refusals' <see cref="IdentityError.Code"/>s, as the account's audit row records them.</summary>
    public static class Codes
    {
        public const string TooShort = "PasswordTooShort";
        public const string TooLong = "PasswordTooLong";
        public const string ControlCharacter = "PasswordControlCharacter";
        public const string OnlySpaces = "PasswordOnlySpaces";
        public const string Listed = "PasswordListed";
        public const string ContainsName = "PasswordContainsName";
        public const string ContainsUserName = "PasswordContainsUserName";
        public const string ContainsAgency = "PasswordContainsAgency";
        public const string ContainsProductName = "PasswordContainsProductName";
        public const string Breached = "PasswordBreached";
    }

    /// <summary>The product's name, a context word for every account (D13).</summary>
    public const string ProductName = "authority records";

    /// <summary>A context word shorter than this, after <see cref="ContextForm"/>, is not checked (D13).</summary>
    public const int ShortestContextWord = 4;

    public async Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string? password)
    {
        ArgumentNullException.ThrowIfNull(user);
        password ??= string.Empty;

        var errors = new List<IdentityError>();
        var floor = Math.Max(1, identity.Value.Password.RequiredLength);

        var (total, length, onlySpaces, wellFormed, control) = Measure(password);
        if (!wellFormed || control)
            errors.Add(Error(Codes.ControlCharacter,
                "The password can't contain control characters, such as a tab or a line break, or broken characters."));
        if (onlySpaces)
            errors.Add(Error(Codes.OnlySpaces, "The password can't be only spaces."));
        if (total > ConfigurationKeys.MaxPasswordLength)
            errors.Add(Error(Codes.TooLong,
                $"Use at most {ConfigurationKeys.MaxPasswordLength} characters."));

        if (await IsExemptDemoAccountAsync(user))
        {
            if (length < floor)
                errors.Add(TooShort(floor));
            return Result(errors);
        }

        var minimum = Math.Max(floor, await rules.PasswordMinimumLengthAsync(user.AgencyId));
        if (length < minimum)
            errors.Add(TooShort(minimum));

        if (bannedList.Contains(password))
            errors.Add(Error(Codes.Listed,
                "This password is on the list of common passwords that attackers try first. Choose another: a few unrelated " +
                "words make a strong passphrase that is easy to remember."));

        errors.AddRange(await ContextRefusalsAsync(user, password));

        // The third party is asked only about a password every other rule accepts, and only when the host turned it on.
        if (errors.Count == 0 && await rangeCheck.IsBreachedAsync(password) == true)
            errors.Add(Error(Codes.Breached,
                "This password has appeared in a published data breach, so attackers will try it. Choose another."));

        return Result(errors);
    }

    /// <summary>
    /// The words a password must not contain (D13): the user name, the e-mail address's name part (before the @, of the
    /// address and of a user name that is one), the first and last names, the primary agency's name and code, and
    /// <see cref="ProductName"/>, each in <see cref="ContextForm"/>, with those shorter than <see cref="ShortestContextWord"/>
    /// left out. A person's name and an e-mail name count whole and by their parts ("Blake-Hughes" gives "blakehughes",
    /// "blake" and "hughes"; "jordan.blake" gives "jordanblake", "jordan" and "blake"); the agency's name counts whole only,
    /// since its parts are mostly words such as "police" or "county". Each is grouped with the code its refusal carries.
    /// </summary>
    public static IReadOnlyList<(string Code, string Word)> ContextWords(ApplicationUser user, string? agencyName, string? agencyCode)
    {
        var words = new List<(string Code, string Word)>();
        void Add(string code, string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            var form = ContextForm(text);
            if (new StringInfo(form).LengthInTextElements >= ShortestContextWord && !words.Contains((code, form)))
                words.Add((code, form));
        }

        void AddWithParts(string code, string? text)
        {
            Add(code, text);
            if (text is null)
                return;
            foreach (var part in NamePart().Split(text))
                Add(code, part);
        }

        Add(Codes.ContainsUserName, user.UserName);
        AddWithParts(Codes.ContainsUserName, LocalPart(user.UserName));
        AddWithParts(Codes.ContainsUserName, LocalPart(user.Email));
        AddWithParts(Codes.ContainsName, user.FirstName);
        AddWithParts(Codes.ContainsName, user.LastName);
        Add(Codes.ContainsAgency, agencyName);
        Add(Codes.ContainsAgency, agencyCode);
        Add(Codes.ContainsProductName, ProductName);
        return words;
    }

    /// <summary>
    /// The form a password and a context word are compared in: NFKC, lower case, letters and digits only, so
    /// "Smith-2024", "SMITH 2024" and "ｓｍｉｔｈ2024" all contain "smith", and "Authority.Records" is the product's name.
    /// </summary>
    public static string ContextForm(string text)
    {
        var composed = BannedPasswordList.Normalise(text);
        var kept = new StringBuilder(composed.Length);
        foreach (var rune in composed.EnumerateRunes())
            if (Rune.IsLetterOrDigit(rune))
                kept.Append(rune.ToString());
        return kept.ToString();
    }

    private async Task<IEnumerable<IdentityError>> ContextRefusalsAsync(ApplicationUser user, string password)
    {
        var (agencyName, agencyCode) = await AgencyAsync(user.AgencyId);
        var form = ContextForm(password);
        var found = ContextWords(user, agencyName, agencyCode)
            .Where(w => form.Contains(w.Word, StringComparison.Ordinal))
            .Select(w => w.Code)
            .Distinct()
            .ToList();

        return found.Select(code => code switch
        {
            Codes.ContainsName => Error(code, "The password can't contain the person's first or last name."),
            Codes.ContainsUserName => Error(code, "The password can't contain the user name or the name part of the e-mail address."),
            Codes.ContainsAgency => Error(code, "The password can't contain the agency's name or code."),
            _ => Error(code, "The password can't contain \"Authority Records\"."),
        });
    }

    /// <summary>The primary agency's name and code, from a context of its own (the caller's may be busy, as a circuit's is).</summary>
    private async Task<(string? Name, string? Code)> AgencyAsync(Guid agencyId)
    {
        if (agencyId == Guid.Empty)
            return (null, null);
        await using var lease = AccountsContextLease.Create(scopes);
        var agency = await lease.Context.Agencies.AsNoTracking()
            .Where(a => a.Id == agencyId)
            .Select(a => new { a.Name, a.Code })
            .FirstOrDefaultAsync();
        return (agency?.Name, agency?.Code);
    }

    /// <summary>D16: a demo account (the shared one, by its configured e-mail, or a visitor) while the demo is on.</summary>
    private async Task<bool> IsExemptDemoAccountAsync(ApplicationUser user)
    {
        if (!demoMode.Value.Enabled)
            return false;

        var demoEmail = DemoUserMatching.ResolveDemoEmail(
            services.GetService<IConfiguration>()?[DemoUserMatching.LoginEmailConfigKey]);
        if (DemoUserMatching.IsDemoEmail(user.Email, demoEmail) || DemoUserMatching.IsDemoEmail(user.UserName, demoEmail))
            return true;
        if (string.IsNullOrEmpty(user.Id))
            return false;

        await using var lease = AccountsContextLease.Create(scopes);
        return await lease.Context.UserClaims.AsNoTracking()
            .AnyAsync(c => c.UserId == user.Id && c.ClaimType == DemoUserMatching.DemoVisitorClaimType);
    }

    /// <summary>
    /// The password's code points (<c>Total</c>, for the maximum), those that show (<c>Visible</c>, for the minimum: an invisible
    /// format character such as a zero-width space or a word joiner counts for nothing), whether every one that shows is a
    /// space, whether every surrogate is paired, and whether any is a control character.
    /// </summary>
    private static (int Total, int Visible, bool OnlySpaces, bool WellFormed, bool Control) Measure(string password)
    {
        int total = 0, visible = 0, spaces = 0;
        var control = false;
        var span = password.AsSpan();
        while (!span.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(span, out var rune, out var used) != OperationStatus.Done)
                return (total + span.Length, visible + span.Length, false, false, control);
            total++;
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.Control:
                    control = true;
                    break;
                case UnicodeCategory.Format:
                    break;
                default:
                    visible++;
                    if (Rune.IsWhiteSpace(rune))
                        spaces++;
                    break;
            }

            span = span[used..];
        }

        return (total, visible, visible > 0 && spaces == visible, true, control);
    }

    /// <summary>What separates the parts of a name: anything that is not a letter, a digit or a combining mark.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"[^\p{L}\p{Nd}\p{M}]+")]
    private static partial System.Text.RegularExpressions.Regex NamePart();

    private static string? LocalPart(string? address)
    {
        var at = address?.IndexOf('@') ?? -1;
        return at > 0 ? address![..at] : null;
    }

    private static IdentityError TooShort(int minimum) => Error(Codes.TooShort,
        $"Use at least {minimum} characters. Spaces count, so a passphrase of a few ordinary words is the easiest way.");

    private static IdentityError Error(string code, string description) => new() { Code = code, Description = description };

    private static IdentityResult Result(List<IdentityError> errors) =>
        errors.Count == 0 ? IdentityResult.Success : IdentityResult.Failed([.. errors]);
}
