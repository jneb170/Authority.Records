using System.Security.Cryptography;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Mapping;

// A mapping's sample and its preview (roadmap 1G.0 PR 4, D32; "Mapping and crosswalks"). A sample is a real export of the
// other system, so content: it is stored encrypted, cleared when a mapping of its type goes live or after 30 days, and
// opening it (its fields' example values, "suggest matches", the preview) takes interface.content as well as
// interface.configure. Every request here is administration, always recorded; the file itself is never in the audit row.

/// <summary>A stored sample, by size and count: nothing of what it holds.</summary>
public sealed record InterfaceMappingSampleSummaryDto(
    Guid Id, string MessageTypeKey, int MessageTypeVersion, int SizeBytes, int ItemCount, string UploadedBy, DateTime UploadedUtc, DateTime ExpiresUtc);

/// <summary>One of their fields in a sample, with up to three different values from it, each cut to 100 characters.</summary>
public sealed record InterfaceSampleFieldDto(string Name, IReadOnlyList<string> Examples);

/// <summary>A line "suggest matches" offers (D37): nothing is saved until the editor puts it in a draft.</summary>
public sealed record InterfaceMappingSuggestionDto(InterfaceMappingLineDto Line, string Why);

/// <summary>A sample opened: its fields with examples, and the lines "suggest matches" offers for the message type.</summary>
public sealed record InterfaceMappingSampleDto(
    InterfaceMappingSampleSummaryDto Sample, IReadOnlyList<InterfaceSampleFieldDto> Fields, IReadOnlyList<InterfaceMappingSuggestionDto> Suggestions);

/// <summary>
/// One of our fields in a previewed item, cut to <see cref="InterfaceMappingSampleRules.PreviewValueLength"/> characters.
/// <paramref name="Label"/> is our code's label for a code (an officer's name, not the id a crosswalk keeps); null for another
/// kind of field.
/// </summary>
public sealed record InterfacePreviewValueDto(string Field, string Name, string? Value, InterfaceValueState State, string? Label = null);

/// <summary>One previewed item: our fields as the mapping made them, what holds it, and whether a crosswalk answer skips it.</summary>
public sealed record InterfacePreviewItemDto(
    int Number,
    IReadOnlyList<InterfacePreviewValueDto> Values,
    IReadOnlyList<InterfaceMappingProblem> Problems,
    IReadOnlyList<InterfaceUnmatchedValue> Unmatched,
    bool Skipped);

/// <summary>
/// A mapping version run on the sample (PR 4's sample preview; the rules' dry run is PR 12a's): what the inbound worker would
/// do with a message holding these items, and up to <see cref="InterfaceMappingSampleRules.PreviewItems"/> items, those with a
/// problem taken first, in the sample's order.
/// <paramref name="Outcome"/> is <c>Held</c>, <c>Skipped</c> or <c>Mapped</c>. <paramref name="ItemsWithProblems"/> and
/// <paramref name="ItemsSkipped"/> count over the whole sample, and so does <paramref name="UnmatchedCodes"/> (PR 7): the different
/// values no crosswalk answers, the most met first, at most <see cref="InterfaceMappingSampleRules.PreviewUnmatched"/> of the
/// <paramref name="UnmatchedCodeCount"/> found.
/// </summary>
public sealed record InterfaceMappingPreviewDto(
    Guid MappingId, int Number, string Outcome, InterfaceHeldCause? HeldCause, string Reason, string Summary, int ItemCount,
    int ItemsWithProblems, int ItemsSkipped, int UnmatchedCodeCount, IReadOnlyList<InterfacePreviewUnmatchedDto> UnmatchedCodes,
    IReadOnlyList<InterfacePreviewItemDto> Items);

/// <summary>A value of theirs in the sample that a crosswalk has no answer for, and how many of the sample's items carry it.</summary>
public sealed record InterfacePreviewUnmatchedDto(string ListKey, string TheirValue, int Items);

