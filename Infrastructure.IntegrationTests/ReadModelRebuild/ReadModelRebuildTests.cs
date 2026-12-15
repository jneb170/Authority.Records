using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.ReadModelRebuild;

public sealed class ReadModelRebuildTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<SqliteTestAppDbContext> _options;
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public ReadModelRebuildTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    [Fact]
    public async Task RebuildReadModels_Should_Preserve_Citation_IssueDate_And_Location()
    {
        var citationId = Guid.Empty;
        var expectedIssueDate = new DateTime(2026, 03, 13);
        var expectedLocationId = Guid.NewGuid();
        var modificationContext = new UserModificationContext(Guid.NewGuid(), false, false, false);

        await using (var context = CreateContext())
        {
            var citation = new Citation(_tenantId, _agencyId, "Original citation", new DateTime(2026, 01, 01), "CT-100");
            context.Citations.Add(citation);
            await context.SaveChangesAsync();

            citation.UpdateDetails("Updated citation", expectedIssueDate, courtId: null, citationNum: "CT-200", defendantNameId: null, modificationContext);
            citation.SetLocation(expectedLocationId, modificationContext);
            await context.SaveChangesAsync();

            citationId = citation.Id;
        }

        await using (var rebuildContext = CreateContext())
        {
            var handler = new RebuildReadModelsHandler(rebuildContext, new TestTenantProvider(_tenantId, _agencyId));
            var result = await handler.Handle(new RebuildReadModelsCommand(), CancellationToken.None);

            Assert.Equal(1, result.CitationsRebuilt);
        }

        await using (var verificationContext = CreateContext())
        {
            var readModel = await verificationContext.CitationReadModels
                .AsNoTracking()
                .SingleAsync(c => c.Id == citationId);

            Assert.Equal(expectedIssueDate, readModel.IssueDate);
            Assert.Equal(expectedLocationId, readModel.LocationId);
            Assert.Equal("Updated citation", readModel.Description);
            Assert.Equal("CT-200", readModel.CitationNum);
        }
    }

    [Fact]
    public async Task RebuildReadModels_Refuses_A_Second_Rebuild_While_One_Runs_And_Allows_One_After()
    {
        var tenant = new HoldingTenantProvider(_tenantId, _agencyId);
        await using var firstContext = CreateContext();
        var first = Task.Run(() => new RebuildReadModelsHandler(firstContext, tenant)
            .Handle(new RebuildReadModelsCommand(), CancellationToken.None));

        // The first rebuild holds the jurisdiction's gate and waits inside its work; wait for the event, not a time.
        await tenant.Reached.Task.WaitAsync(TimeSpan.FromMinutes(1));

        await using (var secondContext = CreateContext())
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() =>
                new RebuildReadModelsHandler(secondContext, new TestTenantProvider(_tenantId, _agencyId))
                    .Handle(new RebuildReadModelsCommand(), CancellationToken.None));
            Assert.Equal(RebuildReadModelsHandler.AlreadyRunningCode, refused.Code);
        }

        tenant.Release.SetResult();
        await first.WaitAsync(TimeSpan.FromMinutes(1));

        await using var thirdContext = CreateContext();
        await new RebuildReadModelsHandler(thirdContext, new TestTenantProvider(_tenantId, _agencyId))
            .Handle(new RebuildReadModelsCommand(), CancellationToken.None);
    }

    // Blocks the second time the jurisdiction is read: the handler takes its gate on the first read and starts work on the second.
    private sealed class HoldingTenantProvider(Guid tenantId, Guid agencyId) : ITenantProvider
    {
        private int _reads;
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Guid GetJurisdictionId()
        {
            if (Interlocked.Increment(ref _reads) == 2)
            {
                Reached.SetResult();
                Release.Task.Wait(TimeSpan.FromMinutes(1));
            }
            return tenantId;
        }

        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    public void Dispose()
    {
        _connection.Dispose();
    }

    private SqliteTestAppDbContext CreateContext()
    {
        return new SqliteTestAppDbContext(
            _options,
            new TestTenantProvider(_tenantId),
            new TestDomainEventDispatcher());
    }
}
