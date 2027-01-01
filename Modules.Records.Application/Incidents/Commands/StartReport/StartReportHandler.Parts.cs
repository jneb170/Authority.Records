using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Involvements;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Incidents.Commands.StartReport;

/// <summary>
/// The parts of a whole new report that 4.13 PR 9b added to the one save: property and vehicles, the offenses, offenders and
/// victims, cargo theft, the family violence section and the list of filled-in answers. Each goes through the command its own
/// page sends, in the steps of <see cref="StartReportHandler"/>.
/// </summary>
public sealed partial class StartReportHandler
{
    /// <summary>
    /// Stands for the reason a VIN's warnings ask for, where step 2 goes on to the vehicle's duplicate question so both are asked
    /// in one answer. Never stored: the vehicle built with it is added to no context.
    /// </summary>
    private const string ReasonAskedFor = ".";

    /// <summary>What step 2 found of the request's new items and vehicles.</summary>
    private sealed record Things(
        IReadOnlyList<ReportItemQuestion> ItemQuestions,
        IReadOnlyList<ReportVehicleQuestion> VehicleQuestions,
        IReadOnlyList<Apart> ItemsApart,
        IReadOnlyList<Apart> VehiclesApart)
    {
        public bool Asks => ItemQuestions.Count > 0 || VehicleQuestions.Count > 0;
    }

    /// <summary>What the sends before a part made, for the parts that name it by <c>ref</c>.</summary>
    private sealed class Made
    {
        /// <summary>The name record of each person of the request that has a <c>ref</c>.</summary>
        public Dictionary<string, Guid> Names { get; } = new(StringComparer.Ordinal);

        /// <summary>The entry on the report of each person's role, by the person's <c>ref</c> and the role.</summary>
        public Dictionary<(string Ref, Guid RoleId), Guid> Entries { get; } = [];

        public Dictionary<string, Guid> Vehicles { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Guid> Offenses { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Guid> Offenders { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Guid> Victims { get; } = new(StringComparer.Ordinal);
        public Guid? UnknownOffender { get; set; }
    }

    // ---- Step 1 --------------------------------------------------------------------------------------------------------------

    /// <summary>Each new part's field rules, by the validators of the command it will be sent as, on the request's own paths.</summary>
    private async Task ValidatePartsAsync(StartReportCommand request, List<ValidationFailure> failures, CancellationToken cancellationToken)
    {
        var vehicles = request.Vehicles ?? [];
        for (var i = 0; i < vehicles.Count; i++)
        {
            if (vehicles[i].New is { } entry)
                await ValidateAsync(NewVehicle(entry), NewVehiclePath(i), failures, cancellationToken);
            var roles = vehicles[i].Roles ?? [];
            for (var r = 0; r < roles.Count; r++)
                await ValidateAsync(VehicleLink(NotYet, vehicles[i].VehicleId ?? NotYet, roles[r], null), VehicleRolePath(i, r), failures, cancellationToken);
        }

        var items = request.Property ?? [];
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].New is { } entry)
                await ValidateAsync(entry, NewItemPath(i), failures, cancellationToken);
            var roles = items[i].Roles ?? [];
            for (var r = 0; r < roles.Count; r++)
                await ValidateAsync(ItemLink(NotYet, items[i].PropertyItemId ?? NotYet, roles[r], null), ItemRolePath(i, r), failures, cancellationToken);
        }

        var offenses = request.Offenses ?? [];
        for (var i = 0; i < offenses.Count; i++)
        {
            await ValidateAsync(OffenseOf(NotYet, offenses[i]), OffensePath(i), failures, cancellationToken);
            if (PropertyAnswerOf(NotYet, NotYet, offenses[i]) is { } answer)
                await ValidateAsync(answer, OffensePath(i), failures, cancellationToken);
        }
        var offenders = request.Offenders ?? [];
        for (var i = 0; i < offenders.Count; i++)
            await ValidateAsync(new SaveIncidentOffenderCommand(NotYet, null, offenders[i].Details ?? new()), OffenderPath(i), failures, cancellationToken);
        var victims = request.Victims ?? [];
        for (var i = 0; i < victims.Count; i++)
            await ValidateAsync(new SaveIncidentVictimCommand(NotYet, null, victims[i].Details), VictimPath(i), failures, cancellationToken);
        if (request.FamilyViolence is { } section)
            await ValidateAsync(FamilyViolenceOf(NotYet, section, _ => NotYet), FamilyViolencePath, failures, cancellationToken);
    }

