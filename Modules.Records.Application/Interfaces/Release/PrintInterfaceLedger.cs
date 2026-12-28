using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>
/// Prints what was sent to other systems and what was held back (roadmap 1G.0 PR 14b, D33): the lines of
/// <see cref="GetInterfaceLedgerPageQuery"/> for the same choices, all of them, as the person who prints is shown them, and never what a record said.
/// </summary>
/// <param name="Recipient">Who the copy is for, printed on the first page and logged.</param>
/// <remarks>
/// <c>interface.audit</c> is "see and print": an auditor holds no <c>records.print</c>, and the list prints no record. The output log and the audit rows say
/// that it was printed, for whom and which records it names, as the list's own row does; not how many lines there were or which were asked for, since a count
/// beside a reason would tell the audit log's readers of court orders (D23).
/// </remarks>
[RequiresPermission(Permissions.InterfaceAudit)]
[Audited(AuditKind.Print)]
public sealed record PrintInterfaceLedgerCommand(
    Guid? ConnectionId = null,
    InterfaceLedgerOutcome? Outcome = null,
    InterfaceWithheldReason? Reason = null,
    DateOnly? From = null,
    DateOnly? To = null,
    bool SentBefore = false,
    string? Recipient = null,
    InterfaceLedgerSource? Source = null) : IRequest<RecordReport>, IInterfaceLedgerFilter, IAuditSubjectSource
{
    /// <summary>The request names no record; the row names those the paper does (<see cref="RecordReport.AlsoNames"/>).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [];
}

public sealed class PrintInterfaceLedgerValidator : AbstractValidator<PrintInterfaceLedgerCommand>
{
    public PrintInterfaceLedgerValidator()
    {
        this.AddLedgerFilterRules();
        RuleFor(x => x.Recipient).MaximumLength(RecordOutputs.RecipientMaxLength);
    }
}

public sealed class PrintInterfaceLedgerHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<PrintInterfaceLedgerCommand, RecordReport>
{
    public const string TooManyCode = "interface.ledger.too-many";

    /// <summary>The most lines on one paper, however many the agency allows in an export: some hundred pages.</summary>
    public const int MaxLines = 2_000;

    public async Task<RecordReport> Handle(PrintInterfaceLedgerCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = request.ConnectionId is { } id ? await InterfaceConnectionRules.FindAsync(db, agencyId, id, cancellationToken) : null;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var (exportRows, _) = await PrintSettings.ExportSettingsAsync(db, agencyId, cancellationToken);
        var most = Math.Min(MaxLines, exportRows);

        var keys = await InterfaceLedgerReading.Asked(db, agencyId, settings, request).Take(most + 1).ToListAsync(cancellationToken);
        if (keys.Count > most)
            throw new DomainException(TooManyCode,
                $"There are more than {most.ToString("N0", CultureInfo.InvariantCulture)} lines, the most one paper holds. Choose fewer days or one connection, and print again.");
        var lines = await InterfaceLedgerReading.LinesAsync(db, currentUser, agencyId, settings, keys, cancellationToken);

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);
        var sections = new InterfaceLedgerDocument(
            request, connection?.Name, lines, tellsOfOrders: db.Access.CanReadCourtOrders && !OfStateReportsAlone(request), printer).Sections();

        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrint(reservation, RecordOutputs.InterfaceLedger, RecordOutputs.Pdf, AuditSubjects.Agency, agencyId, null, [], request.Recipient);
        await db.SaveChangesAsync(cancellationToken);

