using Modules.Records.Application.Common.Paging;
using System.Collections;
using System.Reflection;
using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Citations.Commands.SoftDeleteCitation;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Locations.Commands.SoftDeleteLocation;
using Modules.Records.Application.Locations.PremiseNotes;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Interfaces;

namespace Infrastructure.IntegrationTests.AgencyIsolation;

/// <summary>
/// Every query that takes a parent record's id (a <see cref="Guid"/> named like <c>IncidentId</c>, <c>ArrestId</c>,
/// <c>CitationId</c>, <c>OwnerId</c>, <c>CaseId</c> or <c>FilingId</c>), sent by a user of agency A with agency B's ids,
/// returns nothing: null, an empty list, a result with nothing in it, or a not-found or unauthorized refusal (roadmap
/// 1.3, D5 and issue #118). The queries are found by reflection, so a new parent-id query is covered as soon as it
/// exists. Agency B's records carry children (charges, people, narratives, photos, NIBRS segments, a case and its
/// log, a hazard note on its place) so a query that forgot to check its parent would hand them over; agency A holds nothing, so anything that
/// comes back is agency B's. Queries by a shared index record's id (a person, place or item only agency B's records
/// name) are checked the same way for the agency records they show, except those that answer with the index record
/// itself, which is jurisdiction-wide by design (D29) and listed in <see cref="SharedIndexQueries"/>.
/// </summary>
public sealed class ParentIdQueryGuardTests : MasterIndexHarness
{
    private readonly TestFieldKeys _fieldKeys = new();

