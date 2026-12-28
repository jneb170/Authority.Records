using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Mapping;

// A connection's mappings (roadmap 1G.0 PR 4, D2, D9, D35, D37; Documents/specs/1G.0-interface-engine.md, "Mapping and
// crosswalks"). Reading them takes interface.read; a draft, its lines and discarding it interface.configure; putting one live
// interface.activate, with the agency's second-person setting (D35). A mapping holds no record and no person, so reads are
// audited as reference reads and every change as administration, always recorded.

/// <summary>The changes of the fixed list (D37), as the API names them.</summary>
public enum InterfaceMappingChangeKind
{
    Copy,
    Combine,
    Split,
    DateTime,
    Units,
    CaseAndSpacing,
    Constant,
    Crosswalk,
}

/// <summary>
/// One line of a mapping over HTTP: our field <paramref name="To"/>, the change, and the change's own settings (the others
/// are left out). <paramref name="From"/> names the source's fields: one for every change but combine (two or more) and a
/// constant (none or one).
/// </summary>
public sealed record InterfaceMappingLineDto(
    string To,
    InterfaceMappingChangeKind Change,
    IReadOnlyList<string>? From = null,
    string? Separator = null,
    int? Part = null,
    int? Start = null,
    int? Length = null,
    InterfaceDatePattern? Pattern = null,
    string? TimeZoneId = null,
    InterfaceUnitConversion? Conversion = null,
    InterfaceLetterCase? Case = null,
    bool? CollapseSpaces = null,
    bool? RemovePunctuation = null,
    string? Value = null)
{
    /// <summary>The line as the mapping keeps it; a missing setting is a refusal in plain words.</summary>
    public InterfaceMappingLine ToLine()
    {
        var from = From ?? [];
        string One() => from.Count == 1 ? from[0] : throw Refused($"{To}: name one field of the source's");
        InterfaceMappingChange change = Change switch
        {
            InterfaceMappingChangeKind.Copy => new InterfaceCopyChange(One()),
            InterfaceMappingChangeKind.Combine => new InterfaceCombineChange(from, Separator ?? " "),
            InterfaceMappingChangeKind.Split => new InterfaceSplitChange(One(), Separator, Part, Start, Length),
            InterfaceMappingChangeKind.DateTime => new InterfaceDateTimeChange(One(), Pattern ?? InterfaceDatePattern.Unspecified, TimeZoneId),
            InterfaceMappingChangeKind.Units => new InterfaceUnitsChange(One(), Conversion ?? InterfaceUnitConversion.Unspecified),
            InterfaceMappingChangeKind.CaseAndSpacing => new InterfaceCaseAndSpacingChange(One(), Case ?? InterfaceLetterCase.AsGiven,
                CollapseSpaces ?? false, RemovePunctuation ?? false),
            InterfaceMappingChangeKind.Constant => new InterfaceConstantChange(
                from.Count switch { 0 => null, 1 => from[0], _ => throw Refused($"{To}: a constant reads at most one of the source's fields") },
                Value ?? string.Empty),
            InterfaceMappingChangeKind.Crosswalk => new InterfaceCrosswalkChange(One()),
            _ => throw Refused($"{To}: choose a change from the list"),
        };
        return new InterfaceMappingLine(To?.Trim() ?? string.Empty, change);
    }

    public static InterfaceMappingLineDto Of(InterfaceMappingLine line) => line.Change switch
    {
        InterfaceCopyChange c => new(line.To, InterfaceMappingChangeKind.Copy, [c.From]),
        InterfaceCombineChange c => new(line.To, InterfaceMappingChangeKind.Combine, c.From, Separator: c.Separator),
        InterfaceSplitChange c => new(line.To, InterfaceMappingChangeKind.Split, [c.From], c.Separator, c.Part, c.Start, c.Length),
        InterfaceDateTimeChange c => new(line.To, InterfaceMappingChangeKind.DateTime, [c.From], Pattern: c.Pattern, TimeZoneId: c.TimeZoneId),
        InterfaceUnitsChange c => new(line.To, InterfaceMappingChangeKind.Units, [c.From], Conversion: c.Conversion),
        InterfaceCaseAndSpacingChange c => new(line.To, InterfaceMappingChangeKind.CaseAndSpacing, [c.From], Case: c.Case,
            CollapseSpaces: c.CollapseSpaces, RemovePunctuation: c.RemovePunctuation),
        InterfaceConstantChange c => new(line.To, InterfaceMappingChangeKind.Constant, c.From is null ? [] : [c.From], Value: c.Value),
        InterfaceCrosswalkChange c => new(line.To, InterfaceMappingChangeKind.Crosswalk, [c.From]),
        _ => throw new InvalidOperationException("A change outside the fixed list."),
    };

    /// <summary>The changes that can make <paramref name="field"/>, in the list's order, as <see cref="InterfaceMappingRunner.KindProblem"/> decides.</summary>
    public static IReadOnlyList<InterfaceMappingChangeKind> KindsFor(InterfaceMessageField field) =>
        OneOfEach.Where(c => InterfaceMappingRunner.KindProblem(field, c.Change) is null).Select(c => c.Kind).ToList();

    /// <summary>A change of each kind, for asking which fields it suits; what it reads does not matter.</summary>
    private static readonly IReadOnlyList<(InterfaceMappingChangeKind Kind, InterfaceMappingChange Change)> OneOfEach =
        new InterfaceMappingChange[]
        {
            new InterfaceCopyChange("a"),
            new InterfaceCombineChange(["a", "b"], " "),
            new InterfaceSplitChange("a", ",", 1, null, null),
            new InterfaceDateTimeChange("a", InterfaceDatePattern.Iso8601, null),
            new InterfaceUnitsChange("a", InterfaceUnitConversion.FeetAndInchesToInches),
            new InterfaceCaseAndSpacingChange("a", InterfaceLetterCase.Upper, false, false),
            new InterfaceConstantChange(null, "a"),
            new InterfaceCrosswalkChange("a"),
        }.Select(c => (Of(new InterfaceMappingLine("a", c)).Change, c)).ToList();

    private static DomainException Refused(string message) => new("interface.mapping.lines", message + ".");
}

