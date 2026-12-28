using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>What was wrong with one feature or line of a boundary file, which was left out of the version.</summary>
/// <param name="Number">The feature by its place in the file, counted from 1, or the line of the table as a spreadsheet numbers it.</param>
public sealed record AreaFileProblem(int Number, string Message);

/// <summary>What a boundary file held.</summary>
public sealed record AreaFileContent(
    IReadOnlyList<AreaContent> Areas, IReadOnlyList<AddressRangeContent> AddressRanges, IReadOnlyList<AreaFileProblem> Refused);

/// <summary>The most a boundary file may hold (roadmap 1.12, D16), so that one upload fills neither the request nor the database.</summary>
public static class AreaFileLimits
{
    public const int MaxMegabytes = 20;
    public const int MaxBytes = MaxMegabytes * 1024 * 1024;
    public const int MaxAreas = AreaLayerVersion.MaxAreas;
    public const int MaxVertices = 100_000;
    public const int MaxAddressRanges = 50_000;

    /// <summary>The most refusals an answer lists; the version says how many there were.</summary>
    public const int MaxProblemsListed = 200;

    /// <summary>A version whose nearest edge is farther than this from the map start the agency has set may be in the wrong place.</summary>
    public const double FarMeters = 100_000;
}

/// <summary>
/// A boundary file of which nothing was loaded (roadmap 1.12, D16): it is not such a file, it holds too much, or every feature or line of it was
/// refused. The message says nothing the file holds; <see cref="Problems"/>, for whoever sent it, may.
/// </summary>
public sealed class AreaImportRefusedException(string message, IReadOnlyList<AreaFileProblem>? problems = null)
    : DomainException(RefusedCode, message)
{
    public const string RefusedCode = "area.import-refused";

    /// <summary>At most <see cref="AreaFileLimits.MaxProblemsListed"/> of them.</summary>
    public IReadOnlyList<AreaFileProblem> Problems { get; } = [.. (problems ?? []).Take(AreaFileLimits.MaxProblemsListed)];
}
