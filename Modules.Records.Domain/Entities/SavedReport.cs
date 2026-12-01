using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A custom report's definition, saved (roadmap 1.28, <c>Documents/specs/1.21-reports.md</c>, D25): a name and description,
/// the builder definition (<see cref="SavedReportDefinition"/>), its owner and who it is shared with. Never results: whoever
/// runs it sees what they may see, under their own permissions. It holds no record and no person, so the court order
/// catalog classes it as holding no person data; the name and description are typed text others read, which the screen
/// asks the author to keep free of names.
/// </summary>
/// <remarks>
/// Created and changed only through <see cref="Create"/> and its methods, which check the definition's shape
/// (<see cref="SavedReports.Checked"/>); the application checks it against the field catalog. Each change raises an event,
/// written as the change's audit row (D31). Deletion is soft: a deleted report does not run. Saves are checked against
/// <see cref="ContentVersion"/> (<c>expectedVersion</c>, the rule book's "Record versions").
/// </remarks>
public sealed class SavedReport : AggregateRoot, IMultiTenant, IAgencyOwned, IContentVersioned
{
    private static readonly JsonSerializerOptions Json = new();

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The user who owns it: who edits, shares and deletes it (D25).</summary>
    public Guid OwnerUserId { get; private set; }

    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }

    /// <summary>The definition's source, kept beside it so lists need not read the definition.</summary>
    public string Source { get; private set; } = string.Empty;

    /// <summary>The definition as JSON (<see cref="Definition"/> reads it).</summary>
    public string DefinitionJson { get; private set; } = string.Empty;

    /// <summary>One of <see cref="ReportSharings"/>.</summary>
    public string Sharing { get; private set; } = ReportSharings.Private;

    /// <summary>For <see cref="ReportSharings.Units"/>: the units' ids, space-separated.</summary>
    public string? SharedUnitIds { get; private set; }

    /// <inheritdoc />
    public Guid ContentVersion { get; private set; }

    private SavedReport() { } // EF Core materialization: must not raise events.

    /// <summary>The builder definition.</summary>
    public SavedReportDefinition Definition =>
        JsonSerializer.Deserialize<SavedReportDefinition>(DefinitionJson, Json) ?? new SavedReportDefinition();

    /// <summary>The units it is shared with (<see cref="ReportSharings.Units"/>).</summary>
    public IReadOnlyList<Guid> SharedUnits => ReportSharings.Parse(SharedUnitIds);

    /// <summary>A new private report, owned by <paramref name="ownerUserId"/>: a new definition, or a "Save as" copy.</summary>
    public static SavedReport Create(
        Guid jurisdictionId, Guid agencyId, Guid ownerUserId, string name, string? description, SavedReportDefinition definition)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("A saved report belongs to an agency.");
        if (ownerUserId == Guid.Empty)
            throw new ArgumentException("A saved report has an owner.", nameof(ownerUserId));

        var report = new SavedReport
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            OwnerUserId = ownerUserId,
        };
        report.Apply(name, description, definition);
        report.MarkContentChanged();
        report.AddDomainEvent(new SavedReportSavedDomainEvent(report.Id, agencyId, report.Name, report.Definition, Created: true));
        return report;
    }

    /// <summary>Changes the name, description and definition. A save that changes nothing records nothing.</summary>
    public void Update(string name, string? description, SavedReportDefinition definition)
    {
        EnsureNotDeleted();
        var before = (Name, Description, DefinitionJson);
        Apply(name, description, definition);
        if (before == (Name, Description, DefinitionJson))
            return;
        MarkContentChanged();
        AddDomainEvent(new SavedReportSavedDomainEvent(Id, AgencyId, Name, Definition, Created: false));
    }

    /// <summary>
    /// Shares the report (D25): <see cref="ReportSharings.Private"/>, with <paramref name="unitIds"/>, or with the agency.
    /// <paramref name="byOwner"/> is false for an administrator unsharing a report of someone who left.
    /// </summary>
    public void Share(string sharing, IReadOnlyCollection<Guid>? unitIds, bool byOwner)
    {
        EnsureNotDeleted();
        var units = ReportSharings.Checked(sharing, unitIds, "report");
        var stored = ReportSharings.Join(units);
        if (Sharing == sharing && SharedUnitIds == stored)
            return;
        Sharing = sharing;
        SharedUnitIds = stored;
        MarkContentChanged();
        AddDomainEvent(new SavedReportSharedDomainEvent(Id, AgencyId, Name, sharing, units, byOwner));
    }

    /// <summary>Deletes the report: it no longer lists or runs. <paramref name="byOwner"/> as for <see cref="Share"/>.</summary>
    public void Delete(bool byOwner)
    {
        EnsureNotDeleted();
        IsDeleted = true;
        MarkContentChanged();
        AddDomainEvent(new SavedReportDeletedDomainEvent(Id, AgencyId, Name, byOwner));
    }

    /// <summary>Refuses a change made against an older version.</summary>
    public void EnsureVersion(Guid? expected)
    {
        if (expected is { } version && version != ContentVersion)
            throw new RecordVersionConflictException("saved report");
    }

    /// <inheritdoc />
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    public bool IsSavedSeparately(string column) => false;

    /// <summary>A deleted report is gone for every change; restoring one is not offered.</summary>
    public override void SoftDelete(Guid userId) => Delete(byOwner: userId == OwnerUserId);

    private void EnsureNotDeleted()
    {
        if (IsDeleted)
            throw new DomainException("saved-report.deleted", "This report was deleted.");
    }

    private void Apply(string name, string? description, SavedReportDefinition definition)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > SavedReports.NameMaxLength)
            throw new DomainException("saved-report.name", $"Give the report a name of 1 to {SavedReports.NameMaxLength} characters.");
        var about = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (about is { Length: > SavedReports.DescriptionMaxLength })
            throw new DomainException("saved-report.description", $"A description is at most {SavedReports.DescriptionMaxLength} characters.");
        var checkedDefinition = SavedReports.Checked(definition);
        var json = JsonSerializer.Serialize(checkedDefinition, Json);
        if (json.Length > SavedReports.DefinitionMaxLength)
            throw new DomainException("saved-report.definition", "The definition is too large to save.");

        Name = trimmed;
        Description = about;
        Source = checkedDefinition.Source;
        DefinitionJson = json;
    }
}