/// <summary>
/// Stores a sample file for one message type the connection's mapped connector receives, replacing the one before. It must
/// be one the connector can read. Returns what was stored, by size and count.
/// </summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record UploadInterfaceMappingSampleCommand(
    Guid ConnectionId,
    string MessageTypeKey,
    int MessageTypeVersion,
    [property: AuditRedact(AuditMask.Omit)] byte[] Content) : IRequest<InterfaceMappingSampleSummaryDto>, IExemptFromDemoWriteSizeLimit
{
    /// <summary>The file by size only: never its content.</summary>
    public override string ToString() => $"Sample for {MessageTypeKey} v{MessageTypeVersion} ({Content?.Length ?? 0} bytes)";
}

/// <summary>
/// Opens the sample of one message type: its fields with examples, and "suggest matches". Null when none is stored. Needs
/// interface.content too, and unless the reader uploaded the sample, the message type's own permission for its content
/// (<see cref="InterfaceMessageType.ContentPermission"/>) and seeing juvenile records where it can tell of a child.
/// </summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record GetInterfaceMappingSampleQuery(Guid ConnectionId, string MessageTypeKey, int MessageTypeVersion) : IRequest<InterfaceMappingSampleDto?>;

/// <summary>Runs one version of the connection's mapping on the sample of its message type. Needs what opening the sample needs.</summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record PreviewInterfaceMappingQuery(Guid ConnectionId, Guid MappingId) : IRequest<InterfaceMappingPreviewDto>;

public sealed class UploadInterfaceMappingSampleValidator : AbstractValidator<UploadInterfaceMappingSampleCommand>
{
    public UploadInterfaceMappingSampleValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.MessageTypeKey).NotEmpty().MaximumLength(InterfaceMessage.MessageTypeKeyMaxLength);
        RuleFor(x => x.MessageTypeVersion).GreaterThan(0);
        RuleFor(x => x.Content).NotNull()
            .Must(c => c is { Length: > 0 }).WithMessage("The sample file is empty.")
            .Must(c => c is null || c.Length <= InterfaceFileLimits.Sample.MaxBytes)
            .WithMessage($"A sample is at most {InterfaceFileLimits.Sample.MaxBytes / 1024 / 1024} MB: a few items are enough to map.");
    }
}

public sealed class GetInterfaceMappingSampleValidator : AbstractValidator<GetInterfaceMappingSampleQuery>
{
    public GetInterfaceMappingSampleValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.MessageTypeKey).NotEmpty().MaximumLength(InterfaceMessage.MessageTypeKeyMaxLength);
        RuleFor(x => x.MessageTypeVersion).GreaterThan(0);
    }
}

/// <summary>What the sample handlers share.</summary>
internal static class InterfaceMappingSampleRules
{
    /// <summary>How many items a preview shows.</summary>
    public const int PreviewItems = 25;

    /// <summary>How many different values with no answer a preview lists: a sample can hold a thousand items.</summary>
    public const int PreviewUnmatched = 500;

    /// <summary>How many different values of one field a sample shows, and how long each may be.</summary>
    public const int Examples = 3, ExampleLength = 100;

    /// <summary>How much of one value a preview shows: a call's remarks can run to thousands of characters.</summary>
    public const int PreviewValueLength = 500;

    /// <summary>
    /// Opening a sample is opening content (D32): interface.content as well as interface.configure. <paramref name="doing"/>
    /// names the act in the refusal ("Opening a sample", "Answering a crosswalk").
    /// </summary>
    public static void RequireContent(ICurrentUserContext currentUser, string doing = "Opening a sample")
    {
        if (!currentUser.HasPermission(Permissions.InterfaceContent))
            throw new UnauthorizedAccessException(
                $"{doing} shows what another system sent, so it takes the permission to open what a message carries (interface.content).");
    }

