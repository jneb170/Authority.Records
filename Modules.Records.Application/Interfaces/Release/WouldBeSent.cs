using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>One reason for holding records back, in plain words.</summary>
public sealed record InterfaceReasonDto(InterfaceWithheldReason Reason, string Label);

/// <summary>How many records one reason holds back. A record held back for two reasons is counted under both.</summary>
public sealed record WouldBeWithheldDto(InterfaceWithheldReason Reason, string Label, int Records);

/// <summary>One record of the period that the message is for, and the person asking may see.</summary>
public sealed record WouldBeSentRecordDto(
    string RecordType, Guid RecordId, string RecordNumber, bool Sent, IReadOnlyList<InterfaceReasonDto> Reasons) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(RecordType, RecordId);
}

/// <summary>What one connection would have been sent over some days, and what would have been held back (roadmap 1G.0 PR 12a).</summary>
/// <param name="ReleaseTable">The release table that decided, by state and version; null in a state with none, where everything restricted is held back.</param>
/// <param name="Sent">Records that would be sent.</param>
/// <param name="Withheld">Records the message is for that would be held back.</param>
/// <param name="NotMatched">Records of the period that the message is not for: no charge, or not on the way to that jail.</param>
/// <param name="Records">Those the person asking may see, newest first; at most <see cref="GetWouldBeSentHandler.MaxListed"/>.</param>
/// <param name="NotListed">How many more were counted: past that many, or not theirs to see.</param>
/// <param name="CourtOrdersLeftOut">
/// Some or all court orders are left out of it, because the person asking does not both carry them out and read the register. A record
/// that only an order in the register holds back is counted as if there were no order, since they can see the record itself and would
/// find it missing here (<see cref="InterfaceReleaseReading.AsToldTo"/>). One that carries a court's mark is in no count
/// (<see cref="InterfaceReleaseReading.MayBeToldOf"/>): sealed or nondisclosed, for who does not read the register; held for an order, for who does not
/// both read it and carry orders out. True for such a person whether or not there are any, so that it tells them nothing.
/// </param>
public sealed record WouldBeSentDto(
    string MessageType, DateOnly From, DateOnly To, string? ReleaseTable, int Sent, int Withheld, int NotMatched,
    IReadOnlyList<WouldBeWithheldDto> Reasons, IReadOnlyList<WouldBeSentRecordDto> Records, int NotListed, bool CourtOrdersLeftOut) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Records.Select(r => r.GetAuditSubject());
}

/// <summary>
/// The dry run (D26, "Outbound, step by step"): what a connection's message would have carried over a past period, how many records
/// would be sent, held back and why, and not matched. It decides as sending does, builds no message, sends nothing and writes nothing.
/// </summary>
/// <param name="MessageType">The message type's key (<c>arrest-for-booking</c>).</param>
/// <param name="From">The first day, on the agency's calendar, by when the record's event happened.</param>
/// <param name="FacilityId">Only arrests bound for this booking facility; null for any.</param>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.List)]
public sealed record GetWouldBeSentQuery(
    Guid ConnectionId, [property: AuditKeep] string MessageType, DateOnly From, DateOnly To,
    ArrestForBookingTrigger Trigger = ArrestForBookingTrigger.Recorded, Guid? FacilityId = null) : IRequest<WouldBeSentDto>;

public sealed class GetWouldBeSentValidator : AbstractValidator<GetWouldBeSentQuery>
{
    /// <summary>The most days one answer covers, as the traffic page has it.</summary>
    public const int MaxDays = GetInterfaceTrafficValidator.MaxDays;

    public GetWouldBeSentValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.MessageType).Equal(ArrestForBookingMessage.Key).WithMessage("Choose a message that is sent about a record.");
        RuleFor(x => x.From).Must(d => d.Year is >= 1900 and <= 9000).WithMessage("Choose a date from 1900 on.");
        RuleFor(x => x.To).Must((x, to) => to >= x.From && to.DayNumber - x.From.DayNumber < MaxDays && to.Year <= 9000)
            .WithMessage($"Choose from 1 to {MaxDays} days, the last on or after the first.");
        RuleFor(x => x.Trigger).IsInEnum();
        RuleFor(x => x.FacilityId).NotEqual(Guid.Empty);
    }
}

