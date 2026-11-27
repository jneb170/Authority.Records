using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Involvements.ReportProperty;

/// <summary>
/// The report rules for property on a report (roadmap 1.10, spec "Report status rules"):
/// <list type="bullet">
/// <item>an open or closed incident takes links and changes; a closed one keeps the copy of the item it was closed with;</item>
/// <item>an archived incident refuses everything except recording a recovery, because recoveries land on old incidents and NIBRS wants the update;</item>
/// <item>a voided incident refuses everything (<see cref="InvolvementRules.ResolveWritableOwnerAgencyAsync"/>);</item>
/// <item>arrests and citations take the agency check only, as for the other involvements.</item>
/// </list>
/// </summary>
internal static class PropertyReportRules
{
    /// <summary>
    /// Property on a report is part of the property index too: changing it needs
    /// <see cref="Permissions.PropertyRead"/> as well as the report write the request carries, so a role
    /// whose property read was taken away sees and touches none of it.
    /// </summary>
    public static void EnsureCanReadProperty(ICurrentUserContext currentUser)
    {
        if (!currentUser.HasPermission(Permissions.PropertyRead))
            throw new UnauthorizedAccessException("Property on a report needs permission to read the property index.");
    }

    /// <summary>
    /// The role's picklist value (its NIBRS DE 14 code for an official role), read only from the
    /// report's agency's picklist, so another agency's role id is refused before anything reads it.
    /// </summary>
    public static async Task<string> RoleValueAsync(IApplicationDbContext db, Guid agencyId, Guid roleId, CancellationToken cancellationToken) =>
        await db.PicklistItems.AsNoTracking()
            .Where(p => p.Id == roleId && p.AgencyId == agencyId && p.PicklistType == PicklistTypes.PropertyInvolvementRole)
            .Select(p => p.Value)
            .FirstOrDefaultAsync(cancellationToken)
        ?? throw new InvalidOperationException("The role is not an active involvement role for this index.");

    /// <summary>None (1) and Unknown (8) describe a report with no item, so they are never item roles (D3).</summary>
    public static void EnsureItemRole(string roleValue)
    {
        if (PropertyInvolvementRoles.NotItemRoles.Contains(roleValue))
            throw new InvalidOperationException(
                "None and Unknown describe a report with no property item, so an item cannot have that role.");
    }

    /// <summary>
    /// Whether the report may take this change: <paramref name="refreshingCopy"/> for replacing the
    /// copy of the item, otherwise a link, a change of what the report says, a role move (from
    /// <paramref name="fromRoleValue"/> to <paramref name="roleValue"/>) or, with
    /// <paramref name="removingEntry"/>, an unlink. An archived incident keeps what it records: it
    /// takes a new recovery and changes to a recovery, never a removal.
    /// </summary>
    public static async Task EnsureReportMayChangeAsync(
        IApplicationDbContext db,
        string ownerType,
        Guid ownerId,
        string roleValue,
        bool refreshingCopy,
        CancellationToken cancellationToken,
        string? fromRoleValue = null,
        bool removingEntry = false)
    {
        await InvolvementRules.ResolveWritableOwnerAgencyAsync(db, ownerType, ownerId, cancellationToken);
        if (ownerType != InvolvementOwnerTypes.Incident)
            return;

        var status = await db.Incidents.AsNoTracking()
            .Where(x => x.Id == ownerId).Select(x => x.Status).FirstAsync(cancellationToken);
        if (refreshingCopy && status is RecordStatus.Closed or RecordStatus.Archived)
            throw new InvalidOperationException("The incident is closed, so it keeps the copy of the item it was closed with.");
        if (status != RecordStatus.Archived)
            return;
        if (removingEntry)
            throw new InvalidOperationException(
                "The incident is archived, so the property it records stays on it.");
        if (!PropertyInvolvementRoles.IsRecovered(roleValue)
            || (fromRoleValue is not null && !PropertyInvolvementRoles.IsRecovered(fromRoleValue)))
            throw new InvalidOperationException(
                "The incident is archived. Only a recovery of its property can still be recorded on it.");
    }

    /// <summary>
    /// The date rules: a recovery has a date (NIBRS DE 17); no date is after today in the agency's
    /// zone; on an incident with an occurred date, no date is before the incident's local date (the
    /// occurred time is stored in UTC, so an evening incident is already the next day in UTC).
    /// </summary>
    public static async Task EnsureDateAsync(
        IApplicationDbContext db,
        Guid agencyId,
        string ownerType,
        Guid ownerId,
        string roleValue,
        DateTime? involvedOn,
        CancellationToken cancellationToken)
    {
        if (involvedOn is null)
        {
            if (PropertyInvolvementRoles.IsRecovered(roleValue))
                throw new InvalidOperationException("Give the date the property was recovered.");
            return;
        }

        var date = involvedOn.Value.Date;
        var zoneId = await db.AgencyConfigurations.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.TimeZoneId)
            .Select(c => c.Value)
            .FirstOrDefaultAsync(cancellationToken);
        if (date > IncidentNibrsSupport.ToAgencyDate(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(zoneId)))
            throw new InvalidOperationException("The date cannot be in the future.");

