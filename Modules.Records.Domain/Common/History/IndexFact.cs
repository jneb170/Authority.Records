using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Common.History;

/// <summary>The record a fact was recorded on, and the detail row of it that the fact is about.</summary>
/// <param name="Type">One of <see cref="MasterIndexTypes"/>.</param>
public sealed record IndexFactSubject(Guid JurisdictionId, string Type, Guid Id, Guid? ItemId = null);

/// <summary>A value as the field catalog writes it. All null but the label: the field was emptied.</summary>
/// <param name="Value">A code, an id, a number, a date, words, or a small JSON object for a field of several parts.</param>
/// <param name="Text">Instead of <paramref name="Value"/>, for prose.</param>
/// <param name="Label">How the codes and the address in it read then.</param>
/// <param name="RefersToNameId">The other name an employer or a contact is; see <see cref="IndexFact.RefersToNameId"/>.</param>
public sealed record IndexFactValue(string? Value, string? Text = null, string? Label = null, Guid? RefersToNameId = null)
{
    public static readonly IndexFactValue Blank = new(Value: null);

    public bool IsBlank => Value is null && Text is null;
}

/// <summary>When a fact was recorded and by whom, and from when the record showed it: null where it never did (D11).</summary>
public sealed record IndexFactRecording(DateTime AtUtc, Guid? UserId, Guid? AgencyId, DateTime? ShownFromUtc);

/// <summary>
/// One past value of one field of a name, a vehicle, a property item or a location, or of one of its detail rows (roadmap 1.29,
/// <c>Documents/specs/1.29-index-history.md</c>, D2). The record keeps its current value where it always was; this says what it was, when, how sure that
/// is, and where it came from.
/// <para>
/// Written by the save (<c>IndexFactCapture</c>) and never changed but for the marks of D2, each set by one path; <c>IndexFactGuard</c> refuses any other
/// change, and any delete. An order of a court deletes it with its record or its report, by the store catalog (D15). Nothing outside the history of one
/// record reads it, and the audit log is another thing (D19).
/// </para>
/// </summary>
public sealed class IndexFact : Entity, IMultiTenant
{
    public const int SubjectTypeMaxLength = 20;
    public const int FieldMaxLength = 60;
    public const int CodeMaxLength = 20;
    public const int DateAsWrittenMaxLength = 200;
    public const int ImportRowKeyMaxLength = 200;
    public const int ReasonMaxLength = 500;

    public Guid JurisdictionId { get; private set; }

    /// <summary>The agency whose user recorded it; null for work nobody signed in for. Not whose the fact is: an index record is the jurisdiction's.</summary>
    public Guid? RecordedByAgencyId { get; private set; }

    /// <summary>One of <see cref="MasterIndexTypes"/>.</summary>
    public string SubjectType { get; private set; } = string.Empty;

    /// <summary>The record it was recorded on. A merge never changes it (D13).</summary>
    public Guid SubjectId { get; private set; }

    /// <summary>The detail row it is about; null for a field of the record itself.</summary>
    public Guid? ItemId { get; private set; }

    /// <summary>A key of the field catalog (<c>IndexFactCatalog</c>).</summary>
    public string Field { get; private set; } = string.Empty;

    /// <inheritdoc cref="IndexFactValue.Value" />
    public string? Value { get; private set; }

    /// <inheritdoc cref="IndexFactValue.Text" />
    public string? Text { get; private set; }

    /// <inheritdoc cref="IndexFactValue.Label" />
    public string? Label { get; private set; }

    /// <summary>
    /// The name an order has to take this with, beside the record it is of: the one an employer or a contact is; and in a field of the record itself, the
    /// name record a part of the value was first recorded on, where a merge brought it and <see cref="MergeId"/> alone does not lead there (D13): it came
    /// through two merges, or beside a part that another merge brought.
    /// </summary>
    public Guid? RefersToNameId { get; private set; }

    /// <summary>The first day it can have begun to be true (D6).</summary>
    public DateOnly? EarliestOn { get; private set; }

    /// <summary>The last day it can have begun to be true.</summary>
    public DateOnly? LatestOn { get; private set; }

    /// <summary>One of <see cref="IndexFactDateBases"/>.</summary>
    public string DateBasis { get; private set; } = IndexFactDateBases.Recorded;

    public DateOnly? EndEarliestOn { get; private set; }
    public DateOnly? EndLatestOn { get; private set; }

    /// <summary>An imported date as the old system wrote it.</summary>
    public string? DateAsWritten { get; private set; }

    public DateTime RecordedAtUtc { get; private set; }

    /// <summary>Null where nobody was signed in, and where a value is older than the store and who typed it is not known.</summary>
    public Guid? RecordedByUserId { get; private set; }

    /// <summary>One of <see cref="IndexFactKinds"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>One of <see cref="IndexFactSaidBy"/>.</summary>
    public string KindSaidBy { get; private set; } = string.Empty;

    /// <summary>When the record itself began to show it; null if it never did (D11).</summary>
    public DateTime? ShownFromUtc { get; private set; }