    /// <summary>Each new part's permission, as its own command would be refused when sent alone, before any part is used.</summary>
    private void EnsureMayParts(StartReportCommand request, Where where)
    {
        var vehicles = request.Vehicles ?? [];
        for (var i = 0; i < vehicles.Count; i++)
        {
            var part = StartReportParts.Vehicle(i);
            // A vehicle on a report, and a property item that names one, take a reader of the vehicle index (1.9 D18, D24).
            if (!user.HasPermission(Permissions.VehicleRead))
                throw Refused(PermissionRefusal.For(modules, where.AgencyId, Permissions.VehicleRead), part);
            if (vehicles[i].New is not null)
                EnsureMay<CreateVehicleCommand>(part, where);
            if (vehicles[i].Roles is { Count: > 0 })
                EnsureMay<LinkVehicleInvolvementCommand>(part, where);
        }

        var items = request.Property ?? [];
        for (var i = 0; i < items.Count; i++)
        {
            var part = StartReportParts.Item(i);
            // Property on a report takes a reader of the property index (PropertyReportRules.EnsureCanReadProperty).
            if (!user.HasPermission(Permissions.PropertyRead))
                throw Refused(PermissionRefusal.For(modules, where.AgencyId, Permissions.PropertyRead), part);
            if (items[i].New is not null)
                EnsureMay<CreatePropertyItemCommand>(part, where);
            EnsureMay<LinkPropertyInvolvementCommand>(part, where);
        }

        if (request.Offenses is { Count: > 0 })
            EnsureMay<SaveIncidentOffenseCommand>(StartReportParts.Offense(0), where);
        if (request.Offenders is { Count: > 0 })
            EnsureMay<SaveIncidentOffenderCommand>(StartReportParts.Offender(0), where);
        if (request.UnknownOffender)
            EnsureMay<AddUnknownOffenderCommand>(StartReportParts.Offenders, where);
        if (request.Victims is { Count: > 0 })
            EnsureMay<SaveIncidentVictimCommand>(StartReportParts.Victim(0), where);
        if (request.CargoTheft is not null)
            EnsureMay<SetIncidentCargoTheftCommand>(StartReportParts.Report, where);
        if (request.FamilyViolence is not null)
            EnsureMay<SaveFamilyViolenceCommand>(StartReportParts.FamilyViolence, where);
    }

    /// <summary>
    /// The items and vehicles that exist and the roles, read as the links that use them read them, so one that is not there takes
    /// no number. A record the user's filters hide is not found, as it is to its own link.
    /// </summary>
    private async Task ReadPartsAsync(StartReportCommand request, Where where, CancellationToken cancellationToken)
    {
        var vehicles = request.Vehicles ?? [];
        var vehicleRoles = new HashSet<Guid>();
        for (var i = 0; i < vehicles.Count; i++)
        {
            var vehicle = vehicles[i];
            await PartAsync(StartReportParts.Vehicle(i), string.Empty, async () =>
            {
                if (vehicle.VehicleId is { } vehicleId)
                    await VehicleReportRules.FindVehicleAsync(db, vehicleId, cancellationToken);
                foreach (var role in (vehicle.Roles ?? []).Where(r => vehicleRoles.Add(r.RoleId)))
                {
                    await InvolvementRules.EnsureRoleAsync(db, MasterIndexTypes.Vehicle, where.AgencyId, role.RoleId, cancellationToken);
                    VehicleReportRules.EnsureVehicleRole(await VehicleReportRules.RoleValueAsync(db, where.AgencyId, role.RoleId, cancellationToken));
                }
                return true;
            });
        }

        var items = request.Property ?? [];
        var itemRoles = new HashSet<Guid>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            await PartAsync(StartReportParts.Item(i), string.Empty, async () =>
            {
                if (item.PropertyItemId is { } itemId && !await db.PropertyItems.AsNoTracking().AnyAsync(p => p.Id == itemId, cancellationToken))
                    throw new InvalidOperationException("Property item not found.");
                foreach (var role in (item.Roles ?? []).Where(r => itemRoles.Add(r.RoleId)))
                {
                    await InvolvementRules.EnsureRoleAsync(db, MasterIndexTypes.Property, where.AgencyId, role.RoleId, cancellationToken);
                    PropertyReportRules.EnsureItemRole(await PropertyReportRules.RoleValueAsync(db, where.AgencyId, role.RoleId, cancellationToken));
                }
                return true;
            });
        }

