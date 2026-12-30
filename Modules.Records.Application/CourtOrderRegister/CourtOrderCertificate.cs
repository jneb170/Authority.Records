using System.Globalization;
using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Prints the certificate of a court order (roadmap 1.20 PR 10a, D27): what the system found of each record the order covers and what it cleared, table by
/// table, and what it did not clear and why; the copies that left the agency (D30); what the search found and the order does not cover. Made from what the order
/// stores each time it is asked for and never kept. An order that is reduced has none any more: what it would say is gone (D28).
/// </summary>
/// <remarks>
/// Refused, as the return package is, for a caller who cannot open every record on the order: one left out in silence would make the certificate say less than
/// was done. The output log and the trail name the order alone (D21, D25).
/// </remarks>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Print, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record PrintCourtOrderCertificateCommand(Guid Id) : IRequest<RecordReport>;

public sealed class PrintCourtOrderCertificateValidator : AbstractValidator<PrintCourtOrderCertificateCommand>
{
    public PrintCourtOrderCertificateValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class PrintCourtOrderCertificateHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage,
    ICourtOrderHostFacts host) : IRequestHandler<PrintCourtOrderCertificateCommand, RecordReport>
{
    /// <summary>The handling line of the page, in place of the agency's internal-copy marking.</summary>
    internal const string Marking = "About a court order, for the court and the agency's own file. Not for any other use.";

    public async Task<RecordReport> Handle(PrintCourtOrderCertificateCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        var order = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access).FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken)
            ?? throw new InvalidOperationException(CourtOrderRules.NotFound);
        order.EnsureCertificatePossible(await CourtOrderEnding.FilesWaitAsync(db, order.Id, cancellationToken));
        var copies = await GetCourtOrderCopiesThatLeftHandler.ReadAsync(db, timeZones, users, currentUser, agencyId, order, cancellationToken);
        if (copies.HiddenLineCount > 0)
            throw new DomainException("court-order.scope.unreadable",
                "This order's scope holds a record you cannot open, so you cannot print its certificate.");

        var p = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await p.LoadAsync(cancellationToken);
        var counts = await db.CourtOrderStoreCounts.AsNoTracking().Where(c => c.OrderId == order.Id).ToListAsync(cancellationToken);
        var setAsides = await CourtOrderRules.ReadableSetAsidesAsync(db, currentUser, access, order, cancellationToken);
        var found = await CourtOrderCandidateSearch.RunAsync(db, access, tenant.GetJurisdictionId(), order, timeZones.GetTimeZone(agencyId), cancellationToken);
        // Texts beside a sealed record are read and may stay as they are (B8); every other order's reviews went when it was carried out.
        var textsLeft = await db.CourtOrderTextReviews.AsNoTracking()
            .CountAsync(r => r.OrderId == order.Id && r.Decision == CourtOrderTexts.LeftAsItIs, cancellationToken);
        var names = await p.NamesAsync(CourtOrderCertificate.People(order), cancellationToken);
        var sections = new CourtOrderCertificate(order, counts, copies, setAsides, found.Undecided(order).Count, found.SealedApart(order).Count, textsLeft, host, names, p).Sections();

        // As for the letters: the log keeps the order alone, and not the court (D25).
        var reservation = await p.LogAsync(RecordOutputs.CourtOrderCertificate, AuditSubjects.CourtOrder, order.Id, order.Number, [], recipient: null, cancellationToken);
        var header = await p.HeaderAsync(reservation, order.Court, containsJuvenile: false, cancellationToken, Marking);
        return new RecordReport(header, "Certificate", $"Court order {order.DisplayNumber}", null, sections, []);
    }
}

