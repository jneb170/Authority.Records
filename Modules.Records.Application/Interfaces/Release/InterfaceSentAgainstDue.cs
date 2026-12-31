using System.Security.Cryptography;
using System.Text.Json;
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
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

// Sent against due (roadmap 1G.0 PR 15b, D21, "Reconciliation"): the live rule of a connection run over some days and compared with what the other system was
// sent. A change of the record makes it due; this finds what no change tells of: a mark that came from the name record alone, a list or a charge that was
// corrected, an order that was lifted, what changed before the rule went live, and what a restored backup has forgotten. It names records that an order may
// hold back, and so does each of its numbers: all of it is for who both carries court orders out and reads the register (rulings/1G.0.md, 23 December 2026).

/// <summary>What is wrong between a record and what the other system has of it, the most pressing first.</summary>
public enum InterfaceSentDifference
{
    /// <summary>They have it, and it would be held back now.</summary>
    HeldBackNow = 0,

    /// <summary>What would go now is not what they have.</summary>
    OutOfDate,

    /// <summary>The rule sends it, and they never took it.</summary>
    NeverSent,

    /// <summary>They have it, and the rule is not for it any more: the person was released, or is taken to another jail.</summary>
    NoLongerSent,

    /// <summary>They have what the arrest says, and the person's name record says something else.</summary>
    NameRecordDiffers,
}

/// <summary>Whether anything is under way about such a record.</summary>
public enum InterfaceSendStanding
{
    /// <summary>Nothing waits: it stays as it is until the record changes or a person has it sent again.</summary>
    NothingDue = 0,

    /// <summary>It waits to be looked at, and goes by itself if it may.</summary>
    Waiting,

    /// <summary>The last try could not send it, and it waits for a person.</summary>
    Failed,
}

/// <summary>How many records have one difference.</summary>
public sealed record InterfaceSentDifferenceCountDto(InterfaceSentDifference Difference, int Records);

/// <summary>One record that is not as the other system has it, which the reader may see.</summary>
/// <param name="RecordVoided">The record was voided, so it has no page to open.</param>
/// <param name="ToldItIsOff">The last they took said that the record was voided, and it is not any more: they have it as cancelled.</param>
/// <param name="Fields">
/// Which fields differ, by our names and never by what they say. Null when that is not known: what was sent is no longer kept, or it was another kind of message than would go
/// now, as when the record was voided and they are to be told so.
/// </param>
/// <param name="Reasons">Why it would be held back.</param>
/// <param name="SentUtc">When they last took a message about it; null when they never did.</param>
/// <param name="MayHaveIt">A message was handed over that they never answered: they may have that one.</param>
/// <param name="FailedBecause">Of one that failed: why, in plain words.</param>
public sealed record InterfaceSentDifferenceDto(
    InterfaceSentDifference Difference, string RecordType, Guid RecordId, string RecordNumber, bool RecordVoided, bool ToldItIsOff, IReadOnlyList<string>? Fields,
    IReadOnlyList<InterfaceReasonDto> Reasons, DateTime? SentUtc, bool MayHaveIt, InterfaceSendStanding Standing, string? FailedBecause);

