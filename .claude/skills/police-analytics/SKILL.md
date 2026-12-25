---
name: police-analytics
description: Crime analysis and police performance measurement for RMS data - the four types of crime analysis (tactical, strategic, administrative, intelligence), pattern and series detection, hot-spot and temporal methods, CompStat-style comparisons, exact definitions of crime counts, rates, clearance rates, response times, arrest, stop and use-of-force measures, case workload and repeat-offender, repeat-victim and repeat-location measures, disparity analysis of stop data, the data model and projections needed to serve dashboards, maps and reports, and the privacy and fairness rules for publishing police data. Use this whenever a task involves a dashboard, chart, map, statistic, KPI, report, trend, comparison, count or rate built from incidents, offenses, arrests, citations, calls, stops or force records; when someone asks "how many", "is crime up", "what is our clearance rate" or "where are the hot spots"; when designing read models, exports or open-data feeds for analysis; or when considering prediction, risk scores or officer-level metrics. Read it before writing any query that counts police records, because the counting unit, date and geography choices change the answer.
---

# Police analytics

Counting crime looks simple and is not. The same month of data gives different
"burglary" numbers depending on whether you count incidents, offenses or victims,
whether you date them by occurrence or by report, whether attempts and unfounded
reports are in, and which geography was in force. Analysts spend much of their time
explaining why two reports disagree. An RMS that fixes these choices, labels them and
applies them the same way everywhere is worth more than one with more chart types.

## Which reference to read

| You are working on | Read |
|---|---|
| The definition of a measure: counts, rates, clearances, response times, arrests, workload, repeats, comparisons over time | `references/measures-and-definitions.md` |
| Analytical methods: pattern and series detection, hot spots, temporal analysis, thresholds, problem analysis, link analysis, forecasting | `references/crime-analysis-methods.md` |
| Building it: fact tables and projections, dimensions, geography, performance, exports, dashboards and maps in this codebase | `references/analytics-data-design.md` |
| Stop and force disparity analysis, small numbers, privacy on maps and in open data, prediction and officer-level metrics | `references/fairness-privacy-and-publication.md` |

Related skills: `nibrs-ucr-reporting` for offense codes, counting rules and the
relationship to legacy Summary statistics; `modern-policing-practices` for the
accountability data being measured and the release rules; `rms-data-entry` for the
quality of what goes in. For chart construction, colour and layout, use the `dataviz`
skill.

## Four kinds of crime analysis

The International Association of Crime Analysts groups the work into four types. They
have different users, time horizons and data needs.

| Type | Question | Typical output | Needs from the RMS |
|---|---|---|---|
| Tactical | What is happening right now that patrol and detectives should act on? | Pattern and series bulletins, suspect and vehicle leads, daily summaries | Fresh data within hours, modus operandi details, suspect and vehicle descriptions, searchable narratives, precise locations and times |
| Strategic | What are the long-term problems and are our responses working? | Trend reports, problem analyses, hot-spot studies, evaluations | Consistent definitions over years, stable geography, offense attributes, repeat-location and repeat-victim linkage |
| Administrative | What do managers, councils, grant-makers and the public need to know? | Monthly and annual statistics, CompStat packs, staffing and workload studies, public dashboards | Reproducible official counts, calls-for-service and time data, clear labelling, release rules |
| Crime intelligence | Who is involved, and how are people, groups and events connected? | Link charts, offender profiles, network analysis, prolific-offender lists | Reliable identity across records, associations, intelligence held under proper rules |

A single dashboard rarely serves more than one of these. Ask which before designing.

## The six choices behind every number

Fix these explicitly for each measure, store them with the report definition, and print
them on the output.

1. **Unit.** Incidents, offenses, victims, arrests, arrestees, charges, calls, stops.
   NIBRS convention: crimes against persons are counted by victim, crimes against
   property by offense (motor vehicle theft by vehicle), crimes against society by
   offense.
2. **Classification.** Which codes are in. "Violent crime" and "property crime" have
   conventional definitions; "assault" does not until you say whether simple assault
   and intimidation are included. Which offense of a multi-offense incident counts (all
   of them, or the most serious under the legacy hierarchy).
3. **Date.** Occurrence date (when it happened, sometimes a range, often unknown for
   property crime), report date (when police learned of it) or a processing date.
   Official statistics usually use one consistently; pattern analysis uses occurrence.
4. **Status filter.** Draft, approved, unfounded, deleted, reclassified since. Whether
   attempts count. Whether the number is frozen as of a date or live.
5. **Geography.** Jurisdiction, beat or district, and which boundary version.
   Incidents that could not be geocoded still count toward the total and must not be
   silently dropped from area breakdowns.
