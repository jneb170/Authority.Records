using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Picklists.Commands.ImportNcicCodeTable;

public sealed class ImportNcicCodeTableHandler : IRequestHandler<ImportNcicCodeTableCommand, NcicCodeTableImportResult>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ISender _sender;

    public ImportNcicCodeTableHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ISender sender)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _sender = sender;
    }

    public async Task<NcicCodeTableImportResult> Handle(ImportNcicCodeTableCommand request, CancellationToken cancellationToken)
    {
        // ImportNcicCodeTableValidator has already refused a type with no table.
        var table = NcicCodeTables.For(request.PicklistType)!;
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        // Defaults first: where the system has its own wording for an NCIC code (Brown rather
        // than BROWN), the list should get that, as it would have on first use.
        await _sender.Send(new SeedDefaultPicklistItemsCommand(request.PicklistType), cancellationToken);

        var existing = await _dbContext.PicklistItems
            .Where(p => p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId && p.PicklistType == request.PicklistType)
            .Select(p => new { p.Value, p.Label, p.IsActive, p.SortOrder })
            .ToListAsync(cancellationToken);

        var codes = table.Codes;
        var tableValues = codes.Select(c => c.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var notInTable = existing
            .Where(e => !tableValues.Contains(e.Value))
            .OrderBy(e => e.SortOrder).ThenBy(e => e.Value, StringComparer.OrdinalIgnoreCase)
            .Select(e => new NcicCodeNotInTable(e.Value, e.Label, e.IsActive))
            .ToList();

        var added = PicklistItem.ImportCodeTable(
            jurisdictionId,
            agencyId,
            request.PicklistType,
            $"the NCIC {table.NcicField} table ({NcicCodeTables.SourceRelease})",
            codes,
            existing.Select(e => e.Value),
            firstSortOrder: existing.Count == 0 ? 0 : existing.Max(e => e.SortOrder) + 1);

        if (added.Count > 0)
        {
            _dbContext.PicklistItems.AddRange(added);
            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                // If the list changed since it was read, the unique index on agency, type and
                // value refused a code another request added at the same moment, and loading
                // again will work. Any other failure (a provider error, a timeout) is not a race
                // and surfaces as it is. Nothing from this load was saved either way.
                if (!await ListChangedSinceReadAsync(request.PicklistType, existing.Count, cancellationToken))
                    throw;
                throw new InvalidOperationException(
                    "Another change to this picklist was saved while the NCIC codes were loading. Load them again.", ex);
            }
        }

        return new NcicCodeTableImportResult(added.Count, codes.Count - added.Count, notInTable);
    }

    private async Task<bool> ListChangedSinceReadAsync(string picklistType, int countWhenRead, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var now = await _dbContext.PicklistItems
            .AsNoTracking()
            .CountAsync(p => p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId && p.PicklistType == picklistType,
                cancellationToken);
        return now != countWhenRead;
    }
}