/// <summary>One version of a connection's mapping, as the list shows it.</summary>
public sealed record InterfaceMappingSummaryDto(
    Guid Id,
    string MessageTypeKey,
    int MessageTypeVersion,
    string MessageTypeName,
    int Number,
    InterfaceMappingStatus Status,
    int? CopiedFromNumber,
    string LastEditedBy,
    DateTime LastEditedUtc,
    string? WentLiveBy,
    DateTime? WentLiveUtc,
    DateTime? EndedUtc,
    long Revision);

/// <summary>
/// One of our fields in a mapping's message type, as the field mapper shows it (PR 7). <paramref name="RequiredWith"/> is the key
/// of the field that needs this one. A code's list is named by <paramref name="CodeListKey"/>, its crosswalk's key;
/// <paramref name="Codes"/> holds a fixed list's codes (what a constant may be) and is empty for an agency's own list.
/// <paramref name="Changes"/> are the changes of the fixed list that can make it.
/// </summary>
public sealed record InterfaceMappingFieldDto(
    string Key,
    string Name,
    InterfaceFieldKind Kind,
    bool Required,
    string? RequiredWith,
    int MaxLength,
    int? Minimum,
    int? Maximum,
    string? CodeListKey,
    IReadOnlyList<InterfaceCodeDto> Codes,
    IReadOnlyList<InterfaceMappingChangeKind> Changes);

/// <summary>
/// One version with its lines. <paramref name="BeforeLive"/> lists, in plain words, what stands between a draft and going
/// live (empty for a version that is not a draft, or a draft ready to go). <paramref name="Fields"/> are our fields in its
/// message type (empty when this release no longer has the type). <paramref name="Sample"/> is the message type's stored sample
/// by size and count, null when none is stored: nothing of what it holds. <paramref name="RecentRefusal"/> says why the reader may not run
/// the version on the messages that came (<see cref="RunInterfaceMappingOnRecentQuery"/>), null when they may.
/// </summary>
public sealed record InterfaceMappingDto(
    InterfaceMappingSummaryDto Version,
    IReadOnlyList<InterfaceMappingLineDto> Lines,
    IReadOnlyList<string> BeforeLive,
    bool SecondPersonRequired,
    IReadOnlyList<InterfaceMappingFieldDto> Fields,
    InterfaceMappingSampleSummaryDto? Sample,
    string? RecentRefusal);

