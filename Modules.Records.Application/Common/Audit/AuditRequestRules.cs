using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// What <c>AuditBehavior</c> needs to know about a request type, read once from its <see cref="AuditedAttribute"/>:
/// its kind, whether it only reads, and how to find its records (roadmap 1.4).
/// </summary>
public sealed class AuditRequestRule
{
    private static readonly ConcurrentDictionary<Type, AuditRequestRule> Rules = new();

    private readonly PropertyInfo? _subjectKey;

    private AuditRequestRule(Type requestType)
    {
        RequestName = requestType.Name;
        var attribute = requestType.GetCustomAttribute<AuditedAttribute>(inherit: false);
        Declared = attribute is not null;
        Kind = attribute?.Kind ?? AuditKind.View;
        Subject = attribute?.Subject;
        if (attribute?.SubjectKey is { } key)
            _subjectKey = requestType.GetProperty(key, BindingFlags.Public | BindingFlags.Instance);

        IsQuery = ReadsOnly(requestType);
        OpensRecord = Kind is AuditKind.Print or AuditKind.Export || (Kind == AuditKind.View && attribute?.OpensRecord == true);
        IsCommand = NamespaceSegments(requestType).Contains("Commands") || requestType.Name.EndsWith("Command", StringComparison.Ordinal);
    }

    /// <summary>The parts of a request's namespace: an Admin request lives under a <c>Queries</c> or <c>Commands</c> one.</summary>
    public static IReadOnlyList<string> NamespaceSegments(Type requestType) =>
        (requestType.Namespace ?? string.Empty).Split('.');