    /// <summary>The report it came from, one of <see cref="InvolvementOwnerTypes"/>.</summary>
    public string? SourceOwnerType { get; private set; }
    public Guid? SourceOwnerId { get; private set; }

    /// <summary>For a correction made from another report than the one it corrects (D8): that report.</summary>
    public string? AlsoSourceOwnerType { get; private set; }
    public Guid? AlsoSourceOwnerId { get; private set; }

    /// <summary>One of <see cref="IndexFactOrigins"/>.</summary>
    public string Origin { get; private set; } = string.Empty;

    /// <summary>The merge that made it or was undone by it, or that gave a part of the value, whatever made this fact: it goes with the merge.</summary>
    public Guid? MergeId { get; private set; }

    /// <summary>The proposed update that the value, or a part of it, was taken from, whatever made this fact: it goes with the proposal.</summary>
    public Guid? ProposalId { get; private set; }

    /// <summary>The import it came with, the old system's row, and the day it was typed there (D24).</summary>
    public Guid? ImportProjectId { get; private set; }
    public string? ImportRowKey { get; private set; }
    public DateOnly? EnteredThereOn { get; private set; }

    /// <summary>The fact this one corrects (D8).</summary>
    public Guid? CorrectsFactId { get; private set; }

    public DateTime? InErrorAtUtc { get; private set; }
    public Guid? InErrorByUserId { get; private set; }
    public string? InErrorReason { get; private set; }

    /// <summary>When the merge that made it, or gave a part of it, was undone (D13): the record did say it, and it was never true of it.</summary>
    public DateTime? UndoneAtUtc { get; private set; }

    /// <summary>The line of the court order with which a custodian closed it (D16).</summary>
    public Guid? ClosedByOrderLineId { get; private set; }

    /// <summary>Imported beside a record that somebody else keeps: in its history, and never what the record shows (D12).</summary>
    public bool BesideOnly { get; private set; }

    private IndexFact() { } // EF Core materialization

    /// <param name="id">Where whoever said it has named it already, or to find it again when it is copied once more; null for one of its own.</param>
    public IndexFact(
        IndexFactSubject subject, string field, IndexFactValue value, IndexFactDate date, string kind, string kindSaidBy,
        IndexFactRecording recording, IndexFactOrigin origin, SourceReport? source, SourceReport? alsoSource = null, Guid? id = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(date);
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(origin);
        if (!MasterIndexTypes.IsSupported(subject.Type))
            throw new ArgumentException($"'{subject.Type}' keeps no history.", nameof(subject));
        if (subject.JurisdictionId == Guid.Empty || subject.Id == Guid.Empty || subject.ItemId == Guid.Empty)
            throw new ArgumentException("A fact is about one record of a jurisdiction.", nameof(subject));
        if (string.IsNullOrWhiteSpace(field) || field.Length > FieldMaxLength)
            throw new ArgumentException("A fact is of one field of the catalog.", nameof(field));
        if (!IndexFactKinds.All.Contains(kind))
            throw new ArgumentException($"'{kind}' is no kind of fact.", nameof(kind));
        if (!IndexFactSaidBy.All.Contains(kindSaidBy))
            throw new ArgumentException($"'{kindSaidBy}' does not say who said so.", nameof(kindSaidBy));
        if (value.IsBlank != (kind == IndexFactKinds.Emptied))
            throw new ArgumentException("A fact has a value, unless it says that the field was emptied.", nameof(value));
        if (value.Value is not null && value.Text is not null)
            throw new ArgumentException("A fact is a value or a text, not both.", nameof(value));

        Id = id ?? Guid.NewGuid();
        JurisdictionId = subject.JurisdictionId;
        SubjectType = subject.Type;
        SubjectId = subject.Id;
        ItemId = subject.ItemId;
        Field = field;
        Value = value.Value;
        Text = value.Text;
        Label = value.Label;
        RefersToNameId = value.RefersToNameId;
        EarliestOn = date.EarliestOn;
        LatestOn = date.LatestOn;
        DateBasis = date.Basis;
        DateAsWritten = date.AsWritten;
        RecordedAtUtc = recording.AtUtc;
        RecordedByUserId = recording.UserId;
        RecordedByAgencyId = recording.AgencyId;
        ShownFromUtc = recording.ShownFromUtc;
        Kind = kind;
        KindSaidBy = kindSaidBy;
        Origin = origin.Code;
        MergeId = origin.MergeId;
        ProposalId = origin.ProposalId;
        SourceOwnerType = source?.OwnerType;
        SourceOwnerId = source?.OwnerId;
        AlsoSourceOwnerType = alsoSource?.OwnerType;
        AlsoSourceOwnerId = alsoSource?.OwnerId;
    }

    public SourceReport? Source => SourceOwnerType is { } type && SourceOwnerId is { } id ? new SourceReport(type, id) : null;

    public SourceReport? AlsoSource => AlsoSourceOwnerType is { } type && AlsoSourceOwnerId is { } id ? new SourceReport(type, id) : null;

    /// <summary>The merge that gave it was undone at <paramref name="atUtc"/>; the first time stays.</summary>
    public void MarkUndone(DateTime atUtc) => UndoneAtUtc ??= atUtc;
}
