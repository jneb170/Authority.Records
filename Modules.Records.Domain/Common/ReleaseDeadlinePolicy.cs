namespace Modules.Records.Domain.Common;

/// <summary>
/// Works out a public records request's dates for one agency (roadmap 1.19, decision D6): the statutory date where
/// the state's law is on file (Texas: the 10th business day after receipt, Gov't Code 552.301(b), and the production
/// date of 552.221(d)), the agency's own
/// target (<see cref="ConfigurationKeys.ReleaseResponseDays"/>), never later than the statutory date, and the dates
/// the clarification and ruling steps start. Pure: the caller stores what it returns, so a later change to the
/// calendar or the settings never moves a stored deadline by itself.
/// </summary>
/// <param name="ResponseDays">The agency's target; 0 for none.</param>
/// <param name="DayKind">One of <see cref="ReleaseRequests.DayKinds"/>.</param>
public sealed record ReleaseDeadlinePolicy(StateProfile State, PublicRecordsCalendar Calendar, int ResponseDays, string DayKind)
{
    /// <summary>The law's date, counted from the day the clock starts, or null where no law is on file.</summary>
    public DateOnly? StatutoryDueOn(DateOnly clockStartsOn) =>
        State.PublicRecordsDecisionBusinessDays is { } days ? Calendar.AddBusinessDays(clockStartsOn, days) : null;

    /// <summary>
    /// The production date where the state's law sets one (Texas: 10 business days, 552.221(d), (f), (g)), counted from
    /// the earliest day the request could have arrived: the postmark of a mailed request whose receipt is unknown.
    /// </summary>
    public DateOnly? ProductionDueOn(DateOnly earliestReceipt) =>
        State.PublicRecordsProductionBusinessDays is { } days ? Calendar.AddBusinessDays(earliestReceipt, days) : null;

    /// <summary>The agency's target, or null when it has none (<see cref="ResponseDays"/> 0).</summary>
    public DateOnly? TargetDueOn(DateOnly clockStartsOn) =>
        ResponseDays <= 0 ? null
        : DayKind == ReleaseRequests.CalendarDays ? clockStartsOn.AddDays(ResponseDays)
        : Calendar.AddBusinessDays(clockStartsOn, ResponseDays);

    /// <summary>
    /// The date the request is due: the earliest of the statutory date, the agency's target and a date the clerk set
    /// by hand. Null when none applies (no law on file, no target, nothing entered).
    /// </summary>
    public DateOnly? DueOn(DateOnly clockStartsOn, DateOnly earliestReceipt, DateOnly? setByHand) =>
        new[] { StatutoryDueOn(clockStartsOn), ProductionDueOn(earliestReceipt), TargetDueOn(clockStartsOn), setByHand }
            .Where(d => d is not null)
            .Min();

    /// <summary>The date the ruling submission is due once a ruling is requested (Texas: 15th business day, 552.301(e)).</summary>
    public DateOnly? RulingSubmissionDueOn(DateOnly clockStartsOn) =>
        State.PublicRecordsRulingSubmissionBusinessDays is { } days ? Calendar.AddBusinessDays(clockStartsOn, days) : null;

    /// <summary>
    /// The day a mailed request counts as received when its actual receipt date cannot be established (Texas: the
    /// third business day after the postmark, 552.301(a-1)). Where no rule is on file, the postmark date itself, the
    /// earliest (safest) reading.
    /// </summary>
    public DateOnly ReceivedOnFromPostmark(DateOnly postmarkedOn) =>
        State.MailReceiptBusinessDaysAfterPostmark is { } days ? Calendar.AddBusinessDays(postmarkedOn, days) : postmarkedOn;

    /// <summary>
    /// The day by which a written answer to a clarification request must arrive, or the request is considered withdrawn
    /// (Texas: "by the 61st day after the date" it was sent, 552.222(d)). Null where no rule is on file.
    /// </summary>
    /// <param name="method">One of <see cref="ReleaseRequests.ClarificationMethods"/>.</param>
    /// <param name="consequenceStated">The written request stated what happens without an answer (552.222(e)).</param>
    /// <param name="receivedVia">How the request arrived (<see cref="ReleaseRequests.ReceivedVia"/>).</param>
    /// <remarks>
    /// Texas: the request is withdrawn only when the clarification request stated the consequence (552.222(e)) and went
    /// by certified mail to the address the requester gave (f), or by e-mail when the request itself came by e-mail (g).
    /// Any other way, no withdrawal date.
    /// </remarks>
    public DateOnly? ClarificationWithdrawalOn(DateOnly sentOn, string method, bool consequenceStated, string receivedVia) =>
        State.ClarificationWithdrawalDays is { } days && consequenceStated
        && (method == ReleaseRequests.CertifiedMailToRequester
            || (method == ReleaseRequests.EmailToRequester && receivedVia == ReleaseRequests.Email))
            ? sentOn.AddDays(days)
            : null;
}
