namespace Modules.Records.Domain.DomainEvents;

// The media blotter and public statistics (roadmap 1.21, D40). Each is written as its change's audit row: the message names
// the output (its kind, and its date or its table and period), never a record or a person. Neither has a handler.

/// <summary>A media blotter or a statistics table was prepared for issue.</summary>
/// <param name="RowCount">The blotter's rows or the table's figures that will print.</param>
/// <param name="HeldCount">Held rows not yet decided (D39(c)).</param>
/// <param name="Decisions">The preparer's decisions about held rows recorded with it.</param>
public sealed record PublicOutputPreparedDomainEvent(
    Guid PreparedOutputId, string Kind, DateOnly? BlotterDate, string? Table, string? Period, DateOnly? PeriodStart,
    int RowCount, int HeldCount, int Decisions) : DomainEvent;

/// <summary>A prepared media blotter or statistics table was issued: it left the agency (D40).</summary>
/// <param name="Records">For a blotter, the records it holds; 0 for statistics.</param>
/// <param name="Cells">For statistics, the figures stored with it; 0 for a blotter.</param>
/// <param name="ReplacesId">The earlier issue it corrects, if any.</param>
public sealed record PublicOutputIssuedDomainEvent(
    Guid IssuedOutputId, string Kind, DateOnly? BlotterDate, string? Table, string? Period, DateOnly? PeriodStart,
    string OutputNumber, int Records, int Cells, Guid? ReplacesId) : DomainEvent;
