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

/// <summary>
/// One line of the ledger: a record that left through a connection, or was held back, and why; or a monthly report to the state
/// (<paramref name="StateReport"/>). Nothing of what it says.
/// </summary>
/// <param name="ConnectionId">The connection it went through; null for a monthly report to the state, which a person sends.</param>
/// <param name="Party">To whom, as it was called then.</param>
/// <param name="RecordId">The record, when the reader may see it; otherwise null, and <paramref name="RecordNotShown"/> says so.</param>
/// <param name="RecordVoided">The record is shown and was voided, so it has no page to open.</param>
/// <param name="Reasons">Why it was held back; empty for one that left.</param>
/// <param name="Changes">What was changed before it left, in plain words.</param>
/// <param name="Fields">The fields that left, by name; empty for one held back.</param>
/// <param name="ReleaseTable">The release table that decided, by state and version.</param>
/// <param name="SentBefore">For one held back: something about it went to this connection before, so the other system still has it.</param>
/// <param name="ContentKeptUntilUtc">
/// For a message about a record that is shown, told only to who holds <c>interface.content</c>: until when what it said is kept (<see cref="GetInterfaceSentContentQuery"/>).
/// Null when it is not kept, or not any more. An order that changed the record can have taken it early.
/// </param>
/// <param name="StateReport">What it says of a monthly report to the state, which names no record; null for a record.</param>
public sealed record InterfaceLedgerEntryDto(
    Guid Id,
    DateTime AtUtc,
    Guid? ConnectionId,
    string? ConnectionName,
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
    bool RecordVoided,
    IReadOnlyList<InterfaceReasonDto> Reasons,
    IReadOnlyList<string> Changes,
    IReadOnlyList<string> Fields,
    string? ReleaseTable,
    bool SentBefore,
    DateTime? ContentKeptUntilUtc,
    InterfaceLedgerStateReportDto? StateReport = null) : IAuditSubjects
{
    /// <summary>
    /// For the audit row of what showed it: the submission, as the list of submissions names it; or the record, when it is shown. Never one held back for a court order: beside the reason
    /// asked for, which the row keeps, it would tell the audit log's readers which records the register names (3.3, D21).
    /// </summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        StateReport is not null ? [AuditSubject.ById(AuditSubjects.NibrsSubmission, Id)]
        : RecordId is { } id && !Reasons.Any(r => r.Reason is InterfaceWithheldReason.HeldForCourtOrder or InterfaceWithheldReason.UnderNondisclosure)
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
/// <param name="TellsOfCourtOrders">
/// The reader reads the register, so a line, and a print of these, can name a record with a court order as the reason. It is not the opposite of
/// <paramref name="CourtOrdersLeftOut"/>: who reads the register and carries no order out is told of some and not of others.
/// </param>
public sealed record InterfaceLedgerPageDto(
    IReadOnlyList<InterfaceLedgerEntryDto> Items, int TotalCount, int PageNumber, int PageSize, bool CourtOrdersLeftOut, bool TellsOfCourtOrders) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Items.SelectMany(i => i.GetAuditSubjects());
}

/// <summary>Which store a line of the ledger is read from: each keeps its own, and nothing is copied from one into another (D38).</summary>
public enum InterfaceLedgerSource
{
    /// <summary>What went through a connection, or was held back from one.</summary>
    Connections = 0,

    /// <summary>The monthly reports to the state (NIBRS submissions), which a person sends.</summary>
    StateReports,
}

/// <summary>Which lines of the ledger are asked for: by the page, and by its print.</summary>
public interface IInterfaceLedgerFilter
{
    /// <summary>One store only; null for all.</summary>
    InterfaceLedgerSource? Source { get; }

    Guid? ConnectionId { get; }
    InterfaceLedgerOutcome? Outcome { get; }
    InterfaceWithheldReason? Reason { get; }

    /// <summary>The first day, on the agency's calendar; null for the first there is.</summary>
    DateOnly? From { get; }

    DateOnly? To { get; }

    /// <summary>Only records held back after something about them went (D23): what somebody may have to tell the other system.</summary>
    bool SentBefore { get; }
}

/// <summary>
/// What the interface engine sent to other systems and what it held back, and the monthly reports to the state, the latest first (roadmap 1G.0, D33, D38).
/// The reports are read from their own store (PR 16), as the filings will be (PR 17).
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
    bool SentBefore = false,
    InterfaceLedgerSource? Source = null) : IRequest<InterfaceLedgerPageDto>, IInterfaceLedgerFilter;

public sealed class GetInterfaceLedgerPageValidator : AbstractValidator<GetInterfaceLedgerPageQuery>
{
    public GetInterfaceLedgerPageValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        this.AddLedgerFilterRules();
    }
}

