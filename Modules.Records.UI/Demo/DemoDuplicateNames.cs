using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// One person entered twice, so the possible duplicate names queue has a pair for a visitor to compare and merge: the resident of the
/// welfare check, typed again with her first name misspelled by the officer who took her later call, with the same date of birth and phone.
/// Added once and last, after every other name has its number: when the second record is there, merged or not, nothing is added.
/// </summary>
internal static class DemoDuplicateNames
{
    internal const string LastName = "Whitaker", FirstName = "Eleanor", Misspelled = "Elenor";

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, ILogger logger)
    {
        try
        {
            var names = db.Names.IgnoreQueryFilters().AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && n.LastOrBusinessName.ToLower() == LastName.ToLower());
            if (await names.AnyAsync(n => n.FirstName!.ToLower() == Misspelled.ToLower()))
                return;
            var first = await names.Where(n => n.FirstName!.ToLower() == FirstName.ToLower() && !n.IsDeleted && n.MergedIntoNameId == null)
                .OrderBy(n => n.RecordNumber)
                .Select(n => new { n.Id, n.DateOfBirth, n.PrimaryPhone, n.SexId, n.RaceId })
                .FirstOrDefaultAsync();
            if (first is null)
                return; // Merged away or deleted by a visitor: there is nobody to enter twice.

            await using var scope = await DemoOfficers.SignedInAsync(sp, DemoOfficers.Chen.Email);
            await scope.ServiceProvider.GetRequiredService<ISender>().Send(new CreateNameCommand(
                NameTypes.Person, LastName, Misspelled, null, first.SexId, first.RaceId, first.DateOfBirth, null, null, null, null, null, null,
                null, null, null, null, null, IsCitizen: true, DeceasedDate: null, PrimaryPhone: first.PrimaryPhone,
                ReviewedMatchNameIds: [first.Id], NotDuplicateReason: "Entered from a phone call. To be compared with the older record."));
            // The scheduled scan would find the pair within the hour; a visitor may come sooner.
            await sp.GetRequiredService<ISender>().Send(new ScanNameDuplicatesCommand());
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the name entered twice.");
        }
    }
}
