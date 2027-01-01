using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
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

    protected static HashSet<string> Without(string role, params string[] permissions) => [.. RolePermissions.For(role).Except(permissions)];
    protected static HashSet<string> With(string role, params string[] permissions) => [.. RolePermissions.For(role), .. permissions];
    protected static HashSet<string> OfficerWithout(params string[] permissions) => Without(RoleNames.Officer, permissions);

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

    /// <summary>What a form that loaded <paramref name="view"/> sends back: every line, and nothing the view did not show.</summary>
    protected static FieldContactEntry SentBack(FieldContactDto view) => new()
    {
        Kind = view.Kind, ReasonId = view.ReasonId, ContactedAt = view.ContactedAt, EndedAt = view.EndedAt, LocationId = view.LocationId,
        LocationDetail = view.LocationDetail, LegalBasis = view.LegalBasis, Narrative = view.Narrative,
        Persons = view.Persons.Select(p => new FieldContactPersonEntry
        {
            LineId = p.LineId, Role = p.Role, NameId = p.NameId, EstimatedAgeLow = p.EstimatedAgeLow, EstimatedAgeHigh = p.EstimatedAgeHigh,
            DescriptionAtTime = p.DescriptionAtTime, VehicleNumber = p.VehicleNumber,
        }).ToList(),
        Vehicles = view.Vehicles.Select(v => new FieldContactVehicleEntry
        {
            LineId = v.LineId, VehicleId = v.VehicleId, PlateNumber = v.PlateNumber, PlateStateCode = v.PlateStateCode, Description = v.Description,
            VehicleWithheld = v.VehicleWithheld,
        }).ToList(),
        Actions = view.Actions.Select(a => new FieldContactActionInput(a.ActionId, a.Basis)).ToList(),
    };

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

    // ---- Stops (PR 5) ----

    /// <summary>Every question about a stop answered, with nothing but its result to tell of.</summary>
    protected static FieldContactStopData StopAnswers(string result = "VerbalWarning")
    {
        var arrest = StopDataCodes.FindResult(result)!.IncludesArrest;
        return new()
        {
            PlaceKind = "CityStreet", RaceOrEthnicityKnownBefore = false, RaceOrEthnicity = "White", RaceOrEthnicitySource = "Determined",
            Gender = "Female", Reason = "MovingTrafficViolation", Searched = false, Result = result, ForceUsed = false,
            ArrestBasis = arrest ? "OutstandingWarrant" : null, OffenseText = arrest ? "Failure to appear" : null,
        };
    }

    /// <summary>A stop of a driver nobody identified, in a vehicle known by its plate only.</summary>
    protected async Task<FieldContactEntry> StopEntryAsync(string? basis = "Ran the red light") => await EntryAsync(FieldContactKind.MotorVehicleStop, basis) with
    {
        Vehicles = [new() { PlateNumber = "ABC1234", PlateStateCode = "TX" }],
        Persons = [Described(role: FieldContactPersonRole.Driver) with { VehicleNumber = 1 }],
    };

    protected Task<FieldContactSavedDto> RecordAsync(Guid contactId, FieldContactStopData answers, string? reason = null) =>
        WithLockAsync(contactId, () => Send(new RecordStopDataCommand(contactId, answers, reason)));

    protected Task<FieldContactSavedDto> SubmitAsync(Guid contactId) =>
        WithLockAsync(contactId, () => Send(new SubmitFieldContactCommand(contactId)));

    /// <summary>The acting user's draft stop, its stop data recorded.</summary>
    protected async Task<Guid> DraftStopAsync(FieldContactStopData? answers = null, string? basis = "Ran the red light")
    {
        var stop = await CreateAsync(await StopEntryAsync(basis));
        await RecordAsync(stop.Id, answers ?? StopAnswers());
        return stop.Id;
    }

    // ---- What a contact goes with ----

    protected async Task<List<(string Role, Guid? UserId, string Name)>> OfficersAsync(Guid contactId)
    {
        await using var db = CreateDb();
        return (await db.OfficersOfRecord.IgnoreQueryFilters().AsNoTracking().Where(o => o.OwnerId == contactId).ToListAsync())
            .OrderByDescending(o => o.Role == OfficerOfRecordRoles.Reporting).ThenBy(o => o.Position).Select(o => (o.Role, o.UserId, o.Name)).ToList();
    }

    protected async Task<Guid> CitationAsync(bool? fromStop = null)
    {
        var record = await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), [], FromMotorVehicleStop: fromStop));
        await using var db = CreateDb();
        return await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == record).Select(c => c.Id).SingleAsync();
    }

    protected async Task<Guid> ArrestAsync(Guid nameId, bool? fromStop = null)
    {
        var record = await Send(new CreateArrestCommand(nameId, TestAgencyTime.Now.AddHours(-1), [], FromMotorVehicleStop: fromStop));
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == record).Select(a => a.Id).SingleAsync();
    }

    protected Task<FieldContactSavedDto> LinkAsync(Guid contactId, string type, Guid recordId, string? reason = null) =>
        WithLockAsync(contactId, () => Send(new LinkFieldContactCommand(contactId, type, recordId, reason)));

    protected Task<FieldContactSavedDto> UnlinkAsync(Guid contactId, string type, Guid recordId, string? reason = null) =>
        WithLockAsync(contactId, () => Send(new UnlinkFieldContactCommand(contactId, type, recordId, reason)));

    protected async Task<Guid> VehicleAsync(bool identified = true)
    {
        var vehicle = new Vehicle(JurisdictionId, AgencyA, new VehicleDetails
        {
            VinState = identified ? VehicleVinStates.Known : VehicleVinStates.Unknown, Vin = identified ? "1HGCM82633A004352" : null,
            ModelYear = 2003, MakeCode = "HOND", Model = "Accord", PrimaryColorCode = "SIL",
        }, DateTime.UtcNow.Date);
        if (identified)
            vehicle.RecordPlate(new VehiclePlateDetails { Number = "ABC1234", StateCode = "TX", ExpiryYear = 2027, PlateTypeCode = "PC" },
                new UserModificationContext(Officer), AgencyA, new DateTime(2026, 7, 14));
        await using var db = CreateDb();
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();
        return vehicle.Id;
    }

    /// <summary>A report of <paramref name="author"/>'s, a supervisor, on which <paramref name="victim"/> has the pseudonym A.B.</summary>
    protected async Task<(Guid Incident, Guid Pseudonym)> ReportOfVictimAsync(Guid author, Guid victim, bool draft = false)
    {
        As(author);
        ActInRole(RoleNames.Supervisor, With(RoleNames.Supervisor, Permissions.RecordsPseudonym));
        var incident = await CreateIncidentAsync(open: !draft);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        return (incident, await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20))));
    }

    /// <summary>
    /// The officer's contact with a victim who has the pseudonym A.B. on a linked incident, first on it and named in each text,
    /// and someone else, with a vehicle.
    /// </summary>
    /// <param name="victimFirst">False puts the other person first on it, whom a list's row then names.</param>
    /// <param name="draftReport">True leaves the incident a draft, which can still be deleted.</param>
    protected async Task<(Guid Contact, Guid Incident, Guid Victim, Guid Other, Guid Pseudonym)> VictimAsync(bool victimFirst = true, bool draftReport = false)
    {
        As(Supervisor);
        var victim = await CreateNameAsync("Pseudovictim", "Alma", dob: new DateTime(1990, 5, 20), phone: "9725550144");
        var (incident, pseudonym) = await ReportOfVictimAsync(Supervisor, victim, draftReport);

        As(Officer);
        var other = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1988, 2, 2));
        FieldContactPersonEntry[] people =
        [
            Named(victim) with { DescriptionAtTime = "Alma Pseudovictim, red coat" },
            Named(other, FieldContactPersonRole.Companion) with { DescriptionAtTime = "Husband of Alma Pseudovictim" },
        ];
        var contact = await CreateAsync(await EntryAsync(FieldContactKind.Detention, "Alma Pseudovictim pointed him out",
            victimFirst ? people : [people[1], people[0]]) with
        {
            Narrative = "Spoke with Alma Pseudovictim about it", LocationDetail = "Porch",
            Vehicles = [new FieldContactVehicleEntry { VehicleId = await VehicleAsync(), Description = "Alma Pseudovictim drives it" }],
        });
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, incident);
        return (contact.Id, incident, victim, other, pseudonym);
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