/// <summary>The versions of the connection's mappings, newest first in each message type.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceMappingsQuery(Guid ConnectionId) : IRequest<IReadOnlyList<InterfaceMappingSummaryDto>>;

/// <summary>One version of a connection's mapping, with its lines.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceMappingQuery(Guid ConnectionId, Guid MappingId) : IRequest<InterfaceMappingDto>;

/// <summary>
/// Starts a draft of the connection's mapping for one message type it receives: empty, or a copy of an earlier version
/// (<paramref name="CopyFromMappingId"/>; rolling back is a copy of an earlier version put live). Refused while a draft of the
/// type is open. Returns its id.
/// </summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record CreateInterfaceMappingDraftCommand(Guid ConnectionId, string MessageTypeKey, int MessageTypeVersion, Guid? CopyFromMappingId)
    : IRequest<Guid>;

/// <summary>Replaces a draft's lines. <paramref name="ExpectedRevision"/> is the revision the editor loaded; returns the new one.</summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record SaveInterfaceMappingDraftCommand(
    Guid ConnectionId,
    Guid MappingId,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<InterfaceMappingLineDto> Lines,
    long ExpectedRevision) : IRequest<long>;

/// <summary>
/// Puts a draft live (D35): the live version before it becomes an earlier one, and the sample of its message type is
/// deleted (D32). Refused while it is incomplete, and to its last editor when the agency requires a second person.
/// </summary>
/// <param name="AcceptanceGoesOn">
/// The person putting it live says that the connection's automatic acceptance goes on under the new matching (roadmap 1G.0 PR 23,
/// automatic acceptance, A16). Without it, a connection with a kind that is on stops accepting until someone starts it again: a
/// matching is where a field shifts, and a shifted field is a thousand clean-looking corrections. Where the agency requires a second
/// person, whoever puts a matching live is never its last editor, so this is said by a second person there too.
/// </param>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record PutInterfaceMappingLiveCommand(Guid ConnectionId, Guid MappingId, long ExpectedRevision, bool AcceptanceGoesOn = false)
    : IRequest<long>;

/// <summary>Gives a draft up; it is kept, discarded.</summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record DiscardInterfaceMappingDraftCommand(Guid ConnectionId, Guid MappingId, long ExpectedRevision) : IRequest<long>;

public sealed class CreateInterfaceMappingDraftValidator : AbstractValidator<CreateInterfaceMappingDraftCommand>
{
    public CreateInterfaceMappingDraftValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.MessageTypeKey).NotEmpty().WithMessage("Choose the message type to map.")
            .MaximumLength(InterfaceMessage.MessageTypeKeyMaxLength);
        RuleFor(x => x.MessageTypeVersion).GreaterThan(0);
        RuleFor(x => x.CopyFromMappingId).NotEqual(Guid.Empty);
    }
}

public sealed class SaveInterfaceMappingDraftValidator : AbstractValidator<SaveInterfaceMappingDraftCommand>
{
    public SaveInterfaceMappingDraftValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.MappingId).NotEmpty();
        RuleFor(x => x.Lines).NotNull()
            .Must(lines => lines is null || lines.Count <= InterfaceMapping.MaxLines)
            .WithMessage($"A mapping has at most {InterfaceMapping.MaxLines} lines.");
        RuleForEach(x => x.Lines).NotNull().WithMessage("A line is empty: remove it, or say what it makes.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.To).NotEmpty().WithMessage("Every line names a field of ours.")
                .MaximumLength(InterfaceMessageField.KeyMaxLength);
            line.RuleFor(l => l.Change).IsInEnum();
            line.RuleFor(l => l.From).Must(from => from is null || from.Count <= InterfaceMappingChange.CombineMaxFields)
                .WithMessage($"A line reads at most {InterfaceMappingChange.CombineMaxFields} of the source's fields.");
            line.RuleForEach(l => l.From).NotEmpty().MaximumLength(InterfaceMappingChange.FieldNameMaxLength);
            line.RuleFor(l => l.Value).MaximumLength(InterfaceMappingChange.ConstantMaxLength);
            line.RuleFor(l => l.Separator).MaximumLength(InterfaceMappingChange.SeparatorMaxLength);
            line.RuleFor(l => l.TimeZoneId).MaximumLength(InterfaceDateTimeChange.TimeZoneIdMaxLength);
        });
    }
}

