using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Charges;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.EntryTypes;

/// <summary>
/// One line of the agency's "What happened?" list as its administrators see it (roadmap 4.13, entry by type, E1 to E3). The
/// name and the hint are plain text somebody typed: a client shows them as text, never as markup.
/// </summary>
/// <param name="Key">What a configuration file matches the type by. It never changes.</param>
/// <param name="Group">One of <see cref="EntryTypeGroups"/>.</param>
/// <param name="Pattern">The name of one of the product's patterns (<see cref="EntryPatterns"/>). It never changes.</param>
/// <param name="Kind">The kind chosen ahead, one of the pattern's; null so the officer is asked.</param>
/// <param name="OpenParts">The pattern's optional parts that start open.</param>
/// <param name="FollowsStateCharges">True while the type names its state's usual charges and none of the agency's own choosing.</param>
/// <param name="CanFollowStateCharges">True on one of the twelve defaults: a save that leaves the charges out goes back to the state's usual ones. On any other type it names none.</param>
/// <param name="Charges">Every charge it names, in its order, each saying whether an officer is offered it today.</param>
/// <param name="Edition">Named by a change, so that one made from an older copy is refused.</param>
public sealed record EntryTypeDto(
    Guid Id, string Key, string Name, string Hint, string Group, int SortOrder, bool IsActive, string Pattern, string? Kind,
    IReadOnlyList<string> OpenParts, bool SentencesStartNarrative, bool FollowsStateCharges, bool CanFollowStateCharges,
    IReadOnlyList<EntryTypeChargeDto> Charges,
    DateTime LastChangedUtc, long Edition);

/// <summary>A pattern a type can be on: what a type on it may choose (E1, E3). The same in every agency.</summary>
/// <param name="OffenseCodes">The NIBRS offense codes the entry page may file for it; none for a pattern that is no crime.</param>
public sealed record EntryPatternDto(
    string Name, string Group, IReadOnlyList<string> OffenseCodes, IReadOnlyList<EntryPatternKindDto> Kinds, IReadOnlyList<string> Parts);

/// <summary>A kind of a pattern and the NIBRS offense code it files.</summary>
public sealed record EntryPatternKindDto(string Code, string OffenseCode);

/// <summary>The agency's whole list for its administrators, in its order, off ones too.</summary>
/// <param name="OrderEdition">Named by a reorder, so that one made from an older list is refused.</param>
/// <param name="MaxActive">The most types that can be on at once (E2).</param>
public sealed record EntryTypeListDto(
    IReadOnlyList<EntryTypeDto> Types, string OrderEdition, IReadOnlyList<EntryPatternDto> Patterns, int MaxActive);

/// <summary>A type as an officer is offered it: on, with the charges that are active and in effect today.</summary>
/// <param name="PutsChargeOn">
/// The type names exactly one charge, the one in <paramref name="Charges"/>, and puts it on the report (E3). False with one charge
/// in the list where the type names others that are not offered today: the officer chooses it or not.
/// </param>
public sealed record EntryTypeChoiceDto(
    Guid Id, string Name, string Hint, string Group, string Pattern, string? Kind, IReadOnlyList<string> OpenParts,
    bool SentencesStartNarrative, bool PutsChargeOn, IReadOnlyList<EntryTypeChoiceChargeDto> Charges);

/// <summary>A charge of a type an officer is offered: put on the report where the type says so, and otherwise one to choose (E3).</summary>
/// <param name="OutsidePattern">Choosing it fills in no offense: its NIBRS codes hold none of the pattern's (E3).</param>
/// <param name="NibrsCodes">
/// The NIBRS codes it is known to stand for, none where they are not known: a charge the officer chose stays when they change the
/// type (E10), and the entry page then asks the same of it for the other type's pattern.
/// </param>
public sealed record EntryTypeChoiceChargeDto(
    Guid Id, string Name, string? Statute, string? Level, bool OutsidePattern, IReadOnlyList<string> NibrsCodes);

