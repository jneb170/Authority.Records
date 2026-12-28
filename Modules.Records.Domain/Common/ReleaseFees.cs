using System.Globalization;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// What a state's law fixes about the cost of a public information request (roadmap 3.4, post-MVP 17 PR 2): the amounts,
/// the counts of days and each citation. Texas: Gov't Code ch. 552 subchapter F, read on tcss.legis.texas.gov, and 1 Tex.
/// Admin. Code ch. 70 as reprinted in the Attorney General's Public Information Act Handbook 2026, both read 24 and
/// 27 December 2026. Null on a <see cref="StateProfile"/> where no law is on file: the calculator then applies no rule.
/// Where the rule and the statute differ the stricter for the agency is kept (see <c>Documents/specs/3.4-letters-and-fees.md</c>).
/// </summary>
public sealed record ReleaseFeeRules
{
    /// <summary>A written itemized statement comes first when the charge will exceed this (552.2615(a)); with none sent, no more may be collected (1 TAC 70.7(a)).</summary>
    public required long StatementOverCents { get; init; }
    public required string StatementCitation { get; init; }
    public required string NoStatementCitation { get; init; }

    /// <summary>Paper pages up to which only the charge per page may be made (552.261(a)).</summary>
    public required int PagesWithoutLabor { get; init; }
    public required string PagesWithoutLaborCitation { get; init; }

    /// <summary>Business days after a statement is sent within which the requester answers in writing, or the request is withdrawn (552.2615(b)).</summary>
    public required int AnswerBusinessDays { get; init; }
    public required string AnswerCitation { get; init; }

    /// <summary>An updated statement is due when the estimate will exceed the statement by this percent or more (552.2615(c)); the final charge stays under it (552.2615(d)(2)).</summary>
    public required int UpdatedStatementPercent { get; init; }
    public required string UpdatedStatementCitation { get; init; }
    public required string FinalChargeCitation { get; init; }

    /// <summary>A deposit may be required when the estimate exceeds this (552.263(a)(2)(A): more than 15 full-time employees).</summary>
    public required long DepositOverCents { get; init; }

    /// <summary>The same for a body with fewer than 16 full-time employees (552.263(a)(2)(B)).</summary>
    public required long SmallBodyDepositOverCents { get; init; }
    public required string DepositCitation { get; init; }

    /// <summary>A deposit for earlier unpaid amounts may be required when they exceed this (552.263(c); 1 TAC 70.7(f): statements provided and accepted).</summary>
    public required long EarlierUnpaidOverCents { get; init; }
    public required string EarlierUnpaidCitation { get; init; }

    /// <summary>A deposit under 552.263(a) not made before this business day after it is required: withdrawn (552.263(f)).</summary>
    public required int DepositBusinessDays { get; init; }
    public required string DepositUnpaidCitation { get; init; }

    /// <summary>The request counts as received on the day the deposit is (552.263(e)); a change made in answer is a separate request (552.263(e-1)).</summary>
    public required string DepositReceivedCitation { get; init; }
    public required string ChangedAfterDepositCitation { get; init; }

    /// <summary>Days after the requester is told of the charges by which they are paid, or the request is withdrawn (552.221(e)).</summary>
    public required int UnpaidWithdrawalDays { get; init; }
    public required string UnpaidWithdrawalCitation { get; init; }

    /// <summary>Business days after the requester's written answer within which the information is produced, or a later date and hour certified (1 TAC 70.7(h)).</summary>
    public required int ProductionAfterAnswerBusinessDays { get; init; }
    public required string ProductionAfterAnswerCitation { get; init; }

    /// <summary>A local body may charge up to this percent more than the state's amounts (552.262(a)).</summary>
    public required int LocalCeilingPercent { get; init; }
    public required string LocalCeilingCitation { get; init; }

    public required string WaiverCitation { get; init; }
    public required string CombiningCitation { get; init; }
    public required string LaborStatementCitation { get; init; }
    public required string RatesCitation { get; init; }
    public required string LaborCitation { get; init; }
    public required string OverheadCitation { get; init; }
    public required string RedactionCitation { get; init; }
    public required string ReviewCitation { get; init; }

    /// <summary>The state's own amounts, in cents (and the overhead in percent).</summary>
    public required ReleaseFeeRates StateRates { get; init; }

    /// <summary>The most an agency may set for one rate: the state's amount and the percent a local body may add, exact and rounded down to the cent.</summary>
    public long Ceiling(string rate) =>
        rate == ReleaseFees.OverheadPercent
            ? StateRates[rate] // a percent of labor that may itself be 25 percent higher; a higher percent would pass the limit
            : StateRates[rate] * (100 + LocalCeilingPercent) / 100;

