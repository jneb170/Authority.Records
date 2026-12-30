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

    /// <summary>
    /// The copies preserved for a security incident, which outlive <see cref="BackupRetentionDays"/> until the incident closes (amendment A3), each as the
    /// certificate names it to a court: what it is and the day it was made, never what is in it.
    /// </summary>
    public IReadOnlyList<string> PreservedBackups { get; set; } = [];

    /// <summary>
    /// Any other copy of the databases or files the host keeps outside its backups (amendment A3), each as the certificate says it: what it is and until when
    /// it stays. A host that has none lists that, for example "No other copy is kept"; an empty list says that the host has not stated it.
    /// </summary>
    public IReadOnlyList<string> OtherCopies { get; set; } = [];
}
