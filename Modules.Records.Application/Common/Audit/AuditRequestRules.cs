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

        IsQuery = NamespaceSegments(requestType).Contains("Queries");
    }

    /// <summary>The parts of a request's namespace: an Admin request lives under a <c>Queries</c> or <c>Commands</c> one.</summary>
    public static IReadOnlyList<string> NamespaceSegments(Type requestType) =>
        (requestType.Namespace ?? string.Empty).Split('.');

    public static AuditRequestRule For(Type requestType) => Rules.GetOrAdd(requestType, static t => new AuditRequestRule(t));

    public string RequestName { get; }

    /// <summary>False for a request without <see cref="AuditedAttribute"/>; the coverage test keeps it from shipping.</summary>
    public bool Declared { get; }

    public AuditKind Kind { get; }

    public string? Subject { get; }

    /// <summary>True for a request under a <c>Queries</c> namespace: how an <see cref="AuditKind.Admin"/> read is told from a write.</summary>
    public bool IsQuery { get; }

    /// <summary>True when the request only reads, so a failed audit write refuses it (D9).</summary>
    public bool IsRead => Kind switch
    {
        AuditKind.View or AuditKind.Search or AuditKind.List or AuditKind.Print or AuditKind.Export or AuditKind.AuditRead => true,
        AuditKind.Admin => IsQuery,
        AuditKind.Reference => true,
        _ => false,
    };

    /// <summary>True when the request's typed criteria are kept on its row.</summary>
    public bool KeepsCriteria => Kind is AuditKind.Search or AuditKind.List or AuditKind.AuditRead
        || (Kind == AuditKind.Admin && IsQuery);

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
                    return (all.Take(max).ToList(), all.Count);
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

    private static PropertyInfo? ItemsProperty(Type type) => Items.GetOrAdd(type, static t =>
    {
        var property = t.GetProperty("Items", BindingFlags.Public | BindingFlags.Instance);
        return property is not null && typeof(IEnumerable).IsAssignableFrom(property.PropertyType) && property.PropertyType != typeof(string)
            ? property
            : null;
    });

    /// <summary>The size of a file a print or export returned: a byte array, or a <c>Content</c> or <c>Bytes</c> property.</summary>
    public static long? ResponseBytes(object? response)
    {
        if (response is byte[] bytes)
            return bytes.Length;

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