internal static class InterfaceLedgerFilterRules
{
    public static void AddLedgerFilterRules<T>(this AbstractValidator<T> validator) where T : IInterfaceLedgerFilter
    {
        validator.RuleFor(x => x.Source).IsInEnum().When(x => x.Source is not null);
        validator.RuleFor(x => x.Outcome).IsInEnum().When(x => x.Outcome is not null);
        validator.RuleFor(x => x.Reason).IsInEnum().When(x => x.Reason is not null);
        validator.RuleFor(x => x.From).Must(d => d is null || d.Value.Year is >= 1900 and <= 9000).WithMessage("Choose a date from 1900 on.");
        validator.RuleFor(x => x.To).Must(d => d is null || d.Value.Year is >= 1900 and <= 9000).WithMessage("Choose a date from 1900 on.")
            .Must((x, to) => to is null || x.From is null || to >= x.From).WithMessage("The last day is before the first.");
    }
}

public sealed class GetInterfaceLedgerPageHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<GetInterfaceLedgerPageQuery, InterfaceLedgerPageDto>
{
    public async Task<InterfaceLedgerPageDto> Handle(GetInterfaceLedgerPageQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var (keys, total, page) = await InterfaceLedgerReading.Asked(db, agencyId, settings, request)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new InterfaceLedgerPageDto(
            await InterfaceLedgerReading.LinesAsync(db, currentUser, agencyId, settings, keys, cancellationToken),
            total, page, request.PageSize, InterfaceReleaseReading.LeavesOutCourtOrders(db.Access), db.Access.CanReadCourtOrders);
    }
}

/// <summary>A line of the ledger by where it is kept, so that lines of more than one store stand, and are paged, in one order of time.</summary>
internal sealed class InterfaceLedgerKey
{
    public Guid Id { get; init; }
    public DateTime AtUtc { get; init; }
    public bool OfStateReport { get; init; }
}

/// <summary>Which lines of the ledger a reader is shown, and as what: the ledger itself, its print (PR 14b), and what a line's message said (PR 12b).</summary>
internal static class InterfaceLedgerReading
{
    private const string Held = nameof(InterfaceWithheldReason.HeldForCourtOrder), Nondisclosure = nameof(InterfaceWithheldReason.UnderNondisclosure);

    /// <summary>A reason by its name, as the entry holds it.</summary>
    public const string Sealed = nameof(InterfaceWithheldReason.SealedByOrder);

    /// <summary>The lines the reader may be shown of those asked for, the latest first.</summary>
    public static IQueryable<InterfaceLedgerKey> Asked(IApplicationDbContext db, Guid agencyId, AgencySettings settings, IInterfaceLedgerFilter filter)
    {
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var entries = EntriesAsked(db, agencyId, zone, filter).Select(e => new InterfaceLedgerKey { Id = e.Id, AtUtc = e.AtUtc, OfStateReport = false });
        var stateReports = StateReportReading.Asked(db, agencyId, zone, filter);
        var asked = filter.Source != InterfaceLedgerSource.StateReports
            ? stateReports is null ? entries : entries.Concat(stateReports)
            : stateReports ?? entries.Where(_ => false);
        return asked.OrderByDescending(k => k.AtUtc).ThenByDescending(k => k.Id);
    }

    private static IQueryable<InterfaceLedgerEntry> EntriesAsked(IApplicationDbContext db, Guid agencyId, TimeZoneInfo zone, IInterfaceLedgerFilter filter)
    {
        var entries = ShownTo(db.Access, db.InterfaceLedgerEntries.AsNoTracking().Where(e => e.AgencyId == agencyId));
        if (filter.ConnectionId is { } connectionId)
            entries = entries.Where(e => e.ConnectionId == connectionId);
        if (filter.Outcome is { } outcome)
            entries = entries.Where(e => e.Outcome == outcome);
        if (filter.Reason is { } reason)
        {
            // Whole names between commas, so no reason is found in another's.
            var named = $",{reason},";
            entries = entries.Where(e => e.ReasonNames != null && ("," + e.ReasonNames + ",").Contains(named));
            // A sealed record's line tells no other reason, so no other finds it.
            if (reason != InterfaceWithheldReason.SealedByOrder)
                entries = entries.Where(e => !e.ReasonNames!.Contains(Sealed));
        }
        if (filter.SentBefore)
            entries = entries.Where(e => e.SentBefore);
        if (filter.From is { } from)
        {
            var start = AgencyTimeZone.DayStartUtc(from, zone);
            entries = entries.Where(e => e.AtUtc >= start);
        }
        if (filter.To is { } to)
        {
            var end = AgencyTimeZone.DayStartUtc(to.AddDays(1), zone);
            entries = entries.Where(e => e.AtUtc < end);
        }
        return entries;
    }

