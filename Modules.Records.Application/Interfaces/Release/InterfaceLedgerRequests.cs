using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>One line of the ledger: a record that left through a connection, or was held back, and why. Nothing of what it says.</summary>
/// <param name="Party">To whom, as it was called then.</param>
/// <param name="RecordId">The record, when the reader may see it; otherwise null, and <paramref name="RecordNotShown"/> says so.</param>
/// <param name="Reasons">Why it was held back; empty for one that left.</param>
/// <param name="Changes">What was changed before it left, in plain words.</param>
/// <param name="Fields">The fields that left, by name; empty for one held back.</param>
/// <param name="ReleaseTable">The release table that decided, by state and version.</param>
/// <param name="SentBefore">For one held back: something about it went to this connection before, so the other system still has it.</param>
/// <param name="ContentKeptUntilUtc">
/// For a message about a record that is shown, told only to who holds <c>interface.content</c>: until when what it said is kept (<see cref="GetInterfaceSentContentQuery"/>).
/// Null when it is not kept, or not any more. An order that changed the record can have taken it early.
/// </param>
public sealed record InterfaceLedgerEntryDto(
    Guid Id,
    DateTime AtUtc,
    Guid ConnectionId,
    string ConnectionName,
    string Party,
    string? PartyOri,
    InterfaceDestinationKind DestinationKind,
    string DestinationKindLabel,
    string MessageType,
    InterfaceLedgerOutcome Outcome,
    string RecordType,
    Guid? RecordId,
    string? RecordNumber,
    bool RecordNotShown,
    IReadOnlyList<InterfaceReasonDto> Reasons,
    IReadOnlyList<string> Changes,
    IReadOnlyList<string> Fields,
    string? ReleaseTable,
    bool SentBefore,
    DateTime? ContentKeptUntilUtc) : IAuditSubjects
{
    /// <summary>
    /// For the audit row of what showed it: the record, when it is shown. Never one held back for a court order: beside the reason
    /// asked for, which the row keeps, it would tell the audit log's readers which records the register names (3.3, D21).
    /// </summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        RecordId is { } id && !Reasons.Any(r => r.Reason is InterfaceWithheldReason.HeldForCourtOrder or InterfaceWithheldReason.UnderNondisclosure)
            ? [AuditSubject.ById(RecordType, id)]
            : [];
}

/// <summary>One page of the ledger.</summary>
/// <param name="CourtOrdersLeftOut">
/// Some or all lines about court orders are not among them, because the reader does not both carry orders out and read the register:
/// one under nondisclosure is shown to who reads the register, one held for an order to who does both. True for such a reader whether
/// or not there are any, so that it tells them nothing. A record that is not among the lines may have been held back, but may as well wait, have
/// failed or be one no rule sends, and nothing tells such a reader which (PR 12b).
/// </param>
public sealed record InterfaceLedgerPageDto(
    IReadOnlyList<InterfaceLedgerEntryDto> Items, int TotalCount, int PageNumber, int PageSize, bool CourtOrdersLeftOut) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Items.SelectMany(i => i.GetAuditSubjects());
}

/// <summary>
/// What the interface engine sent to other systems and what it held back, the latest first (roadmap 1G.0, D33, D38). The filings and
/// the state crime reports are read from their own stores by the "what left" screen (PRs 14, 16 and 17).
/// </summary>
/// <param name="From">The first day, on the agency's calendar; null for the first there is.</param>
/// <param name="SentBefore">Only records held back after something about them went (D23): what somebody may have to tell the other system.</param>
[RequiresPermission(Permissions.InterfaceAudit)]
[Audited(AuditKind.List)]
public sealed record GetInterfaceLedgerPageQuery(
    Guid? ConnectionId = null,
    InterfaceLedgerOutcome? Outcome = null,
    InterfaceWithheldReason? Reason = null,
    DateOnly? From = null,
    DateOnly? To = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize,
    bool SentBefore = false) : IRequest<InterfaceLedgerPageDto>;