    /// <summary>The deposit threshold for this agency.</summary>
    public long DepositOver(bool largeStaff) => largeStaff ? DepositOverCents : SmallBodyDepositOverCents;

    public static ReleaseFeeRules Texas { get; } = new()
    {
        StatementOverCents = 40_00,
        StatementCitation = "Gov't Code 552.2615(a)",
        NoStatementCitation = "1 Tex. Admin. Code 70.7(a)",
        PagesWithoutLabor = 50,
        PagesWithoutLaborCitation = "Gov't Code 552.261(a)",
        AnswerBusinessDays = 10,
        AnswerCitation = "Gov't Code 552.2615(b)",
        UpdatedStatementPercent = 20,
        UpdatedStatementCitation = "Gov't Code 552.2615(c)",
        FinalChargeCitation = "Gov't Code 552.2615(d)",
        DepositOverCents = 100_00,
        SmallBodyDepositOverCents = 50_00,
        DepositCitation = "Gov't Code 552.263(a)",
        EarlierUnpaidOverCents = 100_00,
        EarlierUnpaidCitation = "Gov't Code 552.263(c); 1 Tex. Admin. Code 70.7(f)",
        DepositBusinessDays = 10,
        DepositUnpaidCitation = "Gov't Code 552.263(f)",
        DepositReceivedCitation = "Gov't Code 552.263(e)",
        ChangedAfterDepositCitation = "Gov't Code 552.263(e-1)",
        UnpaidWithdrawalDays = 60,
        UnpaidWithdrawalCitation = "Gov't Code 552.221(e)",
        ProductionAfterAnswerBusinessDays = 10,
        ProductionAfterAnswerCitation = "1 Tex. Admin. Code 70.7(h)",
        LocalCeilingPercent = 25,
        LocalCeilingCitation = "Gov't Code 552.262(a)",
        WaiverCitation = "Gov't Code 552.267",
        CombiningCitation = "Gov't Code 552.261(e)",
        LaborStatementCitation = "Gov't Code 552.261(b)",
        RatesCitation = "1 Tex. Admin. Code 70.3",
        LaborCitation = "1 Tex. Admin. Code 70.3(d)(2)",
        OverheadCitation = "1 Tex. Admin. Code 70.3(e)",
        RedactionCitation = "1 Tex. Admin. Code 70.3(d)(4)",
        ReviewCitation = "1 Tex. Admin. Code 70.3(d)(3)",
        StateRates = new ReleaseFeeRates(new Dictionary<string, long>
        {
            [ReleaseFees.StandardPage] = 10, // 70.3(b)(1): $.10 a page, each side with information a page
            [ReleaseFees.OversizePage] = 50, // 70.3(b)(2)(L)
            [ReleaseFees.Disc] = 1_00, // 70.3(b)(2)(A), (E), (F): diskette, CD-RW, CD-R
            [ReleaseFees.Dvd] = 3_00, // 70.3(b)(2)(G)
            [ReleaseFees.VhsTape] = 2_50, // 70.3(b)(2)(J)
            [ReleaseFees.AudioCassette] = 1_00, // 70.3(b)(2)(K)
            [ReleaseFees.Labor] = 15_00, // 70.3(d)(1), an hour
            [ReleaseFees.Programming] = 28_50, // 70.3(c)(1), an hour
            [ReleaseFees.OverheadPercent] = 20, // 70.3(e)(3), percent of labor and programming
            [ReleaseFees.Mainframe] = 10_00, // 70.3(h)(3), a CPU minute
            [ReleaseFees.Midsize] = 1_50, // a CPU minute
            [ReleaseFees.ClientServer] = 2_20, // a clock hour
            [ReleaseFees.Pc] = 1_00, // a clock hour
        }),
    };
}

/// <summary>
/// An agency's rates for copies of public information, in whole cents (the overhead in percent), by
/// <see cref="ReleaseFees.Rated"/> code. Stored in the setting <see cref="ConfigurationKeys.ReleaseFeeRates"/> as
/// <c>StandardPage=10,OversizePage=50,…</c>, and on each statement as it was when the statement was made.
/// </summary>
public sealed class ReleaseFeeRates
{
    private readonly Dictionary<string, long> _cents;

    public ReleaseFeeRates(IReadOnlyDictionary<string, long> cents)
    {
        ArgumentNullException.ThrowIfNull(cents);
        _cents = ReleaseFees.Rated.ToDictionary(r => r.Code, r => cents.TryGetValue(r.Code, out var value) ? value : 0L);
    }

    public long this[string rate] => _cents.TryGetValue(rate, out var value) ? value : 0;