public sealed class PutInterfaceMappingLiveValidator : AbstractValidator<PutInterfaceMappingLiveCommand>
{
    public PutInterfaceMappingLiveValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.MappingId).NotEmpty();
    }
}

public sealed class DiscardInterfaceMappingDraftValidator : AbstractValidator<DiscardInterfaceMappingDraftCommand>
{
    public DiscardInterfaceMappingDraftValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.MappingId).NotEmpty();
    }
}

/// <summary>What the mapping, crosswalk and sample handlers share.</summary>
internal static class InterfaceMappingRules
{
    internal const string NotFound = "Mapping not found.";

    /// <summary>
    /// The connection's connector, when it is mapped and available to the agency, and its message type
    /// <paramref name="key"/> version <paramref name="version"/>, which it must receive; otherwise a refusal.
    /// </summary>
    public static (IInterfaceConnector Connector, InterfaceMessageType Type) RequireMappedType(
        IInterfaceConnectorRegistry registry, InterfaceConnection connection, StateProfile state, string key, int version)
    {
        var connector = InterfaceConnectionRules.RequireConnector(registry, connection, state);
        if (!connector.Descriptor.Mapped)
            throw new DomainException("interface.mapping.not-mapped", "This connection's connector reads its messages as they are: it has no mapping.");
        var type = MappedTypes(connector).FirstOrDefault(t => t.Key == key && t.Version == version)
            ?? throw new DomainException("interface.mapping.message-type", "This connection's connector does not receive that message type.");
        return (connector, type);
    }

    /// <summary>The message types a mapped connector receives (each needs its own live mapping, D2).</summary>
    public static IReadOnlyList<InterfaceMessageType> MappedTypes(IInterfaceConnector connector) =>
        connector.Descriptor.Mapped
            ? connector.Descriptor.MessageTypes.Where(t => t.Direction == InterfaceDirection.Inbound).ToList()
            : [];

    /// <summary>The code lists a mapped connector's message types translate into: one crosswalk each.</summary>
    public static IReadOnlyList<InterfaceCodeList> CodeLists(IInterfaceConnector connector) =>
        MappedTypes(connector).SelectMany(t => t.Fields).Where(f => f.CodeList is not null).Select(f => f.CodeList!)
            .GroupBy(l => l.Key).Select(g => g.First()).ToList();

    /// <summary>
    /// The set-up steps a connection's mapping still needs (D2): for a mapped connector, a live mapping for each message type it
    /// receives. Empty for a connector that is not mapped.
    /// </summary>
    public static async Task<IReadOnlyList<string>> OutstandingStepsAsync(
        IApplicationDbContext db, IInterfaceConnector connector, InterfaceConnection connection, CancellationToken cancellationToken)
    {
        var types = MappedTypes(connector);
        if (types.Count == 0)
            return [];
        var live = await db.InterfaceMappings.AsNoTracking()
            .Where(m => m.ConnectionId == connection.Id && m.AgencyId == connection.AgencyId && m.Status == InterfaceMappingStatus.Live)
            .Select(m => new { m.MessageTypeKey, m.MessageTypeVersion })
            .ToListAsync(cancellationToken);
        return types
            .Where(t => !live.Any(l => l.MessageTypeKey == t.Key && l.MessageTypeVersion == t.Version))
            .Select(t => $"put a mapping live for {t.Name}")
            .ToList();
    }