6. **Denominator and comparison.** Per what (residents, households, vehicles, calls,
   arrests), compared with what (prior period, same period last year, multi-year
   average), over which period length.

## Working rules

- **One definition per measure, in one place.** Implement each measure once (a query
  object or a view) and have every chart, export and report use it. Two implementations
  will drift.
- **Label everything.** Title, unit, date basis, period, filters, data-as-of time and
  the count of records excluded for missing date or location.
- **Show counts beside percentages.** "Robbery up 100%" from 1 to 2 is not news.
- **Prefer medians and percentiles** for times and durations. Means are dominated by a
  few extreme records.
- **Keep official figures reproducible.** Snapshot the data, or record the as-of time
  and make history queryable, so that last month's published number can be regenerated
  even though records have since changed.
- **Never analyze drafts as fact** without saying so. Unapproved reports are provisional.
- **Respect access and release rules in analytics too.** Aggregates can disclose: a
  count of one sexual assault on a short street identifies a household.
- **Describe before predicting.** Most agency needs are met by correct counts, clear
  comparisons and good maps. Forecasts and risk scores bring governance obligations.
- **Say what the data cannot show.** Police records measure reported and recorded
  crime and police activity. They do not measure all crime, and enforcement-driven
  categories (drugs, weapons, traffic) mostly measure where police looked.

## Applying this in Authority.Records

Check the current code before relying on this table.

| Topic | Where to look | What to know |
|---|---|---|
| Query side | Read models in `Modules.Records.Application/ReadModels` (incident, arrest, citation, name, location, links), updated by projectors from domain events and by scheduled rebuilds | Analytics should read from projections, not from aggregate tables through tracked entities. Add analysis-shaped projections (one row per offense, per victim, per arrest charge) instead of stretching list read models |
| Offense classification | `Charge.UcrCode`, `NibrsGroup`, `CrimeAgainst`, `UcrCategory`, linked through `IncidentChargeLink`, `ArrestChargeLink`, `CitationChargeLink` | Group by NIBRS code and category. Statute-level grouping is for local questions only |
| Dates | `AgencyTimeZone`; UTC storage | Bucket by agency-local date. A day, week or month boundary computed in UTC misplaces evening incidents |
| Geography | `Location` aggregate and `LocationReadModel`; Google Maps Places for address resolution | Coordinates and reporting areas must be stored on the event's location as of the event. An agency's own layers (beat, district) are: `ReportAreaStamp` keeps each report's area by the boundaries of its day (1.12 PR 6a). The standard reports count by it as rows, columns and a filter (`ReportFactAreas`, 1.12 PR 6b); the report builder and the analytics page do not |
| Lifecycle | Incident Draft, Open, Closed, Archived; soft delete | Decide which statuses each measure includes. Soft-deleted records are excluded by global filters, which is right for analytics |
| Tenancy | Agency-scoped global query filters | Every analytic query is per agency unless a deliberate multi-agency view is being built with each agency's consent |
| Database | PostgreSQL in production (roadmap 1.6D); in-memory SQLite in the tests | Pre-aggregate heavy aggregation into summary projections, and keep queries provider-neutral so the SQLite tests run them as production does |
| Reports and statistics (1.21, 1.28) | The fact tables in `Modules.Records.Application/Reports/Facts`, the measure catalog (`ReportMeasures`), the standard reports and the builder in `Modules.Records.Application/Reports`, the outside outputs in `Reports/Public`; the spec is `Documents/specs/1.21-reports.md` | A count reads the facts, never the lists, and counts only the records its reader may open; every figure says how it counts and drills down to its records. The media blotter and public statistics (D37 to D43) are built from allow-lists, mask locations to the hundred block and withhold small numbers on the server; one person prepares, another issues |
| UI | React screens in `web/src/features/reports` (`/app/reports`, the builder, `/app/reports/public` for the blotter and public statistics) and `web/src/features/analytics` (`/app/analytics`); the classic home page's counts and map were removed with it (classic retirement A1b) | Charts are SVG with a data table beside each. Send aggregated series to the client, never record-level data it does not need; a public figure is shown as the server words it, never recomputed |
| Audit | `Shared.Infrastructure/Audit` | Record-level exports and searches by analysts are auditable events |

## Before shipping a number

- Can a records supervisor reproduce it by listing the underlying records?
- Does the drill-down total equal the headline?
- Does it agree with the NIBRS submission for the same period, or is the difference
  explained (date basis, unit, updates since submission)?
- Are records with missing date, location or classification counted somewhere visible?
- Is the comparison period the same length and the same season?
- Would a small-number change be misread?
- Who may see it, and does any cell identify a person?
