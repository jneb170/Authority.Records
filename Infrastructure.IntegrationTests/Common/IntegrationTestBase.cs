using Infrastructure.IntegrationTests.Outbox.Idempotency;
using Infrastructure.IntegrationTests.Outbox.RetryBehavior;
using Infrastructure.IntegrationTests.Outbox.TenantIsolation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Outbox;
using Shared.Infrastructure.Persistence;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Infrastructure.IntegrationTests.Common
{
    public abstract class IntegrationTestBase : IDisposable
    {
        // Keeps the named in-memory database alive for the lifetime of the test.
        // SQLite drops a shared-cache in-memory database when its last connection closes.
        private readonly SqliteConnection _keepAliveConnection;

        protected readonly ServiceProvider ServiceProvider;

        protected IntegrationTestBase()
        {
            // Each DbContext gets its own connection to a shared-cache, named in-memory
            // database instead of every context sharing one SqliteConnection object.
            // A SqliteConnection is not thread-safe: tests that run processors on separate
            // threads (e.g. TestIdempotency) failed intermittently with
            // "SQLite Error 5: 'database is locked'" when EF Core initialised the second
            // context on a connection the first thread was using (issue #162).
            // The unique name keeps each test class instance isolated. Pooling is off so the
            // database is released when the test disposes its connections.
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = $"integration-tests-{Guid.NewGuid():N}",
                Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared,
                Pooling = false
            }.ToString();

            _keepAliveConnection = new SqliteConnection(connectionString);
            _keepAliveConnection.Open();

            var services = new ServiceCollection();

            services.AddLogging(); //required for MediatR

            services.AddDbContext<AppDbContext, TestAppDbContext>(options =>
                options.UseSqlite(connectionString));

            services.AddScoped<ITenantProvider>(sp => new TestTenantProvider(Guid.NewGuid()));
            services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
            services.AddSingleton<IApplicationActivityTracker, ApplicationActivityTracker>();
            services.AddSingleton<IOptions<ApplicationMaintenanceOptions>>(
                Options.Create(new ApplicationMaintenanceOptions()));

            services.AddMediatR(cfg =>
                cfg.RegisterServicesFromAssembly(typeof(IntegrationTestBase).Assembly));

            //services.AddScoped<OutboxProcessor>();
            services.AddScoped<OutboxProcessor>(sp =>
            {
                return new OutboxProcessor(
                    sp,
                    sp.GetRequiredService<DomainEventTypeRegistry>(),
                    sp.GetRequiredService<IApplicationActivityTracker>(),
                    sp.GetRequiredService<IOptions<ApplicationMaintenanceOptions>>(),
                    sp.GetRequiredService<ILogger<OutboxProcessor>>(),
                    maxRetries: 1);
            });

            services.AddScoped<OutboxCleanupProcessor>();
            services.AddScoped<DeadLetterQueueWriter>();

            //adding DomainEvents to DomainEventTypeRegistry
            services.AddSingleton(sp =>
                new DomainEventTypeRegistry(
                    typeof(IDomainEvent).Assembly,
                    typeof(FailingDomainEvent).Assembly
                ));

            ServiceProvider = services.BuildServiceProvider();

            using var scope = ServiceProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.EnsureCreated();

        }

        public void Dispose()
        {
            ServiceProvider.Dispose();
            _keepAliveConnection.Dispose();
        }
    }

}
