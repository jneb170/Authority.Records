using System.Text.RegularExpressions;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Tests.Lookups;

/// <summary>
/// Roadmap 1G.1 PR 18a, D5: only a person asks the state's system. One handler has an ask carried, one class gives it to a connector, and nothing else in the product can reach
/// either: no worker, no route of its own and no other system's key.
/// </summary>
public sealed partial class LookupGuardTests
{
    [Fact]
    public void One_class_asks_a_connector_and_one_handler_has_it_do_so()
    {
        var files = Sources();
        // The other one asks our own records, for a court order.
        Assert.Equal(["CourtOrderRemoval.Identity.cs", "LookupDesk.cs"], Naming(files, ".AskAsync("));
        Assert.DoesNotContain("IInterfaceAsker", files.Single(f => f.Name == "CourtOrderRemoval.Identity.cs").Code, StringComparison.Ordinal);
        Assert.Equal(["RunLookup.cs"], Naming(files, "desk.Carry("));
        Assert.Equal(["DependencyInjection.cs", "LookupDesk.cs", "RunLookup.cs"], Naming(files, "ILookupDesk"));
        Assert.Equal(["RunLookup.cs"], Naming(files, "new LookupAsk("));
    }

    [Fact]
    public void An_ask_is_made_of_a_request_and_never_of_a_row()
    {
        var files = Sources();
        // What was asked is opened in one place, which decides first what the reader may be told (D18, D32).
        Assert.Equal(["LookupLogReading.cs"], Naming(files, "LookupAskedText.From("));
        Assert.DoesNotContain("RevealAsync", files.Single(f => f.Name == "LookupDesk.cs").Code, StringComparison.Ordinal);
        Assert.DoesNotContain("RevealAsync", files.Single(f => f.Name == "LookupSweeper.cs").Code, StringComparison.Ordinal);
        Assert.DoesNotContain("AskAsync", files.Single(f => f.Name == "LookupSweeper.cs").Code, StringComparison.Ordinal);
    }

    [Fact]
    public void No_answer_is_logged_or_kept_where_the_code_writes()
    {
        var files = Sources();
        foreach (var name in new[] { "LookupDesk.cs", "LookupSweeper.cs", "RunLookup.cs", "GetLookup.cs" })
        {
            var code = files.Single(f => f.Name == name).Code;
            // An exception goes into a log line by its type: its message may quote what was asked.
            Assert.DoesNotMatch(LogsAnException(), code);
        }
    }

    /// <summary>Each kind of record a lookup may be run for is found only among those the person may see: one that came without that would say that a hidden record is there.</summary>
    [Fact]
    public void Every_kind_of_record_that_is_a_reason_is_looked_for_as_its_own_page_does()
    {
        var code = Sources().Single(f => f.Name == "LookupReasonRecords.cs").Code;
        var arms = code.Split('\n').Where(l => l.Contains(" => db.", StringComparison.Ordinal)).ToList();
        Assert.Equal(LookupReasonRecords.Types.Count, arms.Count);
        Assert.All(arms, a => Assert.Contains(".WhereVisibleTo(access", a, StringComparison.Ordinal));
        Assert.All(arms, a => Assert.DoesNotContain("IgnoreQueryFilters", a, StringComparison.Ordinal));
    }

    /// <summary>A person's own act in this module needs the permission; a request that needs none, or another system's, would be a way round it.</summary>
    [Fact]
    public void Every_request_of_the_module_needs_one_of_its_permissions()
    {
        var requests = typeof(RunLookupCommand).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false, Namespace: "Modules.Records.Application.Lookups" } && typeof(IBaseRequest).IsAssignableFrom(t)).ToList();
        Assert.True(requests.Count >= 15);
        // A record's own lookups are for whoever sees the record: its handler asks whether they do, and whether the agency uses the module.
        Assert.All(requests, r => Assert.Contains(r.GetCustomAttributes(typeof(RequiresPermissionAttribute), false).Cast<RequiresPermissionAttribute>(),
            a => a.Permission.StartsWith("lookup.", StringComparison.Ordinal) || r == typeof(NameInterfaceDeviceCommand) && a.Permission == Permissions.InterfaceConfigure
                || r == typeof(GetRecordLookupsQuery) && a.Permission == Permissions.RecordsRead));
    }

    /// <summary>A record prints its properties unless it says otherwise, and one that holds what is typed, answered or the state's ID must not, wherever it lands.</summary>
    [Fact]
    public void Nothing_that_holds_what_is_asked_answered_or_the_states_ID_prints_it()
    {
        string[] secret = ["StateUserId", "Asked", "Operator", "Text", "Value", "Fields", "Reason", "RunForName", "StateReason"];
        var telling = new[] { typeof(RunLookupCommand).Assembly, typeof(Lookup).Assembly }.SelectMany(a => a.GetTypes())
            .Where(t => t.Namespace is "Modules.Records.Application.Lookups" or "Modules.Records.Domain.Entities.Lookups" && t.GetMethod("<Clone>$") is not null
                && t.GetProperties().Any(p => p.PropertyType != typeof(bool) && !p.PropertyType.IsEnum && !IsList(p.PropertyType) && secret.Contains(p.Name))
                && t.GetMethod(nameof(ToString), Type.EmptyTypes)!.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false))
            .Select(t => t.Name).Order(StringComparer.Ordinal).ToList();
        // One's own operator record inside the form's set-up prints itself, in its own words.
        Assert.Equal(["LookupSetupDto"], telling);

        // A list prints its type and nothing in it.
        static bool IsList(Type type) => type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);
    }

    private static List<string> Naming(List<(string Name, string Code)> files, string text) =>
        files.Where(f => f.Code.Contains(text, StringComparison.Ordinal)).Select(f => f.Name).Order(StringComparer.Ordinal).ToList();

    /// <summary>The product's own code, comments taken out.</summary>
    private static List<(string Name, string Code)> Sources()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return new[] { "Modules.Records.Application", "Shared.Infrastructure", "Modules.Records.UI", "Modules.Records.Domain" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(dir.FullName, p), "*.cs", SearchOption.AllDirectories))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !p.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(p => (Path.GetFileName(p), Comments().Replace(File.ReadAllText(p), string.Empty))).ToList();
    }

    [GeneratedRegex(@"//[^\n]*")]
    private static partial Regex Comments();

    [GeneratedRegex(@"Log(Error|Warning|Critical|Information)\(\s*(exception|ex)\b")]
    private static partial Regex LogsAnException();
}
