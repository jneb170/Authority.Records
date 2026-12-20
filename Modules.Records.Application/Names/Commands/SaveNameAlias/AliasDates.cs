namespace Modules.Records.Application.Names.Commands.SaveNameAlias;

/// <summary>
/// The calendar dates a name was used (roadmap 1.13, D6), either unknown (null), sent together: a save that carries this
/// replaces both, one that carries none keeps the stored dates. The end is never before the start, and neither is after the
/// agency's today.
/// </summary>
public sealed record AliasDates(DateTime? FromDate, DateTime? ToDate);
