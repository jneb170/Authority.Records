using Authority.Records.Testing;
using Infrastructure.IntegrationTests.Audit.Integrity;
using Infrastructure.IntegrationTests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.FieldContacts;

/// <summary>
/// A field contact in the database (roadmap 1.17 PR 2), on SQLite and on a real PostgreSQL: its people, vehicles and actions
/// come back as entered, its number counts from 70000, its audit rows follow it, and nothing it says about a person is in the
/// audit trail or the outbox, which are never rewritten (D20a). Its list row is <c>ProjectionReplayTests</c>' to check.
/// </summary>
public sealed class FieldContactPersistenceTests
{
    private static readonly Guid Jurisdiction = AuditIntegrityHarness.Jurisdiction;
    private static readonly Guid Agency = AuditIntegrityHarness.AgencyA;
    private static readonly Guid User = AuditIntegrityHarness.User;
    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private const string Ssn = "212-55-1234";

    [Fact]
    public async Task On_SQLite_a_contact_comes_back_as_entered_and_its_text_stays_out_of_the_audit_trail()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await KeepsTheContactAndAuditsItAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_a_contact_comes_back_as_entered_and_its_text_stays_out_of_the_audit_trail()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await KeepsTheContactAndAuditsItAsync(h);
    }

    private static async Task KeepsTheContactAndAuditsItAsync(AuditIntegrityHarness h)
    {
        await h.StartAllAsync();
        var place = new LocationFactory().Create(Jurisdiction, "100 Main", "Austin");
        var name = new Name(Jurisdiction, Agency, NameTypes.Person, "Sample", "Jordan", null,
            null, null, new DateTime(1990, 5, 20), "D1234567", null, 70, 180, null, null, null, "Austin", null, null, Ssn, false, null);
        var vehicle = new Vehicle(Jurisdiction, Agency, new VehicleDetails
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord", PrimaryColorCode = "SIL",
        }, DateTime.UtcNow.Date);
        vehicle.RecordPlate(new VehiclePlateDetails { Number = "ABC1234", StateCode = "TX", ExpiryYear = 2027, PlateTypeCode = "PC" },
            new UserModificationContext(User), Agency, new DateTime(2026, 7, 14));
        await SaveAsync(h, db => { db.Locations.Add(place); db.Names.Add(name); db.Vehicles.Add(vehicle); return Task.CompletedTask; });

        var reason = Guid.NewGuid();
        var frisk = Guid.NewGuid();
        var contact = new FieldContactFactory().Create(Jurisdiction, Agency, new FieldContactDetails
        {
            Kind = FieldContactKind.Detention,
            ReasonId = reason,
            ContactedAt = AgencyLocalTime.FromLocal(new DateTime(2026, 7, 14, 22, 30, 0), Central),
            EndedAtUtc = new DateTime(2026, 7, 15, 3, 42, 0, DateTimeKind.Utc),
            LocationId = place.Id,
            LocationDetail = "behind the store",
            LegalBasis = "Matched the broadcast description",
            Narrative = "Spoke for twelve minutes",
            Persons =
            [
                new()
                {
                    Role = FieldContactPersonRole.Driver, NameId = name.Id, Snapshot = ReportPersonSnapshot.Of(name, "100 Main St, Austin", User),
                    DescriptionAtTime = "Red cap", VehicleNumber = 1,
                },
                new() { Role = FieldContactPersonRole.Passenger, DescriptionAtTime = "Tall, green jacket", EstimatedAgeLow = 20, EstimatedAgeHigh = 30, VehicleNumber = 2 },
            ],
            Vehicles =
            [
                new() { VehicleId = vehicle.Id, Snapshot = ReportVehicleSnapshot.Of(vehicle, vehicle.Plates.Single(), User) },
                new() { PlateNumber = "xyz 987", PlateStateCode = "ok", Description = "Dark pickup" },
            ],
            Actions = [new(frisk, "Bulge at the waistband"), new(Guid.NewGuid())],
        }, User);
        var outboxBefore = await OutboxAsync(h);
        await SaveAsync(h, db => { db.FieldContacts.Add(contact); return Task.CompletedTask; });

        // As entered, in order, from a context that has never seen it.
        await using (var db = h.RawRecords())
        {
            var stored = await db.FieldContacts.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == contact.Id);
            Assert.True(stored.RecordNumber >= 70000, $"number {stored.RecordNumber}");
            Assert.Equal((FieldContactKind.Detention, FieldContactStatus.Draft, (Guid?)reason, (Guid?)place.Id),
                (stored.Kind, stored.ContactStatus, stored.ReasonId, stored.LocationId));
            Assert.Equal((new DateTime(2026, 7, 15, 3, 30, 0), (short)-300, "America/Chicago", new DateTime(2026, 7, 15, 3, 42, 0)),
                (stored.ContactedAtUtc, stored.ContactedAtOffsetMinutes, stored.TimeZoneId, stored.EndedAtUtc!.Value));
            Assert.Equal(DateTimeKind.Utc, stored.ContactedAtUtc.Kind);
            Assert.Equal(("behind the store", "Matched the broadcast description", "Spoke for twelve minutes"),
                (stored.LocationDetail, stored.LegalBasis, stored.Narrative));

            var vehicles = stored.Vehicles.OrderBy(v => v.Sequence).ToList();
            Assert.Equal([(vehicle.Id, "ABC1234", "TX", "Accord", null), (null, "XYZ987", "OK", null, "Dark pickup")],
                vehicles.Select(v => (v.VehicleId, v.PlateNumber, v.PlateStateCode, v.Snapshot?.Model, v.Description)));
            var persons = stored.Persons.OrderBy(p => p.Sequence).ToList();
            Assert.Equal([
                (FieldContactPersonRole.Driver, name.Id, "Sample", new DateTime(1990, 5, 20), "Red cap", null, null, vehicles[0].Id),
                (FieldContactPersonRole.Passenger, (Guid?)null, (string?)null, (DateTime?)null, "Tall, green jacket", (int?)20, (int?)30, (Guid?)vehicles[1].Id)],
                persons.Select(p => (p.Role, p.NameId, p.Snapshot?.LastOrBusinessName, p.Snapshot?.DateOfBirth, p.DescriptionAtTime,
                    p.EstimatedAgeLow, p.EstimatedAgeHigh, p.InVehicleLineId)));
            Assert.Equal([(1, frisk, "Bulge at the waistband"), (2, contact.Actions[1].ActionId, null)],
                stored.Actions.OrderBy(a => a.Sequence).Select(a => (a.Sequence, a.ActionId, a.Basis)));
            Assert.Empty(stored.Links);
        }

        // Deleted with a reason, then restored: each is a change row on the contact, in its agency.
        await SaveAsync(h, async db => (await OfAsync(db, contact.Id)).SoftDelete(User, "Entered twice"));
        await using (var db = h.RawRecords())
        {
            var deleted = await OfAsync(db, contact.Id);
            Assert.Equal((true, "Entered twice", (Guid?)User), (deleted.IsDeleted, deleted.DeleteReason, deleted.DeletedBy));
            Assert.Equal((2, 2, 2), (deleted.Persons.Count, deleted.Vehicles.Count, deleted.Actions.Count));
        }
        await SaveAsync(h, async db => (await OfAsync(db, contact.Id)).Restore(User));

        var rows = await AuditRowsAsync(h, contact.Id);
        Assert.Equal(["Created", "Restored", "SoftDeleted"], rows.Select(a => a.ActionType).Order(StringComparer.Ordinal));
        Assert.All(rows, a =>
        {
            Assert.Equal((Jurisdiction, (Guid?)Agency, FieldContact.RecordType), (a.JurisdictionId, a.AgencyId, a.RecordType));
            Assert.NotNull(a.RowMac);
        });
        Assert.Contains("Entered twice", rows.Single(a => a.ActionType == "SoftDeleted").Payload);

        // Nothing the contact says about a person, a vehicle or the place is in the trail or the outbox, by text or by id.
        var outbox = (await OutboxAsync(h)).Except(outboxBefore).ToList();
        Assert.NotEmpty(outbox);
        string[] ids = [name.Id.ToString(), vehicle.Id.ToString(), place.Id.ToString()];
        string[] texts =
        [
            .. IdentifierLeakAssert.SsnFragments(Ssn), "D1234567", "ABC1234", "XYZ987", "Sample", "Jordan", "Red cap", "green jacket",
            "behind the store", "Matched the broadcast", "Spoke for", "waistband", "Dark pickup",
        ];
        foreach (var json in rows.Select(a => a.Payload).Concat(outbox))
        {
            Assert.All(ids, id => Assert.DoesNotContain(id, json));
            IdentifierLeakAssert.NotInJson(json, texts);
        }

        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);
    }

    private static Task<FieldContact> OfAsync(AppDbContext db, Guid id) => db.FieldContacts.IgnoreQueryFilters().SingleAsync(c => c.Id == id);

    private static async Task SaveAsync(AuditIntegrityHarness h, Func<AppDbContext, Task> change)
    {
        await using var scope = h.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(Jurisdiction);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await change(db);
        await db.SaveChangesAsync();
    }

    private static async Task<List<AuditLogReadModel>> AuditRowsAsync(AuditIntegrityHarness h, Guid aggregateId)
    {
        await using var db = h.RawRecords();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.AggregateId == aggregateId).ToListAsync();
    }

    private static async Task<List<string>> OutboxAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.OutboxMessages.IgnoreQueryFilters().AsNoTracking().Select(m => m.Content).ToListAsync();
    }
}
