namespace Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;

/// <summary>
/// One row of the Texas DPS offense code list (Appendix K), exactly as published.
/// <see cref="LevelDegree"/> is the raw "L/D" value (FX, F1, F2, F3, FS, F*, MA, MB, MC, M*).
/// </summary>
public sealed record DpsOffenseCodeRow(
    int RowNumber,
    string Code,
    string Literal,
    string Citation,
    string Statute,
    string LevelDegree);

/// <summary>The parsed DPS offense code workbook.</summary>
public sealed record DpsOffenseCodeFile(int Version, IReadOnlyList<DpsOffenseCodeRow> Rows);

/// <summary>Raised when a file is not a DPS offense code workbook or contains rows that cannot be read.</summary>
public sealed class DpsOffenseCodeFileException : Exception
{
    public IReadOnlyList<string> Problems { get; }

    public DpsOffenseCodeFileException(string message, IReadOnlyList<string>? problems = null)
        : base(problems is { Count: > 0 } ? $"{message} {string.Join(" ", problems.Take(10))}{(problems.Count > 10 ? $" (and {problems.Count - 10} more)" : "")}" : message)
    {
        Problems = problems ?? [];
    }
}

/// <summary>
/// Reads the DPS offense code spreadsheet (<c>vNNoffensecodes.xls</c>). Implemented in infrastructure,
/// which owns the spreadsheet library.
/// </summary>
public interface IDpsOffenseCodeFileReader
{
    /// <exception cref="DpsOffenseCodeFileException">The file is not a readable DPS offense code workbook.</exception>
    DpsOffenseCodeFile Read(Stream content);
}

/// <summary>
/// Effective dates of DPS list versions as published on the DPS "Appendix K - Offense Codes" page
/// (read 2026-11-22). The workbook itself does not carry its effective date. A version missing here
/// must be imported with an explicit effective date.
/// </summary>
public static class DpsOffenseCodeListVersions
{
    public static readonly IReadOnlyDictionary<int, DateOnly> EffectiveDates = new Dictionary<int, DateOnly>
    {
        [19] = new(2023, 9, 1),
        [20] = new(2025, 9, 1),
    };

    public static DateOnly? KnownEffectiveDate(int version) =>
        EffectiveDates.TryGetValue(version, out var date) ? date : null;
}
