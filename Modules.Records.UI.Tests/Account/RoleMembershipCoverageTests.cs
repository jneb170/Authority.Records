using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.3R, R12: which roles a user holds in an agency has one answer, <c>IUserAgencyRoles</c> (and
/// <c>ICurrentUserContext.Roles</c> and <c>IsInRole</c>, which ask it). These guards fail when code goes by the sign-in's own
/// role claims, reads the stored roles for itself, or decides over the product's list of default roles in place of the
/// agency's: each would miss a role an agency made, one it retired, or one a person was given for a time. Ask
/// <c>IUserAgencyRoles</c>, or add the code below with the reason it may. An entry that no longer needs it fails too.
/// </summary>
public sealed partial class RoleMembershipCoverageTests
{
    /// <summary>The types that may ask <c>ClaimsPrincipal.IsInRole</c>: for Super, and for a jurisdiction-level power (R12).</summary>
    private static readonly Dictionary<string, string> ClaimReaders = new(StringComparer.Ordinal)
    {
        ["Shared.Infrastructure.Identity.ActiveAgencyPermissions"] = "The permission check: the claims for a jurisdiction-level permission only.",
        ["Shared.Infrastructure.Identity.ActiveAgencySwitcher"] = "Whether the session is Super's, which works in no agency.",
        ["Modules.Records.UI.Services.AgencyManagementService"] = "Whether the caller is Super.",
        ["Modules.Records.UI.Services.UserManagementService"] = "Whether the caller is Super.",
        ["Modules.Records.UI.Shared.MainLayout"] = "Whether to show Super's own pages.",
    };

    /// <summary>The files that may read the stored roles themselves, and why.</summary>
    private static readonly Dictionary<string, string> StoredRoleReaders = new(StringComparer.Ordinal)
    {
        ["Shared.Infrastructure/Identity/UserRoleStore.cs"] = "The one query IUserAgencyRoles and the role writer both read by.",
        ["Shared.Infrastructure/Identity/RecordsUserClaimsPrincipalFactory.cs"] = "Builds the sign-in's claims.",
        ["Shared.Infrastructure/Identity/SignInAuditRecorder.cs"] = "Whether a sign-in is Super's, which belongs to no agency's log.",
        ["Shared.Infrastructure/Identity/AccountChangeReader.cs"] = "The account audit: the roles an account held, named on the row of its deletion.",
        ["Modules.Records.UI/Services/UserManagementService.cs"] = "User administration: shows and changes the stored roles; what the caller and the user hold in an agency, its rules ask UserRoleAccount.",
        ["Modules.Records.UI/Program.cs"] = "Start-up: gives the configured administrators their role once.",
        ["Modules.Records.UI/Setup/SuperUserBootstrapper.cs"] = "Start-up: whether there is a Super account yet.",
        ["Modules.Records.UI/Demo/DemoSeeder.cs"] = "Demo seeding: gives the demo's accounts their roles.",
        ["Modules.Records.UI/Demo/DemoEvidence.cs"] = "Demo seeding: gives the demo's accounts their roles.",
        ["Modules.Records.UI/Demo/DemoOfficers.cs"] = "Demo seeding: gives the demo's accounts their roles.",
        ["Modules.Records.UI/Demo/DemoVisitorAccounts.cs"] = "Copies the demo account's roles to a visitor's.",
    };

    /// <summary>The files that may walk the product's own list of roles (<c>RoleNames.All</c>, <c>RoleNames.Agency</c>), and why.</summary>
    private static readonly Dictionary<string, string> RoleListWalkers = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Roles/AgencyRolePermissions.cs"] = "Builds the agency's active roles: the defaults it has not retired, then its own.",
        ["Modules.Records.Application/Abstractions/IAgencyRolePermissions.cs"] = "The active roles of an agency with none stored.",
        ["Modules.Records.Application/Abstractions/RolePermissions.cs"] = "The product's defaults, by role.",
        ["Modules.Records.Application/Roles/AgencyRoleNames.cs"] = "Tells a default role's key from an agency's own, and their names apart.",
        ["Modules.Records.Application/Roles/NamedRoles.cs"] = "Reads a role's name typed into a setting.",
        ["Modules.Records.Application/Roles/RoleOrder.cs"] = "The default order of roles.",
        ["Modules.Records.Application/Roles/SeparationOfDuties.cs"] = "The order a refusal names roles in.",
        ["Modules.Records.Application/Roles/UserRoleAssignmentRule.cs"] = "Which names are no standing role: an agency's own is given for dates, in one agency.",
        ["Modules.Records.Application/Roles/Commands/ResetAgencyRoleAsSuper/ResetAgencyRoleAsSuperCommand.cs"] = "Only a default role has a default to go back to.",
        ["Modules.Records.Application/Roles/Queries/GetAgencyRoles/GetAgencyRolesHandler.cs"] = "Lists the agency's roles, default and own, retired ones too.",
        ["Modules.Records.Application/Reports/ReportSettings.cs"] = "Writes a setting's roles in the usual order.",
        ["Modules.Records.Application/Configurations/Settings/SettingsCatalog.cs"] = "The default roles as a setting's choices.",
        ["Modules.Records.Application/Configurations/Setup/GetAgencySetupDefaultsQuery.cs"] = "The roles setup offers for an agency that does not exist yet, so has none stored.",
        ["Modules.Records.Application/Configurations/ByRole/GetRoleSettingsQuery.cs"] = "Lists the agency's roles, default and own, retired ones too.",
        ["Modules.Records.Application/Configurations/Transfer/ConfigurationImportPlan.Sections.cs"] = "Finds the default role a file names.",
        ["Shared.Infrastructure/Identity/UserRoleStore.cs"] = "The order an account's stored roles are listed in.",
        ["Shared.Infrastructure/Persistence/EditedRoleLookupGrant.cs"] = "Start-up, once: which default roles hold a lookup permission, for the agencies that edited one. An agency's own role follows no default.",
        ["Modules.Records.UI/Program.cs"] = "Start-up: makes the Identity roles.",
        ["Modules.Records.UI/Setup/SuperUserBootstrapper.cs"] = "Start-up: makes the Identity roles.",
    };

    /// <summary>
    /// The files that hold the accounts context and also write past its change tracker, with what they write. None may write an
    /// account, its roles or its agencies so: <c>UserAgencyRoleCacheInterceptor</c> hears only of saves. The exceptions are the
    /// columns of <see cref="SignInNoteWriters"/>, which that cache doesn't hold.
    /// </summary>
    private static readonly Dictionary<string, string> BulkWriters = new(StringComparer.Ordinal)
    {
        ["Shared.Infrastructure/Identity/SessionStore.cs"] = "Sessions.",
        [CodeStepWriter] = "ApplicationUser.LastAuthenticatorStep and no other column (roadmap 1.5 PR 5a).",
        [PasswordListWriter] = "ApplicationUser.PasswordListCheckedUtc and PasswordListVersion and no other column (roadmap 1.5 PR 6b).",
        ["Shared.Infrastructure/Identity/AccessChangeLock.cs"] = "Nothing: it takes advisory locks (R14).",
        ["Shared.Infrastructure/Audit/Integrity/AuditEpochService.cs"] = "Audit rows, in the records database.",
        ["Shared.Infrastructure/Audit/Integrity/AuditChainSealer.cs"] = "Audit rows, in the records database.",
        ["Shared.Infrastructure/Audit/Integrity/AuditRetention.cs"] = "Audit rows, in the records database.",
        ["Shared.Infrastructure/CourtOrderRegister/CourtOrderAfterCommit.cs"] = "CourtOrder.LastClearedAtUtc, in the records database (roadmap 1.20 PR 10a).",
        ["Shared.Infrastructure/DemoVisits/DemoVisitLog.cs"] = "DemoVisits, which holds no account (roadmap 0.1).",
        ["Shared.Infrastructure/DemoVisits/DemoVisitUpkeep.cs"] = "DemoVisits, which holds no account (roadmap 0.1).",
    };

    /// <summary>
    /// The files that may write an account in bulk, and only what a sign-in notes of itself: the step of the last authenticator
    /// code (the database has to decide which of two requests uses a code), and when the password was last compared with the
    /// banned list, and with which. Those columns say nothing of roles, agencies or whether the account is active.
    /// </summary>
    private static readonly IReadOnlyList<string> SignInNoteWriters = [CodeStepWriter, PasswordListWriter];

    private const string CodeStepWriter = "Shared.Infrastructure/Identity/RecordsAuthenticatorTokenProvider.cs";
    private const string PasswordListWriter = "Shared.Infrastructure/Identity/PasswordRecheck.cs";

    [Fact]
    public void Only_the_jurisdiction_level_checks_ask_the_sign_ins_own_roles()
    {
        // Read from the compiled code, where ClaimsPrincipal.IsInRole and ICurrentUserContext.IsInRole cannot be mistaken for
        // each other and a component's markup is code like any other.
        var askers = new[] { typeof(UserManagementService), typeof(UserAgencyRoles), typeof(IUserAgencyRoles), typeof(Incident) }
            .SelectMany(type => CallersOfPrincipalIsInRole(type.Assembly.Location))
            .ToHashSet(StringComparer.Ordinal);

        AssertListed(ClaimReaders, askers, "ask ClaimsPrincipal.IsInRole", "R12: ask IUserAgencyRoles or ICurrentUserContext");

        // The Api host, which these tests do not build, asks about no role at all.
        Assert.DoesNotContain(Matching(IsInRole()), path => path.StartsWith("Api/", StringComparison.Ordinal));
    }

    [Fact]
    public void Nothing_reads_a_role_claim_or_lets_the_framework_check_one()
    {
        // [Authorize(Roles)], AuthorizeView Roles and RequireRole ask the claims too.
        var offenders = Matching(RoleClaim());
        Assert.True(offenders.Count == 0, "These files go by the sign-in's role claims (R12): " + string.Join(", ", offenders));
    }

    [Fact]
    public void Only_these_read_the_stored_roles_themselves() =>
        AssertListed(StoredRoleReaders, Matching(StoredRoles()), "read Identity's stored roles", "R12: ask IUserAgencyRoles");

    [Fact]
    public void No_decision_walks_the_products_list_of_roles() =>
        AssertListed(RoleListWalkers, Matching(RoleList()), "walk RoleNames.All or RoleNames.Agency",
            "R12: a permission is decided over IAgencyRolePermissions.ActiveRoles, which has the agency's own roles and not its retired ones");

    [Fact]
    public void Nothing_writes_accounts_roles_or_memberships_past_the_change_tracker()
    {
        // Migrations and their snapshots are left out: they run before the host answers anyone.
        var writers = Matching(BulkWrite()).Where(path => !path.Contains("/Migrations/", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var root = ProductSource.Root();
        AssertListed(BulkWriters, writers.Where(path => AccountsContext().IsMatch(Code(root, path))).ToHashSet(StringComparer.Ordinal),
            "hold the accounts context and write with a bulk statement", "R15: UserAgencyRoleCache would keep what they changed");

        // And wherever it is written: no statement runs from those tables into a bulk write.
        var offenders = writers
            .Where(path => BulkWriteOfAccounts().IsMatch(SignInNoteWriters.Contains(path) ? WithoutSignInNotes(Code(root, path)) : Code(root, path)))
            .ToList();
        Assert.True(offenders.Count == 0, "These files write accounts, roles or memberships in bulk (R15): " + string.Join(", ", offenders));

        // The files let through write those columns and nothing else in bulk, in SQL or through a query kept in a variable.
        Assert.All(SignInNoteWriters, path => Assert.DoesNotMatch(BulkWrite(), WithoutSignInNotes(Code(root, path))));
    }

    [Theory]
    [InlineData("var role = user.FindFirst(ClaimTypes.Role)?.Value;")]
    [InlineData("identity.FindAll(identity.RoleClaimType)")]
    [InlineData("policy.RequireRole(\"Officer\")")]
    [InlineData("[Authorize(Policy = \"x\", Roles = \"Officer\")]")]
    [InlineData("<AuthorizeView Context=\"auth\" Roles=\"Officer\">")]
    [InlineData("var role = user.FindFirst(\"role\")?.Value;")]
    public void The_scan_knows_a_role_claim_when_it_sees_one(string code) => Assert.Matches(RoleClaim(), code);

    [Theory]
    [InlineData("await db.UserRoles.Where(r => r.UserId == id).ExecuteDeleteAsync(ct);")]
    [InlineData("await db.UserAgencies\n    .Where(a => a.UserId == id)\n    .ExecuteUpdateAsync(s => s.SetProperty(a => a.AgencyId, x));")]
    [InlineData("db.Users.ExecuteUpdate(s => s)")]
    [InlineData("db.RoleAssignments.Where(a => a.UserId == id).ExecuteDelete()")]
    [InlineData("db.Set<IdentityUserRole<string>>().Where(r => r.UserId == id).ExecuteDelete()")]
    public void The_scan_knows_a_bulk_write_of_accounts_when_it_sees_one(string code)
    {
        Assert.Matches(BulkWrite(), code);
        Assert.Matches(BulkWriteOfAccounts(), code);
        Assert.Matches(BulkWriteOfAccounts(), WithoutSignInNotes(code));
    }

    [Theory]
    [InlineData("db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(set => set.SetProperty(u => u.LastAuthenticatorStep, (long?)step));", false)]
    [InlineData("db.Users.ExecuteUpdateAsync(set => set\n    .SetProperty(u => u.PasswordListCheckedUtc, (DateTime?)now)\n    .SetProperty(u => u.PasswordListVersion, asked));", false)]
    [InlineData("db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordListVersion, asked).SetProperty(u => u.AgencyId, id));", true)]
    [InlineData("db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.LastAuthenticatorStep, (long?)step).SetProperty(u => u.IsActive, true));", true)]
    [InlineData("db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.IsActive, true).SetProperty(u => u.LastAuthenticatorStep, (long?)step));", true)]
    [InlineData("var rows = db.Users.Where(u => u.Id == id); await rows.ExecuteUpdateAsync(set => set.SetProperty(u => u.IsActive, true));", true)]
    [InlineData("await db.Database.ExecuteSqlAsync($\"UPDATE auth.\\\"AspNetUsers\\\" SET \\\"IsActive\\\" = true\");", true)]
    public void The_scan_lets_through_what_a_sign_in_notes_alone(string code, bool caught) =>
        Assert.Equal(caught, BulkWrite().IsMatch(WithoutSignInNotes(code)));

    /// <summary><paramref name="code"/> without the bulk writes that set the columns of <see cref="SignInNoteWriters"/> and nothing else.</summary>
    private static string WithoutSignInNotes(string code) => SignInNote().Replace(code, ";");

    [GeneratedRegex(@"\bClaimTypes\.Role\b|\bRoleClaimType\b|\b(FindFirst|FindFirstValue|FindAll|HasClaim)\s*\(\s*""role""|\.RequireRole\s*\(|\bAuthorize\s*\([^)]*\bRoles\s*=|<AuthorizeView\b[^>]*\bRoles\s*=")]
    private static partial Regex RoleClaim();

    [GeneratedRegex(@"\b(GetRolesAsync|IsInRoleAsync|GetUsersInRoleAsync)\s*\(|\.UserRoles\b|\bSet<IdentityUserRole\b")]
    private static partial Regex StoredRoles();

    [GeneratedRegex(@"\.IsInRole\b")]
    private static partial Regex IsInRole();

    [GeneratedRegex(@"\bRoleNames\.(All|Agency)\b")]
    private static partial Regex RoleList();

    [GeneratedRegex(@"\.Execute(Update|Delete|Sql|NonQuery)\w*\s*\(")]
    private static partial Regex BulkWrite();

    [GeneratedRegex(@"(\.(Users|UserRoles|UserAgencies|Roles|RoleAssignments)|\bSet<(ApplicationUser|ApplicationUserAgency|RoleAssignment|Identity(User)?Role))\b[^;]*\.Execute(Update|Delete)\w*\s*\(")]
    private static partial Regex BulkWriteOfAccounts();

    [GeneratedRegex(@"\.ExecuteUpdateAsync\(set => set(\s*\.SetProperty\(u => u\.(LastAuthenticatorStep|PasswordListCheckedUtc|PasswordListVersion), (\(\w+\?\))?\w+\))+\);")]
    private static partial Regex SignInNote();

    [GeneratedRegex(@"\bAuthDbContext\b|\bAccountsContextLease\b")]
    private static partial Regex AccountsContext();

    [GeneratedRegex(@"(^|\s)//.*$", RegexOptions.Multiline)]
    private static partial Regex Comment();

    private static HashSet<string> Matching(Regex pattern)
    {
        var root = ProductSource.Root();
        return ProductSource.Files(root, ".cs", ".razor", ".cshtml")
            .Where(path => pattern.IsMatch(Code(root, path)))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The file without its comments, which may speak of what the code may not do.</summary>
    private static string Code(string root, string path) => Comment().Replace(File.ReadAllText(Path.Combine(root, path)), "$1");

    private static void AssertListed(Dictionary<string, string> allowed, HashSet<string> found, string what, string why)
    {
        var offenders = found.Where(path => !allowed.ContainsKey(path)).Order(StringComparer.Ordinal).ToList();
        Assert.True(offenders.Count == 0, $"These {what} and are not on the list ({why}): {string.Join(", ", offenders)}");
        // A stale entry would let new code of the same name through unnoticed, and an empty scan would prove nothing.
        var stale = allowed.Keys.Where(path => !found.Contains(path)).Order(StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0, $"These are on the list but do not {what} any more: {string.Join(", ", stale)}");
    }

    /// <summary>The types of an assembly whose code names <c>IsInRole</c> of a principal, called or passed as a function.</summary>
    private static IEnumerable<string> CallersOfPrincipalIsInRole(string assembly)
    {
        using var file = File.OpenRead(assembly);
        using var image = new PEReader(file);
        var metadata = image.GetMetadataReader();
        var tokens = metadata.MemberReferences
            .Where(handle => metadata.GetMemberReference(handle) is var member
                             && metadata.StringComparer.Equals(member.Name, "IsInRole")
                             && member.Parent.Kind == HandleKind.TypeReference
                             && metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)member.Parent).Name) is "ClaimsPrincipal" or "IPrincipal")
            .Select(handle => MetadataTokens.GetToken(handle))
            .ToArray();
        var callers = new HashSet<string>(StringComparer.Ordinal);
        if (tokens.Length == 0)
            return callers;
        foreach (var handle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress != 0
                && Names(image.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? [], tokens))
                callers.Add(OutermostTypeOf(metadata, method.GetDeclaringType()));
        }
        return callers;
    }

    // call, callvirt, ldftn or ldvirtftn, followed by the method's token.
    private static bool Names(byte[] code, int[] tokens)
    {
        for (var i = 1; i + 4 <= code.Length; i++)
            if ((code[i - 1] is 0x28 or 0x6F || (code[i - 1] is 0x06 or 0x07 && i > 1 && code[i - 2] == 0xFE))
                && tokens.Contains(BitConverter.ToInt32(code, i)))
                return true;
        return false;
    }

    // A lambda's or an async method's code sits in a type of the compiler's, inside the one it was written in.
    private static string OutermostTypeOf(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var type = metadata.GetTypeDefinition(handle);
        while (!type.GetDeclaringType().IsNil)
            type = metadata.GetTypeDefinition(type.GetDeclaringType());
        return $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}";
    }
}
