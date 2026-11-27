using System.Collections.Concurrent;
using Modules.Records.Application.Abstractions.Audit;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// An <see cref="IAuditWriter"/> that keeps what it is given, for tests of what is recorded outside MediatR (sign-ins,
/// account changes), and that can be told to fail, for tests of what happens when the audit log cannot be written.
/// </summary>
public sealed class CapturingAuditWriter : IAuditWriter
{
    private readonly ConcurrentQueue<AuditAccessEntry> _entries = new();

    /// <summary>When set and it returns an exception for an entry, the write throws it and keeps nothing.</summary>
    public Func<AuditAccessEntry, Exception?>? Fail { get; set; }

    public IReadOnlyList<AuditAccessEntry> Entries => [.. _entries];

    public void Clear() => _entries.Clear();

    public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
    {
        if (Fail?.Invoke(entry) is { } exception)
            throw exception;
        _entries.Enqueue(entry);
        return Task.CompletedTask;
    }
}