/// <summary>The "What happened?" list an officer chooses from: the types that are on, in the agency's order.</summary>
/// <param name="IdentityTheftReportLaw">
/// The article of the agency's state that says what a report of identity theft holds, which the page's narrative hint names
/// (<see cref="StateProfile.IdentityTheftReportLaw"/>); null where none is on file.
/// </param>
/// <param name="MissingPersonEntryLaw">
/// The articles of the agency's state on a missing person's name being entered in the state and national files, which the page of a missing
/// person shows as a reminder (<see cref="StateProfile.MissingPersonEntryLaw"/>); null where none is on file. It says nothing of any entry.
/// </param>
public sealed record EntryTypeChoicesDto(
    IReadOnlyList<EntryTypeChoiceDto> Types, IReadOnlyList<EntryPatternDto> Patterns, string? IdentityTheftReportLaw,
    MissingPersonEntryLaw? MissingPersonEntryLaw);

/// <summary>
/// Every type of the agency, off ones too, for its administrators. An agency that has none yet is given the twelve defaults
/// first (E4). A reference read: it holds no record.
/// </summary>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Reference)]
public sealed record GetEntryTypesQuery : IRequest<EntryTypeListDto>;

/// <summary>
/// The types an officer starting a report chooses from (E7): those that are on, each with the charges that are active and in
/// effect today. A charge that is off, out of effect or gone from the catalog is left out, never an error. A reference read.
/// </summary>
[ScopeCheckedInHandler("Names no record: it lists the agency's types a new report can begin from.")]
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Reference)]
public sealed record GetEntryTypesForEntryQuery : IRequest<EntryTypeChoicesDto>;

/// <summary>
/// Adds a type on a pattern (no <paramref name="Id"/>) or changes one. The agency is the caller's own, so another agency's type
/// is not found. A type asks nothing new: it sets only what its pattern lets it choose (E3). The name and the hint are typed by an
/// administrator and scrubbed as typed text in the audit trail.
/// </summary>
/// <param name="Pattern">The pattern of a new type. A change sends the type's own: a pattern is never changed.</param>
/// <param name="ChargeIds">
/// The agency's charges for the type, in order. Null on one of the twelve defaults follows its state's usual charges; null on a
/// type the agency added names none.
/// </param>
/// <param name="Edition">The <see cref="EntryTypeDto.Edition"/> a change was made from: refused when the type has moved on. Null for a new one.</param>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record SaveEntryTypeCommand(
    Guid? Id,
    [property: AuditRedact(AuditMask.FreeText)] string Name,
    [property: AuditRedact(AuditMask.FreeText)] string? Hint,
    [property: AuditKeep] string? Group,
    [property: AuditKeep] string Pattern,
    [property: AuditKeep] string? Kind,
    [property: AuditKeep] IReadOnlyList<string>? OpenParts,
    bool SentencesStartNarrative,
    IReadOnlyList<Guid>? ChargeIds,
    long? Edition = null) : IRequest<EntryTypeDto>;

public sealed class SaveEntryTypeCommandValidator : AbstractValidator<SaveEntryTypeCommand>
{
    public SaveEntryTypeCommandValidator()
    {
        RuleFor(c => c.Id).NotEqual(Guid.Empty).When(c => c.Id is not null);
        RuleFor(c => c.Name).NotEmpty().MaximumLength(ReportEntryTypes.NameMaxLength);
        RuleFor(c => c.Hint).MaximumLength(ReportEntryTypes.HintMaxLength);
        RuleFor(c => c.Group).Must(g => string.IsNullOrWhiteSpace(g) || EntryTypeGroups.Find(g) is not null)
            .WithMessage($"Choose one of the groups: {string.Join(", ", EntryTypeGroups.All)}.");
        RuleFor(c => c.Pattern).Must(p => EntryPatterns.Find(p) is not null)
            .WithMessage($"Choose one of the patterns: {string.Join(", ", EntryPatterns.All.Select(p => p.Name))}.");
        RuleFor(c => c.Kind).MaximumLength(EntryPatterns.KindMaxLength);
        RuleFor(c => c.OpenParts).Must(p => p is null || p.Count <= 20).WithMessage("List at most 20 parts.");
        RuleForEach(c => c.OpenParts).NotEmpty().MaximumLength(EntryPatterns.KindMaxLength);
        RuleFor(c => c.ChargeIds).Must(ids => ids is null || ids.Count <= ReportEntryTypes.MaxCharges)
            .WithMessage($"A type names at most {ReportEntryTypes.MaxCharges} charges.");
        RuleForEach(c => c.ChargeIds).NotEmpty();
        RuleFor(c => c.Edition).NotNull().When(c => c.Id is not null).WithMessage(EntryTypeRules.SayWhichEdition);
        RuleFor(c => c.Edition).Null().When(c => c.Id is null).WithMessage("A new type has no edition yet.");
    }
}