    /// <summary>
    /// A sample holds what its message type's messages hold, so a type whose content takes a permission of its own (a call's
    /// caller and remarks, D11, D32) takes it here too, and one that can tell of a child takes seeing juvenile records: no
    /// crosswalk has been asked about a sample's calls. interface.content adds to a reader's own access and never replaces it.
    /// The person who uploaded the sample had the file, and may open what they uploaded.
    /// </summary>
    private static void RequireTypeContent(
        ICurrentUserContext currentUser, RecordAccess access, InterfaceMessageType type, InterfaceMappingSample sample, Guid userId)
    {
        if (userId != Guid.Empty && sample.UploadedByUserId == userId)
            return;
        var lacking = type.ContentPermission is { } permission && !currentUser.HasPermission(permission) ? permission
            : type.ContentMayTellOfAChild && !access.QualifiesForUnownedJuvenile ? Permissions.RestrictedJuvenile
            : null;
        if (lacking is not null)
            throw new UnauthorizedAccessException(
                $"This sample holds {type.Name} messages, which take the permission {lacking} to open unless you uploaded the sample yourself. "
                + "Upload a sample of your own, or ask someone who holds it.");
    }

    /// <summary>The connection's mapped receiver; a connector that is mapped and does not receive is refused.</summary>
    public static IInterfaceReceiver Receiver(IInterfaceConnector connector) =>
        connector as IInterfaceReceiver
        ?? throw new DomainException("interface.mapping.not-mapped", "This connection's connector does not read messages.");

    /// <summary>
    /// The sample, opened and read by its connector for <paramref name="currentUser"/>, or null when none is stored. The opened
    /// bytes are cleared after.
    /// </summary>
    public static async Task<(InterfaceMappingSample Sample, InterfaceReading Reading)?> ReadAsync(
        IApplicationDbContext db, IFieldProtector protector, ICurrentUserContext currentUser, Guid userId, IInterfaceReceiver receiver,
        InterfaceConnection connection, InterfaceMessageType type, CancellationToken cancellationToken)
    {
        var sample = await db.InterfaceMappingSamples.AsNoTracking()
            .FirstOrDefaultAsync(s => s.ConnectionId == connection.Id && s.AgencyId == connection.AgencyId
                                      && s.MessageTypeKey == type.Key && s.MessageTypeVersion == type.Version, cancellationToken);
        if (sample is null)
            return null;
        RequireTypeContent(currentUser, db.Access, type, sample, userId);
        var content = await protector.RevealAsync(sample.Protected, InterfaceMappingSample.ProtectionContext(sample.Id), cancellationToken);
        try
        {
            var reading = await receiver.ReadAsync(new InterfaceReceived(sample.Id, type, content),
                new InterfaceReadContext(connection.Id, connection.AgencyId, TestMode: true, Sample: true), cancellationToken);
            return (sample, reading);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }
    }

    public static async Task<InterfaceMappingSampleSummaryDto> SummaryAsync(InterfaceMappingSample s, IUserLookupService users, CancellationToken cancellationToken) =>
        new(s.Id, s.MessageTypeKey, s.MessageTypeVersion, s.SizeBytes, s.ItemCount,
            await users.GetDisplayNameAsync(s.UploadedByUserId, cancellationToken) ?? "A former user", s.UploadedUtc, s.ExpiresUtc);
}

public sealed class UploadInterfaceMappingSampleHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IFieldProtector protector,
    IUserLookupService users, TimeProvider clock)
    : IRequestHandler<UploadInterfaceMappingSampleCommand, InterfaceMappingSampleSummaryDto>
{
    public async Task<InterfaceMappingSampleSummaryDto> Handle(UploadInterfaceMappingSampleCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceMappingRules.ConnectionForChangeAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var (connector, type) = InterfaceMappingRules.RequireMappedType(
            registry, connection, settings.State, request.MessageTypeKey.Trim(), request.MessageTypeVersion);
        var receiver = InterfaceMappingSampleRules.Receiver(connector);

        // Read as the worker will read a message, so a sample the connector cannot read is refused now, not when mapped.
        var id = Guid.NewGuid();
        var reading = await receiver.ReadAsync(new InterfaceReceived(id, type, request.Content),
            new InterfaceReadContext(connection.Id, agencyId, TestMode: true, Sample: true), cancellationToken);
        if (!reading.Readable)
            throw new DomainException("interface.sample.unreadable", "The sample cannot be read: " + reading.UnreadableReason);

        var now = clock.GetUtcNow().UtcDateTime;
        var sample = InterfaceMappingSample.Create(id, tenant.GetJurisdictionId(), agencyId, connection.Id, type.Key, type.Version,
            await protector.ProtectAsync(request.Content, InterfaceMappingSample.ProtectionContext(id), cancellationToken),
            request.Content.Length, reading.Items.Count, tenant.GetUserId(), now);
        var before = await db.InterfaceMappingSamples
            .Where(s => s.ConnectionId == connection.Id && s.AgencyId == agencyId && s.MessageTypeKey == type.Key && s.MessageTypeVersion == type.Version)
            .ToListAsync(cancellationToken);
        db.InterfaceMappingSamples.RemoveRange(before);
        db.InterfaceMappingSamples.Add(sample);
        await db.SaveChangesAsync(cancellationToken);
        return await InterfaceMappingSampleRules.SummaryAsync(sample, users, cancellationToken);
    }
}

public sealed class GetInterfaceMappingSampleHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IInterfaceConnectorRegistry registry,
    IFieldProtector protector, IUserLookupService users)
    : IRequestHandler<GetInterfaceMappingSampleQuery, InterfaceMappingSampleDto?>
{
    public async Task<InterfaceMappingSampleDto?> Handle(GetInterfaceMappingSampleQuery request, CancellationToken cancellationToken)
    {
        InterfaceMappingSampleRules.RequireContent(currentUser);
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var (connector, type) = InterfaceMappingRules.RequireMappedType(
            registry, connection, settings.State, request.MessageTypeKey.Trim(), request.MessageTypeVersion);
        var read = await InterfaceMappingSampleRules.ReadAsync(
            db, protector, currentUser, tenant.GetUserId(), InterfaceMappingSampleRules.Receiver(connector), connection, type, cancellationToken);
        if (read is null)
            return null;
        var (sample, reading) = read.Value;

        // One pass over the items: each of their field names, in the order first met, with its first distinct examples.
        var examples = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var (name, value) in reading.Items.SelectMany(i => i.Fields))
        {
            if (!examples.TryGetValue(name, out var these))
            {
                examples[name] = these = [];
                order.Add(name);
            }
            if (these.Count < InterfaceMappingSampleRules.Examples && value?.Trim() is { Length: > 0 } trimmed
                && InterfaceMappingRunner.Shortened(trimmed, InterfaceMappingSampleRules.ExampleLength) is var example
                && !these.Contains(example, StringComparer.Ordinal))
                these.Add(example);
        }
        var fields = order.Select(name => new InterfaceSampleFieldDto(name, examples[name])).ToList();
        var suggestions = InterfaceMappingSuggestions.For(type, reading.Items)
            .Select(s => new InterfaceMappingSuggestionDto(InterfaceMappingLineDto.Of(new InterfaceMappingLine(s.To, s.Change)), s.Why))
            .ToList();
        return new InterfaceMappingSampleDto(await InterfaceMappingSampleRules.SummaryAsync(sample, users, cancellationToken), fields, suggestions);
    }
}

public sealed class PreviewInterfaceMappingHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IInterfaceConnectorRegistry registry,
    IFieldProtector protector, IUserDirectory directory)
    : IRequestHandler<PreviewInterfaceMappingQuery, InterfaceMappingPreviewDto>
{
    public async Task<InterfaceMappingPreviewDto> Handle(PreviewInterfaceMappingQuery request, CancellationToken cancellationToken)
    {
        InterfaceMappingSampleRules.RequireContent(currentUser);
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var mapping = await InterfaceMappingRules.FindAsync(db, agencyId, request.ConnectionId, request.MappingId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var (connector, type) = InterfaceMappingRules.RequireMappedType(
            registry, connection, settings.State, mapping.MessageTypeKey, mapping.MessageTypeVersion);
        var read = await InterfaceMappingSampleRules.ReadAsync(
                       db, protector, currentUser, tenant.GetUserId(), InterfaceMappingSampleRules.Receiver(connector), connection, type,
                       cancellationToken)
                   ?? throw new DomainException("interface.sample.none", "Upload a sample of this message type first.");
        var reading = read.Reading;
        if (!reading.Readable)
            throw new DomainException("interface.sample.unreadable", "The sample cannot be read: " + reading.UnreadableReason);

        var book = await InterfaceCrosswalkLoader.LoadAsync(db, connection, type, cancellationToken);
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var lines = mapping.Lines;
        type = await InterfaceAgencyCodes.FillAsync(type, lines.Select(l => l.To), db, directory, agencyId, cancellationToken);
        var items = reading.Items.Select(i => InterfaceMappingRunner.Run(type, lines, i, book, zone)).ToList();
        var verdict = InterfaceMappingRunner.Decide(type, items);
        // One row a value as the crosswalk matches it, whichever fields carry it: answered once, it is answered for them all.
        var unmatched = items.SelectMany((item, index) => item.Unmatched.Select(u => (Item: index, u.ListKey, u.TheirValue)))
            .GroupBy(u => (u.ListKey, Match: InterfaceCrosswalkEntry.MatchKeyOf(u.TheirValue)))
            .Select(g => new InterfacePreviewUnmatchedDto(g.Key.ListKey, g.First().TheirValue, g.Select(u => u.Item).Distinct().Count()))
            .OrderByDescending(u => u.Items).ThenBy(u => u.ListKey, StringComparer.Ordinal).ThenBy(u => u.TheirValue, StringComparer.Ordinal)
            .ToList();
        return new InterfaceMappingPreviewDto(
            mapping.Id, mapping.Number,
            verdict.HeldCause is not null ? "Held" : verdict.Skipped ? "Skipped" : "Mapped",
            verdict.HeldCause, verdict.Reason, verdict.Summary, items.Count,
            items.Count(i => i.Problems.Count > 0), items.Count(i => i.Skipped),
            unmatched.Count, unmatched.Take(InterfaceMappingSampleRules.PreviewUnmatched).ToList(),
            // Those with a problem are shown before the others are, wherever in the sample they stand; the list keeps its order.
            items.Select((item, index) => (Item: item, Number: index + 1))
                .OrderBy(i => i.Item.Problems.Count == 0).ThenBy(i => i.Number)
                .Take(InterfaceMappingSampleRules.PreviewItems).OrderBy(i => i.Number)
                .Select(i => new InterfacePreviewItemDto(
                    i.Number,
                    type.Fields.Select(f => PreviewOf(f, i.Item.Values[f.Key])).ToList(),
                    i.Item.Problems,
                    i.Item.Unmatched,
                    i.Item.Skipped)).ToList());
    }

    private static InterfacePreviewValueDto PreviewOf(InterfaceMessageField field, InterfaceMappedValue made) => new(
        field.Key, field.Name,
        made.Value is { } value ? InterfaceMappingRunner.Shortened(value, InterfaceMappingSampleRules.PreviewValueLength) : null,
        made.State,
        field.CodeList?.Codes.FirstOrDefault(c => c.Value == made.Value)?.Label);
}

/// <summary>Loads a connection's crosswalk answers for the code lists a message type uses.</summary>
public static class InterfaceCrosswalkLoader
{
    public static async Task<InterfaceCrosswalkBook> LoadAsync(
        IApplicationDbContext db, InterfaceConnection connection, InterfaceMessageType type, CancellationToken cancellationToken)
    {
        var lists = type.Fields.Where(f => f.CodeList is not null).Select(f => f.CodeList!.Key).Distinct().ToList();
        if (lists.Count == 0)
            return InterfaceCrosswalkBook.None;
        var entries = await db.InterfaceCrosswalkEntries.AsNoTracking()
            .Where(e => e.OwnerKind == InterfaceCrosswalkOwnerKind.Connection && e.ConnectionOrProjectId == connection.Id
                        && e.AgencyId == connection.AgencyId && lists.Contains(e.ListKey))
            .ToListAsync(cancellationToken);
        return new InterfaceCrosswalkBook(entries);
    }
}
