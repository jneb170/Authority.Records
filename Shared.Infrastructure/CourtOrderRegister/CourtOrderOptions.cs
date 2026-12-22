namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>What the host says about court orders (roadmap 1.20, D27 and D29).</summary>
public sealed class CourtOrderOptions
{
    public const string SectionName = "CourtOrders";

    /// <summary>
    /// The directory of the carried-out journal's files. It belongs on a volume of its own, readable only by the service's own
    /// account and backed up apart from the databases: with an old backup beside it, it shows which of that backup's records
    /// were later expunged. A relative path is under the content root; the default is <c>App_Data/court-order-journal</c>.
    /// </summary>
    public string? JournalPath { get; set; }

    /// <summary>How many days a backup is kept, for the certificate (D27). Unset: the certificate says the host has not stated it.</summary>
    public int? BackupRetentionDays { get; set; }
}