/// <summary>Switches a type off (no longer offered to officers) or on again. A type is never deleted (E2).</summary>
/// <param name="Edition">The <see cref="EntryTypeDto.Edition"/> the change was made from.</param>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record SetEntryTypeActiveCommand(Guid Id, bool IsActive, long? Edition) : IRequest<EntryTypeDto>;

public sealed class SetEntryTypeActiveCommandValidator : AbstractValidator<SetEntryTypeActiveCommand>
{
    public SetEntryTypeActiveCommandValidator()
    {
        RuleFor(c => c.Id).NotEmpty();
        RuleFor(c => c.Edition).NotNull().WithMessage(EntryTypeRules.SayWhichEdition);
    }
}

/// <summary>Puts the agency's types in the order given: every one of them, on or off, once.</summary>
/// <param name="OrderEdition">The <see cref="EntryTypeListDto.OrderEdition"/> the order was made from: refused when the list has moved on.</param>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record ReorderEntryTypesCommand(
    IReadOnlyList<Guid> Ids,
    [property: AuditKeep] string OrderEdition) : IRequest<EntryTypeListDto>;

public sealed class ReorderEntryTypesCommandValidator : AbstractValidator<ReorderEntryTypesCommand>
{
    public ReorderEntryTypesCommandValidator()
    {
        RuleFor(c => c.Ids).NotNull()
            .Must(ids => ids is null || ids.Count <= ReportEntryTypes.MaxPerAgency)
            .WithMessage($"An agency keeps at most {ReportEntryTypes.MaxPerAgency} types.")
            .Must(ids => ids is null || ids.Distinct().Count() == ids.Count).WithMessage("List each type once.");
        RuleForEach(c => c.Ids).NotEmpty();
        RuleFor(c => c.OrderEdition).Must(e => !string.IsNullOrWhiteSpace(e) && e.Length <= 64)
            .WithMessage("Say which order of the list was changed (orderEdition).");
    }
}

/// <summary>What the entry type requests share: reading the agency's list, its refusals, and its answers.</summary>
internal static class EntryTypeRules
{
    public const string SayWhichEdition = "Say which edition of the type was changed.";

    /// <summary>The one refusal of a type that is not there, or is another agency's: the API answers 404 for both.</summary>
    public static InvalidOperationException NotFound() => new("Entry type not found.");

    public static Guid AgencyOf(ITenantProvider tenant) =>
        tenant.GetAgencyId() is var id && id != Guid.Empty ? id : throw new InvalidOperationException("Choose an agency first.");

    public static void EnsureEdition(long stored, long? madeFrom)
    {
        if (stored != madeFrom)
            throw new RecordVersionConflictException("entry type");
    }

    /// <summary>The agency's types in its order. The agency's query filter keeps another agency's out.</summary>
    public static async Task<List<ReportEntryType>> ListAsync(IApplicationDbContext db, Guid agencyId, bool tracked, CancellationToken cancellationToken)
    {
        var types = db.ReportEntryTypes.Where(t => t.AgencyId == agencyId);
        return Ordered(await (tracked ? types : types.AsNoTracking()).ToListAsync(cancellationToken));
    }

