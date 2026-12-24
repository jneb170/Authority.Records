using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Incidents;

/// <summary>Incidents with a family violence section (post-MVP item 7), on a clock the test sets and with fixed dates.</summary>
public abstract class FamilyViolenceHarness : MasterIndexHarness
{
    protected static readonly TimeZoneInfo Central = AgencyTimeZone.FromConfigValue("America/Chicago");
    // 11:30 PM on 14 June 2026, US Central.
    protected static readonly DateTime Occurred = new(2026, 6, 15, 4, 30, 0, DateTimeKind.Utc);

    private readonly SetClock _clock = new() { Now = Occurred.AddHours(3) };

    protected DateTime Now { get => _clock.Now; set => _clock.Now = value; }

    protected CapturingAuditWriter Audit { get; } = new();

    private sealed class SetClock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(_ => _clock);
        services.AddSingleton<IAuditWriter>(Audit);
    }

    protected static CustodyTime At(DateTime utc) => new(AgencyLocalTime.FromUtc(utc, Central).Local);

    /// <summary>An incident of 14 June 2026, reported as it happened.</summary>
    protected async Task<Guid> ReportAsync()
    {
        var incidentId = await CreateIncidentAsync(open: false, number: NextIncidentNumber("26-FV"));
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        db.Entry(incident).Property(nameof(Incident.OccurredOn)).CurrentValue = Occurred;
        db.Entry(incident).Property(nameof(Incident.ReportedOnUtc)).CurrentValue = Occurred;
        await db.SaveChangesAsync();
        return incidentId;
    }

    protected async Task<Guid> OnReportAsync(Guid incidentId, string last, string first, string role = "Victim", string nameType = NameTypes.Person) =>
        await OnReportAsync(incidentId, await CreateNameAsync(last, nameType == NameTypes.Person ? first : null, nameType == NameTypes.Person ? new DateTime(1985, 4, 2) : null,
            nameType: nameType), role);

    protected async Task<Guid> OnReportAsync(Guid incidentId, Guid nameId, string role = "Victim") =>
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, role)));

    protected async Task<Guid> NameOfAsync(Guid involvementId)
    {
        await using var db = CreateDb();
        return await db.NameInvolvements.Where(x => x.Id == involvementId).Select(x => x.NameId).SingleAsync();
    }

    /// <summary>An aggravated assault with a victim of this relationship to its one offender. The victim's name record, where the segment names one.</summary>
    protected async Task AssaultAsync(Guid incidentId, string relationship, Guid? victimNameId = null)
    {
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13A", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "20", Weapons = [new NibrsWeapon("20")],
        }));
        await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = "36", Sex = "M", Race = "W" }));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I", NameId = victimNameId, OffenseCodes = ["13A"], Age = "41", Sex = "F", Race = "W", Injuries = ["L"], Circumstances = ["06"],
            Relationships = [new NibrsRelationship(1, relationship)],
        }));
    }

    protected async Task<FamilyViolenceDto> ReadAsync(Guid incidentId) => (await Send(new GetFamilyViolenceQuery(incidentId)))!;

    protected async Task<FamilyViolenceDto> SaveAsync(Guid incidentId, FamilyViolenceInput section)
    {
        await Send(new SaveFamilyViolenceCommand(incidentId, (await ReadAsync(incidentId)).Version, section with { Victims = section.Victims ?? [] }));
        return await ReadAsync(incidentId);
    }

    /// <summary>What was read, as a screen sends it back.</summary>
    protected static FamilyViolenceInput Input(FamilyViolenceDto read)
    {
        static CustodyTime? Time(CustodyTimeDto? time) => time is null ? null : new(time.At);
        return new(read.Answer, read.ChildrenPresent, read.DeadlyWeapon, read.EarlierViolence, read.OrderRequestedBy, read.FosterHome, Time(read.FosterHomeReportedAt),
            read.SuspectMilitary, Time(read.MilitaryNoticeAt),
            [.. read.Victims.Select(v => new FamilyViolenceVictimInput(v.InvolvementId, Time(v.NoticeGivenAt), v.NoticeNotGiven, v.BreathingImpeded, v.Injury, v.InjuriesPhotographed, v.Lethality))]);
    }

    protected Task SettingAsync(string key, string value) => Send(new SetAgencyConfigurationCommand(key, value));

    protected async Task StateIsAsync(string state)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, state));
        await db.SaveChangesAsync();
    }

    protected static string[] CodesOf(FamilyViolenceDto read) => [.. read.Points.Select(p => p.Code)];
}
