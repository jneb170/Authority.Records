using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// Details someone entered for a person that were not written to the person's name record,
/// held for a person who can edit that record to copy in or dismiss. Today the only source is
/// automatic linking (master indices specification, section 11): a new entry whose FBI number
/// matched an existing person opened that record instead of creating one, and the entered
/// values the record did not hold are kept here rather than lost.
/// <para>
/// The record itself is never changed from here. Copying goes through the name's normal edit,
/// under its lock and with its history; the proposal only records that it was applied or
/// dismissed. Like the name, it is shared by every agency in the jurisdiction. The values can
/// include identifiers, so they stay in this row: events and audit entries carry field names
/// only.
/// </para>
/// </summary>
public sealed class NameProposedUpdate : AggregateRoot, IMultiTenant
{
    public const int FieldNamesMaxLength = 1000;

    public Guid JurisdictionId { get; private set; }
    public Guid NameId { get; private set; }

    /// <summary>The agency of the person whose entry produced the proposal.</summary>
    public Guid ProposedByAgencyId { get; private set; }
    public Guid? ProposedByUserId { get; private set; }
    public DateTime ProposedAtUtc { get; private set; }

    /// <summary>See <see cref="NameProposedUpdateSources"/>.</summary>
    public string Source { get; private set; } = NameProposedUpdateSources.AutoLink;

    /// <summary>See <see cref="NameProposedUpdateStatuses"/>.</summary>
    public string Status { get; private set; } = NameProposedUpdateStatuses.Pending;

    /// <summary>The display names of the proposed fields, in form order, separated by "|".</summary>
    public string FieldNames { get; private set; } = string.Empty;

    /// <summary>The proposed values; a field that is not proposed is null.</summary>
    public NameProposedValues Values { get; private set; } = new();

    public Guid? ResolvedByUserId { get; private set; }
    public DateTime? ResolvedAtUtc { get; private set; }

    private NameProposedUpdate()
    {
    }

    public IReadOnlyList<string> Fields =>
        FieldNames.Length == 0 ? [] : FieldNames.Split('|');

    /// <summary>Details from an entry that automatic linking sent to an existing person.</summary>
    public static NameProposedUpdate FromAutoLink(
        Guid jurisdictionId,
        Guid nameId,
        Guid agencyId,
        Guid? userId,
        IReadOnlyList<string> fields,
        NameProposedValues values,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(values);
        if (jurisdictionId == Guid.Empty || nameId == Guid.Empty)
            throw new DomainException("proposal.name", "A proposed update needs a jurisdiction and a name.");
        if (fields.Count == 0)
            throw new DomainException("proposal.empty", "A proposed update needs at least one field.");
        if (fields.Any(f => string.IsNullOrWhiteSpace(f) || f.Contains('|')))
            throw new DomainException("proposal.field", "Proposed field names cannot be blank or contain '|'.");

        var fieldNames = string.Join('|', fields);
        if (fieldNames.Length > FieldNamesMaxLength)
            throw new DomainException("proposal.fields", "Too many proposed fields.");

        var proposal = new NameProposedUpdate
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            NameId = nameId,
            ProposedByAgencyId = agencyId,
            ProposedByUserId = userId,
            ProposedAtUtc = nowUtc,
            Source = NameProposedUpdateSources.AutoLink,
            Status = NameProposedUpdateStatuses.Pending,
            FieldNames = fieldNames,
            Values = values,
        };
        proposal.AddDomainEvent(new NameUpdateProposedDomainEvent(
            proposal.Id, jurisdictionId, nameId, proposal.Source, [.. fields]));
        return proposal;
    }

    /// <summary>Someone copied the details into the name record and saved it.</summary>
    public void MarkApplied(Guid userId, DateTime nowUtc) =>
        Resolve(NameProposedUpdateStatuses.Applied, userId, nowUtc);

    /// <summary>Someone decided the details should not be added.</summary>
    public void Dismiss(Guid userId, DateTime nowUtc) =>
        Resolve(NameProposedUpdateStatuses.Dismissed, userId, nowUtc);

    public override void SoftDelete(Guid userId) =>
        throw new DomainException("proposal.delete", "Proposed updates are applied or dismissed, not deleted.");

    private void Resolve(string status, Guid userId, DateTime nowUtc)
    {
        if (Status != NameProposedUpdateStatuses.Pending)
            throw new DomainException("proposal.resolved", "This proposed update has already been applied or dismissed.");

        Status = status;
        ResolvedByUserId = userId;
        ResolvedAtUtc = nowUtc;
        AddDomainEvent(new NameProposedUpdateResolvedDomainEvent(Id, JurisdictionId, NameId, status, userId));
    }
}

/// <summary>
/// Values proposed for a person's name record, each null unless proposed. The same fields as
/// name entry, less those that identify the record (type, surname, FBI number).
/// </summary>
public sealed record NameProposedValues
{
    public string? FirstName { get; init; }
    public string? MiddleName { get; init; }
    public Guid? SuffixId { get; init; }
    public Guid? SexId { get; init; }
    public Guid? RaceId { get; init; }
    public Guid? EthnicityId { get; init; }
    public DateTime? DateOfBirth { get; init; }
    public string? PlaceOfBirth { get; init; }
    public int? HeightInches { get; init; }
    public int? WeightLbs { get; init; }
    public Guid? HairColorId { get; init; }
    public Guid? EyeColorId { get; init; }
    public Guid? SkinToneId { get; init; }
    public string? DriversLicenseNumber { get; init; }
    public Guid? DriversLicenseStateId { get; init; }
    public string? SocialSecurityNumber { get; init; }
    public string? LocalNumber { get; init; }
    public string? PrimaryPhone { get; init; }
    public string? PrimaryPhoneExtension { get; init; }
    public string? WorkPhone { get; init; }
    public string? WorkPhoneExtension { get; init; }
    public string? OtherPhone { get; init; }
    public string? OtherPhoneExtension { get; init; }
    public DateTime? DeceasedDate { get; init; }
    public bool? IsCitizen { get; init; }
    public string? FingerprintClassification { get; init; }
    public string? ModusOperandi { get; init; }
}

public static class NameProposedUpdateSources
{
    /// <summary>Automatic linking sent a new entry to this existing person.</summary>
    public const string AutoLink = "AutoLink";
}

public static class NameProposedUpdateStatuses
{
    public const string Pending = "Pending";
    public const string Applied = "Applied";
    public const string Dismissed = "Dismissed";
}