    public static List<ReportEntryType> Ordered(IEnumerable<ReportEntryType> types) =>
        [.. types.OrderBy(t => t.SortOrder).ThenBy(t => t.Key, StringComparer.Ordinal)];

    /// <summary>What a reorder names: it changes when a type is added or the order does, and not when a type is renamed.</summary>
    public static string OrderEdition(IEnumerable<ReportEntryType> ordered) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Join(' ', ordered.Select(t => t.Id.ToString("N")))))).ToLowerInvariant()[..16];

    public static readonly IReadOnlyList<EntryPatternDto> Patterns =
        [.. EntryPatterns.All.Select(p => new EntryPatternDto(
            p.Name, p.Group, p.OffenseCodes, [.. p.Kinds.Select(k => new EntryPatternKindDto(k.Code, k.OffenseCode))], p.Parts))];

    public static EntryTypeDto ToDto(ReportEntryType t, EntryTypeCharges charges) =>
        new(t.Id, t.Key, t.Name, t.Hint, t.Group, t.SortOrder, t.IsActive, t.Pattern, t.Kind, t.OpenPartList, t.SentencesStartNarrative,
            t.FollowsStateCharges, EntryTypeDefaults.IsDefaultKey(t.Key), charges.Of(t), t.ModifiedAt ?? t.CreatedAt, t.Version);

    public static EntryTypeListDto ToList(IReadOnlyCollection<ReportEntryType> ordered, EntryTypeCharges charges) =>
        new([.. ordered.Select(t => ToDto(t, charges))], OrderEdition(ordered), Patterns, ReportEntryTypes.MaxActive);

    /// <summary>One type's answer after a change, its charges read against the catalog as it is now.</summary>
    public static async Task<EntryTypeDto> AnswerAsync(
        IApplicationDbContext db, ReportEntryType type, TimeProvider? clock, CancellationToken cancellationToken) =>
        ToDto(type, await EntryTypeCharges.ReadAsync(db, type.AgencyId, [type], clock, cancellationToken));

    /// <summary>Refuses one more type switched on when the agency has the most already (E2).</summary>
    public static async Task EnsureRoomForAnotherActiveAsync(IApplicationDbContext db, Guid agencyId, Guid? except, CancellationToken cancellationToken) =>
        ReportEntryTypes.EnsureRoomForAnotherActive(
            await db.ReportEntryTypes.CountAsync(t => t.AgencyId == agencyId && t.IsActive && t.Id != except, cancellationToken));
}

public sealed class GetEntryTypesHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? clock = null)
    : IRequestHandler<GetEntryTypesQuery, EntryTypeListDto>
{
    public async Task<EntryTypeListDto> Handle(GetEntryTypesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = EntryTypeRules.AgencyOf(tenant);
        await EntryTypeDefaults.EnsureAsync(db, tenant, cancellationToken);
        var types = await EntryTypeRules.ListAsync(db, agencyId, tracked: false, cancellationToken);
        return EntryTypeRules.ToList(types, await EntryTypeCharges.ReadAsync(db, agencyId, types, clock, cancellationToken));
    }
}

public sealed class GetEntryTypesForEntryHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? clock = null)
    : IRequestHandler<GetEntryTypesForEntryQuery, EntryTypeChoicesDto>
{
    public async Task<EntryTypeChoicesDto> Handle(GetEntryTypesForEntryQuery request, CancellationToken cancellationToken)
    {
        var agencyId = EntryTypeRules.AgencyOf(tenant);
        await EntryTypeDefaults.EnsureAsync(db, tenant, cancellationToken);
        var types = (await EntryTypeRules.ListAsync(db, agencyId, tracked: false, cancellationToken)).Where(t => t.IsActive).ToList();
        var charges = await EntryTypeCharges.ReadAsync(db, agencyId, types, clock, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return new EntryTypeChoicesDto(
            [.. types.Select(t => new EntryTypeChoiceDto(
                t.Id, t.Name, t.Hint, t.Group, t.Pattern, t.Kind, t.OpenPartList, t.SentencesStartNarrative, charges.PutOnBy(t) is not null,
                [.. charges.OfferedOf(t).Select(c => new EntryTypeChoiceChargeDto(c.Id!.Value, c.Name ?? string.Empty, c.Statute, c.Level, c.OutsidePattern, charges.NibrsCodesOf(c.Id.Value)))]))],
            EntryTypeRules.Patterns, settings.State.IdentityTheftReportLaw, settings.State.MissingPersonEntryLaw);
    }
}

public sealed class SaveEntryTypeHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? clock = null)
    : IRequestHandler<SaveEntryTypeCommand, EntryTypeDto>
{
    public async Task<EntryTypeDto> Handle(SaveEntryTypeCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EntryTypeRules.AgencyOf(tenant);
        // An agency's first change is made to the list it would have been shown: its defaults come first.
        await EntryTypeDefaults.EnsureAsync(db, tenant, cancellationToken);
        var content = EntryTypeContent.Of(
            request.Name, request.Hint, request.Group, request.Pattern, request.Kind, request.OpenParts, request.SentencesStartNarrative);

        ReportEntryType type;
        if (request.Id is { } id)
        {
            // The agency's query filter: another agency's type is not found, not refused.
            type = await db.ReportEntryTypes.FirstOrDefaultAsync(t => t.Id == id && t.AgencyId == agencyId, cancellationToken)
                ?? throw EntryTypeRules.NotFound();
            EntryTypeRules.EnsureEdition(type.Version, request.Edition);
            var chosen = Chosen(request.ChargeIds, type.Key);
            // What the type already named may have gone off since and stays until the agency takes it out: only a charge
            // newly chosen must be one an officer could be offered.
            await EnsureChoosableAsync(agencyId, chosen?.Except(type.ChargeIdList).ToList(), cancellationToken);
            type.Update(content, chosen);
        }
        else
        {
            if (await db.ReportEntryTypes.CountAsync(t => t.AgencyId == agencyId, cancellationToken) >= ReportEntryTypes.MaxPerAgency)
                throw new ValidationException([new ValidationFailure(nameof(SaveEntryTypeCommand.Name),
                    $"An agency keeps at most {ReportEntryTypes.MaxPerAgency} types; change one of them.")]);
            await EntryTypeRules.EnsureRoomForAnotherActiveAsync(db, agencyId, except: null, cancellationToken);
            var key = await NewKeyAsync(agencyId, cancellationToken);
            var chosen = Chosen(request.ChargeIds, key);
            await EnsureChoosableAsync(agencyId, chosen, cancellationToken);
            var last = await db.ReportEntryTypes.Where(t => t.AgencyId == agencyId).MaxAsync(t => (int?)t.SortOrder, cancellationToken);
            type = ReportEntryType.Create(tenant.GetJurisdictionId(), agencyId, key, content, Math.Min((last ?? -1) + 1, ReportEntryTypes.MaxSortOrder), chosen);
            db.ReportEntryTypes.Add(type);
        }
        await db.SaveChangesAsync(cancellationToken);
        return await EntryTypeRules.AnswerAsync(db, type, clock, cancellationToken);
    }

    /// <summary>No charges sent: a default follows its state's usual ones, and a type the agency added names none.</summary>
    private static IReadOnlyList<Guid>? Chosen(IReadOnlyList<Guid>? chargeIds, string key) =>
        chargeIds is not null ? [.. chargeIds.Distinct()] : EntryTypeDefaults.IsDefaultKey(key) ? null : [];

    /// <summary>A charge newly chosen is the agency's own, active, of its state and in effect today (E3).</summary>
    private async Task EnsureChoosableAsync(Guid agencyId, IReadOnlyCollection<Guid>? chargeIds, CancellationToken cancellationToken)
    {
        if (chargeIds is null || chargeIds.Count == 0)
            return;
        var read = await EntryTypeCharges.ReadAsync(db, agencyId, [], clock, cancellationToken, chargeIds);
        var pattern = EntryPatterns.Get(EntryPatterns.Information);
        var failures = chargeIds.Select(id => read.OfId(id, pattern)).Where(c => c.Status != EntryTypeChargeStatus.Offered)
            .Select(c => new ValidationFailure(nameof(SaveEntryTypeCommand.ChargeIds), c.Status switch
            {
                EntryTypeChargeStatus.NotInCatalog => ChargeAvailability.NotFoundMessage,
                EntryTypeChargeStatus.SwitchedOff => $"\"{c.Name}\" is switched off. Choose an active charge.",
                EntryTypeChargeStatus.OtherState => $"\"{c.Name}\" follows another state's law than this agency's state, {read.State.Name}.",
                _ => $"\"{c.Name}\" is not in effect today. Choose the charge in effect.",
            }))
            .ToList();
        if (failures.Count > 0)
            throw new ValidationException(failures);
    }

    private async Task<string> NewKeyAsync(Guid agencyId, CancellationToken cancellationToken)
    {
        // A key the agency never had, made here: the name can change and the key must not.
        while (true)
        {
            var key = $"own-{Guid.NewGuid():N}"[..12];
            if (!await db.ReportEntryTypes.AnyAsync(t => t.AgencyId == agencyId && t.Key == key, cancellationToken))
                return key;
        }
    }
}

