using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Commands.UpdateLocationDetails;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Organizations.SaveOrganizationDetails;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.PropertyItems.Commands.UpdatePropertyItemDetails;
using Modules.Records.Application.Vehicles.Commands;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// Gives a record save the version its record has now, as a page that has just loaded the record would
/// (1.25 cleanup B: every record save names the version it was made from, and a save without one is refused).
/// A flow test wraps the save it sends, <c>Send(Current(Provider, new SaveArrestPageCommand(...)))</c>, so the
/// save is checked against the record's present version. A version the test sets itself is kept, and a record
/// that does not exist gets an empty version, so the handler's own "not found" answers as before.
/// The rule itself is tested by the save validators' tests and <c>RecordVersionApiTests</c>, not through this.
/// </summary>
public static class TestRecordVersions
{
    public static T Current<T>(IServiceProvider provider, T command) where T : class
    {
        using var scope = provider.CreateScope();
        return Current(scope.ServiceProvider.GetRequiredService<AppDbContext>(), command);
    }

    public static T Current<T>(AppDbContext db, T command) where T : class => command switch
    {
        SaveIncidentPageCommand { ExpectedVersion: null } c =>
            (c with { ExpectedVersion = Version(db.Incidents, c.IncidentId) } as T)!,
        SaveArrestPageCommand { ExpectedVersion: null } c =>
            (c with { ExpectedVersion = Version(db.Arrests, c.ArrestId) } as T)!,
        SaveCitationPageCommand { ExpectedVersion: null } c =>
            (c with { ExpectedVersion = Version(db.Citations, c.CitationId) } as T)!,
        UpdateNameDetailsCommand { ExpectedVersion: null } c =>
            (c with { ExpectedVersion = Version(db.Names, c.NameId) } as T)!,
        SaveOrganizationDetailsCommand { ExpectedVersion: null } c =>
            (c with { ExpectedVersion = Version(db.Names, c.NameId) } as T)!,
        UpdateLocationDetailsCommand { ExpectedVersion: null } c =>
            (c with { ExpectedVersion = Version(db.Locations, c.LocationId) } as T)!,
        SaveLocationCommand { ExpectedVersion: null } c =>
            (c with { ExpectedVersion = Version(db.Locations, c.LocationId) } as T)!,
        UpdateNarrativeContentCommand { ExpectedVersion: null } c =>
            (c with { ExpectedVersion = Version(db.Narratives, c.NarrativeId) } as T)!,
        UpdatePropertyItemDetailsCommand { ExpectedVersion: null } c =>
            (c with { ExpectedVersion = Version(db.PropertyItems, c.PropertyItemId) } as T)!,
        UpdateVehicleDetailsCommand { ExpectedVersion: null } c =>
            (c with { ExpectedVersion = Version(db.Vehicles, c.VehicleId) } as T)!,
        _ => command,
    };

    private static Guid Version<TRecord>(DbSet<TRecord> records, Guid id) where TRecord : class =>
        records.IgnoreQueryFilters().AsNoTracking()
            .Where(r => EF.Property<Guid>(r, "Id") == id)
            .Select(r => EF.Property<Guid>(r, "ContentVersion"))
            .FirstOrDefault();
}