        // A usual answer is one only on the reports the ruling is about (E16; ruling 1 of 27 December 2026), and the one to cargo theft
        // only where the agency reports cargo theft.
        var filled = request.FilledAnswers ?? [];
        for (var i = 0; i < filled.Count; i++)
        {
            if (FilledAnswerRules.Find(filled[i].Answer) is not { } rule)
                continue;
            if (FilledAnswerRules.WhyNotUsual(rule, request.UnknownOffender,
                    (request.Offenses ?? []).Select(o => o.OffenseCode?.Trim().ToUpperInvariant() ?? string.Empty)) is { } reason)
                throw Refused(new DomainException(Incident.FilledAnswerNotFillableCode, reason), StartReportParts.FilledAnswer(i));
            if (rule.Answer != FilledAnswerRules.CargoTheft)
                continue;
            if (!(await AgencyNibrsSettings.GetAsync(db, where.AgencyId, cancellationToken)).ReportsCargoTheft)
                throw Refused(new DomainException(Incident.FilledAnswerNotFillableCode,
                    "\"Not a cargo theft\" is filled in only where the agency reports cargo theft."), StartReportParts.FilledAnswer(i));
        }
    }

    /// <summary>The records the new parts make that the demo limit counts: each new vehicle and each new item.</summary>
    private static int DemoRoomOfParts(StartReportCommand request) =>
        (request.Vehicles ?? []).Count(v => v.New is not null) + (request.Property ?? []).Count(p => p.New is not null);

    // ---- Step 2 --------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Every question about the request's new vehicles and items: each against its index, by its own create's check (and a VIN's
    /// warnings in the same answer), and the new entries of one request against each other, which the index learns of only after
    /// the commit. Nothing is saved and nothing is added to a context.
    /// </summary>
    private async Task<Things> AskOfThingsAsync(StartReportCommand request, Where where, CancellationToken cancellationToken)
    {
        var vehicles = request.Vehicles ?? [];
        var vehicleQuestions = new SortedDictionary<int, ReportVehicleQuestion>();
        var newVehicles = new List<(int Index, VehicleMatchProfile Profile)>();
        var vehiclesApart = new List<Apart>();
        var numbers = new Dictionary<int, IReadOnlyList<string?>>();
        VehicleSettings? vehicleSettings = null;
        for (var i = 0; i < vehicles.Count; i++)
        {
            if (vehicles[i].New is not { } entry)
                continue;
            var index = i;
            await PartAsync(StartReportParts.Vehicle(i), NewVehiclePath(i), async () =>
            {
                var command = NewVehicle(entry);
                IReadOnlyList<string> warnings = [];
                VehicleCreateProbe probe;
                try
                {
                    probe = await VehicleCreateGate.ProbeAsync(db, tenant, modification, agencyClock, command, cancellationToken);
                }
                catch (VinWarningsException vin)
                {
                    warnings = vin.Warnings;
                    probe = await VehicleCreateGate.ProbeAsync(db, tenant, modification, agencyClock, command with { VinOverrideReason = ReasonAskedFor }, cancellationToken);
                }
                vehicleSettings = probe.Settings;
                newVehicles.Add((index, VehicleMatchFinder.ProfileOf(probe.Vehicle)));
                numbers[index] = VehicleReasonRules.NumbersOf(probe.Vehicle, where.AgencyId).ToList();
                PossibleDuplicateVehicleException? possible = null;
                try
                {
                    await VehicleDuplicateCheck.CheckAsync(db, tenant, directory, probe.Settings, probe.Scored,
                        command.ReviewedMatchVehicleIds, command.NotDuplicateReason, cancellationToken);
                }
                catch (PossibleDuplicateVehicleException asked)
                {
                    possible = asked;
                }
                if (possible is not null || warnings.Count > 0)
                    vehicleQuestions[index] = new ReportVehicleQuestion(
                        vehicles[index].Ref, index, possible?.Matches ?? [], possible?.ReasonRequired ?? false, possible?.ReasonMissing ?? false,
                        possible?.VinIndexed ?? false, possible?.Blocked ?? false, warnings, []);
                return true;
            });
        }
        // A create refuses a reason that repeats a number of a vehicle it matched, since both reasons are kept in clear in rows the
        // whole jurisdiction reads (1.9 D21). The index does not hold the request's other new vehicles, so theirs are refused here.
        foreach (var (index, _) in newVehicles)
        {
            var entry = vehicles[index].New!;
            var others = numbers.Where(n => n.Key != index).SelectMany(n => n.Value).ToList();
            await PartAsync(StartReportParts.Vehicle(index), NewVehiclePath(index), () =>
            {
                VehicleReasonRules.EnsureNumbersLeftOut(entry.VinOverrideReason, others);
                VehicleReasonRules.EnsureNumbersLeftOut(entry.NotDuplicateReason, others);
                return Task.FromResult(true);
            });
        }
        for (var b = 1; b < newVehicles.Count; b++)
        {
            for (var a = 0; a < b; a++)
            {
                var result = VehicleMatcher.Compare(newVehicles[b].Profile, newVehicles[a].Profile);
                var sameVin = result.Evidence.Contains(VehicleMatchEvidence.SameVin);
                if (!result.IsCandidate || (!sameVin && result.Strength < MatchStrength.Strong))
                    continue;
                // As VehicleDuplicateCheck: a VIN another vehicle has is refused or needs a reason, whatever the other setting says.
                var contradicted = result.Evidence.Any(e => e.Strength == MatchStrength.Conflict);
                var action = sameVin
                    ? vehicleSettings!.DuplicateVinMatch == VehicleDuplicateVinMatchModes.Block && !contradicted
                        ? NameCreateMatchAction.Block
                        : NameCreateMatchAction.ConfirmWithReason
                    : vehicleSettings!.DuplicateMatch == VehicleDuplicateMatchModes.Advise ? NameCreateMatchAction.None
                    : vehicleSettings.DuplicateMatch == VehicleDuplicateMatchModes.RequireReason ? NameCreateMatchAction.ConfirmWithReason
                    : NameCreateMatchAction.Confirm;
                var (first, later) = (vehicles[newVehicles[a].Index], vehicles[newVehicles[b].Index]);
                Pair(newVehicles[a].Index, newVehicles[b].Index, action, result.Evidence.Select(e => e.Code).ToList(),
                    first.Ref, later.Ref, first.DifferentFromRefs, later.DifferentFromRefs, later.New!.NotDuplicateReason, vehiclesApart,
                    (same, reasonMissing) =>
                    {
                        var asked = vehicleQuestions.TryGetValue(same.Later, out var already)
                            ? already
                            : new ReportVehicleQuestion(later.Ref, same.Later, [], false, false, false, false, [], []);
                        vehicleQuestions[same.Later] = asked with
                        {
                            Blocked = asked.Blocked || action == NameCreateMatchAction.Block,
                            ReasonRequired = asked.ReasonRequired || action == NameCreateMatchAction.ConfirmWithReason,
                            ReasonMissing = asked.ReasonMissing || reasonMissing,
                            SameAsEntries = [.. asked.SameAsEntries, same.Entry],
                        };
                    });
            }
        }

        var items = request.Property ?? [];
        var itemQuestions = new SortedDictionary<int, ReportItemQuestion>();
        var newItems = new List<(int Index, PropertyMatchProfile Profile)>();
        var itemsApart = new List<Apart>();
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].New is not { } entry)
                continue;
            var index = i;
            await PartAsync(StartReportParts.Item(i), NewItemPath(i), async () =>
            {
                // An item that names a vehicle of this request which is not made yet is checked as one that names a vehicle.
                var named = items[index].VehicleRef is { } vehicleRef ? vehicles.First(v => v.Ref == vehicleRef) : null;
                var item = await PropertyCreateGate.ProbeAsync(
                    db, tenant, user, DetailsOf(items[index], named?.VehicleId ?? NotYet), cancellationToken, resolveVehicle: named?.New is null);
                var scored = await new PropertyMatchFinder(db).FindForItemAsync(item, excludeItemId: null, cancellationToken);
                if (item.VehicleId is null)
                    newItems.Add((index, PropertyMatchFinder.ProfileOf(item)));
                try
                {
                    await PropertyCreateGate.CheckAsync(db, directory, entry, scored, where.AgencyId, cancellationToken);
                }
                catch (PossibleDuplicatePropertyException possible)
                {
                    itemQuestions[index] = new ReportItemQuestion(items[index].Ref, index, possible.Matches, possible.ReasonRequired, possible.ReasonMissing, []);
                }
                return true;
            });
        }
        string? mode = null;
        for (var b = 1; b < newItems.Count; b++)
        {
            for (var a = 0; a < b; a++)
            {
                var result = PropertyMatcher.Compare(newItems[b].Profile, newItems[a].Profile);
                if (!result.IsCandidate || result.Strength < MatchStrength.Strong)
                    continue;
                mode ??= await PropertyCreateGate.ModeAsync(db, where.AgencyId, cancellationToken);
                var action = mode == PropertyDuplicateMatchModes.Advise ? NameCreateMatchAction.None
                    : mode == PropertyDuplicateMatchModes.RequireReason ? NameCreateMatchAction.ConfirmWithReason
                    : NameCreateMatchAction.Confirm;
                var (first, later) = (items[newItems[a].Index], items[newItems[b].Index]);
                Pair(newItems[a].Index, newItems[b].Index, action, result.Evidence.Select(e => e.Code).ToList(),
                    first.Ref, later.Ref, first.DifferentFromRefs, later.DifferentFromRefs, later.New!.NotDuplicateReason, itemsApart,
                    (same, reasonMissing) =>
                    {
                        var asked = itemQuestions.TryGetValue(same.Later, out var already)
                            ? already
                            : new ReportItemQuestion(later.Ref, same.Later, [], false, false, []);
                        itemQuestions[same.Later] = asked with
                        {
                            ReasonRequired = asked.ReasonRequired || action == NameCreateMatchAction.ConfirmWithReason,
                            ReasonMissing = asked.ReasonMissing || reasonMissing,
                            SameAsEntries = [.. asked.SameAsEntries, same.Entry],
                        };
                    });
            }
        }

        return new Things([.. itemQuestions.Values], [.. vehicleQuestions.Values], itemsApart, vehiclesApart);
    }

    /// <summary>
    /// Two new entries of one request that match. Where the agency only advises, or the user said they are two (with the reason
    /// where one is asked), they are kept for the trail; else the later of the two gets the question.
    /// </summary>
    private static void Pair(
        int first, int later, NameCreateMatchAction action, IReadOnlyList<string> evidence, string? firstRef, string? laterRef,
        IReadOnlyList<string>? firstDifferentFrom, IReadOnlyList<string>? laterDifferentFrom, string? reason, List<Apart> apart,
        Action<(int Later, ReportSameEntry Entry), bool> ask)
    {
        var confirmed = (laterDifferentFrom ?? []).Contains(firstRef, StringComparer.Ordinal)
                        || (firstDifferentFrom ?? []).Contains(laterRef, StringComparer.Ordinal);
        var reasonMissing = action == NameCreateMatchAction.ConfirmWithReason && string.IsNullOrWhiteSpace(reason);
        if (action == NameCreateMatchAction.None || (action != NameCreateMatchAction.Block && confirmed && !reasonMissing))
            apart.Add(new Apart(first, later, action, evidence));
        else
            ask((later, new ReportSameEntry(firstRef, first, action, evidence)), confirmed && reasonMissing);
    }

    // ---- Step 4 --------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The sends of the new parts, after the report has its date (a link's date is checked against it) and before the narrative:
    /// vehicles, then the items (one may name a vehicle), the offenses, the offenders, the victims (who name offenses and
    /// offenders), each offense's property answer, cargo theft, the family violence section, and last the list of filled-in answers, checked against what the sends before it stored.
    /// </summary>
    private async Task SavePartsAsync(
        ISharedSave save, StartReportCommand request, Guid incidentId, Made made, Things things, Where where, CancellationToken cancellationToken)
    {
        var context = save.Context;

        var vehicles = request.Vehicles ?? [];
        var madeVehicles = new Dictionary<int, VehicleDuplicateOverrideAudit.Other>();
        for (var i = 0; i < vehicles.Count; i++)
        {
            var part = StartReportParts.Vehicle(i);
            var vehicleId = vehicles[i].VehicleId ?? Guid.Empty;
            if (vehicles[i].New is { } entry)
            {
                CreateVehicleResult created;
                try
                {
                    created = await SendAsync(save, part, NewVehiclePath(i), null, NewVehicle(entry), cancellationToken);
                }
                catch (PossibleDuplicateVehicleException possible)
                {
                    // Somebody else's entry since step 2: asked alone, with everything rolled back.
                    throw new ReportPossibleDuplicatesException(null, [], [], vehicles:
                    [
                        new ReportVehicleQuestion(vehicles[i].Ref, i, possible.Matches, possible.ReasonRequired, possible.ReasonMissing,
                            possible.VinIndexed, possible.Blocked, [], []),
                    ]);
                }
                vehicleId = created.Id;
                madeVehicles[i] = new VehicleDuplicateOverrideAudit.Other(created.Id, created.RecordNumber, []);
                // Two new vehicles of the request said to be two, or saved where the agency only advises: the create writes this
                // row for a match in the index, and the index does not hold the first of them yet.
                var others = things.VehiclesApart.Where(p => p.Later == i).Select(p => madeVehicles[p.First] with { Evidence = p.Evidence }).ToList();
                if (others.Count > 0)
                {
                    var version = await context.Vehicles.Where(v => v.Id == vehicleId).Select(v => v.Version).SingleAsync(cancellationToken);
                    context.AuditLogReadModels.Add(VehicleDuplicateOverrideAudit.Row(
                        vehicleId, version, where.JurisdictionId, VehicleDuplicateOverrideAudit.Actions.Created, others, others.Count,
                        entry.NotDuplicateReason, where.UserId));
                    await context.SaveChangesAsync(cancellationToken);
                    save.BetweenCommands();
                }
            }
            if (!string.IsNullOrEmpty(vehicles[i].Ref))
                made.Vehicles[vehicles[i].Ref!] = vehicleId;

            var roles = vehicles[i].Roles ?? [];
            for (var r = 0; r < roles.Count; r++)
                await SendAsync(save, part, VehicleRolePath(i, r), null, VehicleLink(incidentId, vehicleId, roles[r], made), cancellationToken);
        }

        var items = request.Property ?? [];
        var madeItems = new Dictionary<int, PropertyDuplicateOverrideAudit.Other>();
        for (var i = 0; i < items.Count; i++)
        {
            var part = StartReportParts.Item(i);
            var itemId = items[i].PropertyItemId ?? Guid.Empty;
            if (items[i].New is { } entry)
            {
                var details = DetailsOf(items[i], items[i].VehicleRef is { } vehicleRef ? made.Vehicles[vehicleRef] : Guid.Empty);
                CreatePropertyItemResult created;
                try
                {
                    created = await SendAsync(save, part, NewItemPath(i), null, entry with { Details = details }, cancellationToken);
                }
                catch (PossibleDuplicatePropertyException possible)
                {
                    throw new ReportPossibleDuplicatesException(null, [], [], property:
                        [new ReportItemQuestion(items[i].Ref, i, possible.Matches, possible.ReasonRequired, possible.ReasonMissing, [])]);
                }
                itemId = created.Id;
                madeItems[i] = new PropertyDuplicateOverrideAudit.Other(created.Id, created.RecordNumber, []);
                var others = things.ItemsApart.Where(p => p.Later == i).Select(p => madeItems[p.First] with { Evidence = p.Evidence }).ToList();
                if (others.Count > 0)
                {
                    var version = await context.PropertyItems.Where(p => p.Id == itemId).Select(p => p.Version).SingleAsync(cancellationToken);
                    context.AuditLogReadModels.Add(PropertyDuplicateOverrideAudit.Row(
                        itemId, version, others, entry.NotDuplicateReason, where.JurisdictionId, where.UserId));
                    await context.SaveChangesAsync(cancellationToken);
                    save.BetweenCommands();
                }
            }

            var roles = items[i].Roles ?? [];
            for (var r = 0; r < roles.Count; r++)
                await SendAsync(save, part, ItemRolePath(i, r), null, ItemLink(incidentId, itemId, roles[r], made), cancellationToken);
        }

        var offenses = request.Offenses ?? [];
        var offenseIds = new Guid[offenses.Count];
        for (var i = 0; i < offenses.Count; i++)
        {
            offenseIds[i] = await SendAsync(save, StartReportParts.Offense(i), OffensePath(i), null, OffenseOf(incidentId, offenses[i]), cancellationToken);
            if (!string.IsNullOrEmpty(offenses[i].Ref))
                made.Offenses[offenses[i].Ref!] = offenseIds[i];
        }

        var offenders = request.Offenders ?? [];
        for (var i = 0; i < offenders.Count; i++)
        {
            var details = offenders[i].Details ?? new();
            if (offenders[i].PersonRef is { } personRef)
                details = details with { NameId = made.Names[personRef] };
            var offenderId = await SendAsync(save, StartReportParts.Offender(i), OffenderPath(i), null,
                new SaveIncidentOffenderCommand(incidentId, null, details), cancellationToken);
            if (!string.IsNullOrEmpty(offenders[i].Ref))
                made.Offenders[offenders[i].Ref!] = offenderId;
        }
        if (request.UnknownOffender)
            made.UnknownOffender = await SendAsync(save, StartReportParts.Offenders, string.Empty, null, new AddUnknownOffenderCommand(incidentId), cancellationToken);

        var victims = request.Victims ?? [];
        if (victims.Count > 0)
        {
            // An offender's number is the report's to give: read once they all have theirs. Past the filter on what this user may
            // read, as the report itself is read in this save (the same lift, of the report this request just made).
            var numbers = made.Offenders.Count == 0
                ? []
                : await context.Incidents.IgnoreQueryFilters([QueryFilterNames.Visibility]).AsNoTracking()
                    .Where(i => i.Id == incidentId).SelectMany(i => i.Offenders).ToDictionaryAsync(o => o.Id, o => o.SequenceNumber, cancellationToken);
            for (var i = 0; i < victims.Count; i++)
            {
                var details = victims[i].Details with
                {
                    Relationships = [.. (victims[i].Relationships ?? []).Select(r => new NibrsRelationship(numbers[made.Offenders[r.OffenderRef]], r.Code))],
                };
                if (victims[i].PersonRef is { } personRef)
                    details = details with { NameId = made.Names[personRef] };
                var victimId = await SendAsync(save, StartReportParts.Victim(i), VictimPath(i), null,
                    new SaveIncidentVictimCommand(incidentId, null, details), cancellationToken);
                if (!string.IsNullOrEmpty(victims[i].Ref))
                    made.Victims[victims[i].Ref!] = victimId;
            }
        }

        for (var i = 0; i < offenses.Count; i++)
        {
            if (PropertyAnswerOf(incidentId, offenseIds[i], offenses[i]) is { } answer)
                await SendUnitAsync(save, StartReportParts.Offense(i), OffensePath(i), answer, cancellationToken);
        }

        if (request.CargoTheft is not null)
            await SendUnitAsync(save, StartReportParts.Report, string.Empty, new SetIncidentCargoTheftCommand(incidentId, request.CargoTheft), cancellationToken);

        if (request.FamilyViolence is { } section)
            await SendUnitAsync(save, StartReportParts.FamilyViolence, FamilyViolencePath,
                FamilyViolenceOf(incidentId, section, victim => made.Entries[(victim.PersonRef, victim.RoleId)]), cancellationToken);

        await ListFilledAnswersAsync(save, request, incidentId, made, cancellationToken);
    }

    /// <summary>
    /// Lists the answers the entry page says it filled in (E13), each only where the report the sends just stored holds
    /// that value on that entry and the answer is one that may be filled in at all (<see cref="Incident.ListFilledAnswer"/>):
    /// the page's word alone lists nothing. A charge is listed on the link the save of the charges made.
    /// </summary>
    private async Task ListFilledAnswersAsync(ISharedSave save, StartReportCommand request, Guid incidentId, Made made, CancellationToken cancellationToken)
    {
        var answers = request.FilledAnswers ?? [];
        if (answers.Count == 0)
            return;

        var context = save.Context;
        var incident = await IncidentNibrsSupport.LoadAsync(context, tenant, incidentId, cancellationToken);
        Dictionary<Guid, Guid>? chargeLinks = null;
        for (var i = 0; i < answers.Count; i++)
        {
            var answer = answers[i];
            var rule = FilledAnswerRules.Find(answer.Answer)!;
            await PartAsync(StartReportParts.FilledAnswer(i), FilledAnswerPath(i), async () =>
            {
                if (rule.On == FilledAnswerEntry.ChargeLink)
                {
                    chargeLinks ??= await context.IncidentChargeLinks.AsNoTracking().Where(l => l.IncidentId == incidentId)
                        .ToDictionaryAsync(l => l.ChargeId, l => l.Id, cancellationToken);
                    if (!FilledAnswerRules.Allows(rule, answer.Kind, null) || !chargeLinks.TryGetValue(answer.ChargeId!.Value, out var linkId))
                        throw new DomainException(Incident.FilledAnswerNotFillableCode, "That charge is not one the type put on this report.");
                    incident.NoteFilledAnswer(rule.Answer, linkId, answer.ChargeId.Value.ToString("N"), answer.Kind, modification);
                    return true;
                }
                var entryId = rule.On switch
                {
                    FilledAnswerEntry.Offense => made.Offenses[answer.Ref!],
                    FilledAnswerEntry.Victim => made.Victims[answer.Ref!],
                    FilledAnswerEntry.UnknownOffender => made.UnknownOffender!.Value,
                    _ => incidentId,
                };
                incident.ListFilledAnswer(rule.Answer, entryId, answer.Value!, answer.Kind, modification);
                return true;
            });
        }
        await PartAsync(StartReportParts.Report, string.Empty, async () => { await context.SaveChangesAsync(cancellationToken); return true; });
        save.BetweenCommands();
    }

    /// <summary>As <see cref="SendAsync"/>, for a command that answers nothing.</summary>
    private async Task SendUnitAsync(ISharedSave save, string part, string path, MediatR.IRequest command, CancellationToken cancellationToken)
    {
        await PartAsync(part, path, async () => { await sender.Send(command, cancellationToken); return true; });
        save.BetweenCommands();
    }

    // ---- The commands, parts and paths -----------------------------------------------------------------------------------------

    /// <summary>The vehicle's create. A vehicle made here is made for this report, which does not exist yet: it names no source.</summary>
    private static CreateVehicleCommand NewVehicle(CreateVehicleCommand entry) => entry with { CreatedFromOwnerType = null, CreatedFromOwnerId = null };

    /// <summary>
    /// The details of a new item. One that names a vehicle of the request takes that vehicle's id and is not identifiable, whatever
    /// was sent: the vehicle index holds what identifies it, so the item stays the agency's own (roadmap 1.9, D24).
    /// </summary>
    private static PropertyItemDetailsInput DetailsOf(StartReportItem item, Guid vehicleId) =>
        item.VehicleRef is null ? item.New!.Details : item.New!.Details with { VehicleId = vehicleId, IsIdentifiable = false };

    private static LinkVehicleInvolvementCommand VehicleLink(Guid incidentId, Guid vehicleId, StartReportVehicleRole role, Made? made)
    {
        var facts = role.Facts;
        if (made is not null && (role.OwnerRef is not null || role.DriverRef is not null))
            facts = (facts ?? new()) with
            {
                OwnerNameId = role.OwnerRef is { } owner ? made.Names[owner] : facts?.OwnerNameId,
                DriverNameId = role.DriverRef is { } driver ? made.Names[driver] : facts?.DriverNameId,
            };
        return new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, vehicleId, role.RoleId, role.InvolvedOn, facts);
    }

    private static LinkPropertyInvolvementCommand ItemLink(Guid incidentId, Guid itemId, StartReportItemRole role, Made? made)
    {
        var facts = role.Facts;
        if (made is not null && role.OwnerRef is { } owner)
            facts = (facts ?? new()) with { OwnerNameId = made.Names[owner] };
        return new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, itemId, role.RoleId, role.InvolvedOn, facts);
    }

    private static SaveIncidentOffenseCommand OffenseOf(Guid incidentId, StartReportOffense offense) =>
        new(incidentId, null, offense.OffenseCode ?? string.Empty, offense.Details ?? new());

    /// <summary>The offense's property answer of None or Unknown, or null where the request gives none.</summary>
    private static SetOffensePropertyLossCommand? PropertyAnswerOf(Guid incidentId, Guid offenseId, StartReportOffense offense) =>
        offense.PropertyLoss is null && offense.DrugTypesNotSeized is not { Count: > 0 }
            ? null
            : new SetOffensePropertyLossCommand(incidentId, offenseId, offense.PropertyLoss, offense.DrugTypesNotSeized);

    private static SaveFamilyViolenceCommand FamilyViolenceOf(Guid incidentId, StartReportFamilyViolence section, Func<StartReportFamilyViolenceVictim, Guid> entryOf) =>
        new(incidentId, ExpectedVersion: null,
            section.Section with
            {
                Victims = [.. (section.Victims ?? []).Select(v => (v.Answers ?? new FamilyViolenceVictimInput(Guid.Empty)) with { InvolvementId = entryOf(v) })],
            },
            section.EntryTimeZoneId);

    private const string FamilyViolencePath = $"{nameof(StartReportCommand.FamilyViolence)}.";

    private static string NewVehiclePath(int index) => $"{nameof(StartReportCommand.Vehicles)}[{index}].{nameof(StartReportVehicle.New)}.";

    private static string VehicleRolePath(int index, int role) => $"{nameof(StartReportCommand.Vehicles)}[{index}].{nameof(StartReportVehicle.Roles)}[{role}].";

    private static string NewItemPath(int index) => $"{nameof(StartReportCommand.Property)}[{index}].{nameof(StartReportItem.New)}.";

    private static string ItemRolePath(int index, int role) => $"{nameof(StartReportCommand.Property)}[{index}].{nameof(StartReportItem.Roles)}[{role}].";

    private static string OffensePath(int index) => $"{nameof(StartReportCommand.Offenses)}[{index}].";

    private static string OffenderPath(int index) => $"{nameof(StartReportCommand.Offenders)}[{index}].";

    private static string VictimPath(int index) => $"{nameof(StartReportCommand.Victims)}[{index}].";

    private static string FilledAnswerPath(int index) => $"{nameof(StartReportCommand.FilledAnswers)}[{index}].";
}
