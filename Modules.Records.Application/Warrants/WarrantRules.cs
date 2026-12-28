using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Application.Warrants;

/// <summary>Checks and look-ups shared by the warrant requests (roadmap 1.16).</summary>
internal static class WarrantRules
{
    public const string NotFoundMessage = "Warrant not found.";

    /// <summary>A superseding warrant the caller cannot see, or none: about the request's body, not the warrant it changes.</summary>
    public const string LaterWarrantNotFoundMessage = "The later warrant was not found.";
    private const string ForbiddenMessage = "You don't have permission to do this.";

    /// <summary>
    /// The warrant, tracked, when the caller can see it (their agency, the module on, the read permission, and for a
    /// sealed one the sealed-warrant permission, D21); otherwise "not found", so another agency's warrant, a sealed one
    /// and a hidden module all look the same as no warrant at all.
    /// </summary>
    public static async Task<Warrant> FindAsync(
        IApplicationDbContext db, Guid id, CancellationToken cancellationToken, bool includeDeleted = false)
    {
        var query = db.Warrants.AsQueryable();
        if (includeDeleted)
            query = query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]);
        return await query.WhereVisibleTo(db.Access).FirstOrDefaultAsync(w => w.Id == id, cancellationToken)
            ?? throw new InvalidOperationException(NotFoundMessage);
    }

    /// <summary>Refuses, as the pipeline would (403), a caller who lacks a permission the request's attribute cannot also name.</summary>
    public static void EnsurePermission(ICurrentUserContext user, string permission)
    {
        if (!user.HasPermission(permission))
            throw new UnauthorizedAccessException(ForbiddenMessage);
    }

    /// <summary>Refuses unless the caller holds one of the permissions (a request attribute names only one).</summary>
    public static void EnsureAnyPermission(ICurrentUserContext user, params string[] permissions)
    {
        if (!permissions.Any(user.HasPermission))
            throw new UnauthorizedAccessException(ForbiddenMessage);
    }

    /// <summary>
    /// Checks the details against the agency's picklists, charge catalog and state, and resolves the subject to an active
    /// name (a merged name resolves to its survivor, as every name link does). A picklist value the warrant already holds
    /// is accepted even if since deactivated or marked for another state (D4), so an agency can still correct an old
    /// warrant. Returns the details with the resolved subject.
    /// </summary>
    public static async Task<WarrantDetails> ResolveAsync(
        IApplicationDbContext db,
        ITenantProvider tenant,
        WarrantAgency agency,
        WarrantDetails details,
        Warrant? existing,
        CancellationToken cancellationToken)
    {
        // A warrant names a person, so entering or changing one needs the name index (rule book, "Visibility").
        if (!db.Access.CanReadNames)
            throw new UnauthorizedAccessException(ForbiddenMessage);

        var agencyId = tenant.GetAgencyId();
        var ids = new HashSet<Guid> { details.TypeId };
        ids.UnionWith(details.CautionIds);
        if (details.BondTypeId is { } bondTypeId)
            ids.Add(bondTypeId);
        var items = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && ids.Contains(p.Id))
            .Select(p => new { p.Id, p.PicklistType, p.Value, p.IsActive })
            .ToListAsync(cancellationToken);

        var keptCautions = existing?.Cautions.Select(c => c.CautionId).ToHashSet() ?? [];

        string Check(Guid id, string type, string what, bool kept)
        {
            var item = items.FirstOrDefault(i => i.Id == id && i.PicklistType == type)
                ?? throw Warrant.Invalid($"{what} is not one of the agency's choices.");
            if (kept)
                return item.Value;
            if (!item.IsActive)
                throw Warrant.Invalid($"{what} is no longer offered by the agency.");
            if (!StateMarkedValues.IsAvailableFor(item.Value, agency.State.Code))
                throw Warrant.Invalid($"{what} belongs to another state's law and cannot be used by an agency in {agency.State.Name}.");
            return item.Value;
        }

        Check(details.TypeId, PicklistTypes.WarrantType, "The warrant's type", existing?.TypeId == details.TypeId);
        var cautionValues = details.CautionIds
            .Select(id => Check(id, PicklistTypes.WarrantCaution, "A caution", keptCautions.Contains(id)))
            .ToList();
        if (details.BondTypeId is { } bondType)
            Check(bondType, PicklistTypes.WarrantBondType, "The bond type", existing?.BondTypeId == bondType);

        // D12: "other caution" (CMC 01) needs its words.
        if (cautionValues.Contains(NcicCautionCodes.Other) && string.IsNullOrWhiteSpace(details.CautionNote))
            throw Warrant.Invalid("\"Other caution\" needs the caution written in the caution note.");

        // Charges from the agency's own catalog (1.3 D32), active or already on the warrant.
        var chargeIds = details.Charges.Where(c => c.ChargeId is not null).Select(c => c.ChargeId!.Value).Distinct().ToList();
        if (chargeIds.Count > 0)
        {
            var kept = existing?.Charges.Where(c => c.ChargeId is not null).Select(c => c.ChargeId!.Value).ToHashSet() ?? [];
            var found = await db.Charges.AsNoTracking()
                .Where(c => c.AgencyId == agencyId && chargeIds.Contains(c.Id))
                .Select(c => new { c.Id, c.IsActive })
                .ToListAsync(cancellationToken);
            foreach (var id in chargeIds)
            {
                var charge = found.FirstOrDefault(c => c.Id == id)
                    ?? throw Warrant.Invalid("A charge is not in the agency's charge list.");
                if (!charge.IsActive && !kept.Contains(id))
                    throw Warrant.Invalid("A charge is no longer active in the agency's charge list.");
            }
        }

        // A closed warrant's facts are frozen (only its notes and paper location change), so its unchanged subject is
        // kept as it is, even when that name has since been deleted.
        if (existing is not null && !existing.IsActive() && details.SubjectNameId == existing.SubjectNameId)
            return details;

        // The warrant's own subject, kept unchanged, is found even when its name record is hidden from the writer (roadmap
        // 1.3, D15); a subject being chosen is found only as the writer can find it.
        var keptSubject = existing is not null && details.SubjectNameId == existing.SubjectNameId;
        var name = await ActiveNames.FindAsync(db, details.SubjectNameId, tenant.GetJurisdictionId(), cancellationToken, keptOnRecord: keptSubject)
            ?? throw new InvalidOperationException("Name record not found.");
        if (name.NameType == NameTypes.Business)
            throw Warrant.Invalid("The wanted person must be a person, not a business.");

        return details with { SubjectNameId = name.Id };
    }

    /// <summary>
    /// Whether the subject was younger than the agency's adult criminal age on the issue date (D20), from the date of
    /// birth on their name. A protective check (#284, D36): it reads the true date of birth whatever the caller may see,
    /// and shows it nowhere. Unknown birth dates are not juvenile.
    /// </summary>
    public static async Task RefreshJuvenileAsync(IApplicationDbContext db, Warrant warrant, CancellationToken cancellationToken)
    {
        var agency = await WarrantAgency.ReadAsync(db, warrant.AgencyId, cancellationToken);
        var nameId = warrant.SubjectNameId;
        var dateOfBirth = await db.Names.AsNoTracking()
            .ReadToDecide(db.Access)
            .Where(n => n.Id == nameId)
            .Select(n => n.DateOfBirth)
            .FirstOrDefaultAsync(cancellationToken);
        RefreshJuvenile(agency, warrant, dateOfBirth);
    }

    /// <summary>
    /// Works the juvenile flag out from a date of birth the caller already holds (a merge's survivor, whose merged fields
    /// are not saved yet), with the warrant's own agency's settings.
    /// </summary>
    public static async Task RefreshJuvenileForAgencyAsync(
        IApplicationDbContext db, Warrant warrant, DateTime? dateOfBirth, CancellationToken cancellationToken) =>
        RefreshJuvenile(await WarrantAgency.ReadAsync(db, warrant.AgencyId, cancellationToken), warrant, dateOfBirth);

    /// <summary>Works the juvenile flag out from a date of birth the caller already holds.</summary>
    public static void RefreshJuvenile(WarrantAgency agency, Warrant warrant, DateTime? dateOfBirth) =>
        warrant.SetSubjectIsJuvenile(
            PersonAge.On(dateOfBirth, warrant.IssuedOn.ToDateTime(TimeOnly.MinValue)) is { } years && years < agency.AdultCriminalAge);

    /// <summary>
    /// The advisories a save returns (never a refusal): a deceased subject (D34, read to decide) and another warrant of the
    /// agency with the same number from the same court (D25), both compared lower-cased.
    /// </summary>
    public static async Task<IReadOnlyList<WarrantAdvisoryDto>> AdvisoriesAsync(
        IApplicationDbContext db, Warrant warrant, CancellationToken cancellationToken)
    {
        var advisories = new List<WarrantAdvisoryDto>();

        var nameId = warrant.SubjectNameId;
        var deceased = await db.Names.AsNoTracking()
            .ReadToDecide(db.Access)
            .Where(n => n.Id == nameId)
            .Select(n => n.DeceasedDate)
            .FirstOrDefaultAsync(cancellationToken);
        if (deceased is not null)
            advisories.Add(new("subject-deceased",
                "The wanted person is recorded as deceased. Check the name record, and recall or cancel this warrant with the court."));

        var number = warrant.WarrantNumber.ToLowerInvariant();
        var court = warrant.IssuingCourtName.ToLowerInvariant();
        var id = warrant.Id;
        var duplicates = await db.Warrants.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .Where(w => w.Id != id && w.WarrantNumber.ToLower() == number && w.IssuingCourtName.ToLower() == court)
            .OrderBy(w => w.RecordNumber)
            .Select(w => w.RecordNumber)
            .Take(5)
            .ToListAsync(cancellationToken);
        if (duplicates.Count > 0)
            advisories.Add(new("possible-duplicate",
                $"This agency's file already holds a warrant with this number from this court (record {string.Join(", ", duplicates)}). " +
                "If it is the same warrant, close one of them as a duplicate."));
        return advisories;
    }

    /// <summary>The records a warrant links to must be the agency's and readable by the caller (D14); not found otherwise.</summary>
    public static async Task EnsureLinkableAsync(
        IApplicationDbContext db, Guid? incidentId, Guid? citationId, Guid? caseId, CancellationToken cancellationToken)
    {
        if (incidentId is { } incident && !await IsLinkableAsync(db, InvolvementOwnerTypes.Incident, incident, cancellationToken))
            throw new InvalidOperationException("Incident not found.");
        if (citationId is { } citation && !await IsLinkableAsync(db, InvolvementOwnerTypes.Citation, citation, cancellationToken))
            throw new InvalidOperationException("Citation not found.");
        if (caseId is { } @case && !await IsLinkableAsync(db, AttachmentOwnerTypes.Case, @case, cancellationToken))
            throw new InvalidOperationException("Case not found.");
    }

    /// <summary>The incident, citation or case is one the caller can read.</summary>
    public static Task<bool> IsLinkableAsync(IApplicationDbContext db, string recordType, Guid id, CancellationToken cancellationToken) => recordType switch
    {
        InvolvementOwnerTypes.Incident => db.Incidents.WhereVisibleTo(db.Access).AnyAsync(i => i.Id == id, cancellationToken),
        InvolvementOwnerTypes.Citation => db.Citations.WhereVisibleTo(db.Access).AnyAsync(c => c.Id == id, cancellationToken),
        AttachmentOwnerTypes.Case => db.CaseReadModels.WhereVisibleTo(db.Access).AnyAsync(c => c.Id == id, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(recordType), recordType, "A warrant is linked to no such record."),
    };
}
