using System.Reflection;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Numbering;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.EntryTypes;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Involvements;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Application.Locations.Commands;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Matching;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Incidents.Commands.StartReport;

/// <summary>
/// Saves a whole new report through the commands that exist (roadmap 4.13, entry by type, E20), in the specification's order:
/// refuse what can be refused, ask every duplicate question, take the number, then one transaction for the sends, and the
/// commit that delivers what they kept. The only handler that opens a shared save (an architecture test keeps the list).
/// </summary>
/// <remarks>
/// Everything before <see cref="ISharedSaveScope.OpenAsync"/> reads through this handler's own context; nothing after it does:
/// while the shared save is open, a read on another connection does not see what the sends before it wrote (PostgreSQL), or
/// fails as locked (the test host's SQLite).
/// </remarks>
public sealed partial class StartReportHandler(
    IApplicationDbContext db,
    ISharedSaveScope shared,
    ISender sender,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IAgencyWallClock agencyClock,
    IServiceProvider services,
    IOptions<DemoRateLimitOptions> demo,
    IModificationContext modification,
    ICaseAssigneeDirectory directory,
    TimeProvider? time = null) : IRequestHandler<StartReportCommand, StartReportResult>
{
    /// <summary>The refusal of a start key that belongs to somebody else's report: invalid, and nothing of that report.</summary>
    public const string StartKeyInvalid = "This start key can't be used. Open the entry page again to start the report.";

    /// <summary>Stands for an id the request does not have yet, where a part's field rules are checked before anything is saved.</summary>
    private static readonly Guid NotYet = new("4a9d1e52-7b06-4c1f-9d3e-0f5a6b7c8d90");

    /// <summary>
    /// The refusal of two entries of the request that are one record in the name index, though their ids or what was typed differ:
    /// the second's details would take the place of the first's on the report.
    /// </summary>
    public const string PersonTwice =
        "This is the same record in the name index as another person of the report. Give the person once, with all their roles.";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<StartReportResult> Handle(StartReportCommand request, CancellationToken cancellationToken)
    {
        // Only a person starts a report this way (E24): never the interface engine's worker or anything acting for a system.
        Guid userId;
        if (InterfaceEngineWork.IsActive || SystemAccess.IsActive || (userId = tenant.GetUserId()) == Guid.Empty)
            throw new UnauthorizedAccessException("Only a signed-in person starts a report this way.");
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Select an active agency before creating an incident.");
        var where = new Where(tenant.GetJurisdictionId(), agencyId, userId);

        // E22, first of all: a request that was saved before saves nothing again and counts nothing.
        var digest = request.Digest();
        if (await StartedAsync(request.StartKey, digest, where, cancellationToken) is { } started)
            return started;

        try
        {
            return await StartAsync(request, digest, where, cancellationToken);
        }
        catch (Exception refused) when (refused is not OperationCanceledException && shared.Current is null)
        {
            // E22: two sends of one key at once (a double press). The unique index settles two that both came to save, and one
            // that came later is refused before that, by what the first has just saved: its number in use, the report itself as a
            // possible duplicate, the demo limit. Everything of this one was rolled back; if the key is on a report now, this
            // send is answered as any send after it, and else with its own refusal.
            if (await StartedAsync(request.StartKey, digest, where, cancellationToken) is { } raced)
                return raced;
            throw;
        }
    }

    private async Task<StartReportResult> StartAsync(StartReportCommand request, string digest, Where where, CancellationToken cancellationToken)
    {
        var place = request.Place?.New is { } newPlace ? newPlace with { CheckMatches = true } : null;
        var people = (request.People ?? []).ToList();

        // Step 1: everything that can refuse without saving. Step 2: every duplicate question. Neither takes a number.
        var known = await RefuseEarlyAsync(request, place, people, where, cancellationToken);
        var (apart, things) = await AskEveryQuestionAsync(request, place, people, known, where, cancellationToken);

        // Step 3: the number, in a save of its own before the transaction, so the agency's counter is not held for its length.
        var details = request.Details;
        if (string.IsNullOrWhiteSpace(details.IncidentNum))
            details = details with
            {
                IncidentNum = await RecordNumbers.TakeNextAsync(
                    db, where.JurisdictionId, where.AgencyId, InvolvementOwnerTypes.Incident, _time.GetUtcNow().UtcDateTime, cancellationToken),
            };

        return await SaveAsync(request, details, digest, place, people, known, apart, things, where, cancellationToken);
    }

    private sealed record Where(Guid JurisdictionId, Guid AgencyId, Guid UserId);

    /// <summary>What step 1 read of the records that exist, for the steps after it.</summary>
    private sealed record Known(CallForService? Call, IReadOnlyDictionary<int, Guid> NameIds);

    /// <summary>Two new entries of the request that match, and that the user said are two people: kept in the trail once both have a record.</summary>
    private sealed record Apart(int First, int Later, NameCreateMatchAction Action, IReadOnlyList<string> Evidence);

    /// <summary>
    /// The report this key started, when the request is the one it was saved from. Read past two filters, in the agency: a
    /// report since deleted, or one the user can no longer open, still answers its own key, with its id and number alone.
    /// </summary>
    private async Task<StartReportResult?> StartedAsync(Guid startKey, string digest, Where where, CancellationToken cancellationToken)
    {
        var saved = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility]).AsNoTracking()
            .Where(i => i.JurisdictionId == where.JurisdictionId && i.AgencyId == where.AgencyId && i.StartKey == startKey)
            .Select(i => new { i.Id, i.RecordNumber, i.CreatedBy, i.StartDigest })
            .FirstOrDefaultAsync(cancellationToken);
        if (saved is null)
            return null;
        // Somebody else's key: invalid, with nothing of their report.
        if (saved.CreatedBy != where.UserId)
            throw new ValidationException([new ValidationFailure(nameof(StartReportCommand.StartKey), StartKeyInvalid)]);
        // The officer added something after a try that had in fact saved: never a silent 200.
        if (!string.Equals(saved.StartDigest, digest, StringComparison.Ordinal))
            throw new ReportAlreadyStartedException(saved.Id, saved.RecordNumber);
        return new StartReportResult(saved.Id, saved.RecordNumber, AlreadyStarted: true, Linked: []);
    }

    // ---- Step 1 --------------------------------------------------------------------------------------------------------------

    private async Task<Known> RefuseEarlyAsync(
        StartReportCommand request, CreateLocationCommand? place, List<StartReportPerson> people, Where where, CancellationToken cancellationToken)
    {
        // Each part's field rules, by the validators of the command it will be sent as, on the request's own paths.
        var failures = new List<ValidationFailure>();
        await ValidateAsync(new CreateIncidentCommand(
            request.Details, request.ReportedOn, request.FromCallId, request.Place?.LocationId, request.EntryTypeId), string.Empty, failures, cancellationToken);
        var whenAndCharges = WhenAndCharges(request, NotYet, NotYet, request.Details, request.Place?.LocationId, request.ReportedOn);
        if (whenAndCharges is not null)
            await ValidateAsync(whenAndCharges, string.Empty, failures, cancellationToken);
        var namesOfficers = OfficersOf(request, NotYet, NotYet, request.Details, request.Place?.LocationId, request.ReportedOn);
        if (namesOfficers is not null)
            await ValidateAsync(namesOfficers, string.Empty, failures, cancellationToken);
        if (place is not null)
            await ValidateAsync(place, PlacePath, failures, cancellationToken);
        for (var i = 0; i < people.Count; i++)
        {
            if (people[i].New is { } entry)
                await ValidateAsync(entry, NewPersonPath(i), failures, cancellationToken);
            var roles = people[i].Roles ?? [];
            for (var r = 0; r < roles.Count; r++)
            {
                await ValidateAsync(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, NotYet, people[i].NameId ?? NotYet, roles[r].RoleId),
                    RolePath(i, r), failures, cancellationToken);
                if (roles[r].HasDetails)
                    await ValidateAsync(RowOf(NotYet, roles[r]), RolePath(i, r), failures, cancellationToken);
            }
        }
        await ValidatePartsAsync(request, failures, cancellationToken);
        if (request.Narrative is { } narrative)
            await ValidateAsync(NarrativeOf(NotYet, narrative), NarrativePath, failures, cancellationToken);
        if (failures.Count > 0)
            throw new ValidationException(failures.DistinctBy(f => (f.PropertyName, f.ErrorMessage)));

        // Each part's permission, as AuthorizationBehavior would refuse the command sent alone, before any part is used.
        if (place is not null)
            EnsureMay<CreateLocationCommand>(StartReportParts.Place, where);
        // A report's place is chosen by someone who may read locations, a new one included (CreateIncidentHandler).
        if (place is not null && !db.Access.CanReadLocations)
            throw Refused(PermissionRefusal.For(modules, where.AgencyId, Permissions.LocationRead), StartReportParts.Place);
        if (whenAndCharges is not null)
            EnsureMay<SaveIncidentPageCommand>(PartOfWhenAndCharges(request), where);
        if (namesOfficers is not null)
            EnsureMay<SaveIncidentPageCommand>(StartReportParts.Report, where);
        for (var i = 0; i < people.Count; i++)
        {
            if (people[i].New is not null)
                EnsureMay<CreateNameCommand>(StartReportParts.Person(i), where);
            EnsureMay<LinkNameInvolvementCommand>(StartReportParts.Person(i), where);
            if ((people[i].Roles ?? []).Any(r => r.HasDetails))
                EnsureMay<UpdateReportPersonCommand>(StartReportParts.Person(i), where);
        }
        EnsureMayParts(request, where);
        if (request.Narrative is not null)
            EnsureMay<CreateNarrativeCommand>(StartReportParts.Narrative, where);

        // The records that exist, read as the commands that use them read them, so one that is not there takes no number.
        var call = await PartAsync(StartReportParts.Report, string.Empty, async () => request.FromCallId is { } callId
            ? await db.CallsForService.AsNoTracking().WhereVisibleTo(db.Access, db).FirstOrDefaultAsync(c => c.Id == callId, cancellationToken)
              ?? throw new InvalidOperationException(CreateIncidentHandler.CallNotFound)
            : null);
        // When it occurred against when it was reported, which the create fills where the request leaves it out.
        await PartAsync(StartReportParts.Report, string.Empty, () =>
        {
            var now = _time.GetUtcNow().UtcDateTime;
            Incident.EnsureTimesInOrder(request.OccurredOn, request.OccurredTo,
                request.ReportedOn ?? (call is not null ? CreateIncidentHandler.ReportedWithCall(call, now) : now));
            // The list's own rules. Whether each may be named is asked by the save, once the report is what it is.
            if (request.Officers is { } officers)
                IncidentOfficers.Validated(officers);
            return Task.FromResult(true);
        });
        await PartAsync(StartReportParts.Report, string.Empty, async () =>
        {
            if (request.EntryTypeId is { } entryTypeId)
            {
                var entryType = await db.ReportEntryTypes.AsNoTracking()
                                    .FirstOrDefaultAsync(t => t.Id == entryTypeId && t.AgencyId == where.AgencyId, cancellationToken)
                                ?? throw EntryTypeRules.NotFound();
                if (!entryType.IsActive)
                    throw Incident.EntryTypeOff(entryType);
            }
            // A number the officer typed takes none from the sequence; it only has to be free.
            await RecordNumbers.EnsureFreeAsync(db, where.JurisdictionId, where.AgencyId, InvolvementOwnerTypes.Incident,
                request.Details.IncidentNum, stored: null, recordId: null,
                $"{nameof(StartReportCommand.Details)}.{nameof(IncidentDetails.IncidentNum)}", cancellationToken);
            return true;
        });
        if (request.Place?.LocationId is { } locationId)
            await PartAsync(StartReportParts.Place, string.Empty, async () =>
                db.Access.CanReadLocations
                && await db.Locations.AsNoTracking().AnyAsync(l => l.Id == locationId && l.JurisdictionId == where.JurisdictionId, cancellationToken)
                    ? true
                    : throw new InvalidOperationException(CreateIncidentHandler.LocationNotFound));

        var nameIds = new Dictionary<int, Guid>();
        var roleIds = new HashSet<Guid>();
        for (var i = 0; i < people.Count; i++)
        {
            var index = i;
            await PartAsync(StartReportParts.Person(i), string.Empty, async () =>
            {
                // The report copies the name record's details, so it takes a reader of names (LinkNameInvolvementHandler).
                if (!db.Access.CanReadNames)
                    throw new InvalidOperationException("Name record not found.");
                if (people[index].NameId is { } nameId)
                {
                    // A record merged into another is the other one: two ids of the request can be one person.
                    var found = (await ActiveNames.FindAsync(db, nameId, where.JurisdictionId, cancellationToken)
                                 ?? throw new InvalidOperationException("Name record not found.")).Id;
                    if (nameIds.ContainsValue(found))
                        throw GivenTwice($"{nameof(StartReportCommand.People)}[{index}].{nameof(StartReportPerson.NameId)}");
                    nameIds[index] = found;
                }
                foreach (var role in (people[index].Roles ?? []).Where(r => roleIds.Add(r.RoleId)))
                    await InvolvementRules.EnsureRoleAsync(db, MasterIndexTypes.Name, where.AgencyId, role.RoleId, cancellationToken);
                return true;
            });
        }

        if (request.ChargeIds is { Count: > 0 } chargeIds)
            await PartAsync(StartReportParts.Charges, string.Empty, async () =>
            {
                // As the page's save finds them (SaveIncidentPageHandler): the agency's own, active, and offered in its state.
                var charges = await db.Charges.AsNoTracking()
                    .Where(c => chargeIds.Contains(c.Id) && c.AgencyId == where.AgencyId).ToListAsync(cancellationToken);
                if (charges.Count != chargeIds.Count)
                    throw new InvalidOperationException("One or more charges were not found.");
                if (charges.Any(c => !c.IsActive))
                    throw new InvalidOperationException("Only active charges can be linked.");
                await ChargeAvailability.EnsureOfferedAsync(db, where.AgencyId, charges, cancellationToken);
                return true;
            });

        await ReadPartsAsync(request, where, cancellationToken);
        await EnsureDemoRoomAsync(request, place, people, where, cancellationToken);
        return new Known(call, nameIds);
    }

    private async Task ValidateAsync<T>(T command, string path, List<ValidationFailure> failures, CancellationToken cancellationToken)
    {
        foreach (var validator in services.GetServices<IValidator<T>>())
            failures.AddRange((await validator.ValidateAsync(command, cancellationToken)).Errors.Select(e => Renamed(e, path)));
    }

    private void EnsureMay<TCommand>(string part, Where where)
    {
        if (typeof(TCommand).GetCustomAttribute<RequiresPermissionAttribute>() is { } required && !user.HasPermission(required.Permission))
            throw Refused(PermissionRefusal.For(modules, where.AgencyId, required.Permission), part);
    }

    /// <summary>
    /// The demo limit for the whole request (E24), so a visitor never loses a page to it halfway. Each create the request sends is
    /// refused by <see cref="DemoRateLimitBehavior{TRequest, TResponse}"/> once the account's records in the window reach the
    /// limit, and the places, the report, the names, the vehicles and the items made before it count: so the request needs one free
    /// for each of them, and one more when a narrative follows, whose create is checked last though a narrative is not counted.
    /// </summary>
    private async Task EnsureDemoRoomAsync(
        StartReportCommand request, CreateLocationCommand? place, List<StartReportPerson> people, Where where, CancellationToken cancellationToken)
    {
        var limit = demo.Value.MaxCreatesPerWindow;
        if (!user.IsDemoUser || limit <= 0)
            return;
        var window = Math.Max(1, demo.Value.WindowMinutes);
        var created = await DemoCreates.CountSinceAsync(db, where.UserId, DateTime.UtcNow.AddMinutes(-window), cancellationToken);
        var needed = (place is null ? 0 : 1) + 1 + people.Count(p => p.New is not null) + DemoRoomOfParts(request) + (request.Narrative is null ? 0 : 1);
        var left = Math.Max(0, limit - created);
        if (needed > left)
            throw new DemoLimitExceededException(
                $"This report needs room for {needed} new records, and this demo account has {left} left of the {limit} it may create per {window} minutes. " +
                "Nothing was saved. Please wait a little while, or leave something out and add it later.");
    }

    // ---- Step 2 --------------------------------------------------------------------------------------------------------------

    /// <returns>The pairs of new entries that match and were confirmed as two people, and what was found of the new items and vehicles.</returns>
    private async Task<(IReadOnlyList<Apart> People, Things Things)> AskEveryQuestionAsync(
        StartReportCommand request, CreateLocationCommand? place, List<StartReportPerson> people, Known known, Where where, CancellationToken cancellationToken)
    {
        IReadOnlyList<LocationMatchDto>? placeMatches = null;
        if (place is not null)
            await PartAsync(StartReportParts.Place, PlacePath, async () =>
            {
                // As CreateLocationHandler: the content, what the agency requires of its kind, then the check.
                var content = await LocationContents.OfAsync(db, where.JurisdictionId, place, cancellationToken);
                if (place.Kind is not null)
                    await LocationContents.EnsureRequiredFieldsAsync(db, where.AgencyId, content, coordinatesOnly: false, cancellationToken);
                try
                {
                    await LocationDuplicateCheck.EnsureConfirmedAsync(
                        db, user, where.JurisdictionId, where.AgencyId, place, content, locationId: null, cancellationToken);
                }
                catch (PossibleDuplicateLocationException possible)
                {
                    placeMatches = possible.Matches;
                }
                return true;
            });

        // Each new person against the index, by the name create's own gate. One the agency links by itself is never a question.
        var questions = new SortedDictionary<int, ReportPersonQuestion>();
        var compared = new List<(int Index, NameMatchProfile Probe)>();
        var onFile = known.NameIds.Values.ToHashSet();
        for (var i = 0; i < people.Count; i++)
        {
            if (people[i].New is not { } entry)
                continue;
            if (await NameCreateGate.FindAutoLinkAsync(db, entry, where.JurisdictionId, where.AgencyId, cancellationToken) is { } link)
            {
                // The record it links to is on the request already, by its id or by another new entry that links to it.
                if (!onFile.Add(link.Id))
                    throw Refused(GivenTwice(NewPersonPath(i) + nameof(CreateNameCommand.FbiNumber)), StartReportParts.Person(i));
                continue;
            }
            compared.Add((i, await NameCreateGate.ProbeOfAsync(db, entry, where.JurisdictionId, cancellationToken)));
            try
            {
                await NameCreateGate.CheckForDuplicatesAsync(db, agencyClock, entry, where.JurisdictionId, where.AgencyId, cancellationToken);
            }
            catch (PossibleDuplicateNameException possible)
            {
                questions[i] = QuestionOf(people[i], i, possible, []);
            }
        }

        // The new entries of one request against each other: the index learns of them only after the commit.
        var apart = new List<Apart>();
        if (compared.Count > 1)
        {
            var actionFor = await NameCreateGate.ActionsAsync(db, where.AgencyId, cancellationToken);
            var pairs = await new NameMatchFinder(db, today: DateOnly.FromDateTime(agencyClock.Now))
                .CompareEntriesAsync(where.JurisdictionId, compared.ConvertAll(c => c.Probe), cancellationToken);
            foreach (var (a, b, result) in pairs)
            {
                var (first, later) = (compared[a].Index, compared[b].Index);
                var action = actionFor(result);
                if (action == NameCreateMatchAction.None)
                    continue;
                var confirmed = (people[later].DifferentFromRefs ?? []).Contains(people[first].Ref, StringComparer.Ordinal)
                                || (people[first].DifferentFromRefs ?? []).Contains(people[later].Ref, StringComparer.Ordinal);
                var reasonMissing = action == NameCreateMatchAction.ConfirmWithReason
                                    && string.IsNullOrWhiteSpace(people[later].New!.NotDuplicateReason);
                var evidence = result.Evidence.Select(e => e.Code).ToList();
                if (action != NameCreateMatchAction.Block && confirmed && !reasonMissing)
                {
                    apart.Add(new Apart(first, later, action, evidence));
                    continue;
                }
                var same = new ReportSameEntry(people[first].Ref, first, action, evidence);
                var asked = questions.TryGetValue(later, out var already) ? already : new ReportPersonQuestion(people[later].Ref, later, [], false, false, false, []);
                questions[later] = asked with
                {
                    Blocked = asked.Blocked || action == NameCreateMatchAction.Block,
                    ReasonRequired = asked.ReasonRequired || action == NameCreateMatchAction.ConfirmWithReason,
                    ReasonMissing = asked.ReasonMissing || (confirmed && reasonMissing),
                    SameAsEntries = [.. asked.SameAsEntries, same],
                };
            }
        }

        // The report itself, by the check the pages run today, for those who may read reports; every match is answered by id.
        IReadOnlyList<PossibleDuplicateIncidentDto> reports = [];
        if (user.HasPermission(Permissions.IncidentRead))
        {
            var cfs = string.IsNullOrWhiteSpace(request.Details.CFSNum) ? known.Call?.CallNumber : request.Details.CFSNum;
            var matches = await sender.Send(new FindPossibleDuplicateIncidentsQuery(cfs, request.Place?.LocationId, request.OccurredOn), cancellationToken);
            if (matches.Any(m => !(request.NotTheSameReportAs ?? []).Contains(m.IncidentId)))
                reports = matches;
        }

        var things = await AskOfThingsAsync(request, where, cancellationToken);

        if (placeMatches is not null || questions.Count > 0 || reports.Count > 0 || things.Asks)
            throw new ReportPossibleDuplicatesException(placeMatches, [.. questions.Values], reports, things.ItemQuestions, things.VehicleQuestions);
        return (apart, things);
    }

    private static ReportPersonQuestion QuestionOf(StartReportPerson person, int index, PossibleDuplicateNameException possible, IReadOnlyList<ReportSameEntry> same) =>
        new(person.Ref, index, possible.Matches, possible.IsBlocked, possible.ReasonRequired, possible.ReasonMissing, same);

    // ---- Steps 4 and 5 -------------------------------------------------------------------------------------------------------

    private async Task<StartReportResult> SaveAsync(
        StartReportCommand request, IncidentDetails details, string digest, CreateLocationCommand? place, List<StartReportPerson> people,
        Known known, IReadOnlyList<Apart> apart, Things things, Where where, CancellationToken cancellationToken)
    {
        await using var save = await shared.OpenAsync(cancellationToken);
        var context = save.Context;

        // The place, then the report at that place.
        var locationId = request.Place?.LocationId;
        if (place is not null)
        {
            var number = await SendAsync(save, StartReportParts.Place, PlacePath, null, place, cancellationToken);
            locationId = await context.Locations.Where(l => l.RecordNumber == number && l.JurisdictionId == where.JurisdictionId)
                .Select(l => l.Id).SingleAsync(cancellationToken);
        }

        var recordNumber = await SendAsync(save, StartReportParts.Report, string.Empty, null,
            new CreateIncidentCommand(details, request.ReportedOn, request.FromCallId, locationId, request.EntryTypeId) { StartedBy = (request.StartKey, digest) },
            cancellationToken);
        // Past the filter on what this user may read: the report is the one this request just made, whatever its date or its people made of it.
        var incidents = context.Incidents.IgnoreQueryFilters([QueryFilterNames.Visibility]).AsNoTracking();
        var incident = await incidents
            .Where(i => i.RecordNumber == recordNumber && i.JurisdictionId == where.JurisdictionId && i.AgencyId == where.AgencyId)
            .Select(i => new { i.Id, i.IncidentNum, i.LocalNum, i.Description, i.CFSNum, i.ReportedOnUtc })
            .SingleAsync(cancellationToken);

        // The people and organizations, then each one's roles and the report's own details of them.
        var linked = new List<StartReportLinked>();
        var made = new Dictionary<int, NameDuplicateOverrideAudit.Other>();
        var entries = new HashSet<Guid>();
        var parts = new Made();
        for (var i = 0; i < people.Count; i++)
        {
            var part = StartReportParts.Person(i);
            Guid nameId;
            if (people[i].New is { } entry)
            {
                var created = await SendAsync(save, part, NewPersonPath(i), people[i], entry, cancellationToken);
                (nameId, var version) = await context.Names.Where(n => n.RecordNumber == created.RecordNumber && n.JurisdictionId == where.JurisdictionId)
                    .Select(n => new ValueTuple<Guid, long>(n.Id, n.Version)).SingleAsync(cancellationToken);
                if (created.LinkedToExisting)
                    linked.Add(new StartReportLinked(people[i].Ref!, created.RecordNumber, created.DetailsProposed ?? []));
                else
                    made[i] = new NameDuplicateOverrideAudit.Other(nameId, created.RecordNumber);
                // Two entries of the request said to be two people: the name create writes this row for a match in the index, and
                // the index does not hold the first of them yet.
                var others = apart.Where(p => p.Later == i && made.ContainsKey(i) && made.ContainsKey(p.First))
                    .Select(p => made[p.First] with { Action = p.Action, Evidence = p.Evidence }).ToList();
                if (others.Count > 0)
                {
                    context.AuditLogReadModels.Add(NameDuplicateOverrideAudit.Row(
                        nameId, version, others, entry.NotDuplicateReason, where.JurisdictionId, where.AgencyId, where.UserId));
                    await context.SaveChangesAsync(cancellationToken);
                    save.BetweenCommands();
                }
            }
            else
            {
                nameId = known.NameIds[i];
            }
            if (!string.IsNullOrEmpty(people[i].Ref))
                parts.Names[people[i].Ref!] = nameId;

            var roles = people[i].Roles ?? [];
            for (var r = 0; r < roles.Count; r++)
            {
                var involvementId = await SendAsync(save, part, RolePath(i, r), null,
                    new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident.Id, nameId, roles[r].RoleId), cancellationToken);
                // The link answers with the entry that is there when the person already has the role: one of this request, which became the
                // same record since step 1 (a merge, or a number that links it now). Its details are not written over.
                if (!entries.Add(involvementId))
                    throw Refused(GivenTwice(RolePath(i, r) + nameof(StartReportRole.RoleId)), part);
                if (!string.IsNullOrEmpty(people[i].Ref))
                    parts.Entries[(people[i].Ref!, roles[r].RoleId)] = involvementId;
                if (roles[r].HasDetails)
                    await SendAsync(save, part, RolePath(i, r), null, RowOf(involvementId, roles[r]), cancellationToken);
            }
        }

        // What the page's follow-up saves carry today: when it occurred and the charges, then the officers of record. Two saves,
        // because who may be the reporting officer is decided on what the date made of the report (a child on it restricts it), so
        // the page's save refuses to name another in the save that sets the date (OfficersOfRecordWriter). Each replaces every
        // field, so it is given the report as the create stored it, and the version the sends before it left.
        var stored = details with { IncidentNum = incident.IncidentNum, LocalNum = incident.LocalNum, Description = incident.Description, CFSNum = incident.CFSNum };
        async Task SavePageAsync(string part, Func<Guid, SaveIncidentPageCommand?> commandOf)
        {
            var version = await incidents.Where(i => i.Id == incident.Id).Select(i => i.ContentVersion).SingleAsync(cancellationToken);
            if (commandOf(version) is not { } command)
                return;
            await PartAsync(part, string.Empty, async () => { await sender.Send(command, cancellationToken); return true; });
            save.BetweenCommands();
        }
        await SavePageAsync(PartOfWhenAndCharges(request), version => WhenAndCharges(request, incident.Id, version, stored, locationId, incident.ReportedOnUtc));
        await SavePageAsync(StartReportParts.Report, version => OfficersOf(request, incident.Id, version, stored, locationId, incident.ReportedOnUtc));

        await SavePartsAsync(save, request, incident.Id, parts, things, where, cancellationToken);

        if (request.Narrative is { } narrative)
            await SendAsync(save, StartReportParts.Narrative, NarrativePath, null, NarrativeOf(incident.Id, narrative), cancellationToken);

        // Step 5: the commit delivers what the sends kept, once, on ordinary contexts, and marks the audit written.
        await PartAsync(StartReportParts.Report, string.Empty, async () => { await save.CommitAsync(cancellationToken); return true; });
        return new StartReportResult(incident.Id, recordNumber, AlreadyStarted: false, linked);
    }

    /// <summary>
    /// Sends one command of the request through the whole pipeline, on the shared context. A refusal carries the part of the page
    /// it came from; a field refusal is on the request's own path; and a duplicate question that appeared since step 2 (somebody
    /// else's entry in between) is asked alone, as the request's question, with everything rolled back.
    /// </summary>
    private async Task<TResponse> SendAsync<TResponse>(
        ISharedSave save, string part, string path, StartReportPerson? person, IRequest<TResponse> command, CancellationToken cancellationToken)
    {
        try
        {
            var response = await PartAsync(part, path, () => sender.Send(command, cancellationToken));
            save.BetweenCommands();
            return response;
        }
        catch (PossibleDuplicateLocationException possible)
        {
            throw new ReportPossibleDuplicatesException(possible.Matches, [], []);
        }
        catch (PossibleDuplicateNameException possible) when (person is not null)
        {
            var index = int.Parse(part[(part.IndexOf('[') + 1)..^1], System.Globalization.CultureInfo.InvariantCulture);
            throw new ReportPossibleDuplicatesException(null, [QuestionOf(person, index, possible, [])], []);
        }
    }

    /// <summary>The save of when it occurred and the charges, or null for a request with neither. The order of the times was refused in step 1, so with charges what it refuses is a charge.</summary>
    private static SaveIncidentPageCommand? WhenAndCharges(
        StartReportCommand request, Guid incidentId, Guid? version, IncidentDetails details, Guid? locationId, DateTime? reportedOn) =>
        request.OccurredOn is null && request.OccurredTo is null && request.OccurredOnTimeZoneId is null && request.ChargeIds is not { Count: > 0 }
            ? null
            : new SaveIncidentPageCommand(
                incidentId, details, locationId, request.OccurredOn, request.ChargeIds, ChargeIdsToRemove: null, request.OccurredOnTimeZoneId,
                version, Officers: null, new IncidentWhen(request.OccurredTo, reportedOn));

    private static string PartOfWhenAndCharges(StartReportCommand request) =>
        request.ChargeIds is { Count: > 0 } ? StartReportParts.Charges : StartReportParts.Report;

    /// <summary>The save of the officers of record, once the report has its date, or null where the writer stays the reporting officer.</summary>
    private static SaveIncidentPageCommand? OfficersOf(
        StartReportCommand request, Guid incidentId, Guid? version, IncidentDetails details, Guid? locationId, DateTime? reportedOn) =>
        request.Officers is null
            ? null
            : new SaveIncidentPageCommand(
                incidentId, details, locationId, request.OccurredOn, ChargeIdsToAdd: null, ChargeIdsToRemove: null, request.OccurredOnTimeZoneId,
                version, request.Officers, new IncidentWhen(request.OccurredTo, reportedOn));

    private static UpdateReportPersonCommand RowOf(Guid involvementId, StartReportRole role) =>
        new(involvementId, role.RoleId, role.StatementTaken, role.EstimatedAgeLow, role.EstimatedAgeHigh, role.DescriptionAtTime);

    private static CreateNarrativeCommand NarrativeOf(Guid incidentId, StartReportNarrative narrative) =>
        new(NarrativeOwnerTypes.Incident, incidentId, narrative.Title, narrative.Content, AsSupplement: false, narrative.KindId);

    // ---- Parts and paths -----------------------------------------------------------------------------------------------------

    private const string PlacePath = $"{nameof(StartReportCommand.Place)}.{nameof(StartReportPlace.New)}.";
    private const string NarrativePath = $"{nameof(StartReportCommand.Narrative)}.";

    private static string NewPersonPath(int index) => $"{nameof(StartReportCommand.People)}[{index}].{nameof(StartReportPerson.New)}.";

    private static string RolePath(int index, int role) => $"{nameof(StartReportCommand.People)}[{index}].{nameof(StartReportPerson.Roles)}[{role}].";

    /// <summary>
    /// Runs one part of the request. A field it refuses is renamed to the request's path (<c>People[1].New.LastOrBusinessName</c>);
    /// any other refusal is the part's own, unchanged, with the part of the page it came from noted on it.
    /// </summary>
    private static async Task<T> PartAsync<T>(string part, string path, Func<Task<T>> step)
    {
        try
        {
            return await step();
        }
        catch (ValidationException invalid)
        {
            throw Refused(new ValidationException(invalid.Errors.Select(e => Renamed(e, path))), part);
        }
        catch (Exception refused) when (refused is not OperationCanceledException)
        {
            Refused(refused, part);
            throw;
        }
    }

    private static TException Refused<TException>(TException refusal, string part) where TException : Exception
    {
        refusal.Data[StartReportParts.DataKey] ??= part;
        return refusal;
    }

    private static ValidationException GivenTwice(string path) => new([new ValidationFailure(path, PersonTwice)]);

    private static ValidationFailure Renamed(ValidationFailure failure, string path) =>
        path.Length == 0 ? failure : new ValidationFailure(path + failure.PropertyName, failure.ErrorMessage) { ErrorCode = failure.ErrorCode };
}