        if (ownerType != InvolvementOwnerTypes.Incident)
            return;
        var incident = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == ownerId, cancellationToken);
        if (incident is not null
            && await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, cancellationToken) is { } occurredOn
            && date < occurredOn)
            throw new InvalidOperationException("The date cannot be before the incident occurred.");
    }

    /// <summary>
    /// Checks the picklist items a report's property facts name, and turns the drug lines into the
    /// domain's lines with their NIBRS codes. Every id must be an active item of its type in the
    /// report's agency, except a value <paramref name="current"/> already records, so switching a
    /// choice off does not stop the reports that use it being saved; drug codes must be official
    /// NIBRS codes. A location must be in the jurisdiction.
    /// </summary>
    public static async Task<PropertyInvolvementFacts> ResolveFactsAsync(
        IApplicationDbContext db,
        Guid agencyId,
        ReportPropertyFactsInput input,
        CancellationToken cancellationToken,
        PropertyInvolvement? current = null)
    {
        var kept = new HashSet<Guid>();
        if (current is not null)
        {
            if (current.ValueSourceId is { } keptSource)
                kept.Add(keptSource);
            foreach (var line in current.DrugLines)
            {
                kept.Add(line.DrugTypeId);
                kept.Add(line.MeasurementId);
            }
        }

        if (input.ValueSourceId is { } source && !kept.Contains(source)
            && !await IsActiveAsync(db, agencyId, PicklistTypes.PropertyValueSource, source, cancellationToken))
            throw new InvalidOperationException("Whose estimate the value is must be an active choice in this agency's picklist.");
        // A location the report already names stays, even if the shared record was since deleted.
        if (input.LocationId is { } location && location != current?.LocationId
            && !await db.Locations.AsNoTracking().AnyAsync(l => l.Id == location, cancellationToken))
            throw new InvalidOperationException("Location record not found.");

        if (input.OwnerNameId is { } owner && owner != current?.OwnerNameId)
            await EnsureOwnerAsync(db, owner, cancellationToken);

        var lines = input.DrugLines ?? [];
        var ids = lines.SelectMany(l => new[] { l.DrugTypeId, l.MeasurementId }).Distinct().ToList();
        var items = ids.Count == 0
            ? []
            : await db.PicklistItems.AsNoTracking()
                .Where(p => ids.Contains(p.Id) && p.AgencyId == agencyId && (p.IsActive || kept.Contains(p.Id))
                            && (p.PicklistType == PicklistTypes.DrugType || p.PicklistType == PicklistTypes.DrugMeasurement))
                .Select(p => new { p.Id, p.PicklistType, p.Value })
                .ToListAsync(cancellationToken);

        string CodeOf(Guid id, string type, NibrsCodeList list, string field)
        {
            var item = items.FirstOrDefault(i => i.Id == id && i.PicklistType == type);
            if (item is null || !list.Contains(item.Value))
                throw new InvalidOperationException($"The {field} must be an active NIBRS {field} in this agency's picklist.");
            return item.Value;
        }

        return new PropertyInvolvementFacts
        {
            Quantity = input.Quantity,
            Value = input.Value,
            IsValueUnknown = input.IsValueUnknown,
            ValueSourceId = input.ValueSourceId,
            LocationId = input.LocationId,
            OwnerNameId = input.OwnerNameId,
            Remarks = input.Remarks,
            DrugLines = lines.Select(l => new PropertyDrugLine(
                l.DrugTypeId,
                CodeOf(l.DrugTypeId, PicklistTypes.DrugType, NibrsCodes.DrugType, "drug type"),
                l.Quantity,
                l.MeasurementId,
                CodeOf(l.MeasurementId, PicklistTypes.DrugMeasurement, NibrsCodes.DrugMeasurement, "drug measurement"))).ToList()
        };
    }

    /// <summary>
    /// The owner must be a name in the jurisdiction (the jurisdiction filter). A name merged into
    /// another is refused with the record to choose instead, so a stale form cannot put a retired
    /// name back on a report.
    /// </summary>
    private static async Task EnsureOwnerAsync(IApplicationDbContext db, Guid nameId, CancellationToken cancellationToken)
    {
        var name = await db.Names.AsNoTracking()
            .Where(n => n.Id == nameId)
            .Select(n => new { n.MergedIntoNameId, n.JurisdictionId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Owner name record not found.");
        if (name.MergedIntoNameId is null)
            return;

        // Follows the whole chain of merges to the record that is in use now.
        var survivor = await ActiveNames.FindAsync(db, nameId, name.JurisdictionId, cancellationToken);
        throw new InvalidOperationException(survivor is not null
            ? $"That owner was merged into name record {survivor.RecordNumber}. Choose that record."
            : "That owner was merged into another name record. Choose that record.");
    }

    private static Task<bool> IsActiveAsync(IApplicationDbContext db, Guid agencyId, string type, Guid id, CancellationToken cancellationToken) =>
        db.PicklistItems.AsNoTracking().AnyAsync(p => p.Id == id && p.AgencyId == agencyId && p.PicklistType == type && p.IsActive, cancellationToken);
}

/// <summary>What a report says about a property item, as a request gives it (picklist ids).</summary>
public sealed record ReportPropertyFactsInput
{
    public int? Quantity { get; init; }
    public long? Value { get; init; }
    public bool IsValueUnknown { get; init; }
    public Guid? ValueSourceId { get; init; }
    public Guid? LocationId { get; init; }

    /// <summary>The owner this report records (D11): a name in the jurisdiction, not merged away.</summary>
    public Guid? OwnerNameId { get; init; }
    public string? Remarks { get; init; }
    public IReadOnlyList<ReportPropertyDrugLineInput>? DrugLines { get; init; }
}

/// <summary>One drug line as a request gives it.</summary>
public sealed record ReportPropertyDrugLineInput(Guid DrugTypeId, decimal? Quantity, Guid MeasurementId);
