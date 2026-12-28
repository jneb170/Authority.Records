using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;
using Modules.Records.Domain.FieldContacts;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// A disposal of field contacts (roadmap 1.17 PR 6b) on PostgreSQL, which production runs: the whole removal with the entries of the audit log in one
/// transaction on the real schema, and what only a server with several connections can show, somebody who keeps a contact or writes about it at the same moment.
/// </summary>
public sealed class PostgresFieldContactDisposalTests : FieldContactDisposalHarness
{
    // Initialized before the harness builds its services.
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        if (_database is null)
            return;
        services.RemoveAll<AppDbContext>();
        services.AddScoped<AppDbContext>(sp => ActivatorUtilities.CreateInstance<AppDbContext>(sp,
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)) // as in production
                .AddInterceptors([new AuditInterceptor(sp.GetRequiredService<IModificationContext>()), .. sp.GetServices<AuditRowMacInterceptor>()]).Options));
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
    }

    [PostgresFact]
    public async Task Everything_about_a_contact_goes_in_one_transaction_on_postgres()
    {
        await StartIntegrityAsync();
        var e = await EverythingAsync();
        await SealAuditLogAsync();
        var proposed = await ProposeAsync(e.Contact.Id);
        Assert.Equal(1, (await DisposalsAsync()).Single.ContactCount);

        // Up to the commit nobody else sees that anything has gone; and what fails before it has done nothing.
        BeforeCommit = async () =>
        {
            Assert.NotEmpty((await StoredAsync(e.Contact.Id)).Persons);
            throw new IOException("The disk is full.");
        };
        await Assert.ThrowsAsync<IOException>(() => ConfirmAsync(proposed.Id));
        Assert.Contains("AuditTrailEntries.Payload", await TracesAsync([Typed]));
        BeforeCommit = null;

        await ConfirmAsync(proposed.Id);
        Assert.Empty(await TracesAsync([Typed, .. e.Ids.Cast<object>()]));
        Assert.Equal(FieldContactDisposalTests.StillNameIt, await TracesAsync([e.Contact.Id]));
        Assert.Equal([e.Contact.RecordNumber], (await DisposalsAsync(FieldContactDisposalView.Confirmed)).Single.Contacts.Select(c => c.RecordNumber));
        await SealAuditLogAsync();
        Assert.Equal(0, (await VerifyAuditLogAsync()).Breaks);

        ActInRole(RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());
        Assert.Equal(FieldContactDisposalTests.StillNameIt, await TracesAsync([e.Contact.Id]));
    }

    /// <summary>A contact tied to a deleted report, expired and proposed.</summary>
    private async Task<(Guid Contact, Guid Person, Guid Report, Guid Disposal)> ProposedAsync()
    {
        ItIs(new DateOnly(2026, 12, 1));
        As(Supervisor);
        var report = await CreateIncidentAsync(open: false);
        As(Officer);
        var person = await CreateNameAsync("Sample", "Jordan");
        var contact = await CreateAsync(Named(person));
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, report);
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == report).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsDeleted, true));
        ItIs(LastDay.AddDays(1));
        return (contact.Id, person, report, (await ProposeAsync(contact.Id)).Id);
    }

    /// <summary>What keeps the contact and comes a moment too late waits for the disposal, finds that the contact has gone and is refused.</summary>
    [PostgresFact]
    public async Task A_hold_or_a_restored_report_that_meets_a_disposal_waits_for_it_and_is_refused()
    {
        foreach (var restore in new[] { false, true })
        {
            var p = await ProposedAsync();
            Task? other = null;
            OnceHeld = async () =>
            {
                other = Task.Run(async () =>
                {
                    if (restore)
                        await Send(new RestoreIncidentCommand(p.Report));
                    else
                        await HoldAsync(p.Contact, LastDay.AddDays(60));
                });
                await _database!.UntilSomebodyWaitsAsync();
            };
            As(SecondClerk);
            ActWith(With(RoleNames.Records, [.. RolePermissions.For(RoleNames.Admin)])); // who confirms, and who may restore a report
            await Send(new ConfirmFieldContactDisposalCommand(p.Disposal, await VersionAsync(p.Disposal)));
            OnceHeld = null;

            Assert.NotNull((await StoredAsync(p.Contact)).DisposedAtUtc);
            await Assert.ThrowsAnyAsync<Exception>(() => other!.WaitAsync(TimeSpan.FromMinutes(1)));
            await using var db = CreateDb();
            Assert.False(await db.FieldContactHolds.IgnoreQueryFilters().AnyAsync());
            Assert.True(await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == p.Report).Select(i => i.IsDeleted).SingleAsync());
        }
    }

    /// <summary>The other way round: the hold, or the report's return, was first, so the disposal waits for it and then finds it.</summary>
    [PostgresFact]
    public async Task A_disposal_that_meets_a_hold_or_a_restored_report_waits_for_it_and_removes_nothing()
    {
        foreach (var restore in new[] { false, true })
        {
            var p = await ProposedAsync();
            Task<DomainException> refused;
            await using (var db = CreateDb())
            {
                await using var transaction = await db.Database.BeginTransactionAsync();
                if (restore)
                    (await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == p.Report)).Restore(Clerk);
                else
                    db.FieldContactHolds.Add((await db.FieldContacts.IgnoreQueryFilters().SingleAsync(c => c.Id == p.Contact))
                        .PlaceHold("An appeal", LastDay.AddDays(60), LastDay.AddDays(1), new UserModificationContext(Clerk)));
                await db.SaveChangesAsync();
                refused = Task.Run(() => NotConfirmedAsync(FieldContactDisposal.SelectionChangedCode, p.Disposal, p.Contact));
                await _database!.UntilSomebodyWaitsAsync();
                await transaction.CommitAsync();
            }
            await refused.WaitAsync(TimeSpan.FromMinutes(1));
        }
    }

    /// <summary>
    /// A court order that comes to name the contact once a disposal has asked which orders do waits for it too, and does not go on to seal, or to leave
    /// alone, what is no longer there. (One that was first is found: <c>Whatever_keeps_a_contact_in_the_meantime_stops_its_disposal</c>.)
    /// </summary>
    [PostgresFact]
    public async Task A_court_order_that_names_a_contact_as_it_is_disposed_of_waits_and_is_refused()
    {
        foreach (var setAside in new[] { false, true })
        {
            var p = await ProposedAsync();
            var order = NewOrder(publicOnly: setAside);
            await using (var db = CreateDb())
            {
                db.Add(order);
                await db.SaveChangesAsync();
            }
            Task? other = null;
            BeforeCommit = async () =>
            {
                other = Task.Run(() => setAside
                    ? Send(new SetAsideCourtOrderCandidatesCommand(order.Id, null, [new(CourtOrders.FieldContactRecord, p.Contact)], CourtOrders.DifferentPerson))
                    : Send(new AddCourtOrderScopeLineCommand(order.Id, null, CourtOrders.FieldContactRecord, p.Contact, CourtOrders.Seal, p.Person,
                        Instruction: "Adviser: seal it.")));
                await Task.WhenAny(other, _database!.UntilSomebodyWaitsAsync());
                Assert.False(other.IsCompleted, other.Exception?.ToString() ?? "The order was saved beside the disposal.");
            };
            As(SecondClerk);
            ActWith(With(RoleNames.Records, [.. RolePermissions.For(RoleNames.Admin)])); // who confirms, and who may write orders
            await Send(new ConfirmFieldContactDisposalCommand(p.Disposal, await VersionAsync(p.Disposal)));
            BeforeCommit = null;

            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => other!.WaitAsync(TimeSpan.FromMinutes(1)));
            await using var after = CreateDb();
            var stands = await after.CourtOrders.IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == order.Id);
            Assert.Empty(stands.ScopeLines);
            Assert.Empty(stands.SetAsides);
        }
    }

    /// <summary>
    /// The background job that gives reports their areas reads a contact and writes beside it, without its row. It waits for a disposal, and then finds
    /// no contact: the place and the day would stay behind.
    /// </summary>
    [PostgresFact]
    public async Task The_job_that_gives_reports_their_areas_leaves_none_of_a_contact_that_is_disposed_of_meanwhile()
    {
        As(Officer);
        var contact = await CreateAsync();
        ItIs(LastDay.AddDays(1));
        var proposed = await ProposeAsync(contact.Id);
        As(Clerk);
        ActInRole(RoleNames.Admin);
        var beats = (await Send(new CreateAreaLayerCommand(AreaLayerKinds.Beat, "Beats", null, false))).Id;
        var draft = await Send(new ImportAreaVersionCommand(beats, new(2025, 1, 1), AreaFileFormats.AddressRanges, "beats.csv",
            Encoding.UTF8.GetBytes("StreetName,StreetType,FromNumber,ToNumber,Side,City,Zip,AreaCode\nOak,St,1,99,Both,Plano,,12\n")));
        await Send(new ActivateAreaVersionCommand(beats, draft.Version.Id));

        Task<AreaWorkPass>? job = null;
        BeforeCommit = async () =>
        {
            job = Task.Run(async () =>
            {
                await using var db = CreateDb();
                return await AreaWork.RunAsync(db, JurisdictionId, DateTime.UtcNow, new AreaWorkMemory(), default);
            });
            await Task.WhenAny(job, _database!.UntilSomebodyWaitsAsync());
        };
        await ConfirmAsync(proposed.Id);
        BeforeCommit = null;
        Assert.Empty((await job!.WaitAsync(TimeSpan.FromMinutes(1))).Failures);

        Assert.NotNull((await StoredAsync(contact.Id)).DisposedAtUtc);
        await using (var db = CreateDb())
        {
            Assert.False(await db.ReportAreaStamps.IgnoreQueryFilters().AnyAsync(s => s.OwnerId == contact.Id));
            Assert.False(await db.Set<ReportAreaStampHistory>().IgnoreQueryFilters().AnyAsync(s => s.OwnerId == contact.Id));
        }
    }

    /// <summary>
    /// A birth date corrected on a person's own record marks the contacts they are on, without the contacts' rows. It waits for a disposal, and then
    /// finds nobody on the contact: a mark and its entry in the audit log would say that a child had been.
    /// </summary>
    [PostgresFact]
    public async Task A_corrected_birth_date_marks_no_contact_that_is_disposed_of_meanwhile()
    {
        As(Officer);
        var person = await CreateNameAsync("Sample", "Jordan");
        var contact = await CreateAsync(Named(person));
        ItIs(LastDay.AddDays(1));
        var proposed = await ProposeAsync(contact.Id);
        Task? other = null;
        BeforeCommit = async () =>
        {
            other = Task.Run(() => Send(Versioned(new UpdateNameDetailsCommand(person, NameTypes.Person, "Sample", "Jordan", null, null, null,
                new DateTime(2014, 2, 2), null, null, null, null, null, null, null, null, null, null, null, false, null))));
            await Task.WhenAny(other, _database!.UntilSomebodyWaitsAsync());
        };
        await ConfirmAsync(proposed.Id);
        BeforeCommit = null;
        await other!.WaitAsync(TimeSpan.FromMinutes(1));

        Assert.NotNull((await StoredAsync(contact.Id)).DisposedAtUtc);
        await using var db = CreateDb();
        Assert.Equal(new DateTime(2014, 2, 2), await db.Names.IgnoreQueryFilters().Where(n => n.Id == person).Select(n => n.DateOfBirth).SingleAsync());
        Assert.False(await db.Set<RestrictedRecord>().IgnoreQueryFilters().AnyAsync(r => r.RecordId == contact.Id));
        Assert.DoesNotContain(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(e => e.AggregateId == contact.Id).ToListAsync(),
            e => $"{e.EventType} {e.Message} {e.Payload}".Contains("juvenile", StringComparison.OrdinalIgnoreCase));
    }

    [PostgresFact]
    public async Task Of_two_confirmations_at_once_one_removes_and_the_other_is_told_to_come_back()
    {
        var p = await ProposedAsync();
        var version = await VersionAsync(p.Disposal);
        OnceHeld = async () =>
        {
            OnceHeld = null;
            await RefusedAsync(FieldContactDisposal.BusyCode, () => Send(new ConfirmFieldContactDisposalCommand(p.Disposal, version)));
        };
        await ConfirmAsync(p.Disposal);
        await RefusedAsync(FieldContactDisposal.NotOpenCode, () => Send(new ConfirmFieldContactDisposalCommand(p.Disposal, version)));
        Assert.Equal(1, (await DisposalsAsync(FieldContactDisposalView.Confirmed)).Single.ContactCount);
    }
}
