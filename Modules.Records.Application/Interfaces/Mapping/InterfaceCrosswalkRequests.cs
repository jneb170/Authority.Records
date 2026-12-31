using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Mapping;

// A connection's crosswalks and its unmatched list (roadmap 1G.0 PR 4, D9; "Mapping and crosswalks"). One store with an owner
// (here a connection; a legacy import project when 3.2 is built). Reading takes interface.read (a value no one has answered
// only with interface.content as well); answering takes interface.configure and interface.content. Both are audited as
// administration, so always recorded; the value answered is left out of the audit row.

/// <summary>One of our codes a crosswalk can map to.</summary>
public sealed record InterfaceCodeDto(string Value, string Label);

/// <summary>
/// One value of theirs and its answer. <paramref name="OurLabel"/> is our code's label for a <c>MapTo</c> answer. A value with
/// no answer yet came from a message and was answered by nobody, so it is shown only to a holder of <c>interface.content</c>
/// (D32): for anyone else <paramref name="TheirValue"/> is null and <paramref name="ValueHidden"/> true.
/// </summary>
public sealed record InterfaceCrosswalkEntryDto(
    Guid Id,
    string? TheirValue,
    bool ValueHidden,
    InterfaceCrosswalkDisposition Disposition,
    string? OurValue,
    string? OurLabel,
    int TimesHeld,
    DateTime? FirstHeldUtc,
    DateTime? LastHeldUtc,
    string? AnsweredBy,
    DateTime? AnsweredUtc,
    long Revision);

/// <summary>
/// One crosswalk of the connection: the code list of ours it maps into, the answers a connection may give, and its values. An
/// agency's own list (its users, its units) offers those active today; an answer naming one no longer active keeps its label.
/// <paramref name="Unmatched"/> counts the values with no answer yet, which hold the messages that carry them.
/// </summary>
public sealed record InterfaceCrosswalkDto(
    string ListKey,
    string Name,
    IReadOnlyList<InterfaceCodeDto> OurCodes,
    IReadOnlyList<InterfaceCrosswalkDisposition> Answers,
    int Unmatched,
    IReadOnlyList<InterfaceCrosswalkEntryDto> Entries);

/// <summary>
/// The connection's crosswalks, one per code list its mapped message types use. With <paramref name="UnmatchedOnly"/>, only
/// the values with no answer yet: the unmatched list. Audited as administration, so always recorded: for a holder of
/// interface.content it shows values that came from messages (D32), which a reference read would leave unrecorded.
/// </summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Admin)]
public sealed record GetInterfaceCrosswalksQuery(Guid ConnectionId, bool UnmatchedOnly = false) : IRequest<IReadOnlyList<InterfaceCrosswalkDto>>;

/// <summary>
/// Answers one value of theirs in one of the connection's crosswalks (D9): map to one of our codes, unknown, not recorded,
/// skip the message, or back to no answer. A value not met yet is added answered. <paramref name="ExpectedRevision"/> is the
/// revision the editor loaded, null for a value it adds; returns the new revision. Takes interface.content as well: the
/// values with no answer are shown only to its holders, and an answer (or the conflict a guess meets) would tell anyone
/// else which values a message carried.
/// </summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record SetInterfaceCrosswalkEntryCommand(
    Guid ConnectionId,
    string ListKey,
    [property: AuditRedact(AuditMask.Omit)] string TheirValue,
    InterfaceCrosswalkDisposition Disposition,
    string? OurValue,
    long? ExpectedRevision) : IRequest<long>;

public sealed class SetInterfaceCrosswalkEntryValidator : AbstractValidator<SetInterfaceCrosswalkEntryCommand>
{
    public SetInterfaceCrosswalkEntryValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.ListKey).NotEmpty().MaximumLength(InterfaceCrosswalkEntry.ListKeyMaxLength);
        RuleFor(x => x.TheirValue)
            .Must(v => InterfaceCrosswalkEntry.MatchKeyOf(v) is not null)
            .WithMessage($"Their value is 1 to {InterfaceCrosswalkEntry.TheirValueMaxLength} characters, none of them a control character.");
        RuleFor(x => x.Disposition).IsInEnum();
        RuleFor(x => x.OurValue).MaximumLength(InterfaceCrosswalkEntry.OurValueMaxLength);
    }
}

public sealed class GetInterfaceCrosswalksHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IInterfaceConnectorRegistry registry,
    IUserLookupService users, IUserDirectory directory)
    : IRequestHandler<GetInterfaceCrosswalksQuery, IReadOnlyList<InterfaceCrosswalkDto>>
{
    public async Task<IReadOnlyList<InterfaceCrosswalkDto>> Handle(GetInterfaceCrosswalksQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var lists = registry.Find(connection.ConnectorKey) is { } connector ? InterfaceMappingRules.CodeLists(connector) : [];
        Guid? emailsIn = currentUser.HasPermission(Permissions.AdminUsers) ? tenant.GetJurisdictionId() : null;
        var offered = (await InterfaceAgencyCodes.FillAsync(lists, db, directory, agencyId, currentOnly: true, cancellationToken, emailsIn))
            .ToDictionary(l => l.Key, StringComparer.Ordinal);
        lists = await InterfaceAgencyCodes.FillAsync(lists, db, directory, agencyId, currentOnly: false, cancellationToken, emailsIn);
        var entries = await db.InterfaceCrosswalkEntries.AsNoTracking()
            .Where(e => e.OwnerKind == InterfaceCrosswalkOwnerKind.Connection && e.ConnectionOrProjectId == connection.Id && e.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        var names = await users.GetDisplayNamesAsync(
            entries.Where(e => e.AnsweredByUserId is not null).Select(e => e.AnsweredByUserId!.Value).Distinct(), cancellationToken);
        var answers = InterfaceCrosswalkDispositions.For(InterfaceCrosswalkOwnerKind.Connection);
        var mayOpenContent = currentUser.HasPermission(Permissions.InterfaceContent);

        return lists.Select(list =>
        {
            var mine = entries.Where(e => e.ListKey == list.Key).ToList();
            return new InterfaceCrosswalkDto(
                list.Key,
                list.Name,
                offered[list.Key].Codes.Select(c => new InterfaceCodeDto(c.Value, c.Label)).ToList(),
                answers,
                mine.Count(e => e.Disposition == InterfaceCrosswalkDisposition.NoneYet),
                mine.Where(e => !request.UnmatchedOnly || e.Disposition == InterfaceCrosswalkDisposition.NoneYet)
                    .OrderBy(e => e.Disposition != InterfaceCrosswalkDisposition.NoneYet)
                    .ThenBy(e => e.MatchKey, StringComparer.Ordinal)
                    .Select(e => Entry(e, list))
                    .ToList());
        }).ToList();

        InterfaceCrosswalkEntryDto Entry(InterfaceCrosswalkEntry e, InterfaceCodeList list)
        {
            var hidden = e.Disposition == InterfaceCrosswalkDisposition.NoneYet && !mayOpenContent;
            return new InterfaceCrosswalkEntryDto(e.Id, hidden ? null : e.TheirValue, hidden, e.Disposition, e.OurValue,
                list.Codes.FirstOrDefault(c => c.Value == e.OurValue)?.Label, e.TimesHeld, e.FirstHeldUtc, e.LastHeldUtc,
                e.AnsweredByUserId is { } by ? names.GetValueOrDefault(by) ?? "A former user" : null, e.AnsweredUtc, e.Revision);
        }
    }
}

public sealed class SetInterfaceCrosswalkEntryHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IInterfaceConnectorRegistry registry,
    IUserDirectory directory, TimeProvider clock)
    : IRequestHandler<SetInterfaceCrosswalkEntryCommand, long>
{
    public async Task<long> Handle(SetInterfaceCrosswalkEntryCommand request, CancellationToken cancellationToken)
    {
        InterfaceMappingSampleRules.RequireContent(currentUser, "Answering a crosswalk");
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        // Who sees a call follows its type's answer for as long as the call is kept, so also once its connection is retired.
        var connection = await InterfaceMappingRules.ConnectionForChangeAsync(
            db, agencyId, request.ConnectionId, cancellationToken, retiredToo: request.ListKey == CallForServiceMessage.TypeListKey);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var connector = InterfaceConnectionRules.RequireConnector(registry, connection, settings.State);
        var list = InterfaceMappingRules.CodeLists(connector).FirstOrDefault(l => l.Key == request.ListKey)
            ?? throw new DomainException("interface.crosswalk.list", "This connection has no crosswalk for that list.");

        list = (await InterfaceAgencyCodes.FillAsync([list], db, directory, agencyId, currentOnly: true, cancellationToken))[0];

        string? ours = null;
        if (request.Disposition == InterfaceCrosswalkDisposition.MapTo)
            ours = list.Ours(request.OurValue)
                ?? throw new DomainException("interface.crosswalk.our-value", $"Choose one of our codes in {list.Name}.");

        var match = InterfaceCrosswalkEntry.MatchKeyOf(request.TheirValue)!;
        var entry = await db.InterfaceCrosswalkEntries.FirstOrDefaultAsync(
            e => e.OwnerKind == InterfaceCrosswalkOwnerKind.Connection && e.ConnectionOrProjectId == connection.Id && e.AgencyId == agencyId
                 && e.ListKey == list.Key && e.MatchKey == match, cancellationToken);
        await CallTypeMark.EnsureMayAnswerAsync(db, connection, list.Key, match, entry, request.Disposition, ours, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        if (entry is null)
        {
            if (request.ExpectedRevision is not null)
                throw new RecordVersionConflictException("crosswalk entry");
            entry = InterfaceCrosswalkEntry.Answered(tenant.GetJurisdictionId(), agencyId, InterfaceCrosswalkOwnerKind.Connection, connection.Id,
                list.Key, request.TheirValue, request.Disposition, ours, tenant.GetUserId(), now);
            db.InterfaceCrosswalkEntries.Add(entry);
        }
        else
        {
            // Null is a value the editor added: one already here (the worker met it meanwhile) is a conflict to read again.
            if (request.ExpectedRevision != entry.Revision)
                throw new RecordVersionConflictException("crosswalk entry");
            entry.Answer(request.Disposition, ours, tenant.GetUserId(), now);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && request.ExpectedRevision is null)
        {
            // The inbound worker listed the value at the same moment: a conflict to read again, not a fault.
            if (await TakenMeanwhileAsync(connection.Id, agencyId, list.Key, match, entry.Id, cancellationToken))
                throw new RecordVersionConflictException("crosswalk entry");
            throw;
        }
        return entry.Revision;
    }

    private async Task<bool> TakenMeanwhileAsync(Guid connectionId, Guid agencyId, string listKey, string match, Guid mine, CancellationToken cancellationToken)
    {
        db.DetachAllTracked();
        return await db.InterfaceCrosswalkEntries.AsNoTracking().AnyAsync(
            e => e.OwnerKind == InterfaceCrosswalkOwnerKind.Connection && e.ConnectionOrProjectId == connectionId && e.AgencyId == agencyId
                 && e.ListKey == listKey && e.MatchKey == match && e.Id != mine, cancellationToken);
    }
}