public sealed class GetWouldBeSentHandler(IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry)
    : IRequestHandler<GetWouldBeSentQuery, WouldBeSentDto>
{
    /// <summary>The most records listed by number.</summary>
    public const int MaxListed = 200;

    /// <summary>How many arrests are decided on together.</summary>
    private const int PageSize = 500;

    public async Task<WouldBeSentDto> Handle(GetWouldBeSentQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var connector = InterfaceConnectionRules.RequireConnector(registry, connection, settings.State);
        var type = InterfaceMessageTypes.ArrestForBooking;
        if (!connector.Descriptor.MessageTypes.Contains(type))
            throw new DomainException("interface.release.not-sent", "This connection does not send that message.");

        List<Guid> ids;
        // Every arrest of the period, those hidden from the person asking too: they are counted, and never listed. Those that a court has marked are
        // taken out below, once the marks are read.
        using (SystemAccess.Begin())
            ids = await InterfaceReleaseReading.ArrestsOf(db, agencyId, settings, request.From, request.To)
                .OrderByDescending(a => a.ArrestedAt).ThenBy(a => a.Id)
                .Select(a => a.Id).ToListAsync(cancellationToken);

        var access = db.Access;
        var conditions = new ArrestForBookingConditions(request.Trigger, request.FacilityId);
        var decided = new List<(Guid Id, InterfaceRelease? Release)>(ids.Count);
        foreach (var page in ids.Chunk(PageSize))
        {
            var states = (await InterfaceOutbound.DecideAsync(db, agencyId, settings, connector, type, conditions, page,
                    facts => InterfaceReleaseReading.AsToldTo(access, facts), cancellationToken))
                .ToDictionary(s => s.Arrest.Facts.RecordId);
            decided.AddRange(page.Where(states.ContainsKey).Select(id => states[id])
                .Where(s => InterfaceReleaseReading.MayBeToldOf(access, s.Arrest.Facts)).Select(s => (s.Arrest.Facts.RecordId, s.Release)));
        }

        var due = decided.Where(d => d.Release is not null).Select(d => (d.Id, Release: d.Release!)).ToList();
        var dueIds = due.Select(d => d.Id).ToList();
        var numbers = new Dictionary<Guid, string>();
        // Until enough are found, newest first: the numbers are of those the person asking may see, by the arrest list's own rule.
        foreach (var page in dueIds.Chunk(PageSize))
        {
            if (numbers.Count >= MaxListed)
                break;
            foreach (var a in await db.Arrests.AsNoTracking().WhereVisibleTo(access).Where(a => page.Contains(a.Id))
                         .Select(a => new { a.Id, a.ArrestNum }).ToListAsync(cancellationToken))
                numbers[a.Id] = a.ArrestNum;
        }
        var listed = due.Where(d => numbers.ContainsKey(d.Id)).Take(MaxListed)
            .Select(d => new WouldBeSentRecordDto(d.Release.RecordType, d.Id, numbers[d.Id], d.Release.Sends, InterfaceReleaseReading.Reasons(d.Release.Withheld)))
            .ToList();

        return new WouldBeSentDto(
            type.Name, request.From, request.To, settings.State.InterfaceReleaseTable?.Name,
            due.Count(d => d.Release.Sends), due.Count(d => !d.Release.Sends), decided.Count - due.Count,
            due.SelectMany(d => d.Release.Withheld).CountBy(r => r).OrderBy(r => r.Key)
                .Select(r => new WouldBeWithheldDto(r.Key, InterfaceKindLabels.Of(r.Key), r.Value)).ToList(),
            listed, due.Count - listed.Count, InterfaceReleaseReading.LeavesOutCourtOrders(access));
    }
}

/// <summary>What a reader may be told of a decision (roadmap 1G.0, D23, D33): why a record was held back can say that a court order is on it.</summary>
internal static class InterfaceReleaseReading
{
    /// <summary>
    /// The person does not carry court orders out, or may not read the register: they are not told that an order holds anything back.
    /// An expunction is the custodian's alone (D23), and an order of nondisclosure is the register's readers'.
    /// </summary>
    public static bool LeavesOutCourtOrders(RecordAccess access) => !CarriesOutOrders(access) || !access.CanReadCourtOrders;