    /// <summary>The largest amount one rate holds: $10,000, which no state amount comes near.</summary>
    public const long MaxCents = 10_000_00;

    /// <summary>Null when the text is not a full list of rates, each a whole number from 0 to <see cref="MaxCents"/> (the overhead to 100).</summary>
    public static ReleaseFeeRates? TryParse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var read = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var at = part.IndexOf('=');
            if (at <= 0)
                return null;
            var code = ReleaseFees.Rated.FirstOrDefault(r => string.Equals(r.Code, part[..at].Trim(), StringComparison.OrdinalIgnoreCase))?.Code;
            if (code is null || read.ContainsKey(code)
                || !long.TryParse(part[(at + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var cents)
                || cents > (code == ReleaseFees.OverheadPercent ? 100 : MaxCents))
                return null;
            read[code] = cents;
        }
        return read.Count == ReleaseFees.Rated.Count ? new ReleaseFeeRates(read) : null;
    }

    public override string ToString() =>
        string.Join(",", ReleaseFees.Rated.Select(r => $"{r.Code}={_cents[r.Code].ToString(CultureInfo.InvariantCulture)}"));

    /// <summary>The rates above what the state's law lets this agency charge, in words; empty where no law is on file.</summary>
    public IReadOnlyList<string> Over(ReleaseFeeRules? rules) =>
        rules is null
            ? []
            : ReleaseFees.Rated
                .Where(r => _cents[r.Code] > rules.Ceiling(r.Code))
                .Select(r => r.Code == ReleaseFees.OverheadPercent
                    ? $"{r.Label} is at most {rules.Ceiling(r.Code)} percent ({rules.OverheadCitation})."
                    : $"{r.Label} is at most {ReleaseFees.Money(rules.Ceiling(r.Code))}: the state's {ReleaseFees.Money(rules.StateRates[r.Code])} and {rules.LocalCeilingPercent} percent ({rules.LocalCeilingCitation}).")
                .ToList();
}

/// <summary>One rate an agency confirms: its code, how a screen names it, and what one unit is.</summary>
public sealed record ReleaseFeeRate(string Code, string Label, string Unit);

/// <summary>One line as the clerk gives it.</summary>
/// <param name="Kind">One of <see cref="ReleaseFees.LineKinds"/>.</param>
/// <param name="Quantity">Pages or items; quarter hours of labor or programming; seconds of computer time. Not used at cost.</param>
/// <param name="CostCents">The amount of a line charged at cost or set by another law.</param>
/// <param name="Purpose">For labor, one of <see cref="ReleaseFees.LaborPurposes"/>.</param>
/// <param name="Note">The clerk's words: what the supplies are, the citation of the other law.</param>
public sealed record ReleaseFeeLineInput(string Kind, long Quantity, long? CostCents = null, string? Purpose = null, string? Note = null);

/// <summary>What a statement letter says of its estimate.</summary>
/// <param name="LessCostlyWay">A cheaper way to see the records, in the clerk's words; null when there is none.</param>
/// <param name="ReplacesNumber">For an updated statement: the number of the estimate the requester has, with the day it was sent and its amount.</param>
public sealed record ReleaseFeeStatementFacts(
    long TotalCents, string? LessCostlyWay = null, string? ReplacesNumber = null, DateOnly? ReplacesSentOn = null, long? ReplacesCents = null);

/// <summary>One line as worked out. <paramref name="Rule"/> says in words why the law changed it, where it did.</summary>
/// <param name="CostCents">What the clerk typed for a line at cost, kept where the law charges nothing for it.</param>
public sealed record ReleaseFeeLineResult(
    string Kind, string? Purpose, long Quantity, long? RateCents, long AmountCents, string? Rule, string? Note, long? CostCents = null);

/// <summary>An estimate or a final charge worked out: its lines in the order they print, and the total.</summary>
public sealed record ReleaseFeeResult(IReadOnlyList<ReleaseFeeLineResult> Lines, long TotalCents, bool PageRuleApplied);

/// <summary>
/// The cost of a public information request (roadmap 3.4): pure arithmetic in whole cents, rounded half up at each
/// line, never in floating point. It never looks at who asks or why (Texas: Gov't Code 552.222(b)).
/// </summary>
public static class ReleaseFees
{
    // ---- Lines: stored as written ----

    public const string StandardPage = "StandardPage";
    public const string OversizePage = "OversizePage";
    public const string Disc = "Disc";
    public const string Dvd = "Dvd";
    public const string VhsTape = "VhsTape";
    public const string AudioCassette = "AudioCassette";

