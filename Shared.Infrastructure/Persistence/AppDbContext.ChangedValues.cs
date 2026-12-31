using Microsoft.Extensions.Logging;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Audit.Values;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// The old and new values of what a save changes, kept on the change rows it writes (the 1.4 specification, "Old and new values"). In a file of their own, so
/// adding them moved few lines of <c>AppDbContext.cs</c> that other documents cite.
/// </summary>
public partial class AppDbContext
{
    /// <summary>
    /// What this context saves is a court order being carried out, lifted or ended: it takes values away or puts them back, and the order's own entries say
    /// what was done, so none is kept (3.3, "Old and new values in the trail").
    /// </summary>
    internal bool KeepsNoValues { get; set; }

    private void KeepValues(IReadOnlyList<(IDomainEvent Event, AuditLogReadModel Row)> entries)
    {
        if (KeepsNoValues)
            return;
        var changes = RecordValueCapture.Of(ChangeTracker, _identifierTokenizer ?? AuditLogEntryFactory.NoKey);
        var without = RecordValueCapture.Keep(changes, entries);
        // Whatever a person can change writes an entry in the same save. One that does not is a gap in the trail, and is said by its kind alone.
        if (without.Count > 0)
            _logger.LogWarning(
                "{Count} changed rows were saved with no entry of the audit log to keep their old and new values on: {Kinds}.",
                without.Count, string.Join(", ", without.Select(c => c.Kind).Distinct().Order(StringComparer.Ordinal)));
    }
}