/// <summary>
/// Puts an order's certificate together from what the order stores (D27). It says what the system did and what it did not reach, and never a word of a record:
/// a record is named by its type and number.
/// </summary>
/// <param name="setAsides">Those of the order's set-asides whose record the caller can open.</param>
/// <param name="foundSince">How many records the search finds now that nobody decided.</param>
/// <param name="sealedApart">Of a sealing order: how many it finds that nobody decided on this order and that are sealed already, by another or as part of a record this one sealed.</param>
/// <param name="textsLeft">How many texts beside a sealed record were read and left as they are.</param>
internal sealed partial class CourtOrderCertificate(
    CourtOrder order,
    IReadOnlyList<CourtOrderStoreCount> counts,
    CourtOrderCopiesThatLeftDto copies,
    IReadOnlySet<Guid> setAsides,
    int foundSince,
    int sealedApart,
    int textsLeft,
    ICourtOrderHostFacts host,
    IReadOnlyDictionary<Guid, string> names,
    ReportPrinter p)
{
    /// <summary>Said of the backups whatever the host states (amendment A3): a certificate is never kept, so one printed earlier cannot be corrected.</summary>
    internal const string PreservedCopies = "except a copy preserved for a security incident, which is deleted when the incident closes";

    /// <summary>
    /// What a set-aside is printed as, by its reason. A record that was another person's has no words here and is never printed: a certificate about this person
    /// does not say whose records it is not about.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> NotCovered = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [CourtOrders.HandledByHand] = "Not covered by this order: dealt with by hand",
        [CourtOrders.NotCoveredByOrder] = "Not covered by this order",
        [CourtOrders.OtherSetAside] = "Left as it is, for another reason",
    };

    /// <summary>The records in the order the order's page lists them, each under the number the other tables call it by.</summary>
    private readonly IReadOnlyList<CourtOrderScopeLine> _lines = [.. order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id)];

    /// <summary>The lines whose person stays on the report in another role.</summary>
    private readonly IReadOnlySet<Guid> _staysOn = CourtOrderEnding.StaysOn(counts);

    public static IEnumerable<Guid> People(CourtOrder order) =>
        new[] { order.LoggedByUserId, order.ScopedByUserId, order.ConfirmedByUserId, order.CarriedOutByUserId, order.ClosedByUserId, order.Lift?.ConfirmedByUserId }
            .OfType<Guid>();

    public IReadOnlyList<ReportSection> Sections() =>
        [Order(), Records(), NotCleared(), CopiesThatLeft(), OtherRecords(), .. LeftToDo(), Signing()];

    private ReportSection Order()
    {
        var steps = new List<IReadOnlyList<string?>>
        {
            // One the system wrote again by its journal (WriteAgain) has nobody who logged it, and the day that did it is on the paper alone.
            order.LoggedByUserId == Guid.Empty
                ? ["Logged", "Not known: the system wrote the order again after a restored backup", null]
                : Step("Logged", order.LoggedAtUtc, order.LoggedByUserId),
            Step("Records listed", order.ScopedAtUtc, order.ScopedByUserId),
            Step("Confirmed", order.ConfirmedAtUtc, order.ConfirmedByUserId),
            Step("Carried out", order.CarriedOutAtUtc, order.CarriedOutByUserId),
        };
        if (order.Status == CourtOrders.Verified)
            steps.Add(Step("Verified", order.ClosedAtUtc, order.ClosedByUserId));
        if (order.IsLifted)
            steps.Add(Step("Lifted by a later order", order.Lift!.ConfirmedAtUtc, order.Lift.ConfirmedByUserId));
        return new ReportSection(PrintSections.Front, "The order",
        [
            new ReportFields(
            [
                new("Agency's order number", order.DisplayNumber),
                new("Order", CourtOrderViews.KindLabel(order.KindCode)),
                new("Authority", CourtOrderKinds.FindAny(order.KindCode)?.Authority ?? order.Authority),
                new("Court", order.Court),
                new("Cause number", order.CauseNumber),
                new("County", order.County),
                new("Person named in the order", order.SubjectName),
                new("Date of birth", Day(order.SubjectDateOfBirth)),
                new("Signed", Day(order.SignedOn)),
                new("Final", Day(order.FinalOn)),
                new("Received by the agency", Day(order.ReceivedOn)),
            ]),
            new ReportTable(["Step", "When", "By"], steps, Widths: [2f, 2f, 2f]),
            .. order.IsLifted
                ? [new ReportNote("The order was lifted. The marks it put on the records were taken off that day.")]
                : order.IsLiftToRepeat
                    ? [new ReportNote("The order was lifted once, and a restored backup lost that. It is in force until it is lifted again.")]
                    : Array.Empty<ReportBlock>(),
            .. order.Letters.Count == 0 ? Array.Empty<ReportBlock>() :
            [
                new ReportTable(["Letter to the court", "Sent on", "How"],
                    order.Letters.OrderBy(l => l.SentOn).ThenBy(l => l.Kind, StringComparer.Ordinal)
                        .Select(l => (IReadOnlyList<string?>)
                        [
                            CourtOrders.LetterLabel(l.Kind) + (l.IsOfEarlierReceipt ? ", about the order as it first arrived" : ""), Day(l.SentOn), Words(l.Method),
                        ]).ToList(),
                    Widths: [2f, 2f, 2f]),
            ],
        ]);

        IReadOnlyList<string?> Step(string step, DateTime? at, Guid? by) =>
            [step, at is { } when ? p.Time(when) : "Not recorded",
                // Who carried it out is not in the journal, by which the system does it again after a restore (D29).
                by is { } who ? names.GetValueOrDefault(who, "Unknown user") : at is null ? null : "Not known since a backup was restored"];
    }

    /// <summary>What was done with each record, and what was found of it and cleared in each part of the system.</summary>
    private ReportSection Records()
    {
        var ofLine = counts.ToLookup(c => c.LineId);
        return new ReportSection("records", "What was done",
        [
            new ReportTable(["No.", "Record", "What was done", "Done"],
                _lines.Select((l, i) => (IReadOnlyList<string?>)[Number(i), Record(l.RecordType, l.RecordNumber), Done(l), l.DoneAtUtc is { } at ? p.AgencyDate(at) : null]).ToList(),
                "No record is on this order.", [0.4f, 1.6f, 4f, 1f]),
            new ReportNote("What the system held of each record, and what it cleared. A part of the system that held nothing of a record is not listed."),
            new ReportTable(["No.", "Part of the system", "Found", "Cleared"],
                _lines.SelectMany((l, i) => ofLine[l.Id].GroupBy(c => Store(c.Store)).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (IReadOnlyList<string?>)
                [
                    Number(i), g.Key, Text($"{g.Sum(c => c.Found)}"),
                    // A mark on a record that stays is what the order asked for: nothing of it went.
                    g.First().Store == CourtOrderStoreRules.RestrictionMarks && !CourtOrders.TakesAway(l.Disposition) ? "Marked" : Text($"{g.Sum(c => c.Cleared)}"),
                ])).ToList(),
                "Nothing was found to clear.", [0.4f, 4f, 0.8f, 0.8f]),
            .. textsLeft == 0 ? Array.Empty<ReportBlock>() :
                [new ReportNote(Text($"Text on other records: {textsLeft} read by a person and left as {(textsLeft == 1 ? "it is" : "they are")}."))],
        ]);
    }

    /// <summary>What the system does not reach, each with why (D27): said of every order, so that a part nobody has cleared is never left unmentioned.</summary>
    private ReportSection NotCleared()
    {
        var rows = counts.Where(c => c.Cleared < c.Found)
            .GroupBy(c => Store(c.Store)).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (IReadOnlyList<string?>)[Text($"{g.Key}: {g.Sum(c => c.Found - c.Cleared)}"), Why(g.First().Store, g.Sum(c => c.Found - c.Cleared))]).ToList();
        rows.Add(["Backups of the system", Backups()]);
        rows.AddRange(host.PreservedBackups.Select(b => (IReadOnlyList<string?>)["Copy preserved for a security incident", b]));
        if (host.OtherCopies.Count == 0)
            rows.Add(["Other copies the host keeps", "Not stated by the host."]);
        rows.AddRange(host.OtherCopies.Select(c => (IReadOnlyList<string?>)["Other copy the host keeps", c]));
        rows.Add(["Server logs", "They hold the names of requests and internal ids, and nothing a record says. The host deletes them on its own schedule."]);
        rows.Add(["Paper prints and downloaded files", "The system cannot call them back. Those it knows of are listed under \"Copies that left the agency\"."]);
        rows.Add(
        [
            "The system's journal of what was carried out",
            "It holds internal ids and check values, and no name, date of birth or number of the person. By it the order is carried out again when an older backup is restored, "
            + "so it is kept, and its file has to be backed up apart from the databases.",
        ]);
        return new ReportSection("not-cleared", "What is not cleared, and why", [new ReportTable(["What", "Why"], rows, Widths: [2f, 5f])]);
    }

    private string Why(string store, int left) => store switch
    {
        "NibrsSubmissionFiles" => $"The file as it was sent to the state's crime reporting program. It cannot be changed and still be what was sent. {Months(left)}".TrimEnd(),
        "NibrsSubmissionResponses" => $"What the state answered about such a file, as it came. It cannot be changed and still be the answer. {Months(null)}".TrimEnd(),
        CourtOrderStoreRules.PeopleOnReports =>
            "The person stays on the report in another role than the one the order was carried out on, by the agency's decision. What the report says of them in that role stays.",
        "InterfaceMessageContents" => "What another system sent this agency, as it came. It is deleted once the time the agency keeps such messages is over.",
        "AuditTrailEntries" or "AuditEntrySubjects" =>
            "The order was carried out before the system emptied its audit trail of such a record. It does so by itself when it starts again.",
        _ => "Not cleared when the order was carried out. Somebody has to look at what is left here.",
    };

    /// <summary>
    /// The months of the kept state files (amendment A1): the register says them on the copies that went to the state. One it knows no month of is counted, never
    /// left out.
    /// </summary>
    /// <param name="files">How many files there are; null for the answers, of which one file can have several.</param>
    private string Months(int? files)
    {
        // By the submission: one that holds two of the order's records is one copy, and a month can have several.
        var sent = copies.Copies.Where(c => c.Kind == CourtOrders.StateReportCopy && c.Reference is not null)
            .Select(c => CourtOrderCopies.Submission().Match(c.Reference!)).Where(m => m.Success).Select(m => (Whole: m.Value, Month: m.Groups[1].Value, Year: m.Groups[2].Value))
            .Distinct().ToList();
        var months = sent.OrderBy(m => m.Year, StringComparer.Ordinal).ThenBy(m => m.Month, StringComparer.Ordinal).Select(m => $"{m.Month}/{m.Year}").Distinct().ToList();
        var said = months.Count == 0 ? "" : $"Reported for {string.Join(", ", months)}.";
        return files > sent.Count ? Text($"{said} The register does not say the month of {files - sent.Count} of them.").TrimStart() : said;
    }

    private string Backups()
    {
        // The last of it can have gone later: a file, or what a restored backup had brought back. A backup made in between holds that.
        var gone = order.LastClearedAtUtc is { } later && later > order.CarriedOutAtUtc ? later : order.CarriedOutAtUtc ?? default;
        var on = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(gone, DateTimeKind.Utc), p.Zone));
        var kept = host.BackupRetentionDays is { } days
            ? Text($"Each is kept {days} {(days == 1 ? "day" : "days")}, so the last of them is deleted by {Day(on.AddDays(days))}")
            : "How long each is kept is not stated by the host. Each is deleted in its time";
        return $"One made before {Day(on)}, or on that day, can still hold the records as they were. {kept}, {PreservedCopies}.{(host.PreservedBackups.Count == 0 ? " The host names no such copy." : "")}";
    }

    private ReportSection CopiesThatLeft()
    {
        var number = _lines.Select((l, i) => (l.Id, At: i)).ToDictionary(x => x.Id, x => x.At);
        return new ReportSection("copies", "Copies that left the agency",
        [
            new ReportTable(["Copy", "To", "On", "Number and format", "By", "Records"],
                copies.Copies.Select(c => (IReadOnlyList<string?>)
                [
                    c.KindLabel, c.Recipient ?? "Not recorded", Day(c.On), string.Join(", ", new[] { c.Reference, c.Format }.Where(t => !string.IsNullOrWhiteSpace(t))),
                    c.ByUserId is null ? null : c.ByName ?? "Unknown user", string.Join(", ", c.LineIds.Select(id => number[id]).Order().Select(Number)),
                ]).ToList(),
                "The system knows of none.", [1.6f, 1.8f, 0.9f, 1.8f, 1.3f, 0.7f]),
            .. copies.HiddenCopyCount == 0 ? Array.Empty<ReportBlock>() :
            [
                new ReportNote(Text($"{copies.HiddenCopyCount} more {(copies.HiddenCopyCount == 1 ? "copy is of a report" : "copies are of reports")} that whoever printed this certificate cannot open, and {(copies.HiddenCopyCount == 1 ? "is" : "are")} not listed.")),
            ],
            new ReportNote("The agency tells whoever has a copy; the system does not."),
            .. CourtOrderCopies.NeverKnown.Append("Labels and hand-off receipts for evidence are not listed.").Select(t => new ReportNote(t)),
        ]);
    }

    /// <summary>The records of this person, or that looked like this person's, that the order was not carried out on.</summary>
    private ReportSection OtherRecords()
    {
        var listed = order.SetAsides.Where(a => setAsides.Contains(a.Id) && NotCovered.ContainsKey(a.Reason)).ToList();
        // Whatever the reason: which of the reasons it was would tell something of a record the caller cannot open.
        var hidden = order.SetAsides.Count(a => !setAsides.Contains(a.Id));
        var blocks = new List<ReportBlock>
        {
            new ReportTable(["Record", "Why it stays as it is"],
                listed.OrderBy(a => a.RecordType, StringComparer.Ordinal).ThenBy(a => a.RecordNumber).ThenBy(a => a.Id)
                    .Select(a => (IReadOnlyList<string?>)[Record(a.RecordType, a.RecordNumber), NotCovered[a.Reason]]).ToList(),
                "None.", [2f, 4f]),
        };
        if (hidden > 0)
            blocks.Add(new ReportNote(Text($"{hidden} more {(hidden == 1 ? "record was" : "records were")} looked at and left as {(hidden == 1 ? "it is" : "they are")}. Whoever printed this certificate cannot open {(hidden == 1 ? "it" : "them")}, so neither the number nor the reason is given.")));
        if (foundSince > 0)
            blocks.Add(new ReportNote(Text($"The search finds {foundSince} {(foundSince == 1 ? "record" : "records")} that nobody has decided since the order was carried out. The order was not carried out on {(foundSince == 1 ? "it" : "them")}.")));
        if (sealedApart > 0)
            blocks.Add(new ReportNote(Text($"{sealedApart} more {(sealedApart == 1 ? "record" : "records")} the search finds {(sealedApart == 1 ? "is" : "are")} not on this order and {(sealedApart == 1 ? "is" : "are")} sealed already.")));
        return new ReportSection("not-covered", "Records found that this order does not cover", blocks);
    }

    /// <summary>What an order for mistaken identity leaves for a person to do on the records that stay (PR 8b).</summary>
    private IEnumerable<ReportSection> LeftToDo()
    {
        var records = _lines.Select((l, i) => (Line: l, At: i)).Where(x => x.Line.Disposition == CourtOrders.ReIdentify).Select(x => Number(x.At)).ToList();
        if (records.Count == 0)
            yield break;
        yield return new ReportSection("to-do", "Left for a person to do",
        [
            new ReportNote($"On {(records.Count == 1 ? "record" : "records")} {string.Join(", ", records)} the person was taken out of a record made under a mistaken identity. These are entered by hand afterwards:"),
            new ReportNote("For an arrest or a citation: the arrested person's age, sex, race, ethnicity and residence for the state's crime report. The report waits until they are entered."),
            new ReportNote("For a photograph that stayed with the arrest: the name record of whoever was in fact arrested."),
        ]);
    }

    private static ReportSection Signing() => new("signing", "Signed for the agency",
    [
        new ReportSigning(
        [
            new ReportSigningPart("This certificate says what the agency's records system stored when the order was carried out. The agency keeps no copy of it in the system."),
            new ReportSigningPart(null, "Signature, for the agency"),
            new ReportSigningPart(null, "Name and title"),
            new ReportSigningPart(null, "Date"),
        ]),
    ]);

    private string Done(CourtOrderScopeLine line)
    {
        if (line.DoneAtUtc is null)
            return "Not done yet";
        // Whatever this order did with it: nothing of that stands any more (B11 (4)).
        if (line.IsEndedAsRemoved)
            return "Removed since, under another order";
        return line.Disposition switch
        {
            CourtOrders.Remove => "Removed",
            CourtOrders.Obliterate when _staysOn.Contains(line.Id) =>
                "The person was taken out of it in part: they stay on it in another role, by the agency's decision. The record stays, because it concerns others",
            CourtOrders.Obliterate => "The person was taken out of it. The record stays, because it concerns others",
            CourtOrders.ReIdentify when _staysOn.Contains(line.Id) =>
                "The person was taken out of it in part, as a mistaken identity: they stay on it in another role, by the agency's decision. The record stays",
            CourtOrders.ReIdentify => "The person was taken out of it: a mistaken identity. The record stays",
            CourtOrders.Restrict => line.RecordType == CourtOrders.CaseRecord ? "Not disclosed to the public, with its report" : "Marked: not disclosed to the public",
            CourtOrders.Seal => line.RecordType == CourtOrders.CaseRecord ? "Sealed, with its report" : "Sealed",
            CourtOrders.Retain when line.EndedAtUtc is { } ended => $"Kept, as the order allows. It was closed until {p.AgencyDate(ended)}",
            CourtOrders.Retain when line.IsRetainedClosed => "Kept, as the order allows, and closed to all but the agency's custodians of records",
            CourtOrders.Retain => "Kept in use, as the order allows",
            CourtOrders.Exempt => "Left as it is: the order does not reach it",
            _ => Words(line.Disposition),
        };
    }

    private static string Record(string type, long? number) => type switch
    {
        CourtOrders.CaseRecord => "Case of a report",
        CourtOrders.NameRecord => $"Name record {Plain(number)}".TrimEnd(),
        CourtOrders.IncidentRecord => $"Incident report {Plain(number)}".TrimEnd(),
        _ => $"{Words(type)} {Plain(number)}".TrimEnd(),
    };

    /// <summary>
    /// What the records of other kinds are counted under, together and for every reader: who can open the arrest need not be able to open a warrant on it, or know
    /// that somebody on its report has a protected name (D8). The words are the same whichever of them there are.
    /// </summary>
    internal const string OtherParts =
        "Records of other kinds that named it (warrants, protection orders, field contacts, calls, evidence, requests for records), protected names, and who could open it";

    private static readonly IReadOnlySet<string> WhoCouldOpenIt = new HashSet<string>(StringComparer.Ordinal)
    {
        "VictimPseudonyms", "VictimPseudonymDuties", "RecordAccessGrants", "RecordAccessListEntries", "RecordRestrictionLedger", "RestrictedRefusalChecks",
    };

    /// <summary>A part of the system in words, from its table's name: "ArrestChargeLinks" is "Arrest charge links".</summary>
    internal static string Store(string table) => table switch
    {
        _ when WhoCouldOpenIt.Contains(table) || CourtOrderStoreCatalog.Find(table)?.Class == CourtOrderStoreClass.OtherRecord => OtherParts,
        CourtOrderStoreRules.RestrictionMarks => "Marks that restrict the record",
        CourtOrderStoreRules.NamesOfSealedRecords => "Name records",
        _ => Words(table).Replace("Nibrs", "NIBRS", StringComparison.Ordinal),
    };

    private static string Words(string code) => WordStart().Replace(code, m => $" {m.Value.ToLowerInvariant()}");

    private static string Number(int at) => Text($"{at + 1}");

    private static string Plain(long? number) => number?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string? Day(DateOnly? day) => day?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex("(?<!^)[A-Z]")]
    private static partial Regex WordStart();
}
