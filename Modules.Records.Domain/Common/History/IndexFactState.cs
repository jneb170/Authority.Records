namespace Modules.Records.Domain.Common.History;

/// <summary>
/// The moment the history of index records began (roadmap 1.29, D5): one row, written by the migration that made the store and never changed. A record
/// older than that may have held other values before, which nobody kept. A database that held no such record then has no row: the store was always there.
/// </summary>
public sealed class IndexFactState
{
    /// <summary>The one row's key.</summary>
    public const int OnlyId = 1;

    public int Id { get; private set; } = OnlyId;

    public DateTime BeganAtUtc { get; private set; }

    private IndexFactState() { } // EF Core materialization: only the migration makes one
}
