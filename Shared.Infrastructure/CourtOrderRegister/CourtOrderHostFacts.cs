using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>What <see cref="CourtOrderOptions"/> states of the host's copies. A number of days that cannot be one, and a blank line, count as not stated.</summary>
public sealed class CourtOrderHostFacts(IOptions<CourtOrderOptions> options) : ICourtOrderHostFacts
{
    /// <summary>A century: no host keeps a backup longer, and the certificate counts a date with it.</summary>
    private const int MostDays = 36_525;

    public int? BackupRetentionDays => options.Value.BackupRetentionDays is > 0 and <= MostDays and var days ? days : null;

    public IReadOnlyList<string> PreservedBackups => Stated(options.Value.PreservedBackups);

    public IReadOnlyList<string> OtherCopies => Stated(options.Value.OtherCopies);

    private static IReadOnlyList<string> Stated(IReadOnlyList<string> lines) =>
        [.. lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim())];
}
