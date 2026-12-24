using System.Data.Common;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.TakeOverCitationLock;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.TakeOverLocationLock;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;
using Modules.Records.Application.Narratives.Commands.TakeOverNarrativeLock;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Locks;

/// <summary>
/// Roadmap 1.27: whoever lost a lock is told why under the pseudonyms the record's own texts are shown under (the owner's ruling of
/// 24 December 2026 for an arrest's). On an approved report the reason is an amendment's: that case is in
/// <c>ArrestReviewPseudonymTests</c>.
/// </summary>
public sealed class LockTakeoverPseudonymTests : FieldContactHarness
{
    private const string Written = "Alma Pseudovictim is waiting on it.";
    private const string Shown = "[A.B.] is waiting on it.";
    private static readonly IReadOnlySet<string> Holder = Permissions.All.ToHashSet();
    private static readonly IReadOnlySet<string> NonHolder = Permissions.All.Except([Permissions.RecordsPseudonym]).ToHashSet();

    private readonly CapturingAuditWriter _audit = new();
    private readonly SavesDuringAnUnlink _otherSaves = new();
    private readonly SavesBeforeNarrativesAreRead _earlierSaves = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(_audit);
        services.ConfigureDbContext<SqliteTestAppDbContext>(o => o.AddInterceptors(_otherSaves, _earlierSaves));
    }

    /// <summary>Other requests, answered just before the next query that reads narratives.</summary>
    private sealed class SavesBeforeNarrativesAreRead : DbCommandInterceptor
    {
        public Func<Task>? Next { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Next is { } saves && command.CommandText.Contains("FROM \"Narratives\"", StringComparison.Ordinal))
            {
                Next = null;
                await saves();
            }
            return result;
        }
    }

    /// <summary>
    /// The officer's lock on a record of this type, on or linked to an incident where Alma Pseudovictim has the pseudonym "A.B.", taken over by
    /// the supervisor for the reason <see cref="Written"/>. The officer acts after.
    /// </summary>
    private async Task<(Guid RecordId, Guid Pseudonym)> TakenOverAsync(LockableRecord type, string? narrativeOf = null)
    {
        var (contact, incident, _, other, pseudonym) = await VictimAsync();
        ActWith(Holder);
        var id = type switch
        {
            LockableRecord.Incident => incident,
            LockableRecord.Arrest => await ArrestOnAsync(incident, other),
            LockableRecord.Citation => await CitationOnAsync(incident),
            LockableRecord.FieldContact => contact,
            _ when narrativeOf == NarrativeOwnerTypes.Arrest => await NarrativeAsync(NarrativeOwnerTypes.Arrest, await ArrestOnAsync(incident, other)),
            _ => await NarrativeAsync(NarrativeOwnerTypes.Incident, incident),
        };
        await Send(Acquire(type, id));
        await SupervisorTakesOverAsync(type, id);
        return (id, pseudonym);
    }

    /// <summary>The supervisor takes over the officer's lock for the reason <see cref="Written"/>, and does <paramref name="then"/>. The officer acts after.</summary>
    private async Task SupervisorTakesOverAsync(LockableRecord type, Guid id, Func<Task>? then = null)
    {
        ActAs(Supervisor, AgencyA);
        ActInRole(RoleNames.Supervisor, Holder);
        await Send(TakeOver(type, id));
        if (then is not null)
            await then();
        ActAs(Officer, AgencyA);
    }

    private static IRequest Acquire(LockableRecord type, Guid id) => type switch
    {
        LockableRecord.Incident => new AcquireIncidentLockCommand(id),
        LockableRecord.Arrest => new AcquireArrestLockCommand(id),
        LockableRecord.Citation => new AcquireCitationLockCommand(id),
        LockableRecord.FieldContact => new AcquireFieldContactLockCommand(id),
        LockableRecord.Location => new AcquireLocationLockCommand(id),
        _ => new AcquireNarrativeLockCommand(id),
    };

    private static IRequest TakeOver(LockableRecord type, Guid id) => type switch
    {
        LockableRecord.Incident => new TakeOverIncidentLockCommand(id, Written),
        LockableRecord.Arrest => new TakeOverArrestLockCommand(id, Written),
        LockableRecord.Citation => new TakeOverCitationLockCommand(id, Written),
        LockableRecord.FieldContact => new TakeOverFieldContactLockCommand(id, Written),
        LockableRecord.Location => new TakeOverLocationLockCommand(id, Written),
        _ => new TakeOverNarrativeLockCommand(id, Written),
    };

    private async Task<Guid> ArrestOnAsync(Guid incident, Guid arrestee)
    {
        var arrest = await ArrestAsync(arrestee);
        await using var db = CreateDb();
        db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident, arrest, Officer));
        await db.SaveChangesAsync();
        return arrest;
    }

    private async Task<Guid> CitationOnAsync(Guid incident)
    {
        var citation = await CitationAsync();
        await using var db = CreateDb();
        db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incident, citation, Officer));
        await db.SaveChangesAsync();
        return citation;
    }

    private async Task<Guid> NarrativeAsync(string ownerType, Guid ownerId)
    {
        var number = await Send(new CreateNarrativeCommand(ownerType, ownerId, "Transport", "He was driven to the station."));
        await using var db = CreateDb();
        return await db.Narratives.Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();
    }

    private IEnumerable<AuditAccessEntry> RowsShowing(Guid pseudonym) => _audit.Entries.Where(e =>
        e.RequestName == nameof(GetLockTakeoverNoticeQuery) && e.Subjects.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonym)));

    [Theory]
    [InlineData(LockableRecord.Incident, null)]
    [InlineData(LockableRecord.Arrest, null)]
    [InlineData(LockableRecord.FieldContact, null)]
    [InlineData(LockableRecord.Narrative, NarrativeOwnerTypes.Incident)]
    [InlineData(LockableRecord.Narrative, NarrativeOwnerTypes.Arrest)]
    public async Task Whoever_lost_a_lock_is_told_why_with_the_victims_pseudonym(LockableRecord type, string? narrativeOf)
    {
        var (id, pseudonym) = await TakenOverAsync(type, narrativeOf);
        _audit.Clear();

        ActWith(NonHolder);
        var notice = (await Send(new GetLockTakeoverNoticeQuery(id)))!;
        Assert.Equal((Supervisor, Shown), (notice.TakenByUserId, notice.Reason));
        Assert.Empty(RowsShowing(pseudonym));

        // One who may see the name is told what was typed, and the audit log says that they were shown it.
        ActWith(Holder);
        Assert.Equal(Written, (await Send(new GetLockTakeoverNoticeQuery(id)))!.Reason);
        Assert.Single(RowsShowing(pseudonym));
    }

    /// <summary>A record on two incidents goes by both, whichever of them protects the victim.</summary>
    [Fact]
    public async Task An_arrest_on_two_incidents_goes_by_each_of_them()
    {
        var (_, incident, _, other, _) = await VictimAsync();
        ActWith(Holder);
        foreach (var protectingFirst in new[] { true, false })
        {
            var unprotected = await CreateIncidentAsync();
            var arrest = await ArrestOnAsync(protectingFirst ? incident : unprotected, other);
            await using (var db = CreateDb())
            {
                db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, protectingFirst ? unprotected : incident, arrest, Officer));
                await db.SaveChangesAsync();
            }
            ActWith(Holder);
            await Send(Acquire(LockableRecord.Arrest, arrest));
            await SupervisorTakesOverAsync(LockableRecord.Arrest, arrest);

            ActWith(NonHolder);
            Assert.Equal(Shown, (await Send(new GetLockTakeoverNoticeQuery(arrest)))!.Reason);
        }
    }

    /// <summary>Whoever may delete a narrative may restore it, so one that is deleted goes on holding its arrest on the incident.</summary>
    [Fact]
    public async Task The_reason_for_a_deleted_narratives_lock_holds_the_arrest_too()
    {
        var (_, incident, _, other, _) = await VictimAsync();
        ActWith(Holder);
        var arrest = await ArrestOnAsync(incident, other);
        var narrative = await NarrativeAsync(NarrativeOwnerTypes.Arrest, arrest);
        await Send(Acquire(LockableRecord.Narrative, narrative));
        await SupervisorTakesOverAsync(LockableRecord.Narrative, narrative, () => Send(new SoftDeleteNarrativeCommand(narrative)));
        await using (var db = CreateDb())
            Assert.False(await db.Narratives.AnyAsync(n => n.Id == narrative));

        ActWith(NonHolder);
        await RefusedAsync(ArrestPseudonyms.HeldCode, () => Send(new UnlinkArrestFromIncidentCommand(arrest, incident)));
    }

    /// <summary>
    /// The lock of a narrative that names nobody is taken over for a reason that does, while its arrest is being taken off the incident. Once the
    /// unlink has asked and before it saves, it is refused as out of date, and when sent again because of the reason. Before it has read the
    /// narrative, because of the reason at once. Missed, it would tell the officer the name.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_takeover_while_the_arrest_leaves_the_incident_is_not_missed(bool beforeTheNarrativeIsRead)
    {
        var (_, incident, _, other, _) = await VictimAsync();
        ActWith(Holder);
        var arrest = await ArrestOnAsync(incident, other);
        var narrative = await NarrativeAsync(NarrativeOwnerTypes.Arrest, arrest);
        await Send(Acquire(LockableRecord.Narrative, narrative));
        async Task TakenOverMeanwhileAsync()
        {
            await SupervisorTakesOverAsync(LockableRecord.Narrative, narrative);
            ActWith(NonHolder);
        }

        ActWith(NonHolder);
        if (beforeTheNarrativeIsRead)
        {
            _earlierSaves.Next = TakenOverMeanwhileAsync;
        }
        else
        {
            _otherSaves.Next = TakenOverMeanwhileAsync;
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Send(new UnlinkArrestFromIncidentCommand(arrest, incident)));
        }
        await RefusedAsync(ArrestPseudonyms.HeldCode, () => Send(new UnlinkArrestFromIncidentCommand(arrest, incident)));
        Assert.Null(_otherSaves.Next);
        Assert.Null(_earlierSaves.Next);
        Assert.Equal(Shown, (await Send(new GetLockTakeoverNoticeQuery(narrative)))!.Reason);
    }

    /// <summary>
    /// A location is on no incident: the name of a protected person whose place it is is left out of the reason as it is out of the place's comments (roadmap
    /// 1.12), though nothing else that was typed about the place says who lives there. Of another place the reason is told as typed, as its comments are.
    /// </summary>
    [Fact]
    public async Task On_a_protected_persons_home_the_reason_does_not_say_whose_it_is()
    {
        var (_, _, victim, other, pseudonym) = await VictimAsync();
        ActWith(Holder);
        var (hers, theirs) = (await HomeAsync(victim, "4512"), await HomeAsync(other, "77"));
        foreach (var home in new[] { hers, theirs })
        {
            await Send(Acquire(LockableRecord.Location, home));
            await SupervisorTakesOverAsync(LockableRecord.Location, home);
        }
        _audit.Clear();

        ActWith(NonHolder);
        var notice = (await Send(new GetLockTakeoverNoticeQuery(hers)))!;
        Assert.Equal((Supervisor, $"{PseudonymText.Withheld} is waiting on it."), (notice.TakenByUserId, notice.Reason));
        Assert.Equal(Written, (await Send(new GetLockTakeoverNoticeQuery(theirs)))!.Reason);
        Assert.Empty(_audit.Entries);

        ActWith(Holder);
        Assert.Equal(Written, (await Send(new GetLockTakeoverNoticeQuery(hers)))!.Reason);
        Assert.Equal(Written, (await Send(new GetLockTakeoverNoticeQuery(theirs)))!.Reason);
        Assert.Single(RowsShowing(pseudonym));

        async Task<Guid> HomeAsync(Guid person, string number)
        {
            var record = await Send(new CreateLocationCommand("Harborview Ln", "Plano", number, Kind: LocationKinds.Address));
            await using var db = CreateDb();
            var home = await db.Locations.Where(l => l.RecordNumber == record).Select(l => l.Id).SingleAsync();
            await db.Names.Where(n => n.Id == person).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, home));
            return home;
        }
    }

    /// <summary>A citation's own screens keep the true name (the owner's ruling of 6 December 2026), and so does its notice.</summary>
    [Fact]
    public async Task On_a_citation_the_reason_is_told_as_typed()
    {
        var (id, _) = await TakenOverAsync(LockableRecord.Citation);
        ActWith(NonHolder);
        Assert.Equal(Written, (await Send(new GetLockTakeoverNoticeQuery(id)))!.Reason);
    }
}