public sealed class SetEntryTypeActiveHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? clock = null)
    : IRequestHandler<SetEntryTypeActiveCommand, EntryTypeDto>
{
    public async Task<EntryTypeDto> Handle(SetEntryTypeActiveCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EntryTypeRules.AgencyOf(tenant);
        var type = await db.ReportEntryTypes.FirstOrDefaultAsync(t => t.Id == request.Id && t.AgencyId == agencyId, cancellationToken)
            ?? throw EntryTypeRules.NotFound();
        EntryTypeRules.EnsureEdition(type.Version, request.Edition);
        if (request.IsActive && !type.IsActive)
            await EntryTypeRules.EnsureRoomForAnotherActiveAsync(db, agencyId, except: type.Id, cancellationToken);
        type.SetActive(request.IsActive);
        await db.SaveChangesAsync(cancellationToken);
        return await EntryTypeRules.AnswerAsync(db, type, clock, cancellationToken);
    }
}

public sealed class ReorderEntryTypesHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? clock = null)
    : IRequestHandler<ReorderEntryTypesCommand, EntryTypeListDto>
{
    public async Task<EntryTypeListDto> Handle(ReorderEntryTypesCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EntryTypeRules.AgencyOf(tenant);
        var types = await EntryTypeRules.ListAsync(db, agencyId, tracked: true, cancellationToken);
        // A type added or moved since the list was read: the order is made again from the list as it is.
        if (!string.Equals(EntryTypeRules.OrderEdition(types), request.OrderEdition, StringComparison.Ordinal))
            throw new RecordVersionConflictException("list of types");
        if (request.Ids.Count != types.Count || request.Ids.Except(types.Select(t => t.Id)).Any())
            throw new ValidationException([new ValidationFailure(nameof(ReorderEntryTypesCommand.Ids),
                "List every type of the agency once, on or off, in the new order.")]);

        var byId = types.ToDictionary(t => t.Id);
        var moved = new List<ReportEntryType>();
        for (var place = 0; place < request.Ids.Count; place++)
        {
            if (byId[request.Ids[place]].MoveTo(place))
                moved.Add(byId[request.Ids[place]]);
        }
        if (moved.Count > 0)
        {
            moved[0].NoteReordered(moved.Count);
            await db.SaveChangesAsync(cancellationToken);
        }
        var ordered = EntryTypeRules.Ordered(types);
        return EntryTypeRules.ToList(ordered, await EntryTypeCharges.ReadAsync(db, agencyId, ordered, clock, cancellationToken));
    }
}
