using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Projections;

/// <summary>
/// The arrest and citation "not in the future" rules read the agency's configured
/// <see cref="ConfigurationKeys.TimeZoneId"/> through the real pipeline, and compare the record's
/// wall-clock time with the agency's wall clock rather than UTC (#134).
/// </summary>
public sealed class AgencyFutureDateRuleTests : ProjectionHarness
{
    private static TimeZoneInfo Zone(string id) => TimeZoneInfo.FindSystemTimeZoneById(id);

    private static DateTime NowIn(string zoneId) => AgencyTimeZone.ToAgencyTime(DateTime.UtcNow, Zone(zoneId));

    [Fact]
    public async Task DefaultCentralAgency_RejectsAnArrestAheadOfItsClock_ThoughBeforeUtcNow()
    {
        var nameId = await CreateNameAsync();
        var aheadOfCentral = NowIn("America/Chicago").AddHours(2); // still at least three hours before UTC now

        var ex = await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateArrestCommand(nameId, aheadOfCentral, [])));

        Assert.Contains(ex.Errors, e => e.PropertyName == nameof(CreateArrestCommand.ArrestedAt));
        Assert.True(await Send(new CreateArrestCommand(nameId, NowIn("America/Chicago").AddMinutes(-1), [])) > 0);
    }

    [Fact]
    public async Task ConfiguredZone_IsUsed_ForArrestsAndCitations()
    {
        // Tokyo is ahead of UTC, so a Tokyo wall-clock time an hour ago is after UTC now.
        await SetTimeZoneAsync("Asia/Tokyo");
        var nameId = await CreateNameAsync();
        var anHourAgoInTokyo = NowIn("Asia/Tokyo").AddHours(-1);

        Assert.True(await Send(new CreateArrestCommand(nameId, anHourAgoInTokyo, [])) > 0);
        Assert.True(await Send(new CreateCitationCommand("Traffic stop", anHourAgoInTokyo, [])) > 0);

        var aheadOfTokyo = NowIn("Asia/Tokyo").AddMinutes(10);
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateArrestCommand(nameId, aheadOfTokyo, [])));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateCitationCommand("Traffic stop", aheadOfTokyo, [])));
    }

    private async Task SetTimeZoneAsync(string zoneId)
    {
        using var scope = Provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyId, ConfigurationKeys.TimeZoneId, zoneId));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> CreateNameAsync()
    {
        var record = (await Send(new CreateNameCommand(
            "Person", "Smith", "John", null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null))).RecordNumber;
        return (await Send(new GetNameByRecordNumberQuery(record)))!.Id;
    }
}
