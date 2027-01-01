using System.IO.Enumeration;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// Roadmap 1.11, D6: the chain of custody is append-only and an evidence item is never deleted. The context's save guard
/// (<see cref="EvidenceAppendOnlyGuard"/>) refuses what passes through the change tracker, and the PostgreSQL triggers refuse the
/// rest in production; this scan refuses, in the product's source, what would bypass the tracker on the tables the guard protects:
/// an <c>ExecuteUpdate</c> or <c>ExecuteDelete</c>, and raw SQL, anywhere outside the migrations (which create the tables and
/// their triggers). SQLite, the tests' database, has no triggers, so without the scan nothing would stop such code before
/// production. The tables are the guard's own (<see cref="EvidenceAppendOnlyGuard.AppendOnlyTypes"/> and
/// <see cref="EvidenceAppendOnlyGuard.NeverDeletedTypes"/>), so a type a later PR adds there is scanned for at once.
/// <para>
/// One place deletes rows of these tables on purpose: the court order executor (roadmap 1.20 PR 4d-1), when it removes the report an item was
/// taken in on. It deletes by the store catalog's table names (<c>CourtOrderTables</c>), in files that name no custody type or set, so this
/// scan says nothing of it; what admits its deletes in production, and nobody else's, is the triggers' checked exemption
/// (<c>EvidenceCourtOrderExemption</c>).
/// </para>
/// </summary>
public sealed partial class EvidenceAppendOnlyArchitectureTests
{
    /// <summary>
    /// Files that name a protected table, set or type and also run bulk changes on other sets, with the sets each of their bulk
    /// statements must start from, and why. Every bulk statement in them must name one of those sets and no protected name.
    /// </summary>
    private static readonly Dictionary<string, (string Reason, string[] Sets)> BulkBesideCustody = new(StringComparer.Ordinal)
    {
        ["Shared.Infrastructure/Persistence/AppDbContext.cs"] =
            ("The context declares the custody sets; its one bulk update marks this save's outbox rows delivered.", ["OutboxMessages"]),
    };

    /// <summary>
    /// The file that may call, once, on <c>base</c> and in the member named, the overload that takes
    /// <c>acceptAllChangesOnSuccess</c>, and why. Anywhere else, and any other call in it, is an offender.
    /// </summary>
    private static readonly Dictionary<string, (string Reason, string Member)> BaseSaveAcceptingAll = new(StringComparer.Ordinal)
    {
        ["Shared.Infrastructure/Persistence/AppDbContext.cs"] =
            ("The context's own write, which ends its save pipeline: DbContext.SaveChangesAsync(CancellationToken) reaches that "
                + "overload through the context's override, which refuses it.", "WriteAsync"),
    };

    /// <summary>Where SQL naming the tables belongs: the migrations, and the trigger helper they call.</summary>
    private const string Migrations = "Shared.Infrastructure/Persistence/Migrations/";