    /// <summary>The lines as the reader is told of them, in the order given: a record's number only where they may see the record.</summary>
    public static async Task<IReadOnlyList<InterfaceLedgerEntryDto>> LinesAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid agencyId, AgencySettings settings, IReadOnlyList<InterfaceLedgerKey> keys,
        CancellationToken cancellationToken)
    {
        var entryIds = keys.Where(k => !k.OfStateReport).Select(k => k.Id).ToList();
        // Asked again whether they may be shown: a record can have been marked since the lines were chosen.
        var rows = entryIds.Count == 0 ? [] : await ShownTo(db.Access, db.InterfaceLedgerEntries.AsNoTracking().Where(e => e.AgencyId == agencyId && entryIds.Contains(e.Id)))
            .ToListAsync(cancellationToken);
        var entries = (await EntryLinesAsync(db, currentUser, agencyId, settings, rows, cancellationToken)).ToDictionary(l => l.Id);
        var stateReports = await StateReportReading.LinesAsync(db, currentUser, agencyId, keys.Where(k => k.OfStateReport).Select(k => k.Id).ToList(), cancellationToken);
        return keys.Select(k => (k.OfStateReport ? stateReports : entries).GetValueOrDefault(k.Id)).OfType<InterfaceLedgerEntryDto>().ToList();
    }

    private static async Task<IReadOnlyList<InterfaceLedgerEntryDto>> EntryLinesAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid agencyId, AgencySettings settings, IReadOnlyList<InterfaceLedgerEntry> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];
        var connections = await InterfaceMessageReading.ConnectionsAsync(db, agencyId, cancellationToken);
        var arrestIds = rows.Where(r => r.RecordType == RestrictableRecordTypes.Arrest).Select(r => r.RecordId).Distinct().ToList();
        // A voided one's number too, for who may see those: a line of a cancel message is always about one (PR 13b).
        var arrests = await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().WhereVisibleTo(db.Access).Where(a => arrestIds.Contains(a.Id))
            .Select(a => new { a.Id, a.ArrestNum, a.IsDeleted }).ToDictionaryAsync(a => a.Id, a => new ShownRecord(a.ArrestNum, a.IsDeleted), cancellationToken);
        var messageIds = currentUser.HasPermission(Permissions.InterfaceContent)
            ? rows.Where(r => r.MessageId is not null).Select(r => r.MessageId!.Value).Distinct().ToList()
            : [];
        var keptFor = InterfaceSettings.From(settings).ContentDays;
        var kept = await db.InterfaceSentContents.AsNoTracking().Where(c => messageIds.Contains(c.MessageId))
            .Select(c => new { c.MessageId, c.HandedOverUtc }).ToDictionaryAsync(c => c.MessageId, c => c.HandedOverUtc.AddDays(keptFor), cancellationToken);
        return rows.Select(r => Line(r, connections.GetValueOrDefault(r.ConnectionId)?.Name ?? string.Empty, arrests.GetValueOrDefault(r.RecordId),
            r.MessageId is { } id && kept.TryGetValue(id, out var until) ? until : null)).ToList();
    }

    private sealed record ShownRecord(string Number, bool Voided);

    private static InterfaceLedgerEntryDto Line(InterfaceLedgerEntry entry, string connectionName, ShownRecord? record, DateTime? contentKeptUntil)
    {
        var type = InterfaceMessageTypes.Find(entry.MessageTypeKey, entry.MessageTypeVersion);
        // A sealed record's line says that it is sealed, and nothing else of it: not that it is about a child, and never its number.
        var isSealed = entry.Reasons.Contains(InterfaceWithheldReason.SealedByOrder);
        var shown = isSealed ? null : record;
        return new InterfaceLedgerEntryDto(
            entry.Id, entry.AtUtc, entry.ConnectionId, connectionName, entry.Party, entry.PartyOri, entry.DestinationKind,
            InterfaceKindLabels.Of(entry.DestinationKind), type?.Name ?? entry.MessageTypeKey, entry.Outcome, entry.RecordType,
            shown is null ? null : entry.RecordId, shown?.Number, shown is null, shown is { Voided: true },
            InterfaceReleaseReading.Reasons(isSealed ? [InterfaceWithheldReason.SealedByOrder] : entry.Reasons),
            entry.Changes.Select(InterfaceKindLabels.Of).ToList(),
            entry.Fields.Select(f => type?.Field(f)?.Name ?? f).ToList(), entry.ReleaseTable, entry.SentBefore, shown is null ? null : contentKeptUntil);
    }

    /// <summary>
    /// The entries <paramref name="access"/> may be shown (D23, D33). One held back as sealed is shown to every reader of the ledger,
    /// with no number: that a sealed record was not sent is what the ledger is for. Any other line about a record that is sealed or
    /// held for an order now is for who may open such a record, and any line about one that is marked as under nondisclosure is for who may see such
    /// a record. One about an order of nondisclosure is a reader's of the register, and one held back
    /// for an order a custodian's who reads it: the line does not say whether the arrest carried the order's mark or only the register
    /// named it (<see cref="InterfaceReleaseReading.LeavesOutCourtOrders"/>). Nor is a line shown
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
