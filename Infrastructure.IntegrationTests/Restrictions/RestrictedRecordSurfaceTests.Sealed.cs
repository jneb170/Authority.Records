using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.20 PR 7a, 3.3 D18: a sealed record, on the same surfaces. Only <c>restricted.sealed</c> opens it: not its author, a
/// contributor, a holder of every other permission there is, or its case's assignee.
/// </summary>
public sealed partial class RestrictedRecordSurfaceTests
{
    private void AlsoTheCustodian() => ActWith(new HashSet<string>(Acting.Permissions!) { Permissions.RestrictedSealed });

    /// <summary>Everything any role could be given but the custodian's own permission.</summary>
    private static readonly IReadOnlySet<string> AllButTheCustodians = Permissions.All.Except([Permissions.RestrictedSealed]).ToHashSet();

    [Theory]
    [InlineData(Reader.Outsider, false)]
    [InlineData(Reader.Author, true)]
    [InlineData(Reader.Contributor, true)]
    [InlineData(Reader.Holder, true)]
    public async Task A_sealed_report_shows_on_no_surface_but_to_the_custodian_of_records(Reader reader, bool qualifiesOtherwise)
    {
        var report = await ReportAsync();
        await SealAsync(RestrictableRecordTypes.Incident, report.IncidentId);

        ActAsReader(reader);
        AssertEverywhere(await IncidentSurfacesAsync(report), false, reader);

        // Nor with every other permission, whatever part they took in it.
        ActWith(AllButTheCustodians);
        AssertEverywhere(await IncidentSurfacesAsync(report), false, reader);

        // The custodian's opens the seal; what else the report carries still needs its own permission or part.
        ActAsReader(reader);
        AlsoTheCustodian();
        AssertEverywhere(await IncidentSurfacesAsync(report), qualifiesOtherwise, reader);
    }

    [Theory]
    [InlineData(Reader.Author)]
    [InlineData(Reader.Holder)]
    public async Task A_sealed_arrest_is_hidden_while_its_report_stays(Reader reader)
    {
        var report = await ReportAsync();
        await SealAsync(RestrictableRecordTypes.Arrest, report.ArrestId);

        ActAsReader(reader);
        AssertEverywhere(await ArrestSurfacesAsync(report), false, reader);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(report.IncidentId)));
        ActWith(AllButTheCustodians);
        AssertEverywhere(await ArrestSurfacesAsync(report), false, reader);

        ActAsReader(reader);
        AlsoTheCustodian();
        AssertEverywhere(await ArrestSurfacesAsync(report), true, reader);
    }

    /// <summary>The role itself: with the records clerk's beside it, as the roles page advises, it reads the report; alone it reads no record.</summary>
    [Fact]
    public async Task The_custodian_of_records_reads_a_sealed_report_with_the_records_role_beside_it()
    {
        var report = await ReportAsync();
        await SealAsync(RestrictableRecordTypes.Incident, report.IncidentId);

        ActAs(Outsider, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Records));
        Assert.Null(await Send(new GetIncidentByIdQuery(report.IncidentId)));
        Assert.NotNull(await Send(new GetArrestByIdQuery(report.ArrestId)));

        ActWith(RolePermissions.For(RoleNames.Records).Union(RolePermissions.For(RoleNames.CustodianOfRecords)).ToHashSet());
        Assert.NotNull(await Send(new GetIncidentByIdQuery(report.IncidentId)));

        ActWith(RolePermissions.For(RoleNames.CustodianOfRecords));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetIncidentByIdQuery(report.IncidentId)));

        // The seal lifted, everybody sees it as before.
        await SealAsync(RestrictableRecordTypes.Incident, report.IncidentId, sealedNow: false);
        ActWith(RolePermissions.For(RoleNames.Records));
        Assert.NotNull(await Send(new GetIncidentByIdQuery(report.IncidentId)));
    }
}