    [Fact]
    public void Nothing_outside_the_migrations_changes_a_custody_table_by_bulk_or_raw_sql()
    {
        var offenders = Offenders(FindSolutionRoot(), ProtectedNames());

        Assert.True(offenders.Count == 0,
            "These files would change the chain of custody past the context's guard (roadmap 1.11, D6): record a custody event "
            + "through EvidenceItem instead.\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_scan_looks_for_every_table_the_save_guard_protects()
    {
        var names = ProtectedNames();
        // As PR 3a-2 builds it: the custody events and the items, each by its type, its set and its table.
        Assert.Superset(new HashSet<string> { "EvidenceCustodyEvent", "EvidenceCustodyEvents", "EvidenceItem", "EvidenceItems" }, names.ToHashSet());
        Assert.All(EvidenceAppendOnlyGuard.AppendOnlyTypes.Concat(EvidenceAppendOnlyGuard.NeverDeletedTypes), type => Assert.Contains(type.Name, names));
    }

    [Fact]
    public void The_scan_finds_bulk_and_raw_sql_on_a_custody_table_and_skips_tests_build_output_worktrees_and_the_migrations()
    {
        var parent = Path.Combine(Path.GetTempPath(), "evidence-scan-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "bin", "Authority.Records");
        var found = new Dictionary<string, string>
        {
            // A bulk statement on a custody set.
            ["Modules.Records.Application/Evidence/Purge.cs"] = "await db.EvidenceCustodyEvents.Where(e => e.Sequence > 1).ExecuteDeleteAsync(ct);",
            // The same through a variable: the file names the set, and its bulk statement no allowed set.
            ["Modules.Records.UI/Services/Tidy.cs"] = "IQueryable<EvidenceItem> items = db.EvidenceItems;\nawait items.ExecuteUpdateAsync(s => s.SetProperty(i => i.Notes, \"\"));",
            // SQL text naming a table, wherever it is run from.
            ["Shared.Infrastructure/Persistence/Script.cs"] = "public const string Wipe = \"\"\"\n    DELETE FROM \"EvidenceItems\" WHERE true;\n    \"\"\";",
            ["Shared.Infrastructure/Persistence/Escaped.cs"] = "const string Sql = \"TRUNCATE TABLE \\\"EvidenceCustodyEvents\\\"\";",
            // Raw SQL in a file that names a custody type.
            ["Shared.Infrastructure/Persistence/Raw.cs"] = "var table = nameof(EvidenceItem) + \"s\";\nawait db.Database.ExecuteSqlRawAsync(\"UPDATE \\\"\" + table + \"\\\" SET x = 1\");",
            [".claude/skills/some-skill/Example.cs"] = "db.EvidenceItems.ExecuteDelete();",
            // A "/*" or "//" inside a string opens no comment that would hide what follows.
            ["Modules.Records.Application/Evidence/Globbed.cs"] = "var g = \"**/*.cs\";\ndb.EvidenceItems.ExecuteDelete();\n/* c */",
            ["Modules.Records.Application/Evidence/Linked.cs"] = "var u = @\"https://example.test/a\";\ndb.EvidenceItems.ExecuteDelete();",
            ["Shared.Infrastructure/Persistence/Merge.cs"] = "const string Sql = \"MERGE INTO \\\"EvidenceCustodyEvents\\\" AS e USING x ON true WHEN MATCHED THEN DELETE\";",
            // A save that skips the context's guard, whatever it saves.
            ["Modules.Records.UI/Services/Saver.cs"] = "await db.SaveChangesAsync(acceptAllChangesOnSuccess: true, ct);",
            // The same on base, in the member the context is allowed it in, but in a file not allowed it.
            ["Shared.Infrastructure/Persistence/OtherContext.cs"] = "Task<int> WriteAsync(CancellationToken ct) => base.SaveChangesAsync(true, ct);",
        };
        var clean = new Dictionary<string, string>
        {
            ["Shared.Infrastructure/Persistence/Reads.cs"] = "var count = await db.EvidenceItems.CountAsync(ct);",
            ["Shared.Infrastructure/Persistence/Outbox.cs"] = "await db.OutboxMessages.Where(m => m.Done).ExecuteDeleteAsync(ct);",
            ["Shared.Infrastructure/Persistence/Commented.cs"] = "// never db.EvidenceItems.ExecuteDelete()\n/* nor DELETE FROM \"EvidenceItems\" */\nvar n = 1;",
            ["Modules.Records.Application/Evidence/Messages.cs"] = "throw new InvalidOperationException(\"Could not update EvidenceItems from the list.\");",
            ["Shared.Infrastructure/Persistence/Quoted.cs"] = "// it's \"EvidenceItems\": ExecuteDelete() is refused\nvar c = '\"';\nvar n = 1;",
            ["Modules.Records.Application/Catalog.cs"] = "[\"EvidenceItems\"] = StoreClass.OtherRecord,",
        };
        var skipped = new Dictionary<string, string>
        {
            [Migrations + "Postgres/20261211000000_Example.cs"] = "migrationBuilder.Sql(\"DELETE FROM \\\"EvidenceItems\\\"\");",
            [Migrations + "Example.cs"] = "public const string Sql = \"TRUNCATE \\\"EvidenceCustodyEvents\\\"\";",
            [".claude/worktrees/agent-1/Shared.Infrastructure/Bad.cs"] = "db.EvidenceItems.ExecuteDelete();",
            ["Modules.Records.UI/bin/Release/Generated.cs"] = "db.EvidenceItems.ExecuteDelete();",
            ["Modules.Records.UI/obj/Release/Generated.cs"] = "db.EvidenceItems.ExecuteDelete();",
            ["web/node_modules/package/Tool.cs"] = "db.EvidenceItems.ExecuteDelete();",
            ["Infrastructure.IntegrationTests/Evidence/Fixture.cs"] = "db.EvidenceItems.ExecuteDelete();",
            ["Modules.Records.UI.Tests/Fixture.cs"] = "db.EvidenceItems.ExecuteDelete();",
        };
        try
        {
            foreach (var (path, source) in found.Concat(clean).Concat(skipped))
            {
                var full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, source);
            }

            Assert.Equal(found.Keys.Order(StringComparer.Ordinal), Offenders(root, ProtectedNames()).Select(o => o.Path).Distinct().Order(StringComparer.Ordinal));
        }
        finally
        {
            if (Directory.Exists(parent))
                Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public void A_file_allowed_bulk_beside_the_custody_sets_may_not_turn_it_on_them()
    {
        var root = Path.Combine(Path.GetTempPath(), "evidence-scan-" + Guid.NewGuid().ToString("N"));
        var context = Path.Combine(root, "Shared.Infrastructure/Persistence/AppDbContext.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(context)!);
        try
        {
            const string Declares = "public DbSet<EvidenceItem> EvidenceItems => Set<EvidenceItem>();\n";
            File.WriteAllText(context, Declares + "await OutboxMessages.Where(m => ids.Contains(m.Id)).ExecuteUpdateAsync(set => set.SetProperty(m => m.Error, (string?)null));");
            Assert.Empty(Offenders(root, ProtectedNames()));

            File.WriteAllText(context, Declares + "await EvidenceItems.Where(i => i.IsDeleted).ExecuteDeleteAsync();");
            Assert.Single(Offenders(root, ProtectedNames()));

            File.WriteAllText(context, Declares + "await query.ExecuteDeleteAsync();");
            Assert.Single(Offenders(root, ProtectedNames()));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void The_context_may_save_on_the_base_overload_once_and_no_other_call_may()
    {
        var root = Path.Combine(Path.GetTempPath(), "evidence-scan-" + Guid.NewGuid().ToString("N"));
        var context = Path.Combine(root, "Shared.Infrastructure/Persistence/AppDbContext.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(context)!);
        try
        {
            const string Write = "private Task<int> WriteAsync(CancellationToken ct) =>\n    base.SaveChangesAsync(acceptAllChangesOnSuccess: true, ct);\n";
            File.WriteAllText(context, Write);
            Assert.Empty(Offenders(root, ProtectedNames()));

            // Not on base: the override that refuses would be reached.
            File.WriteAllText(context, Write + "public Task<int> Other(CancellationToken ct) => SaveChangesAsync(true, ct);");
            Assert.Single(Offenders(root, ProtectedNames()));

            // A second write past the pipeline.
            File.WriteAllText(context, Write + "internal int Quick() => base.SaveChanges(false);");
            Assert.Single(Offenders(root, ProtectedNames()));

            // A second write past the pipeline, its argument a variable or its named arguments in another order.
            File.WriteAllText(context, Write + "internal int Quick(bool accept) => base.SaveChanges(accept);");
            Assert.Single(Offenders(root, ProtectedNames()));
            File.WriteAllText(context, Write + "internal Task<int> Named(CancellationToken ct) => base.SaveChangesAsync(cancellationToken: ct, acceptAllChangesOnSuccess: false);");
            Assert.Single(Offenders(root, ProtectedNames()));

            // The one write, moved out of the member allowed it.
            File.WriteAllText(context, "private Task<int> Other(CancellationToken ct) => base.SaveChangesAsync(true, ct);");
            Assert.Single(Offenders(root, ProtectedNames()));

            // Two in the member allowed one.
            File.WriteAllText(context, "private Task<int> WriteAsync(CancellationToken ct) =>\n    base.SaveChangesAsync(true, ct).ContinueWith(_ => base.SaveChanges(true))");
            Assert.Single(Offenders(root, ProtectedNames()));
            File.Delete(context);

            // In another part of the context, or a class derived from it, whatever its arguments.
            var part = Path.Combine(root, "Shared.Infrastructure/Persistence/AppDbContext.Visibility.cs");
            File.WriteAllText(part, "public partial class AppDbContext\n{\n    internal int Quick(bool accept) => base.SaveChanges(accept);\n}");
            Assert.Single(Offenders(root, ProtectedNames()));
            File.WriteAllText(part, "public sealed class Derived(DbContextOptions o) : AppDbContext(o)\n{\n    Task<int> Named(CancellationToken ct) => "
                + "base.SaveChangesAsync(cancellationToken: ct, acceptAllChangesOnSuccess: false);\n}");
            Assert.Single(Offenders(root, ProtectedNames()));

            // Another context's own save on base is not the records context's.
            File.WriteAllText(part, "public sealed class OtherDb(DbContextOptions o) : DbContext(o)\n{\n    public override Task<int> SaveChangesAsync(CancellationToken ct = default) => "
                + "base.SaveChangesAsync(ct);\n}");
            Assert.Empty(Offenders(root, ProtectedNames()));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void The_allow_list_names_files_that_exist_and_still_need_it()
    {
        // A stale entry would let a new file of the same name through unnoticed.
        var root = FindSolutionRoot();
        foreach (var (path, (_, member)) in BaseSaveAcceptingAll)
        {
            var full = Path.Combine(root, path);
            Assert.True(File.Exists(full), $"{path} is on the allow-list but does not exist.");
            var source = WithoutComments(File.ReadAllText(full));
            Assert.True(AnyBaseSave().Count(source) == 1 && Statements(source).Sum(s => AllowedBaseSaves(path, s)) == 1,
                $"{path} is allowed one save on the base class's overload that takes acceptAllChangesOnSuccess, in {member}, but does not make exactly that one.");
        }
        var names = ProtectedNames();
        foreach (var (path, (_, sets)) in BulkBesideCustody)
        {
            var full = Path.Combine(root, path);
            Assert.True(File.Exists(full), $"{path} is on the allow-list but does not exist.");
            var source = WithoutComments(File.ReadAllText(full));
            Assert.True(NamesAny(source, names), $"{path} is on the allow-list but no longer names a custody table.");
            var bulk = Statements(source).Where(s => Bulk().IsMatch(s)).ToList();
            Assert.True(bulk.Count > 0, $"{path} is on the allow-list but no longer runs a bulk change.");
            Assert.All(bulk, statement => Assert.Contains(sets, set => Regex.IsMatch(statement, $@"\b{set}\b")));
        }
    }

    [Fact]
    public void The_scan_fails_on_a_folder_it_cannot_read()
    {
        // A folder the scan cannot read must fail the guard, not go unchecked. Only a non-root user on Unix can be locked out of a
        // folder (CI runs as one); elsewhere the folder stays readable and this test has nothing to prove.
        if (OperatingSystem.IsWindows())
            return;
        var root = Path.Combine(Path.GetTempPath(), "evidence-scan-" + Guid.NewGuid().ToString("N"));
        var locked = Path.Combine(root, "Shared.Infrastructure", "Locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "Hidden.cs"), "db.EvidenceItems.ExecuteDelete();");
        try
        {
            File.SetUnixFileMode(locked, UnixFileMode.None);
            if (CanList(locked))
                return;

            Assert.Throws<UnauthorizedAccessException>(() => Offenders(root, ProtectedNames()));
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, recursive: true);
        }
    }

    private static bool CanList(string directory)
    {
        try
        {
            _ = Directory.GetFileSystemEntries(directory);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Every name a protected table goes by in the product's code: for each type the save guard protects, the type's name, the
    /// context's set of it and its table, as the model (production's, PostgreSQL) maps them.
    /// </summary>
    private static List<string> ProtectedNames()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=unused;Database=unused").Options,
            new NoTenant(), new NoDispatch());
        var names = new List<string>();
        foreach (var type in EvidenceAppendOnlyGuard.AppendOnlyTypes.Concat(EvidenceAppendOnlyGuard.NeverDeletedTypes))
        {
            names.Add(type.Name);
            names.Add(db.Model.FindEntityType(type)!.GetTableName()!);
            names.AddRange(typeof(AppDbContext).GetProperties()
                .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>)
                    && p.PropertyType.GenericTypeArguments[0] == type)
                .Select(p => p.Name));
        }
        return names.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>The tables of the types the save guard protects, as the model maps them.</summary>
    private static List<string> ProtectedTables()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=unused;Database=unused").Options,
            new NoTenant(), new NoDispatch());
        return EvidenceAppendOnlyGuard.AppendOnlyTypes.Concat(EvidenceAppendOnlyGuard.NeverDeletedTypes)
            .Select(type => db.Model.FindEntityType(type)!.GetTableName()!)
            .ToList();
    }

    /// <summary>The files under <paramref name="root"/>, relative to it, that would change a protected table past the context.</summary>
    private static List<(string Path, string Why)> Offenders(string root, IReadOnlyCollection<string> names)
    {
        // Built once per scan, each over every name: a pattern per name and statement would churn Regex's small cache as the
        // guard's tables grow (PRs 4, 5a and 6).
        var named = Named(names);
        var sqlNaming = new Regex(SqlNaming(ProtectedTables()), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var offenders = new List<(string, string)>();
        foreach (var path in ProductFiles(root))
        {
            var source = WithoutComments(File.ReadAllText(Path.Combine(root, path)));
            var namesAny = named.IsMatch(source);
            var contextFile = BaseSaveAcceptingAll.ContainsKey(path) || DeclaresTheContext().IsMatch(source);
            var baseSaves = 0;
            foreach (var statement in Statements(source))
            {
                var namesHere = named.IsMatch(statement);
                if (Bulk().IsMatch(statement))
                {
                    if (namesHere)
                        offenders.Add((path, "a bulk change names a custody table: " + Shorten(statement)));
                    else if (namesAny && !(BulkBesideCustody.TryGetValue(path, out var allowed)
                        && allowed.Sets.Any(set => Regex.IsMatch(statement, $@"\b{set}\b"))))
                        offenders.Add((path, "a bulk change in a file that names a custody table starts from no set allowed here: " + Shorten(statement)));
                }
                if (RawSqlApi().IsMatch(statement) && namesAny)
                    offenders.Add((path, "raw SQL in a file that names a custody table: " + Shorten(statement)));
                // AppDbContext runs the guard (and writes the change rows and the custody digests) in SaveChanges() and
                // SaveChangesAsync(CancellationToken) only: EF's overloads that take acceptAllChangesOnSuccess go past them. The
                // context refuses them at run time too; the scan finds a call before any test has to reach it.
                var allowedBase = AllowedBaseSaves(path, statement);
                baseSaves += allowedBase;
                // In the context's own files (a part of it, or a class derived from it), every other save on base counts too,
                // however its arguments are written (a variable, named arguments in another order): such a save either skips the
                // context's pipeline or reaches the refusal.
                var saves = SaveAcceptingAll().Matches(statement).Count + (contextFile
                    ? AnyBaseSave().Matches(statement).Count - BaseSave().Matches(statement).Count
                    : 0);
                if (saves > allowedBase)
                    offenders.Add((path, "a save through the overload that skips the context's guard: " + Shorten(statement)));
            }
            if (baseSaves > 1)
                offenders.Add((path, $"{baseSaves} saves on the base class's overload that skips the context's guard, where one is allowed."));
            foreach (Match match in sqlNaming.Matches(source))
                offenders.Add((path, $"SQL text names {match.Groups["table"].Value}."));
        }
        return offenders;
    }

    /// <summary>
    /// The calls on <c>base</c> to the overload that takes <c>acceptAllChangesOnSuccess</c> that <paramref name="statement"/> may
    /// make: those of the member its file is allowed them in (<see cref="BaseSaveAcceptingAll"/>), declared in the statement.
    /// </summary>
    private static int AllowedBaseSaves(string path, string statement) =>
        BaseSaveAcceptingAll.TryGetValue(path, out var allowed)
        && Regex.IsMatch(statement, $@"\b{Regex.Escape(allowed.Member)}\s*\(\s*CancellationToken\s+\w+\s*\)")
            ? BaseSave().Matches(statement).Count
            : 0;

    /// <summary>
    /// A SQL verb or clause followed by one of the tables, quoted as C# writes a PostgreSQL identifier (PostgreSQL folds an unquoted
    /// name to lower case, so SQL that reaches these tables there quotes them; a message such as "could not update EvidenceItems"
    /// is not SQL). The table is the group <c>table</c>.
    /// </summary>
    private static string SqlNaming(IEnumerable<string> tables) =>
        $@"\b(UPDATE|DELETE\s+FROM|TRUNCATE(\s+TABLE)?|INSERT\s+INTO|MERGE\s+INTO|FROM|JOIN|USING|ALTER\s+TABLE|DROP\s+TABLE|COPY)\s+(ONLY\s+)?((\\?""|"""")?public(\\?""|"""")?\.)?(\\?""|"""")(?<table>{string.Join("|", tables.Select(Regex.Escape))})(\\?""|"""")";

    /// <summary>Any of <paramref name="names"/>, as a whole word.</summary>
    private static Regex Named(IEnumerable<string> names) =>
        new($@"\b({string.Join("|", names.Select(Regex.Escape))})\b", RegexOptions.CultureInvariant);

    private static bool NamesAny(string source, IEnumerable<string> names) => Named(names).IsMatch(source);

    private static string Shorten(string statement)
    {
        var text = Regex.Replace(statement.Trim(), @"\s+", " ");
        return text.Length <= 160 ? text : text[..160] + "…";
    }

    /// <summary>The source cut at each <c>;</c>: a statement, with whatever opened it since the last one.</summary>
    internal static IEnumerable<string> Statements(string source) => source.Split(';');

    /// <summary>
    /// The source with its comments blanked. Strings are matched first and kept, so a "//" or "/*" inside one (a URL, a glob such
    /// as <c>"**/*.cs"</c>) opens no comment that would hide the code after it.
    /// </summary>
    internal static string WithoutComments(string source) =>
        CommentsAndStrings().Replace(source, match => match.Groups["comment"].Success ? " " : match.Value);

    [GeneratedRegex(@"\bExecute(Update|Delete)(Async)?\b")]
    private static partial Regex Bulk();

    [GeneratedRegex(@"\b(ExecuteSql\w*|FromSql\w*|SqlQuery\w*|CommandText|NpgsqlCommand|SqliteCommand|NpgsqlBatch|CreateCommand)\b|\.Sql\s*\(")]
    private static partial Regex RawSqlApi();

    [GeneratedRegex(@"\bSaveChanges(Async)?\s*\(\s*(true\b|false\b|acceptAllChangesOnSuccess\b)")]
    private static partial Regex SaveAcceptingAll();

    /// <summary>The same call on <c>base</c>: only a subclass of the context can make it.</summary>
    [GeneratedRegex(@"\bbase\s*\.\s*SaveChanges(Async)?\s*\(\s*(true\b|false\b|acceptAllChangesOnSuccess\b)")]
    private static partial Regex BaseSave();

    /// <summary>A part of <c>AppDbContext</c>, or a class derived from it.</summary>
    [GeneratedRegex(@"\bpartial\s+class\s+AppDbContext\b|\bclass\s+\w+[^{;]*?:\s*AppDbContext\b")]
    private static partial Regex DeclaresTheContext();

    /// <summary>Any save on <c>base</c>, whatever its arguments.</summary>
    [GeneratedRegex(@"\bbase\s*\.\s*SaveChanges(Async)?\s*\(")]
    private static partial Regex AnyBaseSave();

    // A raw, verbatim or regular string or a character literal (kept), or a line or block comment (blanked), the first that
    // starts at each place, left to right.
    [GeneratedRegex(@"""""""[\s\S]*?""""""|@""(?:""""|[^""])*""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])+'|(?<comment>//[^\n]*|/\*[\s\S]*?\*/)")]
    private static partial Regex CommentsAndStrings();

    /// <summary>The product's C# files under <paramref name="root"/>, relative to it: no tests, build output, agents' worktrees or migrations.</summary>
    internal static List<string> ProductFiles(string root)
    {
        // The same walk as Directory.EnumerateFiles(root, "*.cs", AllDirectories), except that it never enters an agent's worktree
        // (its files are never listed, and a worktree removed while the scan runs cannot break it), and that it also lists files
        // ending in .CS or another casing of .cs.
        var files = new FileSystemEnumerable<string>(root, (ref FileSystemEntry entry) => entry.ToFullPath(), EnumerationOptions)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                !entry.IsDirectory && entry.FileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase),
            // Nor enters build output, packages or git's own store, whose files are never scanned: a folder there that cannot be
            // read would otherwise fail the scan, and walking them is most of its time.
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                Relative(root, entry.ToFullPath()) + "/" is var folder
                && !IsAgentWorktree(folder) && !IsBuildOutput(folder) && entry.FileName is not ".git",
        };
        return files
            .Select(path => Relative(root, path))
            .Where(path => !IsBuildOutput(path) && !IsTestProject(path) && !path.StartsWith(Migrations, StringComparison.Ordinal))
            .ToList();
    }

    private static readonly EnumerationOptions EnumerationOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = 0, // hidden folders such as .claude and .github are scanned
        IgnoreInaccessible = false, // a folder the scan cannot read fails the test rather than going unchecked
    };

    // Judged on the path below the root, so a checkout that itself sits under a folder named bin or obj is still scanned.
    private static bool IsBuildOutput(string relative) =>
        relative.Split('/')[..^1].Any(folder => folder is "bin" or "obj" or "node_modules");

    // An agent's worktree (Claude Code's independent review) is a second copy of the repository.
    private static bool IsAgentWorktree(string relative) => relative.StartsWith(".claude/worktrees/", StringComparison.Ordinal);

    private static bool IsTestProject(string relative) =>
        relative.Split('/')[0] is var project
        && (project.EndsWith(".Tests", StringComparison.Ordinal) || project.EndsWith("IntegrationTests", StringComparison.Ordinal));

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    internal static string FindSolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Solution root not found.");
    }

    private sealed class NoTenant : ITenantProvider
    {
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetAgencyId() => Guid.Empty;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) => throw new NotSupportedException();
    }

    private sealed class NoDispatch : IDomainEventDispatcher
    {
        public Task DispatchAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