        var shown = lines.Select(l => l.RecordId).OfType<Guid>().ToHashSet();
        // Also where only the register names the record: the line itself gives the order as the reason then.
        var restricted = await NondisclosureMarking.ForRecordsAsync(db, shown, cancellationToken)
            ?? (lines.Any(l => l.RecordId is not null && l.Reasons.Any(r => r.Reason == InterfaceWithheldReason.UnderNondisclosure))
                ? $"{NondisclosureMarking.Restricted}. {NondisclosureMarking.NotForRelease}"
                : null);
        // As the record is now too: one sent as an adult's may have turned out to be a child's.
        var ofAChild = lines.Any(TellsOfAChild) || await db.RestrictedRecords.AsNoTracking()
            .AnyAsync(r => shown.Contains(r.RecordId) && (r.Restrictions & (int)RecordRestrictions.Juvenile) != 0, cancellationToken);
        return new RecordReport(
            await printer.HeaderAsync(reservation, request.Recipient, ofAChild, cancellationToken, restricted: restricted),
            "What was sent to other systems", "Interface ledger", Watermark: null, sections,
            NotIncluded: OfStateReportsAlone(request) ? [] : LeftOut(db.Access))
        {
            AlsoNames = lines.SelectMany(l => l.GetAuditSubjects()).Distinct().ToList(),
        };
    }

    /// <summary>No line of these is about a record, so none is about a court order. Told by what was asked for, never by what was found.</summary>
    private static bool OfStateReportsAlone(IInterfaceLedgerFilter asked) => asked.Source == InterfaceLedgerSource.StateReports;

    /// <summary>What the reader's own access leaves out, said whether or not there is any of it (D23).</summary>
    private static string[] LeftOut(RecordAccess access) =>
        InterfaceReleaseReading.LeavesOutCourtOrders(access)
            ? ["Some or all lines about court orders, which the printing person may not see: this is so whether or not there are any"]
        : access.SealedRecordsHidden || InterfaceReleaseReading.HidesNondisclosed(access)
            ? ["Some or all lines about records that a court sealed or restricted since, which the printing person may not open: this is so whether or not there are any"]
        : [];

    /// <summary>A line that names its record and says that a child is in it.</summary>
    private static bool TellsOfAChild(InterfaceLedgerEntryDto line) =>
        line.RecordId is not null
        && (line.Reasons.Any(r => r.Reason is InterfaceWithheldReason.AboutAChild or InterfaceWithheldReason.NamesAnotherChild or InterfaceWithheldReason.ChildVictim)
            || line.Changes.Contains(InterfaceKindLabels.Of(InterfaceReleaseSubject.AdultBesideAChild)));
}

