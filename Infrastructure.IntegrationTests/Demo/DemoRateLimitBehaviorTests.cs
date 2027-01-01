using System.Reflection;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Lookups;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Evidence.DigitalEvidence;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Entities.Lookups;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Demo;

/// <summary>
/// Exercises <see cref="DemoRateLimitBehavior{TRequest,TResponse}"/> against a real in-memory
/// SQLite database: the shared public demo account is capped on how many records it can create
/// per rolling window and on how many bytes a single write may carry, while real users are
/// untouched.
/// </summary>
public sealed class DemoRateLimitBehaviorTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _demoUserId = Guid.NewGuid();

    /// <summary>The custody key a context needs to save an evidence item's first event (roadmap 1.11, D21).</summary>
    private readonly TestCustodyKeys _custodyKeys = new();

    public DemoRateLimitBehaviorTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<ITenantProvider>(_ => new TestTenantProvider(_jurisdictionId, _agencyId));
        services.AddScoped<IDomainEventDispatcher, TestDomainEventDispatcher>();
        services.AddSingleton(_custodyKeys.Ring);

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task DemoUser_AtCreateLimit_IsRejected()
    {
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 3, WindowMinutes = 60 };
        await SeedIncidentsAsync(_demoUserId, DateTime.UtcNow, count: 3);

        var nextCalled = false;
        var ex = await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            Handle(SampleCommand(), isDemo: true, options, () => nextCalled = true));

        Assert.Contains("3 new records", ex.Message);
        Assert.False(nextCalled); // rejected before the handler runs
    }

    [Fact]
    public async Task DemoUser_UnderCreateLimit_PassesThrough()
    {
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 3, WindowMinutes = 60 };
        await SeedIncidentsAsync(_demoUserId, DateTime.UtcNow, count: 2);

        var nextCalled = false;
        await Handle(SampleCommand(), isDemo: true, options, () => nextCalled = true);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task DemoUser_OldRecordsOutsideWindow_DoNotCount()
    {
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 3, WindowMinutes = 60 };
        // 5 records, but created 2 hours ago — outside the 60-minute window.
        await SeedIncidentsAsync(_demoUserId, DateTime.UtcNow.AddHours(-2), count: 5);

        var nextCalled = false;
        await Handle(SampleCommand(), isDemo: true, options, () => nextCalled = true);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task NonDemoUser_IsNeverRateLimited()
    {
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 3, WindowMinutes = 60 };
        await SeedIncidentsAsync(_demoUserId, DateTime.UtcNow, count: 10); // well over the cap

        var nextCalled = false;
        await Handle(SampleCommand(), isDemo: false, options, () => nextCalled = true);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task DemoUser_OversizedWrite_IsRejected()
    {
        // High create cap so only the size limit can trip.
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 1000, MaxBytesPerWrite = 512 };
        var huge = SampleCommand(new string('x', 4096)); // ~4 KB description

        var nextCalled = false;
        var ex = await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            Handle(huge, isDemo: true, options, () => nextCalled = true));

        Assert.Contains("too large", ex.Message);
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task NonDemoUser_OversizedWrite_IsAllowed()
    {
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 1000, MaxBytesPerWrite = 512 };
        var huge = SampleCommand(new string('x', 4096));

        var nextCalled = false;
        await Handle(huge, isDemo: false, options, () => nextCalled = true);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task MugshotUpload_IsExemptFromSizeCap_ForDemoUser()
    {
        // The mugshot command carries image bytes well over the text cap, but enforces its
        // own 5 MB / image-type limit, so it opts out of the per-write size cap.
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 1000, MaxBytesPerWrite = 512 };
        var upload = new UploadMugshotCommand("Name", Guid.NewGuid(), "f.jpg", "image/jpeg",
            Content: new byte[4096]);

        var nextCalled = false;
        await HandleUpload(upload, isDemo: true, options, () => nextCalled = true);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task MugshotUpload_CountsAgainstTheCreateCap()
    {
        // Mugshot uploads create a record too, so they share the demo creation bucket.
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 3, WindowMinutes = 60 };
        await SeedIncidentsAsync(_demoUserId, DateTime.UtcNow, count: 3); // bucket already full

        var upload = new UploadMugshotCommand("Name", Guid.NewGuid(), "f.jpg", "image/jpeg",
            Content: new byte[4096]);

        var nextCalled = false;
        await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            HandleUpload(upload, isDemo: true, options, () => nextCalled = true));

        Assert.False(nextCalled);
    }

    [Fact]
    public async Task Attachments_CountAgainstTheCreateCap_AndAnUploadIsExemptFromTheSizeCap()
    {
        // Roadmap 1.8, A4: a file attached is a record created, and its size is the validator's (A6), not the text cap's.
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 3, WindowMinutes = 60, MaxBytesPerWrite = 16 };
        await SeedAttachmentsAsync(_demoUserId, count: 2, sizeBytes: 1);
        var upload = new AddAttachmentCommand(AttachmentOwnerTypes.Incident, Guid.NewGuid(), null!, "ScenePhotograph",
            "A title much longer than the sixteen bytes the text cap allows");

        var nextCalled = false;
        await RunBehavior<AddAttachmentCommand, AttachmentDto?>(upload, null, isDemo: true, options, () => nextCalled = true);
        Assert.True(nextCalled);

        await SeedAttachmentsAsync(_demoUserId, count: 1, sizeBytes: 1); // the bucket is full now
        nextCalled = false;
        await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            RunBehavior<AddAttachmentCommand, AttachmentDto?>(upload, null, isDemo: true, options, () => nextCalled = true));
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task A_demo_accounts_upload_past_the_demos_file_space_is_refused()
    {
        // Roadmap 1.8, A4: removed files and every agency's count, since their files stay on the disk until the reset.
        var options = new DemoRateLimitOptions { MaxAttachmentTotalMegabytes = 1 };
        await SeedAttachmentsAsync(_demoUserId, count: 2, sizeBytes: 400 * 1024, removeOne: true, otherAgencies: true);
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenant = new FixedTenantProvider(_jurisdictionId, _demoUserId);

        await AttachmentDemoSpace.EnsureRoomAsync(db, new StubCurrentUser(true), tenant, options, 224 * 1024, CancellationToken.None);
        var refused = await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            AttachmentDemoSpace.EnsureRoomAsync(db, new StubCurrentUser(true), tenant, options, 224 * 1024 + 1, CancellationToken.None));
        Assert.Equal(AttachmentDemoSpace.FullMessage, refused.Message);

        // Not a demo account, or the limit off: no limit.
        await AttachmentDemoSpace.EnsureRoomAsync(db, new StubCurrentUser(false), tenant, options, 10 * 1024 * 1024, CancellationToken.None);
        await AttachmentDemoSpace.EnsureRoomAsync(db, new StubCurrentUser(true), tenant, new DemoRateLimitOptions { MaxAttachmentTotalMegabytes = 0 },
            10 * 1024 * 1024, CancellationToken.None);
    }

    [Fact]
    public async Task A_visitors_lookups_have_a_limit_of_their_own_over_a_day_in_every_agency_and_a_refused_one_counts()
    {
        // Roadmap 1G.1, D31. No create cap applies: a lookup is no record.
        var options = new DemoRateLimitOptions { MaxLookupsPerDay = 3, MaxCreatesPerWindow = 1 };
        await SeedLookupsAsync(_demoUserId, DateTime.UtcNow.AddHours(-25), _agencyId, _agencyId, _agencyId);
        await SeedLookupsAsync(Guid.NewGuid(), DateTime.UtcNow.AddHours(-1), _agencyId, _agencyId, _agencyId);
        await SeedLookupsAsync(_demoUserId, DateTime.UtcNow.AddHours(-23), _agencyId, Guid.NewGuid());
        var ask = new RunLookupCommand(Guid.NewGuid(), LookupKind.Vehicle, new LookupFields { PlateNumber = "KZR4471", PlateState = "TX" }, null, null, "Stop on Main", null, null, null);

        var ran = 0;
        Task<RunLookupResult> Run(bool isDemo, DemoRateLimitOptions limits) => RunBehavior(ask, new RunLookupResult(ask.Id, 60), isDemo, limits, () => ran++);
        await Run(isDemo: true, options);
        Assert.Equal(1, ran);

        await SeedLookupsAsync(_demoUserId, DateTime.UtcNow, _agencyId); // the third, refused as the others were
        var refused = await Assert.ThrowsAsync<DemoLimitExceededException>(() => Run(isDemo: true, options));
        Assert.Equal("The demo allows 3 simulated lookups in 24 hours. Please try again later.", refused.Message);
        Assert.Equal(1, ran);

        await Run(isDemo: false, options);
        await Run(isDemo: true, new DemoRateLimitOptions { MaxLookupsPerDay = 0, MaxCreatesPerWindow = 1 });
        Assert.Equal(3, ran);
    }

    /// <summary>One refused lookup in each of the agencies given.</summary>
    private async Task SeedLookupsAsync(Guid userId, DateTime atUtc, params Guid[] agencies)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var agency in agencies)
            db.Lookups.Add(Lookup.Refused(new LookupAsking(Guid.NewGuid(), _jurisdictionId, agency, userId, LookupKind.Vehicle, 1, null, null, null, null, atUtc), LookupRefusal.NotConnected));
        await db.SaveChangesAsync();
    }

    private async Task SeedAttachmentsAsync(Guid userId, int count, long sizeBytes, bool removeOne = false, bool otherAgencies = false)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            // Each on a record of its own; in agencies of their own when asked, since the space is the demo jurisdiction's.
            var file = new AttachmentFactory().Create(_jurisdictionId, otherAgencies ? Guid.NewGuid() : _agencyId, AttachmentOwnerTypes.Incident, Guid.NewGuid(), 1,
                new AttachmentDetails(null, "Seeded", null, null),
                new AttachmentFile("seeded.jpg", "image/jpeg", sizeBytes, new string('a', 64)), AttachmentScanStatuses.NotScanned, userId);
            if (removeOne && i == 0)
                file.Remove("Added in error.", userId);
            db.Attachments.Add(file);
            ids.Add(file.Id);
        }
        await db.SaveChangesAsync();
        await db.Attachments.IgnoreQueryFilters()
            .Where(x => ids.Contains(x.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedBy, userId).SetProperty(x => x.CreatedAt, DateTime.UtcNow));
    }

    [Fact]
    public async Task Vehicles_CountAgainstTheCreateCap_AndAPlateRecordIsRefusedAtIt()
    {
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 3, WindowMinutes = 60 };
        await SeedVehiclesAsync(_demoUserId, count: 2);

        var plate = new RecordVehiclePlateCommand(Guid.NewGuid(),
            new VehiclePlateInput("ABC1234", null, true, null, false, null, null, null, null, null));
        var nextCalled = false;
        await RunBehavior<RecordVehiclePlateCommand, RecordVehiclePlateResult>(plate, new RecordVehiclePlateResult(Guid.NewGuid(), []),
            isDemo: true, options, () => nextCalled = true);
        Assert.True(nextCalled);

        await SeedVehiclesAsync(_demoUserId, count: 1); // the bucket is full now
        nextCalled = false;
        await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            RunBehavior<RecordVehiclePlateCommand, RecordVehiclePlateResult>(plate, new RecordVehiclePlateResult(Guid.NewGuid(), []),
                isDemo: true, options, () => nextCalled = true));
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task A_NIBRS_preparation_counts_against_the_create_cap_and_is_refused_at_it()
    {
        // Roadmap 1.15 PR 6b (the owner's answer on #664, question 3): a preparation creates a submission, and the demo grants
        // nibrs.submit to its Supervisor, so a visitor's preparations are creates.
        Assert.True(typeof(IRateLimitedCommand).IsAssignableFrom(typeof(PrepareNibrsSubmissionCommand)));
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 2, WindowMinutes = 60 };
        var prepare = new PrepareNibrsSubmissionCommand(2026, 10);

        await SeedSubmissionsAsync(_demoUserId, count: 1);
        var nextCalled = false;
        await RunBehavior<PrepareNibrsSubmissionCommand, Guid>(prepare, Guid.NewGuid(), isDemo: true, options, () => nextCalled = true);
        Assert.True(nextCalled);

        await SeedSubmissionsAsync(_demoUserId, count: 1); // two preparations in the window: the bucket is full
        nextCalled = false;
        await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            RunBehavior<PrepareNibrsSubmissionCommand, Guid>(prepare, Guid.NewGuid(), isDemo: true, options, () => nextCalled = true));
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task An_evidence_intake_counts_against_the_create_cap_and_is_refused_at_it()
    {
        // Roadmap 1.11 PR 3b: taking an item into evidence creates a record, counted by the per-visitor create quota (the
        // spec's request table).
        Assert.True(typeof(IRateLimitedCommand).IsAssignableFrom(typeof(TakeEvidenceInCommand)));
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 2, WindowMinutes = 60, MaxCreatesPerWindowAllVisitors = 0 };
        var intake = new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, Guid.NewGuid(), Guid.NewGuid(), EvidenceCustodyReason.Evidence,
            "GeneralEvidence", new EvidenceValuesInput(1), DropOffLocationId: Guid.NewGuid());
        var taken = new EvidenceTakenIn(Guid.NewGuid(), "EV-2026-000001", Guid.NewGuid(), 2);

        await SeedEvidenceItemsAsync(_demoUserId, count: 1);
        var nextCalled = false;
        await RunBehavior<TakeEvidenceInCommand, EvidenceTakenIn>(intake, taken, isDemo: true, options, () => nextCalled = true);
        Assert.True(nextCalled);

        await SeedEvidenceItemsAsync(_demoUserId, count: 1); // two items taken in within the window: the bucket is full
        nextCalled = false;
        await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            RunBehavior<TakeEvidenceInCommand, EvidenceTakenIn>(intake, taken, isDemo: true, options, () => nextCalled = true));
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task Evidence_items_count_toward_the_cap_shared_by_every_visitor()
    {
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 100, WindowMinutes = 60, MaxCreatesPerWindowAllVisitors = 2 };
        var intake = new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, Guid.NewGuid(), Guid.NewGuid(), EvidenceCustodyReason.Evidence,
            "GeneralEvidence", new EvidenceValuesInput(1), DropOffLocationId: Guid.NewGuid());
        var taken = new EvidenceTakenIn(Guid.NewGuid(), "EV-2026-000001", Guid.NewGuid(), 2);
        // Two other visitors each took one item in.
        await SeedEvidenceItemsAsync(Guid.NewGuid(), count: 1);
        await SeedEvidenceItemsAsync(Guid.NewGuid(), count: 1);

        var nextCalled = false;
        await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            RunBehavior<TakeEvidenceInCommand, EvidenceTakenIn>(intake, taken, isDemo: true, options, () => nextCalled = true));
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task An_evidence_count_and_each_full_batch_of_its_scans_count_against_the_create_cap()
    {
        // Roadmap 1.11 PR 6: a count is a record, and its lines are kept for ever and need no item, so a full batch of them is
        // as much as one.
        Assert.True(typeof(IRateLimitedCommand).IsAssignableFrom(typeof(OpenEvidenceInventoryCommand)));
        Assert.True(typeof(IRateLimitedCommand).IsAssignableFrom(typeof(RecordInventoryScansCommand)));
        var scan = new RecordInventoryScansCommand(Guid.NewGuid(), Guid.NewGuid(), ["STRAY-1"]);
        async Task<bool> AllowedAsync(DemoRateLimitOptions options)
        {
            var nextCalled = false;
            try
            {
                await RunBehavior<RecordInventoryScansCommand, EvidenceInventoryScansRecorded>(scan, new(scan.InventoryId, 1, []), isDemo: true, options, () => nextCalled = true);
            }
            catch (DemoLimitExceededException)
            {
                Assert.False(nextCalled);
            }
            return nextCalled;
        }
        DemoRateLimitOptions Mine(int limit) => new() { MaxCreatesPerWindow = limit, WindowMinutes = 60, MaxCreatesPerWindowAllVisitors = 0 };
        DemoRateLimitOptions Shared(int limit) => new() { MaxCreatesPerWindow = 100, WindowMinutes = 60, MaxCreatesPerWindowAllVisitors = limit };

        await SeedEvidenceCountAsync(_demoUserId, scans: EvidenceInventory.MaxScans - 1); // the count, and not yet a batch
        Assert.True(await AllowedAsync(Mine(2)));
        Assert.False(await AllowedAsync(Mine(1)));
        await SeedEvidenceCountAsync(_demoUserId, scans: EvidenceInventory.MaxScans + 1); // two counts and two batches
        Assert.True(await AllowedAsync(Mine(5)));
        Assert.False(await AllowedAsync(Mine(4)));

        await SeedEvidenceCountAsync(Guid.NewGuid(), scans: EvidenceInventory.MaxScans); // another visitor's count and batch
        Assert.True(await AllowedAsync(Mine(5)));
        Assert.True(await AllowedAsync(Shared(7)));
        Assert.False(await AllowedAsync(Shared(6)));
    }

    [Fact]
    public async Task A_digital_evidence_reference_counts_against_both_create_caps_withdrawn_or_not()
    {
        // Roadmap 1.11 PR 8: a reference is a row kept for ever, and a visitor could name as many as they liked.
        Assert.True(typeof(IRateLimitedCommand).IsAssignableFrom(typeof(AddDigitalEvidenceReferenceCommand)));
        var add = new AddDigitalEvidenceReferenceCommand(Guid.NewGuid(), "BodyWornCamera", "AX-1", "Arrest", DateTime.UtcNow.AddDays(-1), null);
        async Task<bool> AllowedAsync(int mine, int shared)
        {
            var nextCalled = false;
            try
            {
                await RunBehavior<AddDigitalEvidenceReferenceCommand, Guid>(add, Guid.NewGuid(), isDemo: true,
                    new DemoRateLimitOptions { MaxCreatesPerWindow = mine, WindowMinutes = 60, MaxCreatesPerWindowAllVisitors = shared }, () => nextCalled = true);
            }
            catch (DemoLimitExceededException)
            {
                Assert.False(nextCalled);
            }
            return nextCalled;
        }

        // The report that names it was created before the window: only the references count.
        await SeedDigitalEvidenceAsync(_demoUserId, withdrawn: false);
        Assert.True(await AllowedAsync(mine: 2, shared: 0));
        await SeedDigitalEvidenceAsync(_demoUserId, withdrawn: true);
        Assert.False(await AllowedAsync(mine: 2, shared: 0));

        await SeedDigitalEvidenceAsync(Guid.NewGuid(), withdrawn: false); // another visitor's
        Assert.True(await AllowedAsync(mine: 3, shared: 4));
        Assert.False(await AllowedAsync(mine: 3, shared: 3));
    }

    [Fact]
    public async Task A_hold_on_evidence_and_a_release_count_against_both_create_caps()
    {
        // Roadmap 1.11 PR 4a: each is a row kept for ever, and a visitor could place as many as they liked.
        Assert.True(typeof(IRateLimitedCommand).IsAssignableFrom(typeof(PlaceEvidenceHoldCommand)));
        Assert.True(typeof(IRateLimitedCommand).IsAssignableFrom(typeof(ReleaseDerivedHoldCommand)));
        var place = new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, Guid.NewGuid());
        async Task<bool> AllowedAsync(int mine, int shared)
        {
            var nextCalled = false;
            try
            {
                await RunBehavior<PlaceEvidenceHoldCommand, Guid>(place, Guid.NewGuid(), isDemo: true,
                    new DemoRateLimitOptions { MaxCreatesPerWindow = mine, WindowMinutes = 60, MaxCreatesPerWindowAllVisitors = shared }, () => nextCalled = true);
            }
            catch (DemoLimitExceededException)
            {
                Assert.False(nextCalled);
            }
            return nextCalled;
        }

        await SeedHoldAndLiftAsync(_demoUserId); // the hold and its lift
        Assert.True(await AllowedAsync(mine: 3, shared: 0));
        Assert.False(await AllowedAsync(mine: 2, shared: 0));
        await SeedHoldAndLiftAsync(Guid.NewGuid()); // another visitor's
        Assert.True(await AllowedAsync(mine: 3, shared: 5));
        Assert.False(await AllowedAsync(mine: 3, shared: 4));
    }

    /// <summary>A hold on a report and its lift, both by <paramref name="userId"/> now, their creator stamped afterwards.</summary>
    private async Task SeedHoldAndLiftAsync(Guid userId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var (now, visitor) = (DateTime.UtcNow, new EvidencePerson(userId, "A visitor", null));
        var hold = EvidenceHold.OnReport(_jurisdictionId, _agencyId, InvolvementOwnerTypes.Incident, Guid.NewGuid(),
            new EvidenceHoldTerms(EvidenceHoldReason.LegalHold, null, null, null), visitor, now);
        var lift = EvidenceHoldRelease.Lift(hold, null, "No longer needed.", null, null, visitor, now);
        db.EvidenceHolds.Add(hold);
        db.EvidenceHoldReleases.Add(lift);
        await db.SaveChangesAsync();
        await db.EvidenceHolds.IgnoreQueryFilters().Where(h => h.Id == hold.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(h => h.CreatedBy, userId).SetProperty(h => h.CreatedAt, now));
        await db.EvidenceHoldReleases.IgnoreQueryFilters().Where(r => r.Id == lift.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedBy, userId).SetProperty(r => r.CreatedAt, now));
    }

    [Fact]
    public async Task A_field_contact_counts_against_both_create_caps_deleted_or_not()
    {
        // Roadmap 1.17, D25.
        var create = new CreateFieldContactCommand(new FieldContactEntry());
        async Task<bool> AllowedAsync(int mine, int shared)
        {
            var nextCalled = false;
            try
            {
                await RunBehavior<CreateFieldContactCommand, FieldContactSavedDto>(create, new FieldContactSavedDto(Guid.NewGuid(), 1, default, false, false, Guid.NewGuid()),
                    isDemo: true, new DemoRateLimitOptions { MaxCreatesPerWindow = mine, WindowMinutes = 60, MaxCreatesPerWindowAllVisitors = shared }, () => nextCalled = true);
            }
            catch (DemoLimitExceededException)
            {
                Assert.False(nextCalled);
            }
            return nextCalled;
        }

        await SeedFieldContactAsync(_demoUserId, deleted: false);
        Assert.True(await AllowedAsync(mine: 2, shared: 0));
        await SeedFieldContactAsync(_demoUserId, deleted: true);
        Assert.False(await AllowedAsync(mine: 2, shared: 0));

        await SeedFieldContactAsync(Guid.NewGuid(), deleted: false); // another visitor's
        Assert.True(await AllowedAsync(mine: 3, shared: 4));
        Assert.False(await AllowedAsync(mine: 3, shared: 3));
    }

    [Fact]
    public async Task A_hold_on_a_field_contact_and_a_proposal_to_dispose_of_one_count_against_both_create_caps()
    {
        // Roadmap 1.17 PR 8b: a demo visitor may place and propose, and each is a row that stays when it is released or withdrawn.
        Assert.True(typeof(IRateLimitedCommand).IsAssignableFrom(typeof(PlaceFieldContactHoldCommand)));
        Assert.True(typeof(IRateLimitedCommand).IsAssignableFrom(typeof(ProposeFieldContactDisposalCommand)));
        var place = new PlaceFieldContactHoldCommand(Guid.NewGuid(), "A claim.", new DateOnly(2026, 12, 31));
        async Task<bool> AllowedAsync(int mine, int shared)
        {
            var nextCalled = false;
            try
            {
                await RunBehavior<PlaceFieldContactHoldCommand, Guid>(place, Guid.NewGuid(), isDemo: true,
                    new DemoRateLimitOptions { MaxCreatesPerWindow = mine, WindowMinutes = 60, MaxCreatesPerWindowAllVisitors = shared }, () => nextCalled = true);
            }
            catch (DemoLimitExceededException)
            {
                Assert.False(nextCalled);
            }
            return nextCalled;
        }

        await SeedContactHoldAndProposalAsync(_demoUserId);
        Assert.True(await AllowedAsync(mine: 3, shared: 0));
        Assert.False(await AllowedAsync(mine: 2, shared: 0));
        await SeedContactHoldAndProposalAsync(Guid.NewGuid()); // another visitor's
        Assert.True(await AllowedAsync(mine: 3, shared: 5));
        Assert.False(await AllowedAsync(mine: 3, shared: 4));
    }

    /// <summary>A released hold on a contact and a withdrawn proposal, by <paramref name="userId"/> now; the contact is from before the window.</summary>
    private async Task SeedContactHoldAndProposalAsync(Guid userId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contactId = await SeedFieldContactAsync(userId, deleted: false);
        await db.FieldContacts.IgnoreQueryFilters().Where(c => c.Id == contactId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CreatedAt, DateTime.UtcNow.AddDays(-2)));
        var contact = await db.FieldContacts.IgnoreQueryFilters().SingleAsync(c => c.Id == contactId);
        var today = DateOnly.FromDateTime(contact.ContactedAtUtc);
        var hold = contact.PlaceHold("A claim.", today.AddDays(30), today, new UserModificationContext(userId));
        db.FieldContactHolds.Add(hold);
        var proposal = FieldContactDisposal.Propose(_jurisdictionId, _agencyId, [contact], "PS4125-05b", "The period is over.", true, DateTime.UtcNow, userId);
        proposal.Withdraw(DateTime.UtcNow, userId);
        db.FieldContactDisposals.Add(proposal);
        await db.SaveChangesAsync();
        await db.FieldContactHolds.IgnoreQueryFilters().Where(h => h.Id == hold.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(h => h.PlacedByUserId, userId).SetProperty(h => h.PlacedAtUtc, DateTime.UtcNow));
        await db.FieldContactDisposals.IgnoreQueryFilters().Where(d => d.Id == proposal.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.CreatedBy, userId).SetProperty(d => d.CreatedAt, DateTime.UtcNow));
    }

    private async Task<Guid> SeedFieldContactAsync(Guid userId, bool deleted)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // At a place found in the index, entered before the window: only the contacts count.
        var place = new LocationFactory().Create(_jurisdictionId, "Main St", "Austin", streetNumber: "100");
        db.Locations.Add(place);
        var contact = TestFieldContacts.New(_jurisdictionId, _agencyId, place.Id, userId, TestFieldContacts.Unidentified(30, 40));
        if (deleted)
            contact.SoftDelete(userId, "Entered twice.");
        db.FieldContacts.Add(contact);
        await db.SaveChangesAsync();
        await db.Locations.IgnoreQueryFilters().Where(l => l.Id == place.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.CreatedAt, DateTime.UtcNow.AddDays(-2)));
        await db.FieldContacts.IgnoreQueryFilters().Where(c => c.Id == contact.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CreatedBy, userId).SetProperty(c => c.CreatedAt, DateTime.UtcNow));
        return contact.Id;
    }

    /// <summary>A reference on a report of its own, added by <paramref name="userId"/> now, its creator stamped afterwards.</summary>
    private async Task SeedDigitalEvidenceAsync(Guid userId, bool withdrawn)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var next = await db.DigitalEvidenceReferences.IgnoreQueryFilters().CountAsync() + 1;
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = _jurisdictionId,
            AgencyId = _agencyId,
            Details = new IncidentDetails { IncidentNum = $"26-DE{next:D3}", LocalNum = "", Description = "Test", CFSNum = "" },
        });
        var now = DateTime.UtcNow;
        var reference = DigitalEvidenceReference.Add(_jurisdictionId, _agencyId, incident.Id, "BodyWornCamera", $"AX-{next}", "Arrest",
            now.AddDays(-1), null, userId, now);
        if (withdrawn)
            reference.Withdraw("Wrong recording.", userId, now);
        db.Incidents.Add(incident);
        db.DigitalEvidenceReferences.Add(reference);
        await db.SaveChangesAsync();
        await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.CreatedBy, Guid.NewGuid()).SetProperty(i => i.CreatedAt, now.AddDays(-2)));
        await db.DigitalEvidenceReferences.IgnoreQueryFilters().Where(r => r.Id == reference.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedBy, userId).SetProperty(r => r.CreatedAt, now));
    }

    /// <summary>An open count of an empty location with <paramref name="scans"/> unknown tags scanned in it by <paramref name="userId"/>, its creator stamped afterwards.</summary>
    private async Task SeedEvidenceCountAsync(Guid userId, int scans)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var next = await db.EvidenceStorageLocations.IgnoreQueryFilters().CountAsync() + 1;
        var visitor = new EvidencePerson(userId, "Demo Visitor", null);
        var shelf = EvidenceStorageLocation.Create(_jurisdictionId, _agencyId, $"SHELF-{next}", "Shelf", EvidenceLocationKind.Shelf,
            isTemporary: false, address: null, sortOrder: 0, parent: null);
        var place = new EvidencePlace(shelf.Id, $"SHELF-{next} Shelf", IsTemporary: false, IsActive: true);
        var (count, lines) = EvidenceInventory.Open(_jurisdictionId, _agencyId, EvidenceInventoryKind.Inventory, place, shelf.Path, visitor, visitor, null, [], [], DateTime.UtcNow);
        db.EvidenceStorageLocations.Add(shelf);
        db.EvidenceInventories.Add(count);
        db.EvidenceInventoryLines.AddRange(lines);
        foreach (var batch in Enumerable.Range(1, scans).Select(i => new EvidenceScan($"STRAY-{i}", null, null)).Chunk(EvidenceInventory.MaxScans))
            db.EvidenceInventoryLines.AddRange(count.RecordScans(place, shelf.Path, batch, visitor, DateTime.UtcNow));
        await db.SaveChangesAsync();
        await db.EvidenceInventories.IgnoreQueryFilters().Where(c => c.Id == count.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CreatedBy, userId).SetProperty(c => c.CreatedAt, DateTime.UtcNow));
    }

    /// <summary>
    /// Items taken in by <paramref name="userId"/> now, through the aggregate (an item is saved only with its first event), their
    /// creator stamped afterwards as the other seeds here do.
    /// </summary>
    private async Task SeedEvidenceItemsAsync(Guid userId, int count)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var next = await db.EvidenceItems.IgnoreQueryFilters().CountAsync() + 1;
        var officer = new EvidencePerson(userId, "Demo Visitor", null);
        // The drop locker and each property item are real rows: the item's foreign keys name them.
        var drop = EvidenceStorageLocation.Create(_jurisdictionId, _agencyId, $"DROP-{next}", "Drop locker", EvidenceLocationKind.Locker,
            isTemporary: true, address: null, sortOrder: 0, parent: null);
        db.EvidenceStorageLocations.Add(drop);
        var locker = new EvidencePlace(drop.Id, $"DROP-{next} Drop locker", IsTemporary: true, IsActive: true);
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var property = new PropertyItem(_jurisdictionId, _agencyId, new PropertyItemDetails
            {
                PropertyDescriptionCode = "07", SerialNumberState = PropertySerialStates.None, Description = "Backpack",
            });
            db.PropertyItems.Add(property);
            var copy = ReportPropertySnapshot.Of(property, userId);
            var (item, submitted) = EvidenceItem.TakeIn(
                new EvidenceIntake(_jurisdictionId, _agencyId, $"DEMO-{next + i:D4}", property.Id, InvolvementOwnerTypes.Incident, Guid.NewGuid(), 1,
                    copy, new EvidenceClassification(EvidenceCustodyReason.Evidence, "GeneralEvidence", EvidenceRetentionClasses.General, null, null),
                    new EvidenceStateRules([], RecordsPawnshop: false, RecordedStolen: false), new EvidencePackage(1, null, null, null, null, null), null),
                EvidenceDropOff.IntoLocation(locker), null, new EvidenceAct(officer, DateTime.UtcNow));
            db.EvidenceItems.Add(item);
            db.EvidenceCustodyEvents.Add(submitted);
            ids.Add(item.Id);
        }
        await db.SaveChangesAsync();
        await db.EvidenceItems.IgnoreQueryFilters()
            .Where(x => ids.Contains(x.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedBy, userId).SetProperty(x => x.CreatedAt, DateTime.UtcNow));
    }

    private async Task SeedSubmissionsAsync(Guid userId, int count)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var next = await db.NibrsSubmissions.IgnoreQueryFilters().CountAsync() + 1;
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            // A discarded one still counts: deleting or discarding never gives a create back.
            var submission = new NibrsSubmissionFactory().Prepare(_jurisdictionId, _agencyId, 2026, 9, next + i,
                NibrsSubmissionFormat.TexasDpsFlatFile, "TX1234500", reportsCargoTheft: false, zeroReportRequested: false,
                new DateOnly(2026, 10, 15), userId);
            submission.MarkFailed("A test.", DateTime.UtcNow);
            submission.Discard(userId, confirmedNotUploaded: false, DateTime.UtcNow);
            db.NibrsSubmissions.Add(submission);
            ids.Add(submission.Id);
        }
        await db.SaveChangesAsync();
        await db.NibrsSubmissions.IgnoreQueryFilters()
            .Where(x => ids.Contains(x.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedBy, userId).SetProperty(x => x.CreatedAt, DateTime.UtcNow));
    }

    private async Task SeedVehiclesAsync(Guid userId, int count)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var vehicle = new Vehicle(_jurisdictionId, _agencyId, new VehicleDetails { MakeCode = "HOND" }, DateTime.UtcNow.Date);
            db.Vehicles.Add(vehicle);
            ids.Add(vehicle.Id);
        }
        await db.SaveChangesAsync();
        await db.Vehicles.IgnoreQueryFilters()
            .Where(x => ids.Contains(x.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedBy, userId).SetProperty(x => x.CreatedAt, DateTime.UtcNow));
    }

    [Fact]
    public async Task DemoVisitor_WhenAllVisitorsTogetherHitSharedCap_IsRejected()
    {
        // Issue #90: each visitor now has their own quota, so a jurisdiction-wide cap bounds the total.
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 30, MaxCreatesPerWindowAllVisitors = 5, WindowMinutes = 60 };
        await SeedIncidentsAsync(Guid.NewGuid(), DateTime.UtcNow, count: 3);
        await SeedIncidentsAsync(Guid.NewGuid(), DateTime.UtcNow, count: 2);

        var nextCalled = false;
        var ex = await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            Handle(SampleCommand(), isDemo: true, options, () => nextCalled = true));

        Assert.Contains("demo is busy", ex.Message);
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task DemoVisitor_OtherVisitorsRecords_DoNotUseTheirOwnQuota()
    {
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 3, MaxCreatesPerWindowAllVisitors = 100, WindowMinutes = 60 };
        await SeedIncidentsAsync(Guid.NewGuid(), DateTime.UtcNow, count: 10); // someone else's records

        var nextCalled = false;
        await Handle(SampleCommand(), isDemo: true, options, () => nextCalled = true);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task DemoVisitor_SharedCap_IgnoresOtherJurisdictions()
    {
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 30, MaxCreatesPerWindowAllVisitors = 2, WindowMinutes = 60 };
        await SeedIncidentsAsync(Guid.NewGuid(), DateTime.UtcNow, count: 5, jurisdictionId: Guid.NewGuid());

        var nextCalled = false;
        await Handle(SampleCommand(), isDemo: true, options, () => nextCalled = true);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task DemoVisitor_AdminTestDataRun_DoesNotUseTheSharedCap()
    {
        // Issue #131: an Admin generated 600 records with /admin/test-data; a new visitor must
        // still be able to create one.
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 30, MaxCreatesPerWindowAllVisitors = 5, WindowMinutes = 60 };
        var admin = Guid.NewGuid();
        await SeedIncidentsAsync(admin, DateTime.UtcNow, count: 20);

        var nextCalled = false;
        await Handle(SampleCommand(), isDemo: true, options, () => nextCalled = true,
            demoAccounts: [_demoUserId]);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task DemoVisitor_SharedCap_CountsOnlyDemoAccountRecords()
    {
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 30, MaxCreatesPerWindowAllVisitors = 5, WindowMinutes = 60 };
        var visitorA = Guid.NewGuid();
        var visitorB = Guid.NewGuid();
        var admin = Guid.NewGuid();
        await SeedIncidentsAsync(admin, DateTime.UtcNow, count: 50);
        await SeedIncidentsAsync(visitorA, DateTime.UtcNow, count: 2);
        await SeedIncidentsAsync(visitorB, DateTime.UtcNow, count: 2);

        // 4 visitor records: under the cap of 5 though 54 records were made in the window.
        var nextCalled = false;
        await Handle(SampleCommand(), isDemo: true, options, () => nextCalled = true,
            demoAccounts: [_demoUserId, visitorA, visitorB]);
        Assert.True(nextCalled);

        // One more visitor record reaches the cap: the quota still protects the public demo.
        await SeedIncidentsAsync(visitorB, DateTime.UtcNow, count: 1);
        nextCalled = false;
        var ex = await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            Handle(SampleCommand(), isDemo: true, options, () => nextCalled = true,
                demoAccounts: [_demoUserId, visitorA, visitorB]));
        Assert.Contains("demo is busy", ex.Message);
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task DemoVisitor_TheirOwnRecords_CountTowardTheSharedCap()
    {
        var options = new DemoRateLimitOptions { MaxCreatesPerWindow = 30, MaxCreatesPerWindowAllVisitors = 3, WindowMinutes = 60 };
        await SeedIncidentsAsync(_demoUserId, DateTime.UtcNow, count: 3);

        await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            Handle(SampleCommand(), isDemo: true, options, () => { }, demoAccounts: [_demoUserId]));
    }

    private static CreateIncidentCommand SampleCommand(string description = "test") =>
        new(new IncidentDetails { IncidentNum = "INC-1", LocalNum = "L-1", Description = description });

    /// <summary>
    /// A visitor who takes the records clerk's role holds the court order permissions, but the demo is one database that every visitor
    /// shares: nothing that changes an order runs for them, and what only reads the register does.
    /// </summary>
    [Fact]
    public async Task DemoUser_ChangingACourtOrder_IsRejected_AndARealUserIsNot()
    {
        var options = new DemoRateLimitOptions();
        var change = new HoldCourtOrderCommand(Guid.NewGuid(), null, "Waiting for the court.", null);

        var reached = 0;
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            RunBehavior<HoldCourtOrderCommand, Unit>(change, Unit.Value, isDemo: true, options, () => reached++));
        Assert.Equal("court-order.demo", refused.Code);
        Assert.Equal(0, reached);

        await RunBehavior<HoldCourtOrderCommand, Unit>(change, Unit.Value, isDemo: false, options, () => reached++);
        Assert.Equal(1, reached);
    }

    /// <summary>Every request of the register that changes something is refused, one added later too; no query is.</summary>
    [Fact]
    public void EveryChangeOfACourtOrder_AndNoOtherRequest_IsWhatAVisitorIsRefused()
    {
        var requests = typeof(LogCourtOrderCommand).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<RequiresPermissionAttribute>() is not null).ToList();
        var refused = requests.Where(CourtOrderRules.ChangesCourtOrder).ToHashSet();

        Assert.Equal(
            requests.Where(t => t.Namespace == typeof(LogCourtOrderCommand).Namespace && t.Name.EndsWith("Command", StringComparison.Ordinal)
                && t.GetCustomAttribute<AuditedAttribute>()!.Kind == AuditKind.Change).OrderBy(t => t.Name).Select(t => t.Name),
            refused.OrderBy(t => t.Name).Select(t => t.Name));
        Assert.Contains(typeof(LogCourtOrderCommand), refused);
        Assert.Contains(typeof(ConfirmCourtOrderScopeCommand), refused);
        Assert.DoesNotContain(typeof(GetCourtOrdersQuery), refused);
    }

    /// <param name="demoAccounts">The users that are demo accounts; null treats every user as one.</param>
    private Task<long> Handle(
        CreateIncidentCommand command, bool isDemo, DemoRateLimitOptions options, Action onNext,
        Guid[]? demoAccounts = null)
        => RunBehavior<CreateIncidentCommand, long>(command, 42L, isDemo, options, onNext, demoAccounts);

    private Task<Guid> HandleUpload(
        UploadMugshotCommand command, bool isDemo, DemoRateLimitOptions options, Action onNext)
        => RunBehavior<UploadMugshotCommand, Guid>(command, Guid.NewGuid(), isDemo, options, onNext);

    private async Task<TResponse> RunBehavior<TRequest, TResponse>(
        TRequest request, TResponse nextResult, bool isDemo, DemoRateLimitOptions options, Action onNext,
        Guid[]? demoAccounts = null)
        where TRequest : notnull
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var behavior = new DemoRateLimitBehavior<TRequest, TResponse>(
            new StubCurrentUser(isDemo),
            new FixedTenantProvider(_jurisdictionId, _demoUserId),
            db,
            new StubDemoAccounts(demoAccounts),
            Options.Create(options));

        return await behavior.Handle(
            request,
            (_) => { onNext(); return Task.FromResult(nextResult); },
            CancellationToken.None);
    }

    private async Task SeedIncidentsAsync(Guid userId, DateTime createdAt, int count, Guid? jurisdictionId = null)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var factory = new IncidentFactory();
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var incident = factory.Create(new CreateIncidentRequest
            {
                JurisdictionId = jurisdictionId ?? _jurisdictionId,
                AgencyId = _agencyId,
                Details = new IncidentDetails { IncidentNum = $"INC-{Guid.NewGuid():N}", LocalNum = $"L-{i}" }
            });
            db.Incidents.Add(incident);
            ids.Add(incident.Id);
        }

        await db.SaveChangesAsync();

        // The AuditInterceptor isn't wired in this minimal harness, so stamp the audit
        // columns directly (column-level update bypasses the private setters).
        await db.Incidents.IgnoreQueryFilters()
            .Where(x => ids.Contains(x.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CreatedBy, userId)
                .SetProperty(x => x.CreatedAt, createdAt));
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
        _custodyKeys.Dispose();
    }

    private sealed class StubCurrentUser(bool isDemo) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool IsDemoUser { get; } = isDemo;
    }

    private sealed class StubDemoAccounts(Guid[]? demoAccounts) : IDemoAccountDirectory
    {
        public Task<IReadOnlySet<Guid>> FindDemoAccountsAsync(
            IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlySet<Guid>>(
                userIds.Where(id => demoAccounts is null || demoAccounts.Contains(id)).ToHashSet());
    }

    private sealed class FixedTenantProvider(Guid jurisdictionId, Guid userId) : ITenantProvider
    {
        public Guid GetAgencyId() => Guid.Empty;
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid value) { }
    }
}