    /// <summary>
    /// True for a request under a <c>Queries</c> namespace, or, under neither a <c>Queries</c> nor a <c>Commands</c>
    /// one (a feature folder such as <c>Configurations.Transfer</c>), for one whose name ends in <c>Query</c>.
    /// </summary>
    public static bool ReadsOnly(Type requestType)
    {
        var segments = NamespaceSegments(requestType);
        if (segments.Contains("Queries"))
            return true;
        if (segments.Contains("Commands"))
            return false;
        return requestType.Name.EndsWith("Query", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether the request's namespace says it is a query or a command (exactly one of <c>Queries</c> and
    /// <c>Commands</c>), or, under neither, its name does (it ends in <c>Query</c> or in <c>Command</c>).
    /// </summary>
    public static bool HasDirection(Type requestType)
    {
        var segments = NamespaceSegments(requestType);
        var queries = segments.Contains("Queries");
        var commands = segments.Contains("Commands");
        if (queries || commands)
            return queries ^ commands;
        return requestType.Name.EndsWith("Query", StringComparison.Ordinal)
            ^ requestType.Name.EndsWith("Command", StringComparison.Ordinal);
    }

    public static AuditRequestRule For(Type requestType) => Rules.GetOrAdd(requestType, static t => new AuditRequestRule(t));

    public string RequestName { get; }

    /// <summary>False for a request without <see cref="AuditedAttribute"/>; the coverage test keeps it from shipping.</summary>
    public bool Declared { get; }

    public AuditKind Kind { get; }

    public string? Subject { get; }

    /// <summary>
    /// True for a request that opens records as a whole: a view marked <see cref="AuditedAttribute.OpensRecord"/>, a print
    /// or an export. Its opens of restricted records, and its refused attempts at them, get rows of their own (1.3, D22).
    /// </summary>
    public bool OpensRecord { get; }

    /// <summary>
    /// True for a query (<see cref="ReadsOnly"/>): how an <see cref="AuditKind.Admin"/> or <see cref="AuditKind.Report"/>
    /// read is told from a write.
    /// </summary>
    public bool IsQuery { get; }

    /// <summary>
    /// True for a request that stores something, under a <c>Commands</c> namespace or named so (a media blotter prepared and
    /// stored, audited as a List, 1.21 D40): each is recorded, never coalesced.
    /// </summary>
    public bool IsCommand { get; }

    /// <summary>True when the request only reads, so a failed audit write refuses it (D9).</summary>
    public bool IsRead => Kind switch
    {
        AuditKind.View or AuditKind.Search or AuditKind.List or AuditKind.Print or AuditKind.Export => true,
        // A run is a read; a command audited as a Report (a public statistics table prepared and stored, 1.21 D40) has saved
        // its change by the time its row is written, so a failed row cannot refuse it. So has a command that changes the audit
        // log's own settings (SetAuditSettingsCommand, roadmap 1.4 D10): its change rows are committed with it.
        AuditKind.Admin or AuditKind.Report or AuditKind.AuditRead => IsQuery,
        AuditKind.Reference => true,
        _ => false,
    };

    /// <summary>
    /// True when the request's typed criteria are kept on its row. A report keeps its parameters, precisely enough to run
    /// it again (1.21, D30).
    /// </summary>
    public bool KeepsCriteria => Kind is AuditKind.Search or AuditKind.List or AuditKind.AuditRead or AuditKind.Report
        || (Kind == AuditKind.Admin && IsQuery);

    /// <summary>
    /// What a <see cref="AuditKind.Report"/> response says about its run (D30); null for any other response. It throws
    /// what the response throws: <c>AuditBehavior</c> catches it, so the row is still written.
    /// </summary>
    public static AuditReportSummary? ReportSummary(object? response) =>
        response is IAuditReportSummary report ? report.GetAuditReportSummary() : null;

    /// <summary>The records the request names: its subject key, or what it says it is about.</summary>
    public IReadOnlyList<AuditSubject> RequestSubjects(object request)
    {
        if (request is IAuditSubjectSource source)
            return source.GetAuditSubjects().ToList();

        if (Subject is null || _subjectKey is null)
            return [];

        return _subjectKey.GetValue(request) switch
        {
            Guid id when id != Guid.Empty => [AuditSubject.ById(Subject, id)],
            long number => [AuditSubject.ByNumber(Subject, number)],
            int number => [AuditSubject.ByNumber(Subject, number)],
            _ => [],
        };
    }

    /// <summary>The records a response returned or exported, at most <paramref name="max"/>, and how many it returned.</summary>
    /// <param name="itemsToo">Also read items that implement <see cref="IAuditSubject"/>; false for a view.</param>
    public static (IReadOnlyList<AuditSubject> Subjects, int? Count) ResponseSubjects(object? response, int max, bool itemsToo = true)
    {
        switch (response)
        {
            case null:
                return ([], null);
            case IAuditSubjects named:
                {
                    var all = named.GetAuditSubjects().ToList();
                    return (all.Take(max).ToList(), named.SaysHowMany() ? all.Count : null);
                }
            case string:
            case byte[]:
                // Text and file content are not records.
                return ([], null);
            case IEnumerable sequence:
                return itemsToo ? FromItems(sequence, max) : ([], Count(sequence));
        }

        if (ItemsProperty(response.GetType()) is { } items && items.GetValue(response) is IEnumerable itemSequence)
            return itemsToo ? FromItems(itemSequence, max) : ([], Count(itemSequence));

        return ([], null);
    }

    private static int Count(IEnumerable sequence) => sequence is ICollection collection ? collection.Count : sequence.Cast<object?>().Count();

    private static (IReadOnlyList<AuditSubject>, int?) FromItems(IEnumerable sequence, int max)
    {
        var subjects = new List<AuditSubject>();
        var count = 0;
        foreach (var item in sequence)
        {
            count++;
            if (subjects.Count < max && item is IAuditSubject subject)
                subjects.Add(subject.GetAuditSubject());
        }
        return (subjects, count);
    }

    private static readonly ConcurrentDictionary<Type, PropertyInfo?> Items = new();

    /// <summary>The public <c>Items</c> sequence of <paramref name="type"/> (a page of a list), or null.</summary>
    internal static PropertyInfo? ItemsProperty(Type type) => Items.GetOrAdd(type, static t =>
    {
        var property = t.GetProperty("Items", BindingFlags.Public | BindingFlags.Instance);
        return property is not null && typeof(IEnumerable).IsAssignableFrom(property.PropertyType) && property.PropertyType != typeof(string)
            ? property
            : null;
    });

    /// <summary>
    /// The size of a file a print or export returned: a byte array, or a <c>Content</c> or <c>Bytes</c> property; or a stored
    /// file handed out as a stream (roadmap 1.8), its recorded size; or a filing packet with its files, the ZIP's.
    /// </summary>
    public static long? ResponseBytes(object? response)
    {
        if (response is byte[] bytes)
            return bytes.Length;

        if (response is Attachments.AttachmentContent file)
            return file.Length;

        if (response is Cases.Commands.ExportFilingPacketBundle.FilingPacketBundle bundle)
            return bundle.Length;

        if (response is null)
            return null;

        foreach (var name in new[] { "Content", "Bytes", "Pdf" })
        {
            if (response.GetType().GetProperty(name)?.GetValue(response) is byte[] content)
                return content.Length;
        }

        return null;
    }
}
