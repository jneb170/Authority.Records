using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Field contacts written through their requests (roadmap 1.17, PR 4a): an officer, a colleague and two supervisors of agency
/// A, each in their default role, with the user directory the officers of a record are checked against.
/// </summary>
public abstract class FieldContactHarness : MasterIndexHarness
{
    protected static readonly Guid Officer = UserA;
    protected static readonly Guid Colleague = Guid.NewGuid();
    protected static readonly Guid Supervisor = Guid.NewGuid();
    protected static readonly Guid SecondSupervisor = Guid.NewGuid();
    protected static readonly Guid Analyst = Guid.NewGuid();

    /// <summary>22:30 on 14 July 2026 in Texas.</summary>
    protected static readonly DateTimeOffset ContactedAt = new(2026, 7, 14, 22, 30, 0, TimeSpan.FromHours(-5));

    protected const string Basis = "Matched the broadcast description";

    private FieldContactOptionsDto? _options;

    protected FieldContactHarness()
    {
        foreach (var (user, name, role) in new[]
                 {
                     (Officer, "Oscar Officer", RoleNames.Officer), (Colleague, "Olga Officer", RoleNames.Officer),
                     (Supervisor, "Sam Sergeant", RoleNames.Supervisor), (SecondSupervisor, "Lee Lieutenant", RoleNames.Supervisor),
                     (Analyst, "Ann Analyst", RoleNames.Analyst),
                 })
        {
            UserNames[user] = name;
            UserAgencies[user] = AgencyA;
            UserRoles[user] = role;
        }
        As(Officer);
    }

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IUserDirectory>(new Users(UserNames, UserAgencies, UserRoles, JurisdictionId));

    /// <summary>Acts as one of the harness's users, in their default role.</summary>
    protected void As(Guid user)
    {
        ActAs(user, AgencyA);
        ActInRole(UserRoles[user]);
    }

    protected async Task<FieldContactOptionsDto> OptionsAsync() => _options ??= await Send(new GetFieldContactOptionsQuery());

    protected async Task<Guid> ActionAsync(string value) => (await OptionsAsync()).Actions.Single(a => a.Value == value).Id;

    protected static FieldContactPersonEntry Described(int? low = 30, int? high = 40, FieldContactPersonRole role = FieldContactPersonRole.Contacted) =>
        new() { Role = role, DescriptionAtTime = "Tall, green jacket", EstimatedAgeLow = low, EstimatedAgeHigh = high };

    protected static FieldContactPersonEntry Named(Guid nameId, FieldContactPersonRole role = FieldContactPersonRole.Contacted) =>
        new() { Role = role, NameId = nameId };

    protected static OfficerChoice Reporting(Guid userId) => new(OfficerOfRecordRoles.Reporting, userId);
    protected static OfficerChoice Assisting(Guid userId) => new(OfficerOfRecordRoles.Assisting, userId);

    /// <summary>A contact of <paramref name="kind"/> with the agency's first reason, at a new place, of someone not identified.</summary>
    protected async Task<FieldContactEntry> EntryAsync(
        FieldContactKind kind = FieldContactKind.Consensual, string? basis = null, params FieldContactPersonEntry[] persons) => new()
    {
        Kind = kind, ReasonId = (await OptionsAsync()).Reasons[0].Id, ContactedAt = ContactedAt, LocationId = await CreateLocationAsync(),
        LegalBasis = basis, Persons = persons.Length == 0 ? [Described()] : persons,
    };

    protected Task<FieldContactSavedDto> CreateAsync(FieldContactEntry entry) => Send(new CreateFieldContactCommand(entry));

    protected async Task<FieldContactSavedDto> CreateAsync(params FieldContactPersonEntry[] persons) =>
        await CreateAsync(await EntryAsync(persons: persons));

    /// <summary>The officer's submitted contact, its lock released.</summary>
    protected async Task<FieldContactSavedDto> SubmittedAsync(FieldContactEntry? entry = null)
    {
        As(Officer);
        var contact = await CreateAsync(entry ?? await EntryAsync());
        return await WithLockAsync(contact.Id, () => Send(new SubmitFieldContactCommand(contact.Id)));
    }

    /// <summary>The officer's contact, submitted and marked reviewed by a supervisor.</summary>
    protected async Task<FieldContactSavedDto> ReviewedAsync(FieldContactEntry? entry = null)
    {
        var contact = await SubmittedAsync(entry);
        As(Supervisor);
        return await WithLockAsync(contact.Id, () => Send(new ReviewFieldContactCommand(contact.Id)));
    }