    /// <summary>Other electronic media and specialty paper, at what it cost (70.3(b)(2)(B) to (D), (H), (I), (M)).</summary>
    public const string OtherMedia = "OtherMedia";
    public const string Labor = "Labor";
    public const string Programming = "Programming";
    public const string Mainframe = "Mainframe";
    public const string Midsize = "Midsize";
    public const string ClientServer = "ClientServer";
    public const string Pc = "Pc";

    /// <summary>Worked out, never typed: a percent of the labor and programming charged.</summary>
    public const string Overhead = "Overhead";
    public const string Retrieval = "Retrieval";
    public const string Supplies = "Supplies";
    public const string Postage = "Postage";
    public const string CardFee = "CardFee";

    /// <summary>A charge another law sets (a crash report, a body-worn camera recording, looking at records): the amount and the citation are typed.</summary>
    public const string OtherLaw = "OtherLaw";

    /// <summary>The rate code of the overhead: a percent, not an amount.</summary>
    public const string OverheadPercent = "OverheadPercent";

    /// <summary>The lines a clerk can add, in the order they print.</summary>
    public static readonly IReadOnlyList<string> LineKinds =
    [
        StandardPage, OversizePage, Disc, Dvd, VhsTape, AudioCassette, OtherMedia, Labor, Programming, Mainframe, Midsize,
        ClientServer, Pc, Retrieval, Supplies, Postage, CardFee, OtherLaw,
    ];

    /// <summary>Lines whose amount is typed: what the thing cost, or what another law sets.</summary>
    public static readonly IReadOnlySet<string> AtCost =
        new HashSet<string>(StringComparer.Ordinal) { OtherMedia, Retrieval, Supplies, Postage, CardFee, OtherLaw };

    private static readonly IReadOnlySet<string> Paper = new HashSet<string>(StringComparer.Ordinal) { StandardPage, OversizePage };

    /// <summary>What stays when only the charge per page may be made: the pages, the postage, and what another law sets.</summary>
    private static readonly IReadOnlySet<string> KeptByPageRule =
        new HashSet<string>(StringComparer.Ordinal) { StandardPage, OversizePage, Postage, OtherLaw };

    private static readonly IReadOnlySet<string> Hours = new HashSet<string>(StringComparer.Ordinal) { Labor, Programming };

    /// <summary>Seconds in the unit a computer's rate is for: a CPU minute, or a clock hour.</summary>
    private static readonly IReadOnlyDictionary<string, int> ComputerUnitSeconds =
        new Dictionary<string, int>(StringComparer.Ordinal) { [Mainframe] = 60, [Midsize] = 60, [ClientServer] = 3600, [Pc] = 3600 };

    /// <summary>The rates an agency confirms, in the order the page lists them.</summary>
    public static readonly IReadOnlyList<ReleaseFeeRate> Rated =
    [
        new(StandardPage, "Standard paper copy", "a page"),
        new(OversizePage, "Oversize paper copy", "a page"),
        new(Disc, "CD or diskette", "each"),
        new(Dvd, "DVD", "each"),
        new(VhsTape, "VHS video cassette", "each"),
        new(AudioCassette, "Audio cassette", "each"),
        new(Labor, "Labor", "an hour"),
        new(Programming, "Programming", "an hour"),
        new(OverheadPercent, "Overhead", "percent of labor"),
        new(Mainframe, "Mainframe computer", "a CPU minute"),
        new(Midsize, "Midsize computer", "a CPU minute"),
        new(ClientServer, "Client/server system", "a clock hour"),
        new(Pc, "PC or LAN", "a clock hour"),
    ];

    public static string LineLabel(string kind) => kind switch
    {
        StandardPage => "Standard paper copies",
        OversizePage => "Oversize paper copies",
        Disc => "CD or diskette",
        Dvd => "DVD",
        VhsTape => "VHS video cassette",
        AudioCassette => "Audio cassette",
        OtherMedia => "Other media or specialty paper, at cost",
        Labor => "Labor",
        Programming => "Programming",
        Mainframe => "Mainframe computer time",
        Midsize => "Midsize computer time",
        ClientServer => "Client/server computer time",
        Pc => "PC or LAN computer time",
        Overhead => "Overhead",
        Retrieval => "Retrieval from remote storage, at cost",
        Supplies => "Supplies, at cost",
        Postage => "Postage and shipping",
        CardFee => "Card company's transaction fee",
        OtherLaw => "Charge set by another law",
        _ => kind,
    };

    // ---- What labor was for ----

    /// <summary>Locating, compiling, manipulating data and reproducing (70.3(d)(1)).</summary>
    public const string LocateAndCopy = "LocateAndCopy";