/// <summary>What a connection was sent over some days, against what its live rule sends now.</summary>
/// <param name="RuleNumber">The version of the rule that is live; null when none is, and then nothing is compared.</param>
/// <param name="Compared">The arrests made on those days, and those sent on them whenever they were made.</param>
/// <param name="AsSent">Of them, those the other system has just as they would go now.</param>
/// <param name="HeldBack">Those the rule is for that are held back, and that the other system does not have.</param>
/// <param name="NotForIt">Those the rule is not for, and that the other system does not have.</param>
/// <param name="ChangedMeanwhile">Those that were being changed while they were read: they are in no other number.</param>
/// <param name="Differences">How many records there are of each difference; one with none is left out.</param>
/// <param name="Records">Those of them that the reader may see, the most pressing first; at most <see cref="GetInterfaceSentAgainstDueHandler.MaxListed"/>.</param>
/// <param name="NotListed">How many more there are: past that many, or not the reader's to see.</param>
/// <param name="ClosedLeftOut">
/// Records that a court sealed, or put under nondisclosure in an agency that keeps those apart, are in none of it, because the reader may not open them. True for such a
/// reader whether or not there are any.
/// </param>
/// <remarks>
/// Its audit row says who looked and at which days, and neither names the records nor says how many: the audit log is read by people who may not know what a court order
/// holds back (<see cref="InterfaceDeliveryRecordPageDto"/>).
/// </remarks>
public sealed record InterfaceSentAgainstDueDto(
    DateOnly From, DateOnly To, int? RuleNumber, DateTime? RuleLiveSinceUtc, int Compared, int AsSent, int HeldBack, int NotForIt, int ChangedMeanwhile,
    IReadOnlyList<InterfaceSentDifferenceCountDto> Differences, IReadOnlyList<InterfaceSentDifferenceDto> Records, int NotListed, bool ClosedLeftOut) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [];

    bool IAuditSubjects.SaysHowMany() => false;
}

/// <summary>
/// Compares what the connection was sent with what its live rule sends now, for the arrests made on some days and those sent on them. It sends nothing and writes
/// nothing. For who both carries court orders out and reads the register, beside <c>interface.audit</c>.
/// </summary>
/// <param name="From">The first day, on the agency's calendar.</param>
[RequiresPermission(Permissions.InterfaceAudit)]
[Audited(AuditKind.List)]
public sealed record GetInterfaceSentAgainstDueQuery(Guid ConnectionId, DateOnly From, DateOnly To) : IRequest<InterfaceSentAgainstDueDto>;

public sealed class GetInterfaceSentAgainstDueValidator : AbstractValidator<GetInterfaceSentAgainstDueQuery>
{
    public GetInterfaceSentAgainstDueValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.From).Must(d => d.Year is >= 1900 and <= 9000).WithMessage("Choose a date from 1900 on.");
        RuleFor(x => x.To).Must((x, to) => to >= x.From && to.DayNumber - x.From.DayNumber < GetWouldBeSentValidator.MaxDays && to.Year <= 9000)
            .WithMessage($"Choose from 1 to {GetWouldBeSentValidator.MaxDays} days, the last on or after the first.");
    }
}

public sealed class GetInterfaceSentAgainstDueHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, ICaseAssigneeDirectory agencies, IFieldProtector protector)
    : IRequestHandler<GetInterfaceSentAgainstDueQuery, InterfaceSentAgainstDueDto>
{
    /// <summary>The most records listed by number.</summary>
    public const int MaxListed = 200;

    /// <summary>How many records are compared together.</summary>
    private const int PageSize = 500;

    /// <summary>How often records that changed while they were read are read again.</summary>
    private const int Rereads = 3;

    public async Task<InterfaceSentAgainstDueDto> Handle(GetInterfaceSentAgainstDueQuery request, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (InterfaceReleaseReading.LeavesOutCourtOrders(access))
            throw new UnauthorizedAccessException("What was sent is compared with what is due only for who carries court orders out and reads the register of them.");
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var connector = InterfaceConnectionRules.RequireConnector(registry, connection, settings.State);
        var type = InterfaceMessageTypes.ArrestForBooking;
        var closedLeftOut = InterfaceReleaseReading.MarksClosedTo(access) != RecordRestrictions.None;
        var rule = await db.InterfaceRules.AsNoTracking().FirstOrDefaultAsync(
            r => r.ConnectionId == connection.Id && r.AgencyId == agencyId && r.MessageTypeKey == type.Key && r.Status == InterfaceRuleStatus.Live, cancellationToken);
        if (rule is null || !connector.Descriptor.MessageTypes.Contains(type))
            return new InterfaceSentAgainstDueDto(request.From, request.To, null, null, 0, 0, 0, 0, 0, [], [], 0, closedLeftOut);

        var ids = await RecordsAsync(connection, type, settings, request, cancellationToken);
        var counted = new Tally();
        foreach (var page in ids.Chunk(PageSize))
            await CompareAsync(connection, connector, type, rule, page, counted, cancellationToken);

        var (listed, notListed) = await ListAsync(counted.Found, cancellationToken);
        return new InterfaceSentAgainstDueDto(
            request.From, request.To, rule.Number, rule.WentLiveUtc, counted.Compared, counted.AsSent, counted.HeldBack, counted.NotForIt, counted.ChangedMeanwhile,
            counted.Found.CountBy(f => f.Difference).OrderBy(c => c.Key).Select(c => new InterfaceSentDifferenceCountDto(c.Key, c.Value)).ToList(),
            listed, notListed, closedLeftOut);
    }

    /// <summary>
    /// The agency's arrests that were made on the days, a voided one only where something was handed over of it, and those sent on them, the latest first. Less those
    /// that carry a court's mark which closes them to the person asking: they are in no number.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> RecordsAsync(
        InterfaceConnection connection, InterfaceMessageType type, AgencySettings settings, GetInterfaceSentAgainstDueQuery request, CancellationToken cancellationToken)
    {
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var (start, end) = (AgencyTimeZone.DayStartUtc(request.From, zone), AgencyTimeZone.DayStartUtc(request.To.AddDays(1), zone));
        var closed = (int)InterfaceReleaseReading.MarksClosedTo(db.Access);
        // Every arrest, those hidden from the person asking for another reason too: they are counted, and never listed.
        using var system = SystemAccess.Begin();
        var states = db.InterfaceSendStates.AsNoTracking()
            .Where(s => s.ConnectionId == connection.Id && s.AgencyId == connection.AgencyId && s.MessageTypeKey == type.Key && s.RecordType == RestrictableRecordTypes.Arrest);
        // By the ledger's lines and not by where the record stands, which knows the last time only: one sent on the days and again since was sent on them.
        string[] messages = [type.Key, ArrestCancelledMessage.Key];
        var made = InterfaceReleaseReading.ArrestsOf(db, connection.AgencyId, settings, request.From, request.To)
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(a => !a.IsDeleted || states.Any(s => s.RecordId == a.Id && s.Messages > 0)).Select(a => a.Id);
        var sent = db.InterfaceLedgerEntries.AsNoTracking()
            .Where(e => e.AgencyId == connection.AgencyId && e.AtUtc >= start && e.AtUtc < end && e.ConnectionId == connection.Id && e.MessageId != null
                        && e.RecordType == RestrictableRecordTypes.Arrest && messages.Contains(e.MessageTypeKey))
            .Select(e => e.RecordId);
        return await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(a => a.AgencyId == connection.AgencyId && (made.Contains(a.Id) || sent.Contains(a.Id))
                        && !db.RestrictedRecords.Any(r => r.RecordId == a.Id && (r.Restrictions & closed) != 0))
            .OrderByDescending(a => a.ArrestedAt).ThenBy(a => a.Id)
            .Select(a => a.Id).ToListAsync(cancellationToken);
    }

    private async Task CompareAsync(
        InterfaceConnection connection, IInterfaceConnector connector, InterfaceMessageType type, InterfaceRule rule, IReadOnlyList<Guid> page, Tally counted,
        CancellationToken cancellationToken)
    {
        // Where each record stands first, and what would go after it: one that is sent in between is found out of date and not the other way round.
        var states = await db.InterfaceSendStates.AsNoTracking()
            .Where(s => s.ConnectionId == connection.Id && s.AgencyId == connection.AgencyId && s.MessageTypeKey == type.Key
                        && s.RecordType == RestrictableRecordTypes.Arrest && page.Contains(s.RecordId))
            .ToDictionaryAsync(s => s.RecordId, cancellationToken);
        // On the facts as the reader may be told them: an order that only a custodian of records finds would show by the arrest it holds back (1.20 PR 7b-4).
        var access = db.Access;
        var prepared = new Dictionary<Guid, InterfacePrepared>();
        IReadOnlyList<Guid> toRead = page;
        for (var time = 0; time < Rereads && toRead.Count > 0; time++)
        {
            foreach (var id in toRead)
                prepared.Remove(id);
            foreach (var (id, made) in await InterfaceOutbound.PrepareAsync(
                         db, agencies, connection, connector, type, ArrestForBookingConditions.Of(rule),
                         toRead.ToDictionary(id => id, id => states.TryGetValue(id, out var s) ? InterfaceHandedOver.Of(s) : InterfaceHandedOver.Nothing),
                         cancellationToken, rule.HeldBackFields, facts => InterfaceReleaseReading.AsToldTo(access, facts)))
                prepared[id] = made;
            toRead = prepared.Where(p => p.Value.ChangedMeanwhile).Select(p => p.Key).ToList();
        }

        var sentIds = states.Values.Where(s => s.SentMessageId is not null).Select(s => s.SentMessageId!.Value).ToList();
        // They were told that it is off, so they do not have it any more.
        var cancelled = (await db.InterfaceLedgerEntries.AsNoTracking()
            .Where(e => e.ConnectionId == connection.Id && e.MessageId != null && sentIds.Contains(e.MessageId.Value) && e.MessageTypeKey == ArrestCancelledMessage.Key)
            .Select(e => e.MessageId!.Value).ToListAsync(cancellationToken)).ToHashSet();

        // By the digest each left first, and what was sent is asked only of those that left another.
        var otherDigest = new List<(Guid Id, InterfaceSendState State)>();
        foreach (var (id, made) in prepared)
            if (made.Message is { } would && states.GetValueOrDefault(id) is { SentUtc: not null } state
                && state.SentDigest != await protector.DigestAsync(would.Content, InterfaceOutbound.DigestContext(state), cancellationToken))
                otherDigest.Add((id, state));
        var differs = otherDigest.Select(d => d.Id).ToHashSet();
        var kept = await KeptAsync(connection.AgencyId, otherDigest.Select(d => d.State), cancellationToken);

        foreach (var id in page)
        {
            var state = states.GetValueOrDefault(id);
            var now = prepared.GetValueOrDefault(id);
            if (now is { ChangedMeanwhile: true })
            {
                counted.ChangedMeanwhile++;
                continue;
            }
            // A court's mark that was put on it since the list was made.
            if (now is not null && !InterfaceReleaseReading.MayBeToldOf(access, now.Facts))
                continue;

            counted.Compared++;
            var toldItIsOff = state?.SentMessageId is { } last && cancelled.Contains(last);
            var unanswered = (state?.PendingMessageId ?? state?.UnansweredMessageId) is not null;
            // Also where they were told that it is off: one that went after that, as the arrest was put back, may have arrived.
            var theyHaveIt = unanswered || (state?.SentUtc is not null && !toldItIsOff);
            if (now is null)
            {
                if (theyHaveIt)
                    counted.Found.Add(new Found(InterfaceSentDifference.NoLongerSent, id, state, [], []));
                else
                    counted.NotForIt++;
            }
            else if (now.Message is not { } message)
            {
                if (theyHaveIt)
                    counted.Found.Add(new Found(InterfaceSentDifference.HeldBackNow, id, state, [], now.Release.Withheld));
                else
                    counted.HeldBack++;
            }
            else if (state?.SentUtc is null)
            {
                counted.Found.Add(new Found(InterfaceSentDifference.NeverSent, id, state, [], []));
            }
            else if (differs.Contains(id) && await DifferingFieldsAsync(state, message, kept, cancellationToken) is var fields and not { Count: 0 })
            {
                counted.Found.Add(new Found(InterfaceSentDifference.OutOfDate, id, state, fields, [], toldItIsOff && !now.Facts.Deleted));
            }
            else if (unanswered)
            {
                // The last one that arrived says what would go now, but one that went after it was never answered, and they may have that one (InterfaceSendState.EndIfNothingNew).
                counted.Found.Add(new Found(InterfaceSentDifference.OutOfDate, id, state, [], []));
            }
            else
            {
                counted.AsSent++;
                counted.SameAsSent.Add(id, (state, now.Release.Fields));
            }
        }

        await FindNamesAsync(counted, cancellationToken);
    }

    /// <summary>What the last message each of <paramref name="states"/> has arrived said, protected, by the message and the record; less those not kept any more.</summary>
    private async Task<IReadOnlyDictionary<(Guid Message, Guid Record), byte[]>> KeptAsync(Guid agencyId, IEnumerable<InterfaceSendState> states, CancellationToken cancellationToken)
    {
        var messages = states.Where(s => s.SentMessageId is not null).Select(s => s.SentMessageId!.Value).ToList();
        return messages.Count == 0 ? new Dictionary<(Guid, Guid), byte[]>()
            : (await db.InterfaceSentContents.AsNoTracking().Where(c => c.AgencyId == agencyId && messages.Contains(c.MessageId))
                .Select(c => new { c.MessageId, c.RecordId, c.Protected }).ToListAsync(cancellationToken)).ToDictionary(c => (c.MessageId, c.RecordId), c => c.Protected);
    }

    /// <summary>
    /// The fields of <paramref name="now"/>, which left another digest, that say something else than the message they have, by name; none when it says the same, as where
    /// the digest was made before the key was changed; null when what was sent is not kept any more, cannot be opened, or was another kind of message.
    /// </summary>
    private async Task<IReadOnlyList<string>?> DifferingFieldsAsync(
        InterfaceSendState state, InterfaceOutboundMessage now, IReadOnlyDictionary<(Guid Message, Guid Record), byte[]> kept, CancellationToken cancellationToken)
    {
        if (state.SentMessageId is not { } messageId || !kept.TryGetValue((messageId, state.RecordId), out var stored))
            return null;
        byte[] sent;
        try
        {
            sent = await protector.RevealAsync(stored, InterfaceSentContent.ProtectionContext(messageId), cancellationToken);
        }
        catch (FieldProtectionException)
        {
            return null;
        }
        try
        {
            return InterfaceSentContents.DifferingFields(now.Type, sent, now.Content);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sent);
        }
    }

    /// <summary>
    /// Of the records they have just as they are, those whose person's name record says something else than the arrest's own copy of them (D21): their name, their date of
    /// birth or their sex. Only what the rule lets go: they were never told the rest, and correcting it sends nothing. Only where the person asking may see both.
    /// </summary>
    private async Task FindNamesAsync(Tally counted, CancellationToken cancellationToken)
    {
        var same = counted.SameAsSent.ToDictionary();
        counted.SameAsSent.Clear();
        if (same.Count == 0)
            return;
        var ids = same.Keys.ToList();
        var seen = db.Names.AsNoTracking().WhereVisibleTo(db.Access);
        var pairs = await db.Arrests.AsNoTracking().WhereVisibleTo(db.Access).Where(a => ids.Contains(a.Id))
            .Join(seen, a => a.NameId, n => (Guid?)n.Id, (a, n) => new { a.Id, Name = n })
            .Join(db.ArrestNameSnapshots.AsNoTracking(), p => p.Id, s => s.ArrestId, (p, s) => new
            {
                p.Id,
                Last = new { Record = p.Name.LastOrBusinessName, Copy = s.LastOrBusinessName },
                First = new { Record = p.Name.FirstName, Copy = s.FirstName },
                Middle = new { Record = p.Name.MiddleName, Copy = s.MiddleName },
                Suffix = new { Record = p.Name.SuffixId, Copy = s.SuffixId },
                Born = new { Record = p.Name.DateOfBirth, Copy = s.DateOfBirth },
                Sex = new { Record = p.Name.SexId, Copy = s.SexId },
            })
            .ToListAsync(cancellationToken);
        foreach (var p in pairs)
        {
            var type = InterfaceMessageTypes.ArrestForBooking;
            var (state, goes) = same[p.Id];
            var fields = new[]
                {
                    (Key: ArrestForBookingMessage.LastName, Differs: !Same(p.Last.Record, p.Last.Copy)),
                    (Key: ArrestForBookingMessage.FirstName, Differs: !Same(p.First.Record, p.First.Copy)),
                    (Key: ArrestForBookingMessage.MiddleName, Differs: !Same(p.Middle.Record, p.Middle.Copy)),
                    (Key: ArrestForBookingMessage.Suffix, Differs: p.Suffix.Record != p.Suffix.Copy),
                    (Key: ArrestForBookingMessage.DateOfBirth, Differs: p.Born.Record?.Date != p.Born.Copy?.Date),
                    (Key: ArrestForBookingMessage.Sex, Differs: p.Sex.Record != p.Sex.Copy),
                }
                .Where(f => f.Differs && goes.Contains(f.Key)).Select(f => type.Field(f.Key)!.Name).ToList();
            if (fields.Count == 0)
                continue;
            counted.AsSent--;
            counted.Found.Add(new Found(InterfaceSentDifference.NameRecordDiffers, p.Id, state, fields, []));
        }

        static bool Same(string? a, string? b) => string.Equals(a?.Trim() ?? string.Empty, b?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Those the person asking may see, by the arrest list's own rule, the most pressing first, and how many are left.</summary>
    private async Task<(IReadOnlyList<InterfaceSentDifferenceDto> Listed, int NotListed)> ListAsync(IReadOnlyList<Found> found, CancellationToken cancellationToken)
    {
        // A stable sort: within a difference the latest arrest stays first.
        var ordered = found.OrderBy(f => f.Difference).ToList();
        var listed = new List<InterfaceSentDifferenceDto>();
        foreach (var page in ordered.Chunk(PageSize))
        {
            if (listed.Count >= MaxListed)
                break;
            var ids = page.Select(f => f.Id).ToList();
            var arrests = await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().WhereVisibleTo(db.Access).Where(a => ids.Contains(a.Id))
                .Select(a => new { a.Id, a.ArrestNum, a.IsDeleted }).ToDictionaryAsync(a => a.Id, cancellationToken);
            listed.AddRange(page.Where(f => arrests.ContainsKey(f.Id)).Take(MaxListed - listed.Count).Select(f =>
            {
                var (arrest, state) = (arrests[f.Id], f.State);
                var standing = state is null ? InterfaceSendStanding.NothingDue
                    : state.DueSinceUtc is not null ? InterfaceSendStanding.Waiting
                    : state.Outcome == InterfaceSendOutcome.Failed ? InterfaceSendStanding.Failed
                    : InterfaceSendStanding.NothingDue;
                return new InterfaceSentDifferenceDto(
                    f.Difference, RestrictableRecordTypes.Arrest, f.Id, arrest.ArrestNum, arrest.IsDeleted, f.ToldItIsOff, f.Fields, InterfaceReleaseReading.Reasons(f.Reasons),
                    state?.SentUtc, state is not null && (state.PendingMessageId ?? state.UnansweredMessageId) is not null, standing,
                    standing == InterfaceSendStanding.Failed ? state!.LastReason ?? InterfaceKindLabels.Of(state.LastCause) : null);
            }));
        }
        return (listed, found.Count - listed.Count);
    }

    private sealed record Found(
        InterfaceSentDifference Difference, Guid Id, InterfaceSendState? State, IReadOnlyList<string>? Fields, IReadOnlyList<InterfaceWithheldReason> Reasons,
        bool ToldItIsOff = false);

    private sealed class Tally
    {
        public int Compared, AsSent, HeldBack, NotForIt, ChangedMeanwhile;

        public List<Found> Found { get; } = [];

        /// <summary>Those of the page that they have as they are, each with the fields the rule lets go, for the look at the name records.</summary>
        public Dictionary<Guid, (InterfaceSendState State, IReadOnlySet<string> Goes)> SameAsSent { get; } = [];
    }
}
