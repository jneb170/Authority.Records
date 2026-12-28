# Post-MVP 17 PR 2: the cost of an open records request

**Spec:** `Documents/specs/3.4-letters-and-fees.md` (by post-MVP 17 PR 1), a new part "Fees", written by this PR from this packet. Queue item M4
**Base:** `b3d467c2` (24 December 2026)
**Risk, model, effort:** what the public is charged, and deposits that move a statutory date → Fable 5.2 `high` (the owner's plan of 24 December); if built after that, Opus 5.6 `xhigh`
**Review:** up to three rounds: round 1 Opus 5.6 `xhigh`, one round not on Opus; one recomputes the table of examples by hand from the law
**Size:** M to L
**Depends on:** post-MVP 17 PR 1
**Collides with:** as PR 1; also `Modules.Records.Domain/Entities/ReleaseRequest.cs` (its dates)

## Scope
Estimate, deposit, final charge and payments on a request. Not: taking money.

## Owner rulings
The owner answered every question about this item on 24 December: [rulings](../rulings/3.4.md). No question is open.

## What master has
No fee, estimate, deposit or payment anywhere (D25 of 1.19). Printing and copying cost nothing in the app.

## The law
**Statute** (Gov't Code, read on tcss.legis.texas.gov, 24 December 2026):
- 552.261(a), (c): for 50 or fewer pages of paper, only the charge per page, no materials, labor or overhead, unless the pages are in two or more buildings not connected or in a remote storage facility. (b): a signed statement of the labor time on request, free. (e): requests one person makes on one day may be counted together; never those of separate people.
- 552.2615: over **$40**, a written itemized statement of every estimated charge, first. It names a cheaper way to see the records if there is one, says that the requester chooses the kind of address, that no written answer means the request is withdrawn, and how to answer. (b): withdrawn unless within **10 business days** after it is sent the requester accepts, changes the request, or says a complaint went to the Attorney General. (c): if the cost will be **20 percent or more** above it, an updated statement, with the same ten days. (d): the final charge, if over $40, may not exceed the updated statement; or, with none sent, may not exceed the first by 20 percent or more. (g): none of this moves the dates for asking for a ruling.
- 552.263: a deposit or bond only after that statement, and only if the estimate is over **$100**, or over **$50** for a body with fewer than 16 full-time employees; also for earlier unpaid amounts over $100. (e): **for Subchapters F and G** (charges; asking the Attorney General) the request then counts as received on the day the deposit is received; Subchapter E, with the 10-day certificate of 552.221(d), is not named. (e-1): changing the request in answer to a deposit makes it a **separate request**, received on the day the written change arrives. (f): a deposit under (a) not paid **before** the 10th business day after it is required: withdrawn; (f) does not name deposits for earlier unpaid amounts, (c).
- 552.221(e): withdrawn if the records are not looked at, or the charges not paid, by the 60th day after the requester was told. 552.267: free or reduced where it is in the public interest, or where collecting costs more than the charge. 552.262(a): the Attorney General sets the amounts; a local body may charge up to **25 percent more**.

**Rates** (1 Tex. Admin. Code ch. 70, read 24 December 2026 as reprinted in the Attorney General's *Public Information Act Handbook 2026*, pages 204 to 222, `www.texasattorneygeneral.gov`; the Secretary of State's own site could not be reached):
- 70.3(b): standard paper copy **$0.10** a page, each printed side a page; oversize paper $0.50; CD or diskette $1.00; DVD $3.00; VHS $2.50; audio cassette $1.00; other media and specialty paper at cost.
- 70.3(d): labor **$15.00** an hour to locate, compile, manipulate data and reproduce. None for 50 or fewer pages of paper unless the records are in two separate buildings (a covered or open walkway connects them, so they are then one) or in remote storage; none for deciding what to withhold or for asking the Attorney General. Blacking out counts only for information confidential under a **mandatory** exception that shares a page with public information, by the same 50 pages; never for what the agency chooses to withhold. 70.3(c): programming **$28.50** an hour.
- 70.3(e): overhead **20 percent** of the labor and programming charge, only where labor is charged. 70.3(h): computer time, mainframe $10.00 and midsize $1.50 a CPU minute, client/server $2.20 and PC or LAN $1.00 a clock hour; none for printing; billed on the actual time (20 seconds of a mainframe: $3.33).
- 70.3(g), (i) to (l): remote retrieval (only where labor may be charged), supplies and postage at cost; where a storage company charges to fetch the boxes, no labor for the same work; no sales tax; the fee a card company charges may be passed on.
- 70.7(a): with no statement sent where one was due, **no more than $40** may be collected. 70.7(h): the certificate of a later date is due when the information cannot be produced within 10 business days after the requester's **written answer** to the statement arrives.
- **Where rule and statute differ, the calculator keeps the stricter for the agency:** a deposit from "$100 or more" (70.7(d)) but "exceed $100" in 552.263(a): over $100, and over $50; a final charge "more than 20%" above the statement (70.7(c)) but "20 percent or more" in 552.2615(d): under 20 percent; a deposit for earlier unpaid amounts, 552.263(c), only where the agency had sent **and the requester had accepted** the statements for them (70.7(f)), over $100 together.
- 70.5 (looking at records without copies) and 70.13 (body-worn camera recordings: $10.00 a recording, and $1.00 a full minute unless a member of the public already got the same recording) are rules of their own, not in the calculator: see "Must hold" and "Not in this PR".

## Decided for the builder
1. **No estimate until the agency has confirmed its rates.** One structured setting, `ReleaseFeeRates`, in cents; unset means not confirmed. The page fills in the state's rates, the administrator checks and saves them. Each may be lower, or higher by up to 25 percent, never more: the ceiling is computed from the state's rate, exactly and rounded down to the cent. An agency that charges nothing saves zeros.
2. **The estimate** is made of lines: what (paper pages, oversize, disc or drive, labor, programming, computer time, postage, supplies at cost), how many, the rate, the amount. Rules applied by the calculator, each shown in words beside the line it changed: 50 pages or fewer (then no labor, overhead, supplies or retrieval, only pages and postage); two buildings or remote storage; overhead on labor only; no labor for deciding what to withhold, nor for blacking out what no mandatory exception covers. An estimate keeps the rates it was made with.
3. **Money is whole cents** in `long`; rounding is half up at each line; labor in quarter hours, computer time in whole seconds, decimals never in floating point.
4. **Over $40 the statement is a letter** of PR 1's kind, with the lines as a table and the required statements fixed; at $40 or less it is a plain notice of the charge. An updated statement names the one before.
5. **What the requester answered** and when: accepted, changed the request, complained to the Attorney General, or nothing. With nothing after the last day the request shows "Counted as withdrawn since 14 January (552.2615(b))"; **the app never closes it**: the clerk does, by the existing close, as "Withdrawn". After a written answer, deposit or not, the page also shows the day of 70.7(h), 10 business days later, for the certificate of a later date; it is shown beside the production date and never replaces an earlier one.
6. **A deposit** can be asked for only when the law allows it: after the statement was sent, over $100 or $50 by the setting `ReleaseLargeStaff` ("more than 15 full-time employees": no default, asked the first time). For earlier unpaid amounts the clerk types the amount with its reason and ticks that the statements were sent and accepted; refused without the tick or at $100 or less.
7. **The day the deposit arrives restarts the clocks,** as an answered clarification can: `ClockStartsOn` moves to it, so the day for asking the Attorney General and the agency's target are worked out again and the first ones are kept. **The production date does not move** (`RecomputeDeadlines` counts it from the receipt, and 552.263(e) does not reach it), so the request's `DueOn` may stay the earlier date; the page says which date is which and offers the "more time" letter. Only for a deposit asked for under 552.263, never earlier than the request. **After a ruling was requested the deposit is only written down:** `ClockStartsOn` stays, because `RecomputeDeadlines` would move `RulingSubmissionDueOn` too.
    - *Not paid:* from the 10th business day after a deposit under 552.263(a) was asked for, the request shows "Counted as withdrawn since …(552.263(f))"; the clerk closes it, as in decision 5. For a deposit under (c) nothing is shown but that it is unpaid.
    - *Request changed instead:* the clerk logs the change as a new request, received that day, by a button that copies the requester and names the first request; the first is closed by the clerk as "Withdrawn" with that number in the note. This is only for a change made in answer to a deposit; a change in answer to the statement (decision 5) stays the same request and gets an updated statement.
8. **Payments are written down, not taken:** amount, date, how (cash, check, money order, card at the counter), receipt number, by whom. **No card or account number is asked for or accepted**: a text with 13 to 19 digits in a row is refused. A refund is its own line. A mistake is reversed with a reason, never deleted.
9. **The final charge** is made from the actual lines and refused above what 552.2615(d) allows, saying which statement sets the limit; with no statement sent, above $40 (70.7(a)). A release copy can be issued with an unpaid charge, after a warning: whether to hold it back is the agency's choice.
10. **Free or reduced** (552.267) needs a reason from its two grounds, and `release.issue`.
11. **Combining** requests of one day: the clerk picks others by the same requester and day; offered only where the names match, refused across two people.
12. **Outside Texas:** lines, rates the agency types without a ceiling, payments; no $40, 50 pages, deposit rule, withdrawal or citation. Every number and citation above comes from one `StateProfile` member, `ReleaseFeeRules` (new).

## Permissions, audit
Estimates, answers, payments: `release.write`; read: `release.read`; waiving and reversing a payment: `release.issue`; rates: `admin.config`. All `[Audited(AuditKind.Change)]` on the request; amounts are kept in the audit, the payer's name is redacted. A month's payments as a CSV for the finance office: `release.read` with `records.export`, logged as an output.

## Must hold
- No fee stops or delays a deadline except by decision 7.
- The calculator never looks at who is asking or why (552.222(b)); requester kinds change nothing.
- Crash reports, body-worn camera recordings (70.13) and records with a fee set by another law are outside 70.3: the page says so and offers "set by another law" as a line with its citation typed.
- The limits on an individual's hours of staff time (552.275) are not built; the spec says so.

## Read first
- What PR 1 built in `Modules.Records.Application/Release/Letters/` (by post-MVP 17 PR 1).
- `Modules.Records.Domain/Entities/ReleaseRequest.cs:95-125` (`ClockStartsOn`, `StatutoryDueOn`) and `:268-308` (`RecordClarificationAnswered`, `RecomputeDeadlines`, `RecordRulingRequested`).
- `Modules.Records.Domain/Common/PublicRecordsCalendar.cs:96-190` (`PublicRecordsCalendar`, `AddBusinessDays`).
- `Modules.Records.Application/Release/ReleaseSettings.cs:13-102` (`ReleaseSettings`, `ReadAsync`); `Modules.Records.Application/Configurations/Settings/SettingsCatalog.cs:1990-2045` (`ReleaseObservedHolidayDays`, `ReleaseNonBusinessDays`): a structured setting with its own editor.

## Files
**Create**
- `Modules.Records.Domain/Common/ReleaseFees.cs` (new): the calculator, pure; `Modules.Records.Domain/Entities/ReleaseFeeStatement.cs` (new) with its lines, `ReleasePayment.cs` (new)
- `Modules.Records.Application/Release/Fees/` (new); `Shared.Infrastructure/Persistence/Configurations/ReleaseFeeConfigurations.cs` (new)
- `web/src/features/release/FeesCard.tsx` (new), `FeeStatementForm.tsx` (new), and the rates' editor on the Settings page

**Change**
- `ReleaseRequest` (the deposit's restart, by the same private step an answer uses), `ReleaseRequests` (entry kinds: statement sent, answered, deposit asked, deposit received, changed into a new request, payment), `ReleaseLetters` (by post-MVP 17 PR 1), `StateProfile`, the settings, `CourtOrderStoreCatalog` (as `ReleaseRequestEntries`), `ReleaseApiEndpoints.cs`, `ApiContracts.cs`, the snapshots

## Tests
- `ReleaseFeesTests` (new, pure), from the law and worked by hand in the test's comment: 50 and 51 pages; 50 pages in two buildings; $40.00 and $40.01; $100.00 and $100.01, and $50 for a small body; a rate at 125 percent and a cent above; a final charge at 119.99 and 120 percent, and over $40 with no statement; every rate and the worked overhead example of 70.3(e)(3) ($8.70); overhead without labor; a quarter hour; 20 seconds of a mainframe; supplies and retrieval at 50 pages and at 51.
- `Infrastructure.IntegrationTests/Release/ReleaseFeeFlowTests.cs` (new): statement, no answer on the 10th and 11th business day across a holiday; updated; deposit received moves the statutory date and not the production date, and moves nothing after a ruling request; a deposit unpaid on the 9th and on the 10th business day, and one for earlier unpaid amounts, with and without accepted statements; the day of 70.7(h) with no deposit; a request changed after a deposit was asked for; waived; reversed; a card number refused; a non-Texas agency.
- `web/src/features/release/requestForm.test.ts`, `web/e2e/release.spec.ts`; `scripts/demo-browser/a11y.js`; one request with a statement in the demo, on typed rates marked as the demo's.

## Migration
One records migration: `ReleaseFeeStatements`, `ReleaseFeeLines`, `ReleasePayments`.

## Not in this PR
Taking cards or paying online. Statements to several people. 552.275. Charges for looking at paper records in the office (552.271): a line "set by another law" covers it for now.

## Also update
Roadmap 3.4 and the queue: strike item 17; D25 of 1.19; this packet and its index row go.
