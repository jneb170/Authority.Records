using System.Text.RegularExpressions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Tests.Interfaces;

/// <summary>
/// Roadmap 1G.0 PR 12a, D18: no way round the release decision. An outbound message is made by its builder alone, a builder takes a
/// decision, a decision is made by <see cref="InterfaceRelease.Decide"/> alone, and one file puts the three together. A second
/// message type adds its builder to <see cref="Builders"/>.
/// </summary>
public sealed partial class InterfaceReleaseGuardTests
{
    private const string Door = "InterfaceOutbound.cs";

    /// <summary>Each outbound message type about a record, its builder and the file it is in.</summary>
    private static readonly (InterfaceMessageType Type, string Call, string File)[] Builders =
    [
        (InterfaceMessageTypes.ArrestForBooking, "ArrestForBookingMessage.Build(", "ArrestForBookingMessage.cs"),
        (InterfaceMessageTypes.ArrestCancelled, "ArrestCancelledMessage.Build(", "ArrestCancelledMessage.cs"),
    ];

    [Fact]
    public void Every_message_type_sent_about_a_record_has_its_builder_here() =>
        Assert.Equal(
            InterfaceMessageTypes.All.Where(t => t.Direction == InterfaceDirection.Outbound && t.RecordKind is not null).Select(t => t.Key),
            Builders.Select(b => b.Type.Key));

    [Fact]
    public void A_builder_and_the_decision_are_called_in_one_place()
    {
        var files = Sources();
        foreach (var (_, call, _) in Builders)
            Assert.Equal([Door], files.Where(f => f.Code.Contains(call, StringComparison.Ordinal)).Select(f => f.Name));
        Assert.Equal([Door], files.Where(f => f.Code.Contains("InterfaceRelease.Decide(", StringComparison.Ordinal)).Select(f => f.Name));
    }

    [Fact]
    public void An_outbound_message_is_made_by_a_builder_and_by_nothing_else()
    {
        Assert.Equal(Builders.Select(b => b.File).Order(StringComparer.Ordinal),
            Sources().Where(f => f.Code.Contains("new InterfaceOutboundMessage(", StringComparison.Ordinal)).Select(f => f.Name).Order(StringComparer.Ordinal));
        // Nobody can write a decision by hand.
        Assert.Empty(typeof(InterfaceRelease).GetConstructors());
        Assert.All(typeof(InterfaceRelease).GetProperties(), p => Assert.Null(p.SetMethod));
    }

    /// <summary>What reads arrests in system mode answers its own two callers: its results are not for a user (the dry run says what may be shown).</summary>
    [Fact]
    public void The_reader_that_sees_every_arrest_is_called_by_the_one_door() =>
        Assert.Equal([Door], Sources().Where(f => f.Name != "ArrestForBookingReader.cs" && f.Code.Contains("ArrestForBookingReader.", StringComparison.Ordinal))
            .Select(f => f.Name));

    /// <summary>The product's own code, comments taken out.</summary>
    private static List<(string Name, string Code)> Sources()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        var root = dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        var files = new[] { "Modules.Records.Domain", "Modules.Records.Application", "Shared.Infrastructure", "Modules.Records.UI" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(path => (Path.GetFileName(path), Comments().Replace(File.ReadAllText(path), " ")))
            .ToList();
        Assert.True(files.Count > 1000, "The source files were not found.");
        return files;
    }

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();
}