public sealed class GetInterfaceLedgerPageValidator : AbstractValidator<GetInterfaceLedgerPageQuery>
{
    public GetInterfaceLedgerPageValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Outcome).IsInEnum().When(x => x.Outcome is not null);
        RuleFor(x => x.Reason).IsInEnum().When(x => x.Reason is not null);
        RuleFor(x => x.From).Must(d => d is null || d.Value.Year is >= 1900 and <= 9000).WithMessage("Choose a date from 1900 on.");
        RuleFor(x => x.To).Must(d => d is null || d.Value.Year is >= 1900 and <= 9000).WithMessage("Choose a date from 1900 on.")
            .Must((x, to) => to is null || x.From is null || to >= x.From).WithMessage("The last day is before the first.");
    }
}

public sealed class GetInterfaceLedgerPageHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<GetInterfaceLedgerPageQuery, InterfaceLedgerPageDto>
{
    public async Task<InterfaceLedgerPageDto> Handle(GetInterfaceLedgerPageQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var access = db.Access;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var connections = await InterfaceMessageReading.ConnectionsAsync(db, agencyId, cancellationToken);

        var entries = InterfaceLedgerReading.ShownTo(access, db.InterfaceLedgerEntries.AsNoTracking().Where(e => e.AgencyId == agencyId));
        if (request.ConnectionId is { } connectionId)
            entries = entries.Where(e => e.ConnectionId == connectionId);
        if (request.Outcome is { } outcome)
            entries = entries.Where(e => e.Outcome == outcome);
        if (request.Reason is { } reason)
        {
            // Whole names between commas, so no reason is found in another's.
            var named = $",{reason},";
            entries = entries.Where(e => e.ReasonNames != null && ("," + e.ReasonNames + ",").Contains(named));
            // A sealed record's line tells no other reason, so no other finds it.
            if (reason != InterfaceWithheldReason.SealedByOrder)
                entries = entries.Where(e => !e.ReasonNames!.Contains(InterfaceLedgerReading.Sealed));
        }
        if (request.SentBefore)
            entries = entries.Where(e => e.SentBefore);
        if (request.From is { } from)
        {
            var start = AgencyTimeZone.DayStartUtc(from, zone);
            entries = entries.Where(e => e.AtUtc >= start);
        }
        if (request.To is { } to)
        {
            var end = AgencyTimeZone.DayStartUtc(to.AddDays(1), zone);
            entries = entries.Where(e => e.AtUtc < end);
        }

        var (rows, total, page) = await entries.OrderByDescending(e => e.AtUtc).ThenByDescending(e => e.Id)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        var arrestIds = rows.Where(r => r.RecordType == RestrictableRecordTypes.Arrest).Select(r => r.RecordId).Distinct().ToList();
        // A voided one's number too, for who may see those: a line of a cancel message is always about one (PR 13b).
        var numbers = await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().WhereVisibleTo(access).Where(a => arrestIds.Contains(a.Id))
            .Select(a => new { a.Id, a.ArrestNum }).ToDictionaryAsync(a => a.Id, a => a.ArrestNum, cancellationToken);
        var messageIds = currentUser.HasPermission(Permissions.InterfaceContent)
            ? rows.Where(r => r.MessageId is not null).Select(r => r.MessageId!.Value).Distinct().ToList()
            : [];
        var keptFor = InterfaceSettings.From(settings).ContentDays;
        var kept = await db.InterfaceSentContents.AsNoTracking().Where(c => messageIds.Contains(c.MessageId))
            .Select(c => new { c.MessageId, c.HandedOverUtc }).ToDictionaryAsync(c => c.MessageId, c => c.HandedOverUtc.AddDays(keptFor), cancellationToken);
        return new InterfaceLedgerPageDto(
            rows.Select(r => Item(r, connections.GetValueOrDefault(r.ConnectionId)?.Name ?? string.Empty, numbers.GetValueOrDefault(r.RecordId),
                r.MessageId is { } id && kept.TryGetValue(id, out var until) ? until : null)).ToList(),
            total, page, request.PageSize, InterfaceReleaseReading.LeavesOutCourtOrders(access));
    }