/// <summary>The words of the paper: what was asked for, each line in order of time, and the fields that each message carried.</summary>
internal sealed class InterfaceLedgerDocument(
    IInterfaceLedgerFilter asked, string? connectionName, IReadOnlyList<InterfaceLedgerEntryDto> lines, bool tellsOfOrders, ReportPrinter printer)
{
    /// <summary>
    /// On every paper of who reads the register of court orders, whether or not one is on it: it may be printed for somebody who may not know of them (D23). Not on
    /// one that was asked for the monthly reports to the state alone.
    /// </summary>
    public const string TellsOfOrders = "This copy can name records that a court order seals, restricts or takes away, with that reason. Give it only to someone who may know of them.";

    /// <summary>What the messages carried, by the fields that left: most lines share a few sets, so each is written once and a line names it by its letter.</summary>
    private readonly List<(string Message, string Fields)> _carried =
        lines.Where(l => l.Fields.Count > 0).Select(Carried).Distinct().OrderBy(c => c.Message, StringComparer.Ordinal).ThenBy(c => c.Fields, StringComparer.Ordinal).ToList();

    public IReadOnlyList<ReportSection> Sections() =>
    [
        new("asked", "What this lists",
        [
            new ReportFields(
            [
                new("Days", Days()),
                new("Connection", connectionName ?? (asked.Source switch
                {
                    InterfaceLedgerSource.StateReports => StateReportReading.SentByHand,
                    InterfaceLedgerSource.Connections => "All, without the monthly reports to the state",
                    _ => "All",
                })),
                new("What became of it", asked.Outcome is { } outcome ? InterfaceKindLabels.Of(outcome) : "All"),
                new("Why it was held back", asked.Reason is { } reason ? InterfaceKindLabels.Of(reason) : "All"),
                new("Only held back after something was sent", asked.SentBefore ? "Yes" : "No"),
                new("Lines", lines.Count.ToString("N0", CultureInfo.InvariantCulture)),
            ]),
            new ReportNote("Sent: the other system said that it has it. Not confirmed: it was handed over, and the other system may have it. Refused: the other system did not take it. "
                + "Held back: it was not sent."),
            .. lines.Any(l => l.StateReport is not null)
                ? new ReportBlock[]
                {
                    new ReportNote("A monthly report to the state is sent by a person and not by a connection: its line says what was recorded of it. It stands at the "
                        + "time it was recorded as sent, and the days asked for are those it was sent on; for one that nobody has recorded, both are when its file was taken out. How many reports each one holds, and which, is on its own page and not on this paper."),
                }
                : [],
            .. tellsOfOrders ? new ReportBlock[] { new ReportNote(TellsOfOrders) } : [],
        ]),
        new("lines", "What was sent and what was held back, the latest first",
        [
            new ReportTable(["When", "To", "Message", "Record", "What became of it", "Why, or what was sent"],
                lines.Select(l => (IReadOnlyList<string?>)[printer.Time(l.AtUtc), To(l), l.MessageType, Record(l), InterfaceKindLabels.Of(l.Outcome), Why(l)]).ToList(),
                "Nothing that you may see was sent or held back.", Widths: [1.7f, 2.2f, 1.5f, 1.6f, 1.2f, 3.2f]),
        ]),
        .. _carried.Count == 0 ? Array.Empty<ReportSection>() :
        [
            new ReportSection("fields", "The fields that the messages carried",
            [
                new ReportTable(["Fields", "Message", "By name; what they said is not printed"],
                    _carried.Select((c, i) => (IReadOnlyList<string?>)[$"{i + 1}", c.Message, c.Fields]).ToList(), Widths: [0.7f, 1.8f, 7.5f]),
            ]),
        ],
    ];

    private static (string Message, string Fields) Carried(InterfaceLedgerEntryDto line) => (line.MessageType, string.Join(", ", line.Fields));

    private string Days() => (asked.From, asked.To) switch
    {
        (null, null) => "All",
        ({ } from, null) => $"From {Day(from)}",
        (null, { } to) => $"To {Day(to)}",
        ({ } from, { } to) => from == to ? Day(from) : $"{Day(from)} to {Day(to)}",
    };

    private static string Day(DateOnly day) => ReportPrinter.Date(day.ToDateTime(TimeOnly.MinValue));

    private static string To(InterfaceLedgerEntryDto line) =>
        line.StateReport is not null ? line.Party
        : $"{line.Party} ({line.DestinationKindLabel}{(line.PartyOri is { } ori ? $", {ori}" : "")}), through {line.ConnectionName}";

    private static string Record(InterfaceLedgerEntryDto line) =>
        line.StateReport is { } report ? report.Name
        : line.RecordNumber is { } number ? $"{line.RecordType} {number}{(line.RecordVoided ? " (voided)" : "")}"
        : line.Reasons.Any(r => r.Reason == InterfaceWithheldReason.SealedByOrder) ? "A sealed record" : $"{line.RecordType}, not shown to the printing person";

    private string Why(InterfaceLedgerEntryDto line)
    {
        if (line.StateReport is { } report)
            return report.SentOn is { } on ? $"{report.Standing}. Sent on {Day(on)}, as recorded" : report.Standing;
        List<string> said = [.. line.Reasons.Select(r => r.Label), .. line.Changes];
        if (line.Fields.Count > 0)
            said.Add($"Fields {_carried.IndexOf(Carried(line)) + 1}");
        if (line.SentBefore)
            said.Add("Something about it was sent there before");
        if (line.ReleaseTable is { } table)
            said.Add($"Release table {table}");
        return string.Join(". ", said);
    }
}