    /// <summary>Blacking out what a mandatory exception makes confidential, on a page that also holds public information (70.3(d)(4)).</summary>
    public const string RedactMandatory = "RedactMandatory";

    /// <summary>Deciding what to withhold, or preparing a request for a ruling: never charged (70.3(d)(3)).</summary>
    public const string DecideOrRuling = "DecideOrRuling";

    /// <summary>Blacking out what the agency chooses to withhold: never charged (70.3(d)(4) covers mandatory exceptions only).</summary>
    public const string RedactChosen = "RedactChosen";

    public static readonly IReadOnlyList<string> LaborPurposes = [LocateAndCopy, RedactMandatory, DecideOrRuling, RedactChosen];

    public static string LaborPurposeLabel(string? purpose) => purpose switch
    {
        LocateAndCopy => "Locating, compiling and copying",
        RedactMandatory => "Blacking out what a mandatory exception makes confidential",
        DecideOrRuling => "Deciding what to withhold, or asking for a ruling",
        RedactChosen => "Blacking out what the agency chooses to withhold",
        _ => "",
    };

    // ---- Limits on what is typed ----

    public const int MaxLines = 40;
    public const long MaxQuantity = 1_000_000;
    public const long MaxCostCents = 1_000_000_00;
    public const int NoteMaxLength = 200;

    /// <summary>
    /// Works the lines out at the agency's rates. <paramref name="rules"/> null: no law is on file, so every line is
    /// charged as typed. <paramref name="separateBuildingsOrRemoteStorage"/>: the pages are in two or more buildings that
    /// are not connected, or in a remote storage facility (Texas: 552.261(a)(1), (2)).
    /// </summary>
    public static ReleaseFeeResult Calculate(
        IReadOnlyList<ReleaseFeeLineInput> lines, ReleaseFeeRates rates, ReleaseFeeRules? rules, bool separateBuildingsOrRemoteStorage)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(rates);
        if (lines.Count > MaxLines)
            throw new DomainException("release.fees.lines", $"A statement holds at most {MaxLines} lines.");
        foreach (var line in lines)
            Check(line);

        // Texas, 552.261(a): a request for 50 or fewer pages of paper records is charged by the page only. A request that
        // also asks for a disc, programming or computer time is not such a request (1 TAC 70.9, table 2).
        var pages = lines.Where(l => Paper.Contains(l.Kind)).Sum(l => l.Quantity);
        var paperOnly = lines.All(l => KeptByPageRule.Contains(l.Kind) || l.Kind is Labor or Retrieval or Supplies or CardFee);
        var pageRule = rules is not null && pages > 0 && pages <= rules.PagesWithoutLabor && paperOnly && !separateBuildingsOrRemoteStorage;
        var pageRuleWords = rules is null
            ? null
            : $"Not charged: {rules.PagesWithoutLabor} or fewer pages of paper are charged by the page only ({rules.PagesWithoutLaborCitation}).";

        var results = new List<ReleaseFeeLineResult>();
        long laborCharged = 0;
        foreach (var line in LineKinds.SelectMany(kind => lines.Where(l => l.Kind == kind)))
        {
            var note = Trim(line.Note);
            var purpose = line.Kind == Labor ? line.Purpose ?? LocateAndCopy : null;
            if (pageRule && !KeptByPageRule.Contains(line.Kind))
            {
                results.Add(new(line.Kind, purpose, line.Quantity, RateOf(line.Kind, rates), 0, pageRuleWords, note, CostOf(line)));
                continue;
            }
            if (rules is not null && purpose is DecideOrRuling or RedactChosen)
            {
                var why = purpose == DecideOrRuling
                    ? $"Not charged: no labor for deciding what to withhold or for asking for a ruling ({rules!.ReviewCitation})."
                    : $"Not charged: labor for blacking out is only for what a mandatory exception makes confidential ({rules!.RedactionCitation}).";
                results.Add(new(line.Kind, purpose, line.Quantity, rates[Labor], 0, why, note));
                continue;
            }

            long? rate = RateOf(line.Kind, rates);
            var amount = line.Kind switch
            {
                _ when AtCost.Contains(line.Kind) => line.CostCents ?? 0,
                Labor or Programming => HalfUp(line.Quantity * rate!.Value, 4),
                _ when ComputerUnitSeconds.TryGetValue(line.Kind, out var unit) => HalfUp(line.Quantity * rate!.Value, unit),
                _ => line.Quantity * rate!.Value,
            };
            if (Hours.Contains(line.Kind))
                laborCharged += amount;
            results.Add(new(line.Kind, purpose, line.Quantity, rate, amount, null, note, CostOf(line)));
        }

