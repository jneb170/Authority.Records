namespace Modules.Records.Application.Abstractions;

/// <summary>
/// What the host states about the copies it keeps of the records (roadmap 1.20; specification 3.3, D27 and amendment A3): facts of the deployment, set
/// beside it and not by an agency, which the certificate of a court order lists as not cleared. Every one of them can be unstated, and is then printed so.
/// </summary>
public interface ICourtOrderHostFacts
{
    /// <summary>How many days a backup is kept; null where the host has not stated it.</summary>
    int? BackupRetentionDays { get; }

    /// <summary>The copies preserved for a security incident, each as it is named to a court.</summary>
    IReadOnlyList<string> PreservedBackups { get; }

    /// <summary>Any other copy the host keeps, each as it is named to a court; empty where the host has not stated whether there is one.</summary>
    IReadOnlyList<string> OtherCopies { get; }
}