    private static InterfaceLedgerEntryDto Item(InterfaceLedgerEntry entry, string connectionName, string? number, DateTime? contentKeptUntil)
    {
        var type = InterfaceMessageTypes.Find(entry.MessageTypeKey, entry.MessageTypeVersion);
        // A sealed record's line says that it is sealed, and nothing else of it: not that it is about a child, and never its number.
        var isSealed = entry.Reasons.Contains(InterfaceWithheldReason.SealedByOrder);
        var shown = number is not null && !isSealed;
        return new InterfaceLedgerEntryDto(
            entry.Id, entry.AtUtc, entry.ConnectionId, connectionName, entry.Party, entry.PartyOri, entry.DestinationKind,
            InterfaceKindLabels.Of(entry.DestinationKind), type?.Name ?? entry.MessageTypeKey, entry.Outcome, entry.RecordType,
            shown ? entry.RecordId : null, shown ? number : null, !shown,
            InterfaceReleaseReading.Reasons(isSealed ? [InterfaceWithheldReason.SealedByOrder] : entry.Reasons),
            entry.Changes.Select(InterfaceKindLabels.Of).ToList(),
            entry.Fields.Select(f => type?.Field(f)?.Name ?? f).ToList(), entry.ReleaseTable, entry.SentBefore, shown ? contentKeptUntil : null);
    }
}

/// <summary>Which lines of the ledger a reader is shown: the ledger itself, and what a line's message said (PR 12b).</summary>
internal static class InterfaceLedgerReading
{
    private const string Held = nameof(InterfaceWithheldReason.HeldForCourtOrder), Nondisclosure = nameof(InterfaceWithheldReason.UnderNondisclosure);

    /// <summary>A reason by its name, as the entry holds it.</summary>
    public const string Sealed = nameof(InterfaceWithheldReason.SealedByOrder);

    /// <summary>
    /// The entries <paramref name="access"/> may be shown (D23, D33). One held back as sealed is shown to every reader of the ledger,
    /// with no number: that a sealed record was not sent is what the ledger is for. Any other line about a record that is sealed or
    /// held for an order now is for who may open such a record, and any line about one that is marked as under nondisclosure is for who may see such
    /// a record. One about an order of nondisclosure is a reader's of the register, and one held back
    /// for an order a custodian's who reads it: the line does not say whether the arrest carried the order's mark or only the register
    /// named it (<see cref="InterfaceReleaseReading.LeavesOutCourtOrders"/>). The dry run, which knows, tells of the mark. Nor is a line shown
    /// that would repeat the last one such a reader was shown, which would tell of the one between. A sealed record's line that says something
    /// left before is the custodian's alone (D23).
    /// </summary>
    public static IQueryable<InterfaceLedgerEntry> ShownTo(RecordAccess access, IQueryable<InterfaceLedgerEntry> entries)
    {
        if (!access.CanReadCourtOrders)
            entries = entries.Where(e => (e.ReasonNames == null || !e.ReasonNames.Contains(Nondisclosure)) && !e.RepeatsWithoutOrders);
        else if (InterfaceReleaseReading.LeavesOutCourtOrders(access) || access.SealedRecordsHidden)
            entries = entries.Where(e => !e.RepeatsWithoutHeld);
        if (InterfaceReleaseReading.LeavesOutCourtOrders(access))
            entries = entries.Where(e => e.ReasonNames == null || !e.ReasonNames.Contains(Held));
        var hidden = RecordRestrictions.None;
        if (access.SealedRecordsHidden)
        {
            // Whatever the record carries now: a seal that was lifted is told of no more than one that stands.
            entries = entries.Where(e => !e.SentBefore || e.ReasonNames == null || !e.ReasonNames.Contains(Sealed));
            hidden |= RecordRestrictions.Sealed;
        }
        if (!InterfaceReleaseReading.CarriesOutOrders(access))
            hidden |= RecordRestrictions.HeldForCourtOrder;
        if (InterfaceReleaseReading.HidesNondisclosed(access))
            hidden |= RecordRestrictions.Nondisclosed;
        if (hidden == RecordRestrictions.None || access.RestrictedRecords is not { } restricted)
            return entries;
        var ordered = (int)hidden;
        return entries.Where(e => (e.ReasonNames != null && e.ReasonNames.Contains(Sealed))
                                  || !restricted.Any(r => r.RecordId == e.RecordId && (r.Restrictions & ordered) != 0));
    }
}
