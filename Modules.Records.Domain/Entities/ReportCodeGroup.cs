using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// An agency code group (roadmap 1.28, <c>Documents/specs/1.21-reports.md</c>, D26): a named list of NIBRS offense codes,
/// or of Texas DPS offense codes, such as "Our Part 1" or "Quality of life", that a builder filter or dimension uses. It is
/// shared like a saved report and never changes a standard measure (D5). Like <see cref="SavedReport"/>, it holds no
/// record and no person.
/// </summary>
public sealed class ReportCodeGroup : AggregateRoot, IMultiTenant, IAgencyOwned, IContentVersioned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public string Name { get; private set; } = string.Empty;

    /// <summary>One of <see cref="ReportCodeGroupKinds"/>: fixed when the group is made.</summary>
    public string Kind { get; private set; } = ReportCodeGroupKinds.Nibrs;

    /// <summary>The codes, upper-cased, sorted and space-separated (<see cref="CodeList"/>).</summary>
    public string Codes { get; private set; } = string.Empty;

    public string Sharing { get; private set; } = ReportSharings.Private;
    public string? SharedUnitIds { get; private set; }

    /// <inheritdoc />
    public Guid ContentVersion { get; private set; }

    private ReportCodeGroup() { } // EF Core materialization: must not raise events.

    public IReadOnlyList<string> CodeList => Codes.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public IReadOnlyList<Guid> SharedUnits => ReportSharings.Parse(SharedUnitIds);

    /// <summary>
    /// A new private group. The application checks each code against its kind's list (<paramref name="codes"/> are
    /// normalised here: trimmed, upper-cased, each once).
    /// </summary>
    public static ReportCodeGroup Create(
        Guid jurisdictionId, Guid agencyId, Guid ownerUserId, string name, string kind, IEnumerable<string> codes)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("A code group belongs to an agency.");
        if (ownerUserId == Guid.Empty)
            throw new ArgumentException("A code group has an owner.", nameof(ownerUserId));
        if (!ReportCodeGroupKinds.All.Contains(kind))
            throw new DomainException("code-group.kind", $"A code group lists one of: {string.Join(", ", ReportCodeGroupKinds.All)}.");

        var group = new ReportCodeGroup
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            OwnerUserId = ownerUserId,
            Kind = kind,
        };
        group.Apply(name, codes);
        group.MarkContentChanged();
        group.AddDomainEvent(new ReportCodeGroupSavedDomainEvent(group.Id, agencyId, group.Name, kind, group.CodeList, Created: true));
        return group;
    }

    /// <summary>Changes the name and codes; the kind stays. A save that changes nothing records nothing.</summary>
    public void Update(string name, IEnumerable<string> codes)
    {
        EnsureNotDeleted();
        var before = (Name, Codes);
        Apply(name, codes);
        if (before == (Name, Codes))
            return;
        MarkContentChanged();
        AddDomainEvent(new ReportCodeGroupSavedDomainEvent(Id, AgencyId, Name, Kind, CodeList, Created: false));
    }

    /// <summary>Shares the group, as a saved report is shared (D25, D26).</summary>
    public void Share(string sharing, IReadOnlyCollection<Guid>? unitIds, bool byOwner)
    {
        EnsureNotDeleted();
        var units = ReportSharings.Checked(sharing, unitIds, "code group");
        var stored = ReportSharings.Join(units);
        if (Sharing == sharing && SharedUnitIds == stored)
            return;
        Sharing = sharing;
        SharedUnitIds = stored;
        MarkContentChanged();
        AddDomainEvent(new ReportCodeGroupSharedDomainEvent(Id, AgencyId, Name, sharing, units, byOwner));
    }

    /// <summary>Deletes the group: it no longer lists, and a report that uses it no longer runs until it is changed.</summary>
    public void Delete(bool byOwner)
    {
        EnsureNotDeleted();
        IsDeleted = true;
        MarkContentChanged();
        AddDomainEvent(new ReportCodeGroupDeletedDomainEvent(Id, AgencyId, Name, byOwner));
    }

    public void EnsureVersion(Guid? expected)
    {
        if (expected is { } version && version != ContentVersion)
            throw new RecordVersionConflictException("code group");
    }

    /// <inheritdoc />
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    public bool IsSavedSeparately(string column) => false;

    public override void SoftDelete(Guid userId) => Delete(byOwner: userId == OwnerUserId);

    private void EnsureNotDeleted()
    {
        if (IsDeleted)
            throw new DomainException("code-group.deleted", "This code group was deleted.");
    }

    private void Apply(string name, IEnumerable<string> codes)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > SavedReports.NameMaxLength)
            throw new DomainException("code-group.name", $"Give the code group a name of 1 to {SavedReports.NameMaxLength} characters.");
        var list = (codes ?? [])
            .Select(c => c?.Trim().ToUpperInvariant())
            .ToList();
        if (list.Any(c => string.IsNullOrEmpty(c) || c.Length > ReportCodeGroupKinds.CodeMaxLength || c.Contains(' ')))
            throw new DomainException("code-group.codes", $"Each code is 1 to {ReportCodeGroupKinds.CodeMaxLength} characters, with no spaces.");
        var distinct = list.OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (distinct.Count == 0 || distinct.Count > ReportCodeGroupKinds.MaxCodes)
            throw new DomainException("code-group.codes", $"A code group lists 1 to {ReportCodeGroupKinds.MaxCodes} codes.");

        Name = trimmed;
        Codes = string.Join(' ', distinct);
    }
}