    /// <summary>The agency's connection, tracked, not retired: the mapping, crosswalk and sample changes all touch it (two at once conflict).</summary>
    /// <param name="retiredToo">For an answer about records the connection brought, which are kept after it is retired (<see cref="CallTypeMark"/>).</param>
    public static async Task<InterfaceConnection> ConnectionForChangeAsync(
        IApplicationDbContext db, Guid agencyId, Guid connectionId, CancellationToken cancellationToken, bool retiredToo = false)
    {
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, connectionId, cancellationToken);
        if (connection.Status == InterfaceConnectionStatus.Retired && !retiredToo)
            throw new DomainException("interface.connection.retired", "This connection is retired: nothing about it changes again.");
        db.TouchConcurrencyToken(connection);
        return connection;
    }

    /// <summary>The connection's mapping version, or "Mapping not found." (another connection's or agency's is never found).</summary>
    public static async Task<InterfaceMapping> FindAsync(
        IApplicationDbContext db, Guid agencyId, Guid connectionId, Guid mappingId, CancellationToken cancellationToken)
        => await db.InterfaceMappings.FirstOrDefaultAsync(
               m => m.Id == mappingId && m.ConnectionId == connectionId && m.AgencyId == agencyId, cancellationToken)
           ?? throw new InvalidOperationException(NotFound);

    public static async Task<IReadOnlyList<InterfaceMappingSummaryDto>> SummariesAsync(
        IEnumerable<InterfaceMapping> mappings, IUserLookupService users, CancellationToken cancellationToken)
    {
        var list = mappings.ToList();
        var ids = list.Select(m => m.LastEditedByUserId).Concat(list.Where(m => m.WentLiveByUserId is not null).Select(m => m.WentLiveByUserId!.Value));
        var names = await users.GetDisplayNamesAsync(ids.Distinct(), cancellationToken);
        string Name(Guid id) => names.GetValueOrDefault(id) ?? "A former user";
        return list.Select(m => new InterfaceMappingSummaryDto(
                m.Id, m.MessageTypeKey, m.MessageTypeVersion,
                InterfaceMessageTypes.Find(m.MessageTypeKey, m.MessageTypeVersion)?.Name ?? m.MessageTypeKey,
                m.Number, m.Status, m.CopiedFromNumber, Name(m.LastEditedByUserId), m.LastEditedUtc,
                m.WentLiveByUserId is { } by ? Name(by) : null, m.WentLiveUtc, m.EndedUtc, m.Revision))
            .ToList();
    }
}