    /// <summary>Does <paramref name="act"/> with the contact's lock held by the user acting, and releases it.</summary>
    protected async Task<T> WithLockAsync<T>(Guid contactId, Func<Task<T>> act)
    {
        await Send(new AcquireFieldContactLockCommand(contactId));
        try
        {
            return await act();
        }
        finally
        {
            await Send(new ReleaseFieldContactLockCommand(contactId));
        }
    }

    protected Task<FieldContactSavedDto> SaveAsync(Guid id, FieldContactEntry entry, string? reason = null) =>
        WithLockAsync(id, () => Send(new UpdateFieldContactCommand(id, entry, reason)));

    /// <summary>The contact as stored, whoever is acting.</summary>
    protected async Task<FieldContact> StoredAsync(Guid id)
    {
        await using var db = CreateDb();
        using (SystemAccess.Begin())
            return await db.FieldContacts.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == id);
    }

    /// <summary>The people on the contact as stored, in their order.</summary>
    protected async Task<List<FieldContactPerson>> PersonsAsync(Guid id) => (await StoredAsync(id)).Persons.OrderBy(p => p.Sequence).ToList();

    /// <summary>The entry that says what the contact says now, its lines kept, as a form that loaded it sends it back.</summary>
    protected async Task<FieldContactEntry> AsItIsAsync(Guid id)
    {
        var c = await StoredAsync(id);
        return new FieldContactEntry
        {
            Kind = c.Kind, ReasonId = c.ReasonId, ContactedAt = new DateTimeOffset(DateTime.SpecifyKind(c.ContactedAtUtc, DateTimeKind.Utc)),
            EndedAt = c.EndedAtUtc is { } ended ? new DateTimeOffset(DateTime.SpecifyKind(ended, DateTimeKind.Utc)) : null,
            LocationId = c.LocationId, LocationDetail = c.LocationDetail, LegalBasis = c.LegalBasis, Narrative = c.Narrative,
            Vehicles = c.Vehicles.OrderBy(v => v.Sequence).Select(v => new FieldContactVehicleEntry
            {
                LineId = v.Id, VehicleId = v.VehicleId, PlateNumber = v.PlateNumber, PlateStateCode = v.PlateStateCode, Description = v.Description,
            }).ToList(),
            Persons = c.Persons.OrderBy(p => p.Sequence).Select(p => new FieldContactPersonEntry
            {
                LineId = p.Id, Role = p.Role, NameId = p.NameId, EstimatedAgeLow = p.EstimatedAgeLow, EstimatedAgeHigh = p.EstimatedAgeHigh,
                DescriptionAtTime = p.DescriptionAtTime,
                VehicleNumber = p.InVehicleLineId is { } line ? c.Vehicles.Single(v => v.Id == line).Sequence : null,
            }).ToList(),
            Actions = c.Actions.OrderBy(a => a.Sequence).Select(a => new FieldContactActionInput(a.ActionId, a.Basis)).ToList(),
        };
    }

    protected async Task SetAsync(string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    /// <summary>The contact's change rows (not its lock's, nor who may see it), in order.</summary>
    protected async Task<List<AuditLogReadModel>> ChangeRowsAsync(Guid contactId)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.AggregateId == contactId && a.Category == AuditCategories.Change 
                        && !a.EventType.Contains("Lock") && !a.ActionType.StartsWith("RecordAccess"))
            .OrderBy(a => a.OccurredOnUtc).ToListAsync();
    }

    protected async Task<RecordRestrictions> FlagsAsync(Guid contactId)
    {
        await using var db = CreateDb();
        return (await db.RestrictedRecords.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(r => r.RecordId == contactId))?.Flags
            ?? RecordRestrictions.None;
    }

    protected static async Task<DomainException> RefusedAsync(string code, Func<Task> act)
    {
        var refused = await Assert.ThrowsAsync<DomainException>(act);
        Assert.Equal(code, refused.Code);
        return refused;
    }

    protected static async Task NotFoundAsync(Func<Task> act) =>
        Assert.Equal("Field contact not found.", (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message);

    private sealed class Users(
        Dictionary<Guid, string> names, Dictionary<Guid, Guid> agencies, Dictionary<Guid, string> roles, Guid jurisdictionId) : IUserDirectory
    {
        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyUserDto>>(names.Where(n => agencies.GetValueOrDefault(n.Key) == agencyId)
                .Select(n => new AgencyUserDto(n.Key, n.Value, $"{n.Key:N}@example.test", true, [roles[n.Key]], JurisdictionId: jurisdictionId))
                .OrderBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase).ToList());

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(agencies.GetValueOrDefault(userId) == agencyId);
    }
}