        // The overhead is a percent of the labor and programming actually charged, so there is none without them
        // (Texas: 70.3(e)(1), (3)). It prints after the last line of labor or programming.
        if (laborCharged > 0 && rates[OverheadPercent] > 0)
        {
            var overhead = new ReleaseFeeLineResult(
                Overhead, null, laborCharged, rates[OverheadPercent], HalfUp(laborCharged * rates[OverheadPercent], 100), null, null);
            results.Insert(results.FindLastIndex(r => Hours.Contains(r.Kind)) + 1, overhead);
        }

        return new ReleaseFeeResult(results, results.Sum(r => r.AmountCents), pageRule);
    }

    /// <summary>True when the charge needs the written itemized statement first (Texas: over $40).</summary>
    public static bool NeedsStatement(long totalCents, ReleaseFeeRules? rules) => rules is not null && totalCents > rules.StatementOverCents;

    /// <summary>True when a new estimate is so far above the statement last sent that an updated one is due (Texas: 20 percent or more).</summary>
    public static bool NeedsUpdatedStatement(long estimateCents, long statedCents, ReleaseFeeRules? rules) =>
        rules is not null && estimateCents * 100 >= statedCents * (100 + rules.UpdatedStatementPercent);

    /// <summary>True when a deposit may be asked for on an estimate of this size (Texas: over $100, or over $50 for a small body).</summary>
    public static bool DepositAllowed(long estimateCents, bool largeStaff, ReleaseFeeRules rules) => estimateCents > rules.DepositOver(largeStaff);

    /// <summary>True when a deposit for earlier unpaid amounts may be asked for.</summary>
    public static bool EarlierUnpaidDepositAllowed(long unpaidCents, bool statementsAccepted, ReleaseFeeRules rules) =>
        statementsAccepted && unpaidCents > rules.EarlierUnpaidOverCents;

    /// <summary>
    /// The most a final charge may be, and which statement sets it; null where no law is on file. A charge of the
    /// threshold or less is always allowed. <paramref name="firstCents"/>: the first statement sent, null when none
    /// was; <paramref name="updatedCents"/>: the last estimate sent that updated it, null when none was.
    /// </summary>
    public static (long MaxCents, string Why)? FinalChargeLimit(long? firstCents, long? updatedCents, ReleaseFeeRules? rules)
    {
        if (rules is null)
            return null;
        var floor = rules.StatementOverCents;
        if (updatedCents is { } updated)
            return (Math.Max(floor, updated), updated >= floor
                ? $"The final charge may not be more than the updated statement, {Money(updated)} ({rules.FinalChargeCitation}(1))."
                : $"The updated estimate is {Money(updated)}, so the final charge may not be more than {Money(floor)} ({rules.FinalChargeCitation}(1)).");
        if (firstCents is { } first)
        {
            // Under 20 percent more: the largest whole cent below first x 1.20. The rule's "more than 20%" (70.7(c)(2))
            // would allow exactly 20 percent; the statute's "20 percent or more" does not, and is kept.
            var under = (first * (100 + rules.UpdatedStatementPercent) - 1) / 100;
            return (Math.Max(floor, under),
                $"With no updated statement sent, the final charge stays under {rules.UpdatedStatementPercent} percent above the statement of {Money(first)}: at most {Money(under)} ({rules.FinalChargeCitation}(2)).");
        }
        return (floor, $"No itemized statement was sent, so no more than {Money(floor)} may be collected ({rules.NoStatementCitation}).");
    }

    /// <summary>
    /// What a Texas itemized statement of estimated charges must tell the requester, as the provision and words of it that
    /// <see cref="StatementParagraphs"/> prints (Gov't Code 552.2615(a) to (d) and 1 Tex. Admin. Code 70.7(a), read 28 December
    /// 2026). A test checks each, so a change of the wording fails until the law is read again.
    /// </summary>
    public static readonly IReadOnlyList<(string Statute, string Phrase)> TexasStatementRequirements =
    [
        ("552.2615(a)", "itemized"),
        ("552.2615(a)", "you may contact this office regarding that method"),
        ("70.7(a)(2)", "no less costly or no-cost way of viewing the information"),
        ("552.2615(a)(1)", "a mailing, facsimile transmission, or electronic mail address"),
        ("552.2615(a)(1)", "your choice which type of address to provide"),
        ("552.2615(a)(2)", "considered automatically withdrawn if you do not respond in writing"),
        ("552.2615(a)(2)", "any updated itemized statement"),
        ("552.2615(b)", "within 10 business days after the date the statement is sent to you"),
        ("552.2615(b)(1)", "you will accept the estimated charges"),
        ("552.2615(b)(2)", "you are modifying your request in response to this itemized statement"),
        ("552.2615(b)(3)", "you have sent to the Attorney General a complaint alleging that you have been overcharged"),
        ("552.2615(a)(3)", "by mail, in person, by facsimile transmission if this office is capable of receiving documents transmitted in that manner, or by electronic mail if this office has an electronic mail address"),
        ("552.2615(c)", "exceed this estimate by 20 percent or more"),
        ("552.2615(d)(1)", "If the actual charges exceed $40.00, they may not exceed the amount estimated in this updated itemized statement"),
        ("552.2615(d)(2)", "If the actual charges exceed $40.00, they may not exceed the amount estimated in an updated itemized statement"),
    ];

    /// <summary>
    /// The statements a letter that carries an estimate prints after its lines, fixed, with their facts filled in: what the
    /// state's law has the agency tell the requester (Texas: 552.2615(a) names the requester's duties under the section and
    /// the rights the whole section grants). The day the answer is due is not printed as a date: the letter cannot know at
    /// drawing when it will be sent.
    /// </summary>
    public static IReadOnlyList<string> StatementParagraphs(ReleaseFeeRules rules, ReleaseFeeStatementFacts facts)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(facts);
        var body = new List<string>();
        var over = Money(rules.StatementOverCents);
        if (facts.ReplacesNumber is { } before)
            body.Add($"This is an updated itemized statement. It replaces estimate {before}" +
                     (facts.ReplacesSentOn is { } sent ? $", provided to you on {ReleaseLetters.Day(sent)}" : "") +
                     (facts.ReplacesCents is { } was ? $", which estimated {Money(was)}" : "") + "." +
                     // Said only when it is so: an estimate worked out again for less, or for a little more, is not one (c) requires.
                     (facts.ReplacesCents is { } earlier && NeedsUpdatedStatement(facts.TotalCents, earlier, rules)
                         ? $" This office has determined that the charges will exceed that estimate by {rules.UpdatedStatementPercent} percent or more " +
                           "(Government Code section 552.2615(c))."
                         : ""));
        body.Add($"The charges for providing the copies you requested are estimated at {Money(facts.TotalCents)}, itemized above " +
                 "(Government Code section 552.2615(a)).");
        // The rule wants the statement to say whether there is one, so it speaks also when there is none (70.7(a)(2)).
        body.Add(!string.IsNullOrWhiteSpace(facts.LessCostlyWay)
            ? $"A less costly method of viewing the records is available: {facts.LessCostlyWay.Trim().TrimEnd('.')}. " +
              "If you wish, you may contact this office regarding that method."
            : "This office knows of no less costly or no-cost way of viewing the information.");
        body.Add("You must provide this office with a mailing, facsimile transmission, or electronic mail address to receive this itemized " +
                 "statement. It is your choice which type of address to provide.");
        body.Add("Your request is considered automatically withdrawn if you do not respond in writing to this itemized statement, and to any " +
                 $"updated itemized statement, within {rules.AnswerBusinessDays} business days after the date the statement is sent to you. Your written " +
                 "response must inform this office that: (1) you will accept the estimated charges; (2) you are modifying your request in " +
                 "response to this itemized statement; or (3) you have sent to the Attorney General a complaint alleging that you have been " +
                 "overcharged for being provided with a copy of the public information (Government Code section 552.2615(b)).");
        body.Add("You may deliver your written response to this office by mail, in person, by facsimile transmission if this office is capable " +
                 "of receiving documents transmitted in that manner, or by electronic mail if this office has an electronic mail address.");
        // After an updated statement the charge may not pass it at all, not even by less than 20 percent (552.2615(d)(1)).
        body.Add(facts.ReplacesNumber is not null
            ? $"If the actual charges exceed {over}, they may not exceed the amount estimated in this updated itemized statement. If this office " +
              "later determines, before it makes the copies available, that they will, it will send you another updated itemized statement, and the " +
              "same rule about responding in writing applies to it (Government Code section 552.2615(c), (d))."
            : $"If this office later determines, before it makes the copies available, that the charges will exceed this estimate by " +
              $"{rules.UpdatedStatementPercent} percent or more, it will send you an updated itemized statement, and the same rule about responding in " +
              $"writing applies to it. If the actual charges exceed {over}, they may not exceed the amount estimated in an updated itemized " +
              $"statement or, if none is sent, an amount that exceeds this estimate by {rules.UpdatedStatementPercent} percent or more " +
              "(Government Code section 552.2615(c), (d)).");
        return body;
    }

    /// <summary>
    /// True when a text holds 13 or more digits in a row, up to three spaces, dashes or dots between two digits aside (a
    /// number pasted from a web page or a mail has any of these): it may be a card or account number, which the system
    /// neither asks for nor keeps.
    /// </summary>
    public static bool LooksLikeCardNumber(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        var run = 0;
        var gap = 0;
        foreach (var c in text)
        {
            if (char.IsDigit(c))
            {
                run++;
                gap = 0;
                if (run >= 13)
                    return true;
            }
            else if (gap < 3 && (char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == UnicodeCategory.DashPunctuation || c is '.' or '\u00B7' or '\u2212'))
            {
                gap++;
            }
            else
            {
                run = 0;
                gap = 0;
            }
        }
        return false;
    }

    /// <summary>An amount in cents as it prints: $1,234.50.</summary>
    public static string Money(long cents) =>
        (cents < 0 ? "-" : "") + "$" + (Math.Abs(cents) / 100).ToString("N0", CultureInfo.InvariantCulture)
        + "." + (Math.Abs(cents) % 100).ToString("00", CultureInfo.InvariantCulture);

    /// <summary>A quantity as it prints for its line: pages, hours in quarters, or computer time.</summary>
    public static string QuantityText(string kind, long quantity) => kind switch
    {
        Labor or Programming => (quantity / 4m).ToString("0.##", CultureInfo.InvariantCulture) + (quantity == 4 ? " hour" : " hours"),
        Mainframe or Midsize or ClientServer or Pc => quantity < 60
            ? $"{quantity} seconds"
            : quantity % 3600 == 0 ? $"{quantity / 3600} h" : quantity % 60 == 0 ? $"{quantity / 60} min" : $"{quantity / 60} min {quantity % 60} s",
        StandardPage or OversizePage => quantity == 1 ? "1 page" : $"{quantity.ToString("N0", CultureInfo.InvariantCulture)} pages",
        Overhead => Money(quantity),
        _ when AtCost.Contains(kind) => "",
        _ => quantity.ToString("N0", CultureInfo.InvariantCulture),
    };

    /// <summary>A line's rate as it prints: <c>$0.10 a page</c>, <c>20 percent</c>; empty for a line charged at cost.</summary>
    public static string RateText(string kind, long? rateCents)
    {
        if (rateCents is not { } rate)
            return "";
        if (kind == Overhead)
            return $"{rate.ToString(CultureInfo.InvariantCulture)} percent";
        var unit = Rated.FirstOrDefault(r => r.Code == kind)?.Unit;
        return unit is null ? Money(rate) : $"{Money(rate)} {unit}";
    }

    /// <summary>What a line is, as it prints: its kind and, for labor, what the labor was for.</summary>
    public static string LineText(string kind, string? purpose) =>
        kind == Labor && LaborPurposeLabel(purpose) is { Length: > 0 } what ? $"{LineLabel(kind)}: {char.ToLowerInvariant(what[0])}{what[1..]}" : LineLabel(kind);

    private static long? CostOf(ReleaseFeeLineInput line) => AtCost.Contains(line.Kind) ? line.CostCents : null;

    private static long? RateOf(string kind, ReleaseFeeRates rates) => AtCost.Contains(kind) ? null : rates[kind];

    private static void Check(ReleaseFeeLineInput line)
    {
        if (!LineKinds.Contains(line.Kind))
            throw new DomainException("release.fees.kind", $"'{line.Kind}' is not a line of a cost statement.");
        if (Trim(line.Note) is { Length: > NoteMaxLength })
            throw new DomainException("release.fees.note", $"A line's note is at most {NoteMaxLength} characters.");
        if (AtCost.Contains(line.Kind))
        {
            if (line.CostCents is not (> 0 and <= MaxCostCents))
                throw new DomainException("release.fees.cost", $"Give what {LineLabel(line.Kind).ToLowerInvariant()} costs, above nothing.");
            if (line.Kind == OtherLaw && Trim(line.Note) is null)
                throw new DomainException("release.fees.citation", "Name the law that sets this charge.");
            return;
        }
        if (line.Quantity is <= 0 or > MaxQuantity)
            throw new DomainException("release.fees.quantity", $"{LineLabel(line.Kind)}: give how many, above none.");
        if (line.Kind == Labor && line.Purpose is { } purpose && !LaborPurposes.Contains(purpose))
            throw new DomainException("release.fees.purpose", $"'{purpose}' is not something labor is recorded for.");
    }

    /// <summary>Divides and rounds half up: 333.33 to 333, 3562.5 to 3563.</summary>
    private static long HalfUp(long amount, long divisor) => (amount * 2 + divisor) / (divisor * 2);

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