public sealed class GetInterfaceMappingsHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users)
    : IRequestHandler<GetInterfaceMappingsQuery, IReadOnlyList<InterfaceMappingSummaryDto>>
{
    public async Task<IReadOnlyList<InterfaceMappingSummaryDto>> Handle(GetInterfaceMappingsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var mappings = await db.InterfaceMappings.AsNoTracking()
            .Where(m => m.ConnectionId == request.ConnectionId && m.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        return await InterfaceMappingRules.SummariesAsync(
            mappings.OrderBy(m => m.MessageTypeKey, StringComparer.Ordinal).ThenBy(m => m.MessageTypeVersion).ThenByDescending(m => m.Number),
            users, cancellationToken);
    }
}

public sealed class GetInterfaceMappingHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users, IInterfaceConnectorRegistry registry, ICurrentUserContext currentUser)
    : IRequestHandler<GetInterfaceMappingQuery, InterfaceMappingDto>
{
    public async Task<InterfaceMappingDto> Handle(GetInterfaceMappingQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var mapping = await InterfaceMappingRules.FindAsync(db, agencyId, request.ConnectionId, request.MappingId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var summary = (await InterfaceMappingRules.SummariesAsync([mapping], users, cancellationToken))[0];
        var lines = mapping.Lines;

        var type = InterfaceMessageTypes.Find(mapping.MessageTypeKey, mapping.MessageTypeVersion);
        IReadOnlyList<string> beforeLive = [];
        if (mapping.Status == InterfaceMappingStatus.Draft)
        {
            var connector = InterfaceConnectionRules.Available(registry, connection.ConnectorKey, settings.State);
            beforeLive = connection.Status == InterfaceConnectionStatus.Retired ? ["the connection is retired"]
                : type is null || connector is null || !InterfaceMappingRules.MappedTypes(connector).Contains(type)
                    ? ["its connector no longer receives this message type"]
                    : InterfaceMappingRunner.Problems(type, lines, toGoLive: true);
        }
        // The size, the count and who uploaded it, never the content: opening that takes interface.content.
        var sample = await db.InterfaceMappingSamples.AsNoTracking()
            .FirstOrDefaultAsync(s => s.ConnectionId == connection.Id && s.AgencyId == agencyId
                                      && s.MessageTypeKey == mapping.MessageTypeKey && s.MessageTypeVersion == mapping.MessageTypeVersion, cancellationToken);
        return new InterfaceMappingDto(summary, lines.Select(InterfaceMappingLineDto.Of).ToList(), beforeLive,
            InterfaceConnectionRules.SecondPersonRequired(settings), type?.Fields.Select(FieldOf).ToList() ?? [],
            sample is null ? null : await InterfaceMappingSampleRules.SummaryAsync(sample, users, cancellationToken),
            type is null ? "This release no longer reads messages of this type."
                : !currentUser.HasPermission(Permissions.InterfaceConfigure) ? $"Trying a mapping on messages that came takes the permission {Permissions.InterfaceConfigure}."
                : RunInterfaceMappingOnRecentHandler.Refusal(currentUser, db.Access, type));
    }

    private static InterfaceMappingFieldDto FieldOf(InterfaceMessageField f) => new(
        f.Key, f.Name, f.Kind, f.Required, f.RequiredWith, f.MaxLength, f.Minimum, f.Maximum, f.CodeList?.Key,
        f.CodeList?.Codes.Select(c => new InterfaceCodeDto(c.Value, c.Label)).ToList() ?? [],
        InterfaceMappingLineDto.KindsFor(f));
}

public sealed class CreateInterfaceMappingDraftHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<CreateInterfaceMappingDraftCommand, Guid>
{
    public async Task<Guid> Handle(CreateInterfaceMappingDraftCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceMappingRules.ConnectionForChangeAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var (_, type) = InterfaceMappingRules.RequireMappedType(registry, connection, settings.State, request.MessageTypeKey.Trim(), request.MessageTypeVersion);

        var series = await db.InterfaceMappings.AsNoTracking()
            .Where(m => m.ConnectionId == connection.Id && m.AgencyId == agencyId && m.MessageTypeKey == type.Key && m.MessageTypeVersion == type.Version)
            .Select(m => new { m.Id, m.Number, m.Status, m.LinesJson })
            .ToListAsync(cancellationToken);
        if (series.Any(m => m.Status == InterfaceMappingStatus.Draft))
            throw new DomainException("interface.mapping.draft-open",
                "A draft of this mapping is already open. Put it live or discard it before starting another.");

        IReadOnlyList<InterfaceMappingLine> lines = [];
        int? copiedFrom = null;
        if (request.CopyFromMappingId is { } copyFrom)
        {
            var source = series.FirstOrDefault(m => m.Id == copyFrom) ?? throw new InvalidOperationException(InterfaceMappingRules.NotFound);
            var original = await db.InterfaceMappings.AsNoTracking().SingleAsync(m => m.Id == source.Id, cancellationToken);
            lines = original.Lines;
            copiedFrom = source.Number;
        }

        var draft = InterfaceMapping.Draft(tenant.GetJurisdictionId(), agencyId, connection.Id, type.Key, type.Version,
            series.Count == 0 ? 1 : series.Max(m => m.Number) + 1, lines, copiedFrom, tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        db.InterfaceMappings.Add(draft);
        await db.SaveChangesAsync(cancellationToken);
        return draft.Id;
    }
}

public sealed class SaveInterfaceMappingDraftHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<SaveInterfaceMappingDraftCommand, long>
{
    public async Task<long> Handle(SaveInterfaceMappingDraftCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceMappingRules.ConnectionForChangeAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var mapping = await InterfaceMappingRules.FindAsync(db, agencyId, request.ConnectionId, request.MappingId, cancellationToken);
        if (mapping.Revision != request.ExpectedRevision)
            throw new RecordVersionConflictException("mapping");
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var (_, type) = InterfaceMappingRules.RequireMappedType(registry, connection, settings.State, mapping.MessageTypeKey, mapping.MessageTypeVersion);

        var lines = request.Lines.Select(l => l.ToLine()).ToList();
        if (InterfaceMappingRunner.Problems(type, lines, toGoLive: false) is { Count: > 0 } problems)
            throw new DomainException("interface.mapping.lines", "The mapping cannot be saved: " + string.Join("; ", problems) + ".");
        mapping.SaveLines(lines, tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return mapping.Revision;
    }
}

public sealed class PutInterfaceMappingLiveHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<PutInterfaceMappingLiveCommand, long>
{
    public async Task<long> Handle(PutInterfaceMappingLiveCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceMappingRules.ConnectionForChangeAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var mapping = await InterfaceMappingRules.FindAsync(db, agencyId, request.ConnectionId, request.MappingId, cancellationToken);
        if (mapping.Revision != request.ExpectedRevision)
            throw new RecordVersionConflictException("mapping");
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var (_, type) = InterfaceMappingRules.RequireMappedType(registry, connection, settings.State, mapping.MessageTypeKey, mapping.MessageTypeVersion);
        if (mapping.Status == InterfaceMappingStatus.Draft
            && InterfaceMappingRunner.Problems(type, mapping.Lines, toGoLive: true) is { Count: > 0 } problems)
            throw new DomainException("interface.mapping.incomplete", "The mapping cannot go live yet: " + string.Join("; ", problems) + ".");

        var now = clock.GetUtcNow().UtcDateTime;
        var live = await db.InterfaceMappings
            .Where(m => m.ConnectionId == connection.Id && m.AgencyId == agencyId && m.MessageTypeKey == type.Key
                        && m.MessageTypeVersion == type.Version && m.Status == InterfaceMappingStatus.Live && m.Id != mapping.Id)
            .ToListAsync(cancellationToken);
        await CallTypeMark.EnsureMayPutLiveAsync(
            db, connection, type, live.SelectMany(m => m.Lines).ToList(), mapping.Lines, cancellationToken);
        mapping.PutLive(InterfaceConnectionRules.SecondPersonRequired(settings), tenant.GetUserId(), now);
        foreach (var before in live)
            before.Supersede(now);

        // D32: a mapping's sample is cleared when a mapping of its message type goes live.
        var samples = await db.InterfaceMappingSamples
            .Where(s => s.ConnectionId == connection.Id && s.AgencyId == agencyId && s.MessageTypeKey == type.Key && s.MessageTypeVersion == type.Version)
            .ToListAsync(cancellationToken);
        db.InterfaceMappingSamples.RemoveRange(samples);

        // A16: a new matching stops the connection's acceptance unless the person putting it live said that it goes on. In the save
        // that puts it live, so no message is read with the new matching and accepted before the stop. A kind on trial accepts nothing
        // and stops nothing.
        if (!request.AcceptanceGoesOn && !connection.AcceptanceIsStopped)
        {
            var rules = await db.InterfaceConnectionAcceptances
                .Where(r => r.ConnectionId == connection.Id && r.AgencyId == agencyId).ToListAsync(cancellationToken);
            // Only a kind that reads this message type: a matching of another type shifts no field its rule reads.
            if (rules.Exists(r => r.IsOn && InterfaceAcceptanceRegistry.Find(r.Kind) is { } kind && InterfaceAcceptanceRegistry.MessageTypeOf(kind) == type.Key))
                connection.StopAcceptance(
                    rules, InterfaceAcceptanceStopReasons.MappingChanged,
                    $"a new matching of {type.Name} was put live, and nobody said that acceptance goes on under it", now,
                    followedRequestOf: tenant.GetUserId());
        }

        await db.SaveChangesAsync(cancellationToken);
        return mapping.Revision;
    }
}

public sealed class DiscardInterfaceMappingDraftHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<DiscardInterfaceMappingDraftCommand, long>
{
    public async Task<long> Handle(DiscardInterfaceMappingDraftCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        await InterfaceMappingRules.ConnectionForChangeAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var mapping = await InterfaceMappingRules.FindAsync(db, agencyId, request.ConnectionId, request.MappingId, cancellationToken);
        if (mapping.Revision != request.ExpectedRevision)
            throw new RecordVersionConflictException("mapping");
        mapping.Discard(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return mapping.Revision;
    }
}