    /// <summary>What GetArrestSendingQuery needs, which the harness has no use for: the connectors and the ring their secrets are under.</summary>
    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddInterfaceConnectors();
        services.AddSingleton(_fieldKeys.Protector);
        services.TryAddSingleton(TimeProvider.System);
    }

    public override void Dispose()
    {
        base.Dispose();
        _fieldKeys.Dispose();
    }

    private static readonly string[] ParentIdSuffixes = ["IncidentId", "ArrestId", "CitationId", "OwnerId", "CaseId", "FilingId"];

    /// <summary>
    /// The shared index's own ids. A query by one of them is checked too, sent with a person, place and item that only
    /// agency B's records name: what it says of agency records must be agency A's, so nothing (D29: only the links are
    /// filtered). The queries that answer with the index record itself are in <see cref="SharedIndexQueries"/>.
    /// </summary>
    private static readonly string[] IndexIdSuffixes = ["IndexEntryId", "NameId", "LocationId", "ItemId"];

    /// <summary>The agency-owned owner types an <c>OwnerType</c> parameter is tried with.</summary>
    private static readonly string[] AgencyOwnerTypes = [InvolvementOwnerTypes.Incident, InvolvementOwnerTypes.Arrest, InvolvementOwnerTypes.Citation];

    /// <summary>
    /// Shared master-index records (names, locations, property items) are jurisdiction-wide by design (D29): anyone
    /// with the index's read permission in any agency of the jurisdiction sees the record itself, its history and its
    /// matches. So an <c>OwnerType</c> of the index is not tried, and these queries, which answer with the index record
    /// itself, are left out. Only an index record's links to agency records are filtered, which the agency owner types
    /// and the other index-id queries (a name's or place's reports, a name's links) exercise.
    /// </summary>
    private static readonly HashSet<string> SharedIndexQueries = new(StringComparer.Ordinal)
    {
        "GetNameProfileQuery",            // the name record itself, with its own details (its links are filtered)
        "GetNameMergesQuery",             // the name's merge history, the index's own (D35 filters its counts)
        "GetNameProposedUpdatesQuery",    // updates proposed to the name record
        "FindNameMatchesQuery",           // matching against the index
        "FindPropertyMatchesQuery",       // matching against the property index
        "FindLocationMatchesQuery",       // matching against the location index
        "GetPropertyItemByIdQuery",       // the property item itself
        "GetPropertyCrossReferencesQuery",// other index items that share an identifier
    };

    /// <summary>Text every seeded record of agency B carries, so a leak shows in a result's JSON.</summary>
    private const string Marker = "BRAVO";

    /// <summary>The parent records a pass sends the queries with.</summary>
    private sealed record ParentRecords(Guid IncidentId, Guid ArrestId, Guid CitationId, Guid CaseId, string CfsNumber, Guid PersonId, Guid LocationId);

    [Fact]
    public async Task Every_parent_id_query_sent_with_another_agencys_ids_returns_nothing()
    {
        var b = await SeedAgencyBAsync();
        var queries = ParentIdQueryTypes();

        // The seed is rich enough to show a leak: agency B's own user gets data from these.
        ActAs(UserB, AgencyB);
        var seenByB = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (type, request) in queries.SelectMany(t => Variants(t, b)))
        {
            var outcome = await TrySendAsync(request);
            if (outcome.Result is { } r && !IsEmpty(r))
                seenByB.Add(type.Name);
        }
        Assert.Superset(new HashSet<string>(StringComparer.Ordinal)
        {
            "GetIncidentByIdQuery", "GetArrestByIdQuery", "GetCitationByIdQuery", "GetArrestsByIncidentQuery",
            "GetCitationsByIncidentQuery", "GetIncidentsByArrestQuery", "GetIncidentsByCitationQuery",
            "GetChargesByIncidentQuery", "GetChargesByArrestQuery", "GetChargesByCitationQuery",
            "GetNarrativesByOwnerQuery", "GetInvolvementsByOwnerQuery", "GetReportPersonsQuery",
            "GetMugshotsByOwnerQuery", "GetIncidentNibrsQuery", "GetCaseFilingsQuery", "GetInvolvementsByIndexEntryQuery",
            "GetNameLinksQuery", "GetNameLastReportQuery", "GetPremiseNotesQuery",
        }, seenByB);

        ActAs(UserA, AgencyA);
        var problems = new List<string>();
        foreach (var type in queries)
        {
            var exercised = false;
            foreach (var request in Variants(type, b).Select(v => v.Request))
            {
                var outcome = await TrySendAsync(request);
                if (outcome.Invalid)
                    continue; // e.g. an owner type the query does not take
                exercised = true;

                if (outcome.Error is { } error)
                {
                    if (!IsRefusal(error))
                        problems.Add($"{Describe(request)} threw {error.GetType().Name}: {error.Message}");
                    continue;
                }

                var json = JsonSerializer.Serialize(outcome.Result);
                if (!IsEmpty(outcome.Result) || json.Contains(Marker, StringComparison.OrdinalIgnoreCase))
                    problems.Add($"{Describe(request)} returned agency B's data: {json}");
            }

            if (!exercised)
                problems.Add($"{type.Name} was refused as invalid for every value tried, so it was not checked.");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// Queries left out of the deleted-parent pass, each with its reason. A deleted shared index record is not
    /// jurisdiction-wide for what it is (D29): it is absent for everyone who may not see deleted ones (D30), so the
    /// queries that answer with the index record itself are tried here too.
    /// </summary>
    private static readonly HashSet<string> DeletedParentExclusions = new(StringComparer.Ordinal)
    {
        "FindNameMatchesQuery",     // search before create: its ExcludeNameId and LocationId are evidence, not a parent
        "FindPropertyMatchesQuery", // the same for property items (ExcludePropertyItemId)
        "FindLocationMatchesQuery", // the same for locations (ExcludeLocationId)
    };

    /// <summary>Text every seeded record of agency A carries in the deleted-parent pass.</summary>
    private const string DeletedMarker = "ALPHA";

    [Fact]
    public async Task Every_parent_id_query_on_a_deleted_parent_of_the_callers_agency_returns_nothing_without_its_delete_permission()
    {
        // Roadmap 1.3, D30: a deleted record is absent, with everything that hangs off it, for a user without its type's
        // delete permission, wherever it could surface. Agency A's deleted incident, arrest, citation, person and place
        // each stay linked to live records of agency A (a live arrest on the deleted incident and naming the deleted
        // person, the deleted arrest and citation on a live incident at the deleted place), so a query that forgot to
        // check its parent would hand the live records over.
        var a = await SeedAgencyAParentsToDeleteAsync();
        var queries = ParentIdQueryTypes(DeletedParentExclusions);
        var reader = new HashSet<string>(Permissions.Agency.Where(p => !p.EndsWith(".delete", StringComparison.Ordinal)), StringComparer.Ordinal);

        // Control: before the deletes, the same reader gets data from these, so the seed is rich enough to show a leak.
        ActAs(UserA, AgencyA);
        ActWith(reader);
        var seenBefore = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (type, request) in queries.SelectMany(t => Variants(t, a)))
        {
            var outcome = await TrySendAsync(request);
            if (outcome.Result is { } r && !IsEmpty(r))
                seenBefore.Add(type.Name);
        }
        Assert.Superset(new HashSet<string>(StringComparer.Ordinal)
        {
            "GetIncidentByIdQuery", "GetArrestByIdQuery", "GetCitationByIdQuery", "GetArrestsByIncidentQuery",
            "GetCitationsByIncidentQuery", "GetIncidentsByArrestQuery", "GetIncidentsByCitationQuery",
            "GetChargesByIncidentQuery", "GetChargesByArrestQuery", "GetChargesByCitationQuery",
            "GetNarrativesByOwnerQuery", "GetInvolvementsByOwnerQuery", "GetReportPersonsQuery",
            "GetMugshotsByOwnerQuery", "GetIncidentNibrsQuery", "GetCaseFilingsQuery", "GetInvolvementsByIndexEntryQuery",
            "GetNameLinksQuery", "GetNameLastReportQuery", "GetNameProfileQuery", "GetPremiseNotesQuery",
        }, seenBefore);

        ActWith(null);
        await DeleteParentsAsync(a);

        ActWith(reader);
        var problems = new List<string>();
        foreach (var type in queries)
        {
            var exercised = false;
            foreach (var request in Variants(type, a).Select(v => v.Request))
            {
                var outcome = await TrySendAsync(request);
                if (outcome.Invalid)
                    continue;
                exercised = true;

                if (outcome.Error is { } error)
                {
                    if (!IsRefusal(error))
                        problems.Add($"{Describe(request)} threw {error.GetType().Name}: {error.Message}");
                    continue;
                }

                var json = JsonSerializer.Serialize(outcome.Result);
                if (!IsEmpty(outcome.Result) || json.Contains(DeletedMarker, StringComparison.OrdinalIgnoreCase))
                    problems.Add($"{Describe(request)} returned data of a deleted parent: {json}");
            }

            if (!exercised)
                problems.Add($"{type.Name} was refused as invalid for every value tried, so it was not checked.");
        }
        ActWith(null);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_shared_index_exclusion_names_a_query_by_an_index_id()
    {
        // A renamed or removed query must leave the list, so nothing is excluded by a stale name.
        var byIndexId = typeof(DependencyInjection).Assembly.GetTypes()
            .Where(t => typeof(IBaseRequest).IsAssignableFrom(t) && t.GetProperties().Any(IsParentId))
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Empty(SharedIndexQueries.Where(q => !byIndexId.Contains(q)));
    }

    [Fact]
    public void The_queries_with_a_parent_id_are_found()
    {
        var names = ParentIdQueryTypes().Select(t => t.Name).ToHashSet();
        Assert.Superset(new HashSet<string>
        {
            "GetIncidentByIdQuery", "GetArrestsByIncidentQuery", "GetChargesByIncidentQuery", "GetNarrativesByOwnerQuery",
            "GetReportPersonsQuery", "GetIncidentNibrsQuery", "GetCaseFilingsQuery", "GetIncidentsByArrestQuery",
        }, names);
    }

    /// <summary>Every query request type of the application with a parent id, minus <paramref name="excluded"/>.</summary>
    private static List<Type> ParentIdQueryTypes(IReadOnlySet<string>? excluded = null) =>
        typeof(DependencyInjection).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.Name.EndsWith("Query", StringComparison.Ordinal))
            .Where(t => typeof(IBaseRequest).IsAssignableFrom(t))
            .Where(t => !(excluded ?? SharedIndexQueries).Contains(t.Name))
            .Where(t => t.GetProperties().Any(IsParentId))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

    private static bool IsParentId(PropertyInfo p) =>
        (p.PropertyType == typeof(Guid) || p.PropertyType == typeof(Guid?))
        && ParentIdSuffixes.Concat(IndexIdSuffixes).Any(s => p.Name.EndsWith(s, StringComparison.Ordinal));

    /// <summary>The request built with agency B's ids, once for each owner type when it takes one.</summary>
    private static IEnumerable<(Type Type, object Request)> Variants(Type type, ParentRecords b)
    {
        var constructor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var parameters = constructor.GetParameters();
        var ownerTypes = parameters.Any(p => p.Name == "OwnerType") ? AgencyOwnerTypes : [null];
        // Every shared index a query by index entry takes, each with the seeded entry of that index.
        string?[] indexTypes = parameters.Any(p => p.Name == "IndexType") ? [MasterIndexTypes.Name, MasterIndexTypes.Location] : [null];

        foreach (var ownerType in ownerTypes)
        foreach (var indexType in indexTypes)
        {
            var args = parameters.Select(p => ValueFor(p, ownerType, indexType, b)).ToArray();
            yield return (type, constructor.Invoke(args));
        }
    }

    private static object? ValueFor(ParameterInfo p, string? ownerType, string? indexType, ParentRecords b)
    {
        var name = p.Name!;
        if (name == "IndexEntryId" && indexType == MasterIndexTypes.Location) return b.LocationId;
        if (p.ParameterType == typeof(Guid) || p.ParameterType == typeof(Guid?))
        {
            if (name.EndsWith("OwnerId", StringComparison.Ordinal))
                return ownerType switch
                {
                    InvolvementOwnerTypes.Arrest => b.ArrestId,
                    InvolvementOwnerTypes.Citation => b.CitationId,
                    _ => b.IncidentId,
                };
            if (name.EndsWith("IncidentId", StringComparison.Ordinal)) return b.IncidentId;
            if (name.EndsWith("ArrestId", StringComparison.Ordinal)) return b.ArrestId;
            if (name.EndsWith("CitationId", StringComparison.Ordinal)) return b.CitationId;
            if (name.EndsWith("CaseId", StringComparison.Ordinal)) return b.CaseId;
            if (name.EndsWith("FilingId", StringComparison.Ordinal)) return Guid.NewGuid(); // agency B has no filing
            if (name.EndsWith("IndexEntryId", StringComparison.Ordinal) || name.EndsWith("NameId", StringComparison.Ordinal)) return b.PersonId;
            if (name.EndsWith("LocationId", StringComparison.Ordinal)) return b.LocationId;
            if (name.EndsWith("ItemId", StringComparison.Ordinal)) return Guid.NewGuid();
        }

        if (name == "IndexType") return indexType ?? MasterIndexTypes.Name;

        if (name == "OwnerType") return ownerType;
        if (name.Contains("Cfs", StringComparison.OrdinalIgnoreCase)) return b.CfsNumber;
        if (p.HasDefaultValue) return p.DefaultValue;
        if (p.ParameterType == typeof(string)) return "x";
        if (p.ParameterType == typeof(DateTime)) return DateTime.UtcNow;
        if (p.ParameterType == typeof(Guid)) return Guid.NewGuid();
        return p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null;
    }

    private sealed record Outcome(object? Result, Exception? Error, bool Invalid);

    private async Task<Outcome> TrySendAsync(object request)
    {
        try
        {
            using var scope = Provider.CreateScope();
            return new Outcome(await scope.ServiceProvider.GetRequiredService<ISender>().Send(request), null, false);
        }
        catch (ValidationException)
        {
            return new Outcome(null, null, true);
        }
        catch (Exception ex)
        {
            return new Outcome(null, ex, false);
        }
    }

    /// <summary>A not-found or unauthorized refusal, as a handler gives for an id it cannot see.</summary>
    private static bool IsRefusal(Exception error) => error switch
    {
        UnauthorizedAccessException => true,
        KeyNotFoundException => true,
        InvalidOperationException e => e.Message.Contains("not found", StringComparison.OrdinalIgnoreCase),
        DomainException e => e.Code.Contains("not-found", StringComparison.Ordinal)
                             || e.Message.Contains("not found", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>Null, an empty list, or an object whose every property is empty or its default.</summary>
    private static bool IsEmpty(object? value)
    {
        switch (value)
        {
            case null:
                return true;
            case string s:
                return s.Length == 0;
            case IEnumerable items:
                return !items.Cast<object?>().Any();
            // It always says which place it is of, by the id it was asked with and the number the jurisdiction shares: it is empty when it holds no note.
            case PremiseNotesDto notes:
                return IsEmpty(notes.Notes) && IsEmpty(notes.Shared);
        }

        var type = value.GetType();
        if (type.IsPrimitive || type.IsEnum || value is Guid or DateTime or DateOnly or decimal)
            return value.Equals(Activator.CreateInstance(type));

        // A page always says which page it is (number, size, page count): it is empty when it holds and counts nothing.
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(PagedResult<>))
            return IsEmpty(type.GetProperty(nameof(PagedResult<object>.Items))!.GetValue(value))
                   && (int)type.GetProperty(nameof(PagedResult<object>.TotalCount))!.GetValue(value)! == 0;

        return type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract")
            .All(p => IsEmpty(p.GetValue(value)));
    }

    private static string Describe(object request) => request.ToString() ?? request.GetType().Name;

    /// <summary>
    /// Agency B's report with everything that hangs off it: a NIBRS offense, offender and victim, a narrative, a person,
    /// a charge, then opened with a case and a log entry; an arrest and a citation linked to it, each with a charge and
    /// a narrative, and a photo on the arrest; and its hazard note on the place, which it shares with nobody (the default).
    /// </summary>
    private async Task<ParentRecords> SeedAgencyBAsync()
    {
        ActAs(UserB, AgencyB);
        const string cfs = "BRAVO-CFS-0001";

        var locationId = await CreateLocationAsync("Bravo St", "Bravoville");
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyB,
            Details = new IncidentDetails { IncidentNum = "26-BRAVO1", Description = "BRAVO incident secret", LocalNum = "BRAVO-L1", CFSNum = cfs },
        });
        incident.SetLocation(locationId, new UserModificationContext(UserB));
        await using (var db = CreateDb())
        {
            db.Incidents.Add(incident);
            await db.SaveChangesAsync();
        }

        await Send(new SaveIncidentOffenseCommand(incident.Id, null, "120", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "13",
            Weapons = [new NibrsWeapon("12")],
        }));
        await Send(new SaveIncidentOffenderCommand(incident.Id, null, new IncidentOffenderDetails { Age = "30", Sex = "M", Race = "W" }));
        await Send(new SaveIncidentVictimCommand(incident.Id, null, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["120"], Age = "40", Sex = "F", Race = "W", Injuries = ["N"],
            Relationships = [new NibrsRelationship(1, "ST")],
        }));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "BRAVO report", "BRAVO narrative secret"));

        var personId = await CreateNameAsync("BRAVOPERSON", "BRAVO", new DateTime(1981, 2, 3));
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident.Id, personId, suspect));

        Guid arrestId, citationId;
        await using (var db = CreateDb())
        {
            var charge = new Charge(JurisdictionId, AgencyB, UsStates.Texas, "BRAVO ROBBERY", "Robbery", "A", "Property", "120",
                OffenseLevel.ClassCMisdemeanor, isCitationEligible: true, "PC", "29.02");
            var arrest = new Arrest(JurisdictionId, AgencyB, personId,
                DateTime.SpecifyKind(DateTime.UtcNow.AddDays(-1), DateTimeKind.Unspecified), "BRAVO-AR-1", incident.Id);
            var citation = new Citation(JurisdictionId, AgencyB, "BRAVO citation", DateTime.UtcNow.AddDays(-1), "BRAVO-CT-1");
            db.Charges.Add(charge);
            db.Arrests.Add(arrest);
            db.Citations.Add(citation);
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident.Id, arrest.Id, UserB));
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incident.Id, citation.Id, UserB));
            db.IncidentChargeLinks.Add(new IncidentChargeLink(JurisdictionId, incident.Id, charge.Id, UserB));
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, arrest.Id, charge.Id, UserB));
            db.CitationChargeLinks.Add(new CitationChargeLink(JurisdictionId, citation.Id, charge.Id, UserB));

            var photoId = Guid.NewGuid();
            db.Mugshots.Add(new Mugshot(photoId, JurisdictionId, AgencyB, "bravo.jpg", "image/jpeg", 3,
                $"{JurisdictionId:N}/{photoId:N}.jpg", $"/mugshots/{photoId:N}", DateTime.UtcNow));
            db.MugshotLinks.Add(new MugshotLink(JurisdictionId, photoId, MugshotOwnerTypes.Arrest, arrest.Id, UserB, true, 0));
            await db.SaveChangesAsync();
            (arrestId, citationId) = (arrest.Id, citation.Id);
        }

        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "BRAVO arrest", "BRAVO arrest narrative"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Citation, citationId, "BRAVO citation", "BRAVO citation narrative"));

        await using (var db = CreateDb())
        {
            var tracked = await db.Incidents.SingleAsync(i => i.Id == incident.Id);
            tracked.Open(new UserModificationContext(UserB), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }

        var caseId = await Send(new OpenCaseCommand(incident.Id));
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        await Send(new LogCaseActivityCommand(caseId, "WitnessInterview", DateTime.UtcNow.AddHours(-1), "BRAVO interview", null));
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.PremiseHazard));
        await Send(new WritePremiseNoteCommand(locationId, "Dog", "BRAVO dog", PremiseNoteSources.Officer));

        return new ParentRecords(incident.Id, arrestId, citationId, caseId, cfs, personId, locationId);
    }

    /// <summary>
    /// Agency A's records for the deleted-parent pass: a report to delete with everything that hangs off it (NIBRS
    /// segments, a narrative, a person, a charge, a case and its log) and a live arrest and citation on it; a draft arrest
    /// and citation to delete, each with a charge and a narrative (and a photo on the arrest), on a live report at the
    /// place to delete, which has a hazard note; and the person to delete, named by the live arrest and on the live report.
    /// </summary>
    private async Task<ParentRecords> SeedAgencyAParentsToDeleteAsync()
    {
        ActAs(UserA, AgencyA);
        ActWith(null);
        const string cfs = "ALPHA-CFS-0001";

        var locationId = await CreateLocationAsync("Alpha St", "Alphaville");
        var personId = await CreateNameAsync("ALPHAPERSON", "ALPHA", new DateTime(1982, 3, 4));
        var witnessId = await CreateNameAsync("ALPHAWITNESS", "ALPHA", new DateTime(1983, 4, 5));
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");

        Incident NewIncident(string number, string? cfsNumber) => new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyA,
            Details = new IncidentDetails { IncidentNum = number, Description = "ALPHA incident secret", LocalNum = "ALPHA-L", CFSNum = cfsNumber ?? string.Empty },
        });
        var doomed = NewIncident("26-ALPHA1", cfs);
        var live = NewIncident("26-ALPHA2", null);
        live.SetLocation(locationId, new UserModificationContext(UserA));
        await using (var db = CreateDb())
        {
            db.Incidents.AddRange(doomed, live);
            await db.SaveChangesAsync();
        }

        await Send(new SaveIncidentOffenseCommand(doomed.Id, null, "120", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "13",
            Weapons = [new NibrsWeapon("12")],
        }));
        await Send(new SaveIncidentOffenderCommand(doomed.Id, null, new IncidentOffenderDetails { Age = "30", Sex = "M", Race = "W" }));
        await Send(new SaveIncidentVictimCommand(doomed.Id, null, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["120"], Age = "40", Sex = "F", Race = "W", Injuries = ["N"],
            Relationships = [new NibrsRelationship(1, "ST")],
        }));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, doomed.Id, "ALPHA report", "ALPHA narrative secret"));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, doomed.Id, witnessId, suspect));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, live.Id, personId, suspect));

        Guid doomedArrestId, doomedCitationId;
        await using (var db = CreateDb())
        {
            var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "ALPHA ROBBERY", "Robbery", "A", "Property", "120",
                OffenseLevel.ClassCMisdemeanor, isCitationEligible: true, "PC", "29.02");
            DateTime ArrestedAt() => DateTime.SpecifyKind(DateTime.UtcNow.AddDays(-1), DateTimeKind.Unspecified);
            var doomedArrest = new Arrest(JurisdictionId, AgencyA, witnessId, ArrestedAt(), "ALPHA-AR-1", live.Id);
            var liveArrest = new Arrest(JurisdictionId, AgencyA, personId, ArrestedAt(), "ALPHA-AR-2", doomed.Id);
            var doomedCitation = new Citation(JurisdictionId, AgencyA, "ALPHA citation", DateTime.UtcNow.AddDays(-1), "ALPHA-CT-1");
            var liveCitation = new Citation(JurisdictionId, AgencyA, "ALPHA live citation", DateTime.UtcNow.AddDays(-1), "ALPHA-CT-2");
            db.Charges.Add(charge);
            db.Arrests.AddRange(doomedArrest, liveArrest);
            db.Citations.AddRange(doomedCitation, liveCitation);
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, live.Id, doomedArrest.Id, UserA));
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, doomed.Id, liveArrest.Id, UserA));
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, live.Id, doomedCitation.Id, UserA));
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, doomed.Id, liveCitation.Id, UserA));
            db.IncidentChargeLinks.Add(new IncidentChargeLink(JurisdictionId, doomed.Id, charge.Id, UserA));
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, doomedArrest.Id, charge.Id, UserA));
            db.CitationChargeLinks.Add(new CitationChargeLink(JurisdictionId, doomedCitation.Id, charge.Id, UserA));

            var photoId = Guid.NewGuid();
            db.Mugshots.Add(new Mugshot(photoId, JurisdictionId, AgencyA, "alpha.jpg", "image/jpeg", 3,
                $"{JurisdictionId:N}/{photoId:N}.jpg", $"/mugshots/{photoId:N}", DateTime.UtcNow));
            db.MugshotLinks.Add(new MugshotLink(JurisdictionId, photoId, MugshotOwnerTypes.Arrest, doomedArrest.Id, UserA, true, 0));
            await db.SaveChangesAsync();
            (doomedArrestId, doomedCitationId) = (doomedArrest.Id, doomedCitation.Id);
        }

        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, doomedArrestId, "ALPHA arrest", "ALPHA arrest narrative"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Citation, doomedCitationId, "ALPHA citation", "ALPHA citation narrative"));

        await using (var db = CreateDb())
        {
            var tracked = await db.Incidents.SingleAsync(i => i.Id == doomed.Id);
            tracked.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }

        var caseId = await Send(new OpenCaseCommand(doomed.Id));
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        await Send(new LogCaseActivityCommand(caseId, "WitnessInterview", DateTime.UtcNow.AddHours(-1), "ALPHA interview", null));
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.PremiseHazard));
        await Send(new WritePremiseNoteCommand(locationId, "Dog", "ALPHA dog", PremiseNoteSources.Officer));

        return new ParentRecords(doomed.Id, doomedArrestId, doomedCitationId, caseId, cfs, personId, locationId);
    }

    /// <summary>Deletes the parents, as their agency's administrator, through the commands where they allow it.</summary>
    private async Task DeleteParentsAsync(ParentRecords a)
    {
        ActAs(UserA, AgencyA);
        await Send(new SoftDeleteArrestCommand(a.ArrestId));
        await Send(new SoftDeleteCitationCommand(a.CitationId));
        await Send(new SoftDeleteNameCommand(a.PersonId));
        await Send(new SoftDeleteLocationCommand(a.LocationId));

        // Only a draft incident can be deleted now (D31's rule for incidents); one opened with a case and deleted before
        // that rule, or by maintenance, is deleted in place and projected by its event, as then.
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == a.IncidentId);
            incident.SoftDelete(UserA);
            await db.SaveChangesAsync();
        }
        await Publish(new IncidentSoftDeletedDomainEvent(a.IncidentId, UserA));
    }
}
