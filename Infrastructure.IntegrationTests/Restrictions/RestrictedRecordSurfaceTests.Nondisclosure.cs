using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.20, 3.3 D15: a report under an order of nondisclosure, on the same surfaces. The agency's own readers see it as they
/// did, by default; where the agency keeps such records to a permission, only its holders do, whatever part anybody else took in it.
/// </summary>
public sealed partial class RestrictedRecordSurfaceTests
{
    private void AlsoSeesNondisclosed() => ActWith(new HashSet<string>(Acting.Permissions!) { Permissions.RestrictedNondisclosure });

    private void WithoutNondisclosed() => ActWith(new HashSet<string>(Acting.Permissions!.Except([Permissions.RestrictedNondisclosure])));

    private async Task KeepNondisclosedToItsPermissionAsync(string access = NondisclosureAccesses.PermissionOnly)
    {
        var (user, agency, permissions) = Acting;
        ActAs(UserA, AgencyA);
        // Going back opens every such record, so it takes the permission as well (the settings catalog).
        ActWith(new HashSet<string> { Permissions.AdminConfig, Permissions.RestrictedNondisclosure });
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, access));
        ActAs(user, agency);
        ActWith(permissions);
    }

    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Contributor, true)]
    [InlineData(Reader.Holder, true)]
    public async Task A_report_under_an_order_of_nondisclosure_is_seen_inside_as_before_until_the_agency_keeps_it_to_a_permission(
        Reader reader, bool qualifiesOtherwise)
    {
        var report = await ReportAsync();
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, report.IncidentId);

        // The default: the order adds nothing to what the report's own marks ask.
        ActAsReader(reader);
        WithoutNondisclosed();
        AssertEverywhere(await IncidentSurfacesAsync(report), qualifiesOtherwise, reader);

        // Kept to the permission: nobody's part opens it, and the permission opens nothing but this mark.
        await KeepNondisclosedToItsPermissionAsync();
        AssertEverywhere(await IncidentSurfacesAsync(report), false, reader);
        AlsoSeesNondisclosed();
        AssertEverywhere(await IncidentSurfacesAsync(report), qualifiesOtherwise, reader);

        // And open again at once when the agency goes back.
        await KeepNondisclosedToItsPermissionAsync(NondisclosureAccesses.AllReaders);
        WithoutNondisclosed();
        AssertEverywhere(await IncidentSurfacesAsync(report), qualifiesOtherwise, reader);
    }

    [Theory]
    [InlineData(Reader.Author)]
    [InlineData(Reader.Holder)]
    public async Task An_arrest_kept_to_the_nondisclosure_permission_is_hidden_while_its_report_stays(Reader reader)
    {
        var report = await ReportAsync();
        await KeepNondisclosedToItsPermissionAsync();
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, report.ArrestId);

        ActAsReader(reader);
        WithoutNondisclosed();
        AssertEverywhere(await ArrestSurfacesAsync(report), false, reader);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(report.IncidentId)));

        AlsoSeesNondisclosed();
        AssertEverywhere(await ArrestSurfacesAsync(report), true, reader);
    }
}
