using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>A duty a pseudonym brings, done on a date (D13).</summary>
public sealed class VictimPseudonymDuty
{
    public Guid Id { get; private set; }
    public Guid PseudonymId { get; private set; }

    /// <summary>One of <see cref="VictimPseudonyms.Duties"/>.</summary>
    public string Duty { get; private set; } = string.Empty;

    public DateOnly OnDate { get; private set; }
    public string? Note { get; private set; }
    public DateTime AtUtc { get; private set; }
    public Guid ByUserId { get; private set; }

    private VictimPseudonymDuty() { }

    internal VictimPseudonymDuty(Guid pseudonymId, string duty, DateOnly onDate, string? note, DateTime atUtc, Guid byUserId)
    {
        Id = Guid.NewGuid();
        PseudonymId = pseudonymId;
        Duty = duty;
        OnDate = onDate;
        Note = note;
        AtUtc = atUtc;
        ByUserId = byUserId;
    }
}

/// <summary>
/// A pseudonym a victim chose to designate them in the public files and records about an offense (roadmap 1.19,
/// decision D13; Texas: Code of Criminal Procedure ch. 58, read 2026-11-27). Attached to the victim's involvement in
/// one incident, not to the master name: it belongs to that offense. Holds no part of the victim's true identity: the
/// completed form is kept on paper and confidential (art. 58.103(d)(2)). The agency must substitute the pseudonym for
/// the name on its reports (58.103(d)(1)); release copies and internal prints do. Withdrawn with a reason when
/// recorded in error, never deleted.
/// </summary>
public sealed class VictimPseudonym : AggregateRoot, IMultiTenant, IAgencyOwned, IContentVersioned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The victim's involvement on the incident.</summary>
    public Guid InvolvementId { get; private set; }

    /// <summary>"Incident".</summary>
    public string OwnerType { get; private set; } = string.Empty;

    public Guid OwnerId { get; private set; }
    public Guid NameId { get; private set; }

    /// <summary>Initials or a fictitious name (art. 58.001(2)).</summary>
    public string Pseudonym { get; private set; } = string.Empty;

    /// <summary>One of <see cref="VictimPseudonyms"/>.</summary>
    public string Basis { get; private set; } = string.Empty;

    /// <summary>For <see cref="VictimPseudonyms.StateLaw"/>: the law the agency cites.</summary>
    public string? BasisCitation { get; private set; }

    /// <summary>The day the agency received the completed form, in its calendar.</summary>
    public DateOnly FormReceivedOn { get; private set; }

    public DateTime RecordedAtUtc { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    public DateTime? WithdrawnAtUtc { get; private set; }
    public Guid? WithdrawnByUserId { get; private set; }
    public string? WithdrawalReason { get; private set; }

    public bool IsInForce => WithdrawnAtUtc is null;

    /// <inheritdoc />
    public Guid ContentVersion { get; private set; }

    private readonly List<VictimPseudonymDuty> _dutiesDone = [];
    public IReadOnlyList<VictimPseudonymDuty> DutiesDone => _dutiesDone.AsReadOnly();

    /// <summary>The duties the basis brings that have no entry yet.</summary>
    public IReadOnlyList<string> OutstandingDuties =>
        IsInForce ? VictimPseudonyms.DutiesFor(Basis).Where(d => _dutiesDone.All(x => x.Duty != d)).ToList() : [];

    private VictimPseudonym() { } // EF Core materialization: must not raise events.

    /// <param name="allowedBases">The bases the agency's state allows (<see cref="VictimPseudonyms.For"/>).</param>
    /// <param name="victimNames">The victim's recorded last and first names: a pseudonym may not repeat them.</param>
    public static VictimPseudonym Record(
        Guid jurisdictionId, Guid agencyId, Guid involvementId, string ownerType, Guid ownerId, Guid nameId,
        string pseudonym, string basis, string? basisCitation, DateOnly formReceivedOn, DateOnly today,
        IReadOnlyCollection<string> allowedBases, IEnumerable<string?> victimNames, Guid byUserId, DateTime nowUtc)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty || involvementId == Guid.Empty || ownerId == Guid.Empty || nameId == Guid.Empty)
            throw new ArgumentException("A pseudonym belongs to a victim on an agency's incident.");
        if (ownerType != InvolvementOwnerTypes.Incident)
            throw new DomainException("pseudonym.owner", "A pseudonym is recorded for a victim on an incident.");

        var name = pseudonym?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > VictimPseudonyms.PseudonymMaxLength)
            throw new DomainException("pseudonym.text", $"Give the pseudonym, at most {VictimPseudonyms.PseudonymMaxLength} characters.");
        var names = victimNames.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        // Fails closed: with no recorded name to compare, the pseudonym could be the name itself.
        if (names.Count == 0)
            throw new DomainException("pseudonym.no-name", "The victim's recorded name could not be read, so the pseudonym cannot be checked against it.");
        if (VictimPseudonyms.RevealsName(name, names))
            throw new DomainException("pseudonym.same-as-name", "The pseudonym cannot be or contain a name, middle name or alias that the victim has or had.");
        if (!allowedBases.Contains(basis))
            throw new DomainException("pseudonym.basis", $"'{basis}' is not a law a pseudonym rests on for this agency.");

        var citation = string.IsNullOrWhiteSpace(basisCitation) ? null : basisCitation.Trim();
        if (basis == VictimPseudonyms.StateLaw && citation is null)
            throw new DomainException("pseudonym.citation", "Cite the law the pseudonym rests on.");
        if (citation is { Length: > VictimPseudonyms.CitationMaxLength })
            throw new DomainException("pseudonym.citation", $"At most {VictimPseudonyms.CitationMaxLength} characters.");
        if (formReceivedOn > today)
            throw new DomainException("pseudonym.date", "The form cannot be received on a day that has not come yet.");

        var record = new VictimPseudonym
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            InvolvementId = involvementId,
            OwnerType = ownerType,
            OwnerId = ownerId,
            NameId = nameId,
            Pseudonym = name,
            Basis = basis,
            BasisCitation = basis == VictimPseudonyms.StateLaw ? citation : null,
            FormReceivedOn = formReceivedOn,
            RecordedAtUtc = nowUtc,
            RecordedByUserId = byUserId,
        };
        record.MarkContentChanged();
        record.AddDomainEvent(new VictimPseudonymRecordedDomainEvent(record.Id, involvementId, ownerType, ownerId, basis, formReceivedOn));
        return record;
    }

    /// <summary>Withdraws a pseudonym recorded in error. The row is kept.</summary>
    public void Withdraw(string reason, Guid byUserId, DateTime nowUtc)
    {
        if (!IsInForce)
            throw new DomainException("pseudonym.withdrawn", "The pseudonym was already withdrawn.");
        var trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmed is null || trimmed.Length > VictimPseudonyms.ReasonMaxLength)
            throw new DomainException("pseudonym.reason", $"Say why it is withdrawn, at most {VictimPseudonyms.ReasonMaxLength} characters.");

        WithdrawnAtUtc = nowUtc;
        WithdrawnByUserId = byUserId;
        WithdrawalReason = trimmed;
        MarkContentChanged();
        AddDomainEvent(new VictimPseudonymWithdrawnDomainEvent(Id, InvolvementId, OwnerType, OwnerId));
    }

    /// <summary>Records that a duty the basis brings was done.</summary>
    public void RecordDuty(string duty, DateOnly onDate, string? note, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        if (!IsInForce)
            throw new DomainException("pseudonym.withdrawn", "The pseudonym was withdrawn.");
        if (!VictimPseudonyms.DutiesFor(Basis).Contains(duty))
            throw new DomainException("pseudonym.duty", "That is not a duty of a pseudonym on this basis.");
        if (onDate > today || onDate < FormReceivedOn)
            throw new DomainException("pseudonym.date", "The duty is done on or after the day the form was received, and not later than today.");
        var trimmed = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (trimmed is { Length: > VictimPseudonyms.ReasonMaxLength })
            throw new DomainException("pseudonym.note", $"At most {VictimPseudonyms.ReasonMaxLength} characters.");

        _dutiesDone.Add(new VictimPseudonymDuty(Id, duty, onDate, trimmed, nowUtc, byUserId));
        MarkContentChanged();
        AddDomainEvent(new VictimPseudonymChangedDomainEvent(Id, InvolvementId, OwnerType, OwnerId, VictimPseudonyms.DutyLabel(duty).ToLowerInvariant()));
    }

    /// <summary>Refuses a save made against an older version (#278).</summary>
    public void EnsureVersion(Guid? expected)
    {
        if (expected is { } version && version != ContentVersion)
            throw new RecordVersionConflictException("pseudonym");
    }

    /// <inheritdoc />
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    public bool IsSavedSeparately(string column) => false;
}