    /// <summary>They hold <c>court-order.carry-out</c>, the one permission that opens a record held for an order.</summary>
    public static bool CarriesOutOrders(RecordAccess access) => !access.HeldRecordsHidden;

    /// <summary>
    /// The facts without what only the register says and the person may not learn. Leaving the record out instead would tell them: it
    /// is in their own list of arrests, so its absence here would name it (3.3, D21). A record that carries a court's mark is another matter
    /// (<see cref="MayBeToldOf"/>, which is asked of what this leaves).
    /// </summary>
    public static InterfaceReleaseFacts AsToldTo(RecordAccess access, InterfaceReleaseFacts facts) => facts with
    {
        OrderedAway = facts.OrderedAway && !LeavesOutCourtOrders(access) && !(facts.OrderedAwayByCustodiansAlone && access.SealedRecordsHidden),
        UnderNondisclosure = facts.UnderNondisclosure && (facts.MarkedNondisclosed || access.CanReadCourtOrders),
    };

    /// <summary>
    /// Whether the person may be told, by a count, a number or a line, what the decision makes of the record. One that carries a court's mark is left out for
    /// whoever does not read the register, though they may open the record and find the mark on its print and among its restrictions (3.3, D15): no screen tells
    /// them that a named record was held back for an order (the owner's ruling of 23 December 2026). It is left out whatever the decision is, so one that goes
    /// all the same, to a system of the agency's own, is too. That it is left out says no more than the mark does. The ledger tells of some such lines
    /// (<see cref="InterfaceLedgerReading.ShownTo"/>); this is the stricter of the two.
    /// </summary>
    public static bool MayBeToldOf(RecordAccess access, InterfaceReleaseFacts facts) =>
        (!facts.HeldForCourtOrder || !LeavesOutCourtOrders(access))
        && (!facts.Sealed || (access.CanReadCourtOrders && !access.SealedRecordsHidden))
        && (!facts.MarkedNondisclosed || (access.CanReadCourtOrders && !HidesNondisclosed(access)));

    /// <summary>The agency keeps records marked as under nondisclosure to a permission the person does not hold (3.3, D15).</summary>
    public static bool HidesNondisclosed(RecordAccess access) => (access.HiddenWhateverTheirPart & (int)RecordRestrictions.Nondisclosed) != 0;

    /// <summary>The courts' marks that close a record to the person, whatever their part in it: one of them is in no number they are told (3.3, D15, D18, D25).</summary>
    public static RecordRestrictions MarksClosedTo(RecordAccess access) =>
        (access.SealedRecordsHidden ? RecordRestrictions.Sealed : RecordRestrictions.None)
        | (CarriesOutOrders(access) ? RecordRestrictions.None : RecordRestrictions.HeldForCourtOrder)
        | (HidesNondisclosed(access) ? RecordRestrictions.Nondisclosed : RecordRestrictions.None);

    /// <summary>The agency's arrests that were made on the days, on its own calendar. The caller says as whom they are read.</summary>
    public static IQueryable<Arrest> ArrestsOf(IApplicationDbContext db, Guid agencyId, AgencySettings settings, DateOnly from, DateOnly to)
    {
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var (start, end) = (AgencyTimeZone.DayStartUtc(from, zone), AgencyTimeZone.DayStartUtc(to.AddDays(1), zone));
        var (firstDay, dayAfter) = (from.ToDateTime(TimeOnly.MinValue), to.AddDays(1).ToDateTime(TimeOnly.MinValue));
        return db.Arrests.AsNoTracking()
            .Where(a => a.AgencyId == agencyId
                        && ((a.ArrestedAtUtc != null && a.ArrestedAtUtc >= start && a.ArrestedAtUtc < end)
                            || (a.ArrestedAtUtc == null && a.ArrestedAt >= firstDay && a.ArrestedAt < dayAfter)));
    }

    public static IReadOnlyList<InterfaceReasonDto> Reasons(IEnumerable<InterfaceWithheldReason> reasons) =>
        reasons.Select(r => new InterfaceReasonDto(r, InterfaceKindLabels.Of(r))).ToList();
}
