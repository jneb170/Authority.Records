namespace Modules.Records.Domain.Common.History;

/// <summary>
/// A value that a report, or somebody by hand, gives for a day of its own (roadmap 1.29): the record need not show it, so the save can't tell from what
/// changed, and the record's method says it (<see cref="IndexFactOriginsSaid"/>).
/// </summary>
/// <param name="FactId">The fact that holds it.</param>
/// <param name="Property">The property of the record.</param>
/// <param name="Value">As a fact writes it.</param>
/// <param name="Day">The day it was true.</param>
/// <param name="Source">The report that says so; null where somebody typed it from none.</param>
/// <param name="IsShown">The record shows it from now on.</param>
/// <param name="InEffect">What the history said for that day before; null where it said nothing.</param>
public sealed record IndexFactGiven(Guid FactId, string Property, string Value, DateOnly Day, SourceReport? Source, bool IsShown, string? InEffect);
