using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A field an agency added to its incident reports on a page, with no release (roadmap 4.11, <c>Documents/specs/4.11-added-fields.md</c>).
/// This is the definition: what it asks, whom it is about, who may change and see it. It holds no person: the page asks the
/// administrator never to put a name in one. No report holds an answer yet, so everything can change and a field can be deleted; the
/// refusals that count answers come with them.
/// </summary>
public sealed class AddedField : AggregateRoot, IMultiTenant, IAgencyOwned
{
    private readonly List<AddedFieldVersion> _versions = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The record it is on: <see cref="AddedFieldLimits.IncidentRecordType"/> is the only one.</summary>
    public string RecordType { get; private set; } = string.Empty;

    /// <summary>The present name as the rule that no two of an agency's are alike compares it (<see cref="AddedFieldLimits.Fold"/>).</summary>
    public string FoldedName { get; private set; } = string.Empty;

    public AddedFieldKind Kind { get; private set; }

    /// <summary>
    /// The code of the role on a report whose people it is about (a <see cref="PicklistTypes.NameInvolvementRole"/> value, which never
    /// changes), or null when it is about the event. The handler checks it against the agency's own list.
    /// </summary>
    public string? AboutRole { get; private set; }

    public bool IsLocked { get; private set; }
    public bool IsRestricted { get; private set; }
    public bool Prints { get; private set; }

    /// <summary>When it was made required, for the reports created from then on; null when it need not be filled in.</summary>
    public DateTime? RequiredFromUtc { get; private set; }

    /// <summary>Its place among the agency's fields of the record type, lowest first. Two added at one moment may share one.</summary>
    public int Position { get; private set; }

    /// <summary>A new field is off until somebody has looked at the preview; one switched off later is retired.</summary>
    public bool IsActive { get; private set; }

    public IReadOnlyList<AddedFieldVersion> Versions => _versions;

    /// <summary>The wording in force. The caller loads <see cref="Versions"/> with the field.</summary>
    public AddedFieldVersion Wording => _versions.MaxBy(v => v.FromUtc)
        ?? throw new InvalidOperationException("The wordings of this added field were not loaded.");

    public string Name => Wording.Label;

    public AddedFieldRules Rules => new(Kind, AboutRole, IsLocked, IsRestricted, RequiredFromUtc is not null, Prints);

    private AddedField() { } // EF Core materialization: must not raise events.

    /// <summary>A new field, switched off, after the agency's others.</summary>
    public static AddedField Create(
        Guid jurisdictionId, Guid agencyId, string name, string? help, AddedFieldRules rules, int position, DateTime nowUtc)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("An added field belongs to an agency.");
        var field = new AddedField
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            RecordType = AddedFieldLimits.IncidentRecordType,
            Position = position,
        };
        var label = AddedFieldLimits.CheckedName(name);
        field.FoldedName = AddedFieldLimits.Fold(label);
        field._versions.Add(new AddedFieldVersion(field, label, AddedFieldLimits.CheckedHelp(help), nowUtc));
        field.Apply(rules, nowUtc);
        field.AddDomainEvent(new AddedFieldSavedDomainEvent(
            field.Id, agencyId, label, PreviousFieldName: null, HelpChanged: false, field.Rules, PreviousRules: null, Created: true));
        return field;
    }

    /// <summary>Changes the wording and the rules. A save that changes nothing records nothing.</summary>
    public void Update(string name, string? help, AddedFieldRules rules, DateTime nowUtc)
    {
        var (label, line) = (AddedFieldLimits.CheckedName(name), AddedFieldLimits.CheckedHelp(help));
        var before = (Wording.Label, Wording.Help, Rules);
        Apply(rules, nowUtc);
        if (before == (label, line, Rules))
            return;
        FoldedName = AddedFieldLimits.Fold(label);
        Wording.Reword(label, line);
        AddDomainEvent(new AddedFieldSavedDomainEvent(
            Id, AgencyId, label, before.Label == label ? null : before.Label, before.Help != line,
            Rules, before.Rules == Rules ? null : before.Rules, Created: false));
    }

    public void SetActive(bool isActive)
    {
        if (IsActive == isActive)
            return;
        IsActive = isActive;
        AddDomainEvent(new AddedFieldActiveChangedDomainEvent(Id, AgencyId, Name, isActive));
    }

    /// <summary>
    /// Puts an agency's fields in the order of <paramref name="wanted"/>, given in the order they stand. The change is recorded on the
    /// fewest that explain it: one field taken to the top is one move, though every other then stands one place lower.
    /// </summary>
    public static void PutInOrder(IReadOnlyList<AddedField> standing, IReadOnlyList<Guid> wanted)
    {
        ArgumentNullException.ThrowIfNull(standing);
        ArgumentNullException.ThrowIfNull(wanted);
        var places = standing.Select((field, at) => (field, at)).ToDictionary(f => f.field.Id);
        if (wanted.Count != standing.Count || wanted.Distinct().Count() != wanted.Count || !wanted.All(places.ContainsKey))
            throw new ArgumentException("The new order names each field once.", nameof(wanted));

        var from = wanted.Select(id => places[id].at).ToList();
        var stayed = LongestRising(from);
        for (var to = 0; to < wanted.Count; to++)
        {
            var field = places[wanted[to]].field;
            field.Position = to + 1;
            if (!stayed.Contains(from[to]))
                field.AddDomainEvent(new AddedFieldMovedDomainEvent(field.Id, field.AgencyId, field.Name, from[to] + 1, to + 1));
        }
    }

    /// <summary>Records the deletion; the caller then removes the field, and its wordings go with it.</summary>
    public void MarkDeleted() => AddDomainEvent(new AddedFieldDeletedDomainEvent(Id, AgencyId, Name));

    private void Apply(AddedFieldRules rules, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (!Enum.IsDefined(rules.Kind))
            throw new DomainException("added-field.kind", "Choose what kind of answer the field takes.");
        // The officer who is stopped would be told to fill in what they cannot (D10).
        if (rules is { IsRequired: true } and ({ IsLocked: true } or { IsRestricted: true }))
            throw new DomainException("added-field.required", RequiredRefusal);
        (Kind, IsLocked, IsRestricted, Prints) = (rules.Kind, rules.IsLocked, rules.IsRestricted, rules.Prints);
        AboutRole = string.IsNullOrWhiteSpace(rules.AboutRole) ? null : rules.AboutRole.Trim();
        // Taken off and put on again, it starts anew: no report already started is stopped by it.
        RequiredFromUtc = rules.IsRequired ? RequiredFromUtc ?? nowUtc : null;
    }

    /// <summary>Why a locked or restricted field cannot be required.</summary>
    public const string RequiredRefusal =
        "A field that not everybody can change or see can't be required: an officer would be stopped by a field they can't fill in.";

    /// <summary>The longest run of <paramref name="places"/> that already rises: the fields that stayed where they were, among themselves.</summary>
    private static HashSet<int> LongestRising(List<int> places)
    {
        // An agency has at most 200 fields, so the plain way is quick enough.
        var length = new int[places.Count];
        var before = new int[places.Count];
        var last = -1;
        for (var i = 0; i < places.Count; i++)
        {
            (length[i], before[i]) = (1, -1);
            for (var j = 0; j < i; j++)
            {
                if (places[j] < places[i] && length[j] + 1 > length[i])
                    (length[i], before[i]) = (length[j] + 1, j);
            }
            if (last < 0 || length[i] > length[last])
                last = i;
        }
        var run = new HashSet<int>();
        for (var i = last; i >= 0; i = before[i])
            run.Add(places[i]);
        return run;
    }
}
