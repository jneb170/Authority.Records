using System.Reflection;
using System.Text.RegularExpressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.StartReport;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// One transaction shared by the commands of a request (roadmap 4.13, entry by type, E20) is opened by the handler that saves a
/// whole new report and by nothing else. While it is open every command and check of the scope runs on one context, nothing is
/// delivered, and a read on any other connection waits or fails, so a second user of it needs the same care and its own review.
/// Checked twice: by reflection, which sees what each type takes, keeps and calls through a lambda or an async method; and in the
/// sources, which see one taken from a service provider and used at once.
/// </summary>
public sealed partial class SharedSaveAccessTests
{
    /// <summary>The files that may name the shared save, and why.</summary>
    private static readonly Dictionary<string, string> Files = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Abstractions/ISharedSaveScope.cs"] = "Declares it.",
        ["Modules.Records.Application/Incidents/Commands/StartReport/StartReportHandler.cs"] = "The one opener: a whole new report, all of it or none.",
        ["Modules.Records.Application/Incidents/Commands/StartReport/StartReportHandler.Parts.cs"] = "The other half of the same handler: it saves the report's property, vehicles and state answers inside the save the first half opened.",
        ["Shared.Infrastructure/Persistence/SharedSaveScope.cs"] = "Holds it.",
        ["Shared.Infrastructure/Persistence/AppDbContext.cs"] = "A save on it keeps its events for after the commit.",
        ["Shared.Infrastructure/DependencyInjection.cs"] = "Hands its context out while one is open.",
        ["Modules.Records.UI/Api/RecordsApi.cs"] = "Says that only a person's API request may open one.",
    };

    [Fact]
    public void Only_the_handler_that_starts_a_report_takes_the_shared_save()
    {
        var takers = typeof(ISharedSaveScope).Assembly.GetTypes().Concat(typeof(Program).Assembly.GetTypes())
            .Where(t => t != typeof(ISharedSaveScope) && t != typeof(ISharedSave) && Takes(t))
            .Select(Outermost).Distinct().ToList();

        Assert.Equal([typeof(StartReportHandler)], takers);
    }

    [Fact]
    public void Only_the_listed_files_name_the_shared_save_and_one_opens_it()
    {
        var sources = SettingsTableAccessTests.Sources().ToList();
        var naming = sources.Where(f => SharedSaveName().IsMatch(f.Code)).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);

        var offenders = naming.Where(p => !Files.ContainsKey(p)).Order(StringComparer.Ordinal).ToList();
        Assert.True(offenders.Count == 0,
            "These files name the transaction that the commands of one request share (roadmap 4.13, entry by type, E20). Only the save of a whole "
            + "new report opens one. A handler that needs several records saved together adds them on its own context and saves once:\n"
            + string.Join("\n", offenders));
        var stale = Files.Keys.Where(p => !naming.Contains(p)).Order(StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0, "These files are listed but no longer need it. Take them off the list:\n" + string.Join("\n", stale));

        // Of those, one takes it to open it, and it opens it once.
        var opener = Assert.Single(sources, f => f.Path.EndsWith("StartReport/StartReportHandler.cs", StringComparison.Ordinal));
        Assert.Single(Open().Matches(opener.Code));
    }

    [Theory]
    [InlineData("public sealed class MergeHandler(ISharedSaveScope shared)", true)]
    [InlineData("        await using var save = await services.GetRequiredService<ISharedSaveScope>().OpenAsync(ct);", true)]
    [InlineData("    private async Task SaveAsync(ISharedSave save)", true)]
    [InlineData("        var scope = services.GetRequiredService<SharedSaveScope>();", true)]
    [InlineData("        var saved = await shared.SaveAsync(ct);", false)]
    public void The_scan_finds_the_shared_save_and_nothing_else(string line, bool found) => Assert.Equal(found, SharedSaveName().IsMatch(line));

    /// <summary>In a constructor, a field (an async method's and a lambda's locals are fields of a type the compiler makes), a property or a method.</summary>
    private static bool Takes(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        return type.GetConstructors(all).SelectMany(c => c.GetParameters()).Any(p => IsShared(p.ParameterType))
               || type.GetFields(all).Any(f => IsShared(f.FieldType))
               || type.GetMethods(all).Any(m => IsShared(m.ReturnType) || m.GetParameters().Any(p => IsShared(p.ParameterType)));
    }

    private static bool IsShared(Type type) =>
        type == typeof(ISharedSaveScope) || type == typeof(ISharedSave)
        || (type.IsGenericType && type.GetGenericArguments().Any(IsShared))
        || (type.HasElementType && IsShared(type.GetElementType()!));

    private static Type Outermost(Type type) => type.DeclaringType is { } outer ? Outermost(outer) : type;

    [GeneratedRegex(@"\b(ISharedSave(Scope|Gate)?|(Add)?SharedSaveScope)\b")]
    private static partial Regex SharedSaveName();

    [GeneratedRegex(@"\bshared\.OpenAsync\(")]
    private static partial Regex Open();
}
