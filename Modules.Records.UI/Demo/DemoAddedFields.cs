using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.AddedFields;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The fields of the demo agency's own on its incident reports (roadmap 4.11): the setting that switches them on, which no other agency
/// has yet (D17), and one field, the address a citizen's online report came from. Runs until the agency has the setting stored; after
/// that nothing is touched again, so a field a visiting administrator changed or deleted is not brought back before the nightly reset.
/// </summary>
internal static class DemoAddedFields
{
    internal const string ExampleName = "Reporter's IP address";

    internal const string ExampleHelp = "The internet address an online report was sent from.";

    public static async Task EnsureSafelyAsync(AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            if (await db.AgencyConfigurations.IgnoreQueryFilters()
                    .AnyAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.AddedFieldsEnabled))
                return;
            var field = AddedField.Create(
                jurisdictionId, agencyId, ExampleName, ExampleHelp,
                new AddedFieldRules(AddedFieldKind.IpAddress, AboutRole: "ReportingParty"), position: 1, DateTime.UtcNow);
            field.SetActive(true);
            db.AddedFields.Add(field);
            db.AgencyConfigurations.Add(new AgencyConfiguration(
                jurisdictionId, agencyId, ConfigurationKeys.AddedFieldsEnabled, AddedFieldsAvailability.On));
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // The rows that failed are not left for the next step's save to try again.
            db.ChangeTracker.Clear();
            logger.LogWarning(ex, "Demo dataset: could not add the demo agency's own field for incident reports.");
        }
    }
}
