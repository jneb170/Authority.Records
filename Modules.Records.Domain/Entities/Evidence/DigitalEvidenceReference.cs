using System.Globalization;
using System.Text;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Evidence;

/// <summary>
/// A recording, a set of photographs or an extraction that another system holds, named on an incident's report (roadmap 1.11,
/// decision D22): the system, its own id for the file, what kind of event it shows, when it was captured and, for an export, its
/// SHA-256. Nothing of the file is stored here, and no address of it either: the link is built when the reference is read, from the
/// agency's template for that system (<see cref="Domain.Evidence.DigitalEvidenceLinks"/>), so a record cannot carry an address
/// someone typed. Added and withdrawn with a reason, never edited and never deleted: one recorded wrongly is withdrawn and
/// another added.
/// </summary>
public sealed class DigitalEvidenceReference : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int ExternalIdMaxLength = 100;
    public const int CodeMaxLength = 100;
    public const int Sha256Length = 64;
    public const int ReasonMinLength = 5;
    public const int ReasonMaxLength = 500;

    /// <summary>How many references one incident takes, withdrawn ones included: a technical bound on what each read of it lists.</summary>
    public const int MaxPerIncident = 500;

    /// <summary>How far ahead of the server's clock a camera's time may be before it counts as the future.</summary>
    public static readonly TimeSpan AllowedClockSkew = TimeSpan.FromMinutes(5);

    /// <summary>The earliest capture time taken: before it, the camera's clock was never set, or the year was mistyped.</summary>
    public static readonly DateTime EarliestCaptureUtc = new(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The incident whose report names the recording.</summary>
    public Guid IncidentId { get; private set; }

    /// <summary>The system that holds it, a value of the agency's <c>DigitalEvidenceSystem</c> picklist.</summary>
    public string SystemCode { get; private set; } = string.Empty;

    /// <summary>That system's id for it, as typed: it can hold anything, a person's name included, so no event repeats it, and an audit entry only among its values (roadmap 1.4).</summary>
    public string ExternalId { get; private set; } = string.Empty;

    /// <summary>What it shows, a value of the agency's <c>DigitalEvidenceCategory</c> picklist.</summary>
    public string CategoryCode { get; private set; } = string.Empty;

    public DateTime CapturedAtUtc { get; private set; }

    /// <summary>The SHA-256 of an exported copy, 64 lower-case hexadecimal digits; null when none was given.</summary>
    public string? Sha256 { get; private set; }

    public DateTime RecordedAtUtc { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    public DateTime? WithdrawnAtUtc { get; private set; }
    public Guid? WithdrawnByUserId { get; private set; }
    public string? WithdrawalReason { get; private set; }

    public bool IsWithdrawn => WithdrawnAtUtc is not null;

    private DigitalEvidenceReference() { } // EF Core materialization: must not raise events.

    /// <param name="systemCode">An active value of the agency's <c>DigitalEvidenceSystem</c> picklist (the handler checks).</param>
    /// <param name="categoryCode">An active value of the agency's <c>DigitalEvidenceCategory</c> picklist (the handler checks).</param>
    public static DigitalEvidenceReference Add(
        Guid jurisdictionId, Guid agencyId, Guid incidentId, string systemCode, string externalId, string categoryCode,
        DateTime capturedAtUtc, string? sha256, Guid byUserId, DateTime nowUtc)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty || incidentId == Guid.Empty)
            throw new ArgumentException("A digital evidence reference belongs to an agency's incident.");
        if (byUserId == Guid.Empty)
            throw new UnauthorizedAccessException("Sign in to add a digital evidence reference.");

        var id = externalId?.Trim() ?? string.Empty;
        if (ExternalIdProblem(id) is { } problem)
            throw new DomainException("digital-evidence.external-id", problem);
        var hash = string.IsNullOrWhiteSpace(sha256) ? null : sha256.Trim().ToLowerInvariant();
        if (hash is not null && !IsSha256(hash))
            throw new DomainException("digital-evidence.sha256", Sha256Problem);
        if (CapturedProblem(capturedAtUtc, nowUtc) is { } captured)
            throw new DomainException("digital-evidence.captured-at", captured);

        var reference = new DigitalEvidenceReference
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            IncidentId = incidentId,
            SystemCode = Code(systemCode, "digital-evidence.system", "Choose the system that holds it."),
            ExternalId = id,
            CategoryCode = Code(categoryCode, "digital-evidence.category", "Choose what it shows."),
            CapturedAtUtc = capturedAtUtc,
            Sha256 = hash,
            RecordedAtUtc = nowUtc,
            RecordedByUserId = byUserId,
        };
        reference.AddDomainEvent(new DigitalEvidenceReferenceChangedDomainEvent(
            reference.Id, jurisdictionId, agencyId, incidentId, DigitalEvidenceReferenceChanges.Added, reference.SystemCode, reference.CategoryCode));
        return reference;
    }

    /// <summary>Withdraws a reference recorded wrongly. The row is kept, with who withdrew it and why.</summary>
    public void Withdraw(string reason, Guid byUserId, DateTime nowUtc)
    {
        if (IsWithdrawn)
            throw new DomainException("digital-evidence.withdrawn", "This reference was already withdrawn.");
        if (byUserId == Guid.Empty)
            throw new UnauthorizedAccessException("Sign in to withdraw a digital evidence reference.");
        var trimmed = reason?.Trim() ?? string.Empty;
        if (ReasonProblem(trimmed) is { } problem)
            throw new DomainException("digital-evidence.reason", problem);

        WithdrawnAtUtc = nowUtc;
        WithdrawnByUserId = byUserId;
        WithdrawalReason = trimmed;
        AddDomainEvent(new DigitalEvidenceReferenceChangedDomainEvent(
            Id, JurisdictionId, AgencyId, IncidentId, DigitalEvidenceReferenceChanges.Withdrawn, SystemCode, CategoryCode));
    }

    // The rules a validator asks too, so a refusal lands on its field.

    /// <summary>What is wrong with a trimmed id, or null: a letter or digit in it, so that it is never "." or "..".</summary>
    public static string? ExternalIdProblem(string trimmed) => trimmed switch
    {
        "" => "Give the id the system shows for it.",
        { Length: > ExternalIdMaxLength } => $"The id cannot be longer than {ExternalIdMaxLength} characters.",
        _ when Attachment.HasControlCharacter(trimmed, multiLine: false) || trimmed.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) is UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned) =>
            "The id cannot hold tabs, line breaks, control characters, text-direction marks or invisible characters.",
        _ when !trimmed.Any(char.IsLetterOrDigit) => "Give the id the system shows for it: it has a letter or a digit.",
        _ => null,
    };

    public const string Sha256Problem = "A SHA-256 is 64 hexadecimal digits (0 to 9, a to f).";

    public static bool IsSha256(string trimmed) => trimmed.Length == Sha256Length && trimmed.All(char.IsAsciiHexDigit);

    public static string? CapturedProblem(DateTime capturedAtUtc, DateTime nowUtc) =>
        capturedAtUtc > nowUtc + AllowedClockSkew ? "It cannot have been captured in the future."
        : capturedAtUtc < EarliestCaptureUtc ? "Check the year it was captured."
        : null;

    public static string? ReasonProblem(string trimmed) => trimmed switch
    {
        { Length: < ReasonMinLength } => $"Say why the reference is withdrawn, in at least {ReasonMinLength} characters.",
        { Length: > ReasonMaxLength } => $"The reason cannot be longer than {ReasonMaxLength} characters.",
        _ when Attachment.HasControlCharacter(trimmed, multiLine: true) => "The reason cannot hold control characters or text-direction marks.",
        _ => null,
    };

    private static string Code(string? code, string errorCode, string message)
    {
        var trimmed = code?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > CodeMaxLength ? throw new DomainException(errorCode, message) : trimmed;
    }
}
