using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Arrests;

/// <summary>Arrests with a custody record (post-MVP items 5 and 6), on a clock the test sets and with fixed dates.</summary>
public abstract class ArrestCustodyHarness : MasterIndexHarness
{
    protected static readonly TimeZoneInfo Central = AgencyTimeZone.FromConfigValue("America/Chicago");
    // 11:30 PM on 14 June 2026, US Central.
    protected static readonly DateTime ArrestedAt = new(2026, 6, 15, 4, 30, 0, DateTimeKind.Utc);

    private readonly SetClock _clock = new() { Now = ArrestedAt.AddHours(1) };
    private int _arrests;

    protected DateTime Now { get => _clock.Now; set => _clock.Now = value; }

    private sealed class SetClock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(_ => _clock);
        services.AddSingleton<IAgencyNameLookup, NoAgencyNames>();
    }

    /// <param name="noInstant">As a row the #134 backfill has not reached: its instant is not worked out yet.</param>
    /// <param name="offenseOn">The date of the offense, on the charge <paramref name="level"/> gives it.</param>
    protected async Task<Guid> ArrestAsync(
        OffenseLevel? level = null, string? type = null, bool noInstant = false, bool timeUnknown = false, DateTime? arrestedAtUtc = null, DateTime? born = null,
        DateOnly? offenseOn = null)
    {
        var number = $"A26-{++_arrests:0000}";
        var nameId = await CreateNameAsync($"HELD{_arrests}", "PAT", born ?? new DateTime(1980, 1, 1));
        var typeId = type is null ? (Guid?)null : await RoleAsync(PicklistTypes.ArrestType, type);
        var at = AgencyLocalTime.FromUtc(arrestedAtUtc ?? ArrestedAt, Central);
        if (timeUnknown)
            at = AgencyLocalTime.FromLocal(at.Local.Date, Central);
        await using var db = CreateDb();
        var arrest = new Arrest(JurisdictionId, Acting.AgencyId, nameId, at, timeUnknown, number, null, arrestTypeId: typeId);
        db.Arrests.Add(arrest);
        if (level is { } offense)
        {
            var charge = Charge.FromDpsList(JurisdictionId, Acting.AgencyId, $"9997{_arrests:0000}", $"OFFENSE {number}", "PC", "42.01", offense, 1, new DateOnly(2020, 1, 1));
            db.Charges.Add(charge);
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, arrest.Id, charge.Id, UserA, 1, offenseDate: offenseOn));
        }
        await db.SaveChangesAsync();
        if (noInstant)
            await db.Arrests.Where(a => a.Id == arrest.Id).ExecuteUpdateAsync(s => s
                .SetProperty(a => a.ArrestedAtUtc, (DateTime?)null).SetProperty(a => a.TimeZoneId, (string?)null));
        return arrest.Id;
    }

    protected static CustodyTime At(DateTime utc) => new(AgencyLocalTime.FromUtc(utc, Central).Local);

    protected async Task<ArrestCustodyDto> SaveAsync(Guid arrestId, SaveArrestCustodyCommand what)
    {
        await Send(what with { ArrestId = arrestId, ExpectedVersion = (await ReadAsync(arrestId)).Version });
        return await ReadAsync(arrestId);
    }

    protected async Task<ArrestCustodyDto> ReadAsync(Guid arrestId) => (await Send(new GetArrestCustodyQuery(arrestId)))!;

    protected Task<HashSet<Guid>> DueAsync() => FoundAsync(new(MagistrateDue: true, PageSize: 100));

    protected Task<HashSet<Guid>> PastAsync() => FoundAsync(new(PastCustodyLimit: true, PageSize: 100));

    protected Task<HashSet<Guid>> JuvenileDueAsync() => FoundAsync(new(JuvenileDue: true, PageSize: 100));

    private async Task<HashSet<Guid>> FoundAsync(GetArrestsPageQuery filter) => (await Send(filter)).Items.Select(a => a.Id).ToHashSet();

    protected Task SettingAsync(string key, string value) => Send(new SetAgencyConfigurationCommand(key, value));

    protected async Task StateIsAsync(string state)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, state));
        await db.SaveChangesAsync();
    }

    protected async Task BornAsync(Guid arrestId, DateTime born)
    {
        await using var db = CreateDb();
        var nameId = await db.Arrests.Where(a => a.Id == arrestId).Select(a => a.NameId).SingleAsync();
        await db.Names.Where(n => n.Id == nameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.DateOfBirth, born));
        // A save of the arrest works its restriction out again.
        db.Arrests.Single(a => a.Id == arrestId).UpdateNibrsArrestee(new NibrsArresteeDetails { Age = (2026 - born.Year).ToString() }, new UserModificationContext(UserA));
        await db.SaveChangesAsync();
    }

    /// <summary>Links the arrest to a new report on which this person is a victim with a pseudonym in force. Its id.</summary>
    protected async Task<Guid> LinkedWithVictimAsync(Guid arrestId, string last, string first, string pseudonym)
    {
        var incidentId = await LinkedAsync(arrestId);
        var victim = await CreateNameAsync(last, first, new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentId, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, pseudonym, VictimPseudonyms.SexOffense, null, new DateOnly(2026, 6, 10)));
        return incidentId;
    }

    protected async Task<Guid> LinkedAsync(Guid arrestId)
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-LNK"));
        await using var db = CreateDb();
        db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, arrestId, UserA));
        await db.SaveChangesAsync();
        return incidentId;
    }

    /// <summary>Saves the arrest's page as it is, but for its primary incident and the links it removes.</summary>
    protected async Task SavePageAsync(Guid arrestId, Guid? primaryIncidentId, params Guid[] remove)
    {
        await using var db = CreateDb();
        var arrest = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrestId);
        await Send(new SaveArrestPageCommand(arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum ?? string.Empty,
            PrimaryIncidentId: primaryIncidentId, IncidentIdsToRemove: remove, ExpectedVersion: arrest.ContentVersion));
    }

    /// <summary>Takes the arrest off the one incident it is linked to, by either request that does it.</summary>
    protected async Task UnlinkAsync(Guid arrestId, bool byThePage)
    {
        await using var db = CreateDb();
        var incidentId = await db.IncidentArrestLinks.Where(l => l.ArrestId == arrestId).Select(l => l.IncidentId).SingleAsync();
        if (byThePage)
            await SavePageAsync(arrestId, null, incidentId);
        else
            await Send(new UnlinkArrestFromIncidentCommand(arrestId, incidentId));
    }
}
