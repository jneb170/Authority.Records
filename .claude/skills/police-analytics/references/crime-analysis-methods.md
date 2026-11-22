# Crime analysis methods

The methods analysts use, what each needs from the data, and what an RMS can
reasonably build in versus leave to specialist GIS and statistics tools.

## Contents

- [What to build in and what to export](#what-to-build-in-and-what-to-export)
- [Tactical analysis: patterns and series](#tactical-analysis-patterns-and-series)
- [Temporal analysis](#temporal-analysis)
- [Spatial analysis and hot spots](#spatial-analysis-and-hot-spots)
- [Threshold and anomaly detection](#threshold-and-anomaly-detection)
- [Strategic and problem analysis](#strategic-and-problem-analysis)
- [CompStat-style management reporting](#compstat-style-management-reporting)
- [Intelligence and link analysis](#intelligence-and-link-analysis)
- [Evaluation: did it work?](#evaluation-did-it-work)
- [Forecasting and prediction](#forecasting-and-prediction)
- [Text and narrative analysis](#text-and-narrative-analysis)

## What to build in and what to export

| Build into the RMS | Leave to GIS, statistics or BI tools, and export cleanly |
|---|---|
| Correct, labelled counts and comparisons | Kernel density surfaces, statistical hot-spot tests |
| Flexible record search across structured fields and narrative | Space-time clustering, near-repeat tests |
| Saved queries with alerts | Network analysis and link charts |
| Simple point and aggregate maps with filters | Regression, forecasting, evaluation designs |
| Day-of-week and hour-of-day tables | Custom cartography |
| Repeat address, person and vehicle lists | Risk terrain and similar modelling |
| Bulletin and report templates fed by a query | |
| Clean exports: CSV, GeoJSON, a documented reporting schema | |

Analysts already have tools. What they lack is clean, consistent, well-documented data
and fast search. Put effort there first.

## Tactical analysis: patterns and series

A crime pattern is a group of two or more crimes that share enough characteristics to
be treated as one problem, and that is not explained by ordinary background activity.
The International Association of Crime Analysts' pattern typology:

| Pattern type | Meaning |
|---|---|
| Series | Crimes believed to be committed by the same person or group |
| Spree | A series so frequent that it looks like near-continuous activity |
| Hot prey | Crimes against victims who share characteristics |
| Hot product | A particular kind of property being targeted |
| Hot spot | Unrelated crimes close together in space over a short time |
| Hot place | A single address or premises with a cluster of crimes |
| Hot setting | Crimes linked by the type of place (convenience stores, parking garages) |

How analysts find them: read every new report in certain categories daily; query for
recent crimes sharing method, target, time band, area, suspect or vehicle description;
map the results; link by similarity.

What the RMS must capture for this to work, in structured fields, not only in the
narrative:

- Method of entry and point of entry; tools used; whether premises were occupied.
- What the offender said and did (approach, demands, weapon display, sequence).
- Target type: premises type, victim characteristics, property taken.
- Suspect description: sex, race, age range, height, build, hair, facial hair,
  clothing, distinguishing marks, speech.
- Vehicle description: partial plates, make, model, colour, damage.
- Precise time range and precise location.

Features that serve tactical work:

- Search with ranges and partial values (partial plate, height range, time window,
  radius around a point).
- Free-text search across narratives with the result respecting record restrictions.
- Saved searches that run on new reports and alert the analyst.
- The ability to tag incidents as members of a named pattern, with notes, and later
  to record how the pattern ended (arrest, displacement, stopped).
- Bulletin templates that pull incidents, a map and descriptions, with protected
  information excluded by rule.

Similarity scoring across method fields can suggest candidates. Present it as a ranked
list for an analyst to judge, never as a determination that crimes are linked.

## Temporal analysis

**Known-time events** (robberies, assaults): cross-tabulate hour of day by day of week
into a 24 by 7 grid, usually shown as a heat table. Look at each offense type
separately; they have different rhythms.

**Unknown-time events** (burglary, vehicle theft, where the victim only knows a range):
do not use the start, the end or the midpoint blindly.

- **Aoristic analysis** spreads each event's weight evenly across the hours in its
  possible range and sums the weights per hour. An event that could have happened any
  time in a ten-hour window contributes 0.1 to each of those hours.
- Exclude or cap very long ranges (a burglary discovered after a three-week holiday
  tells you nothing about hour of day).
- Midpoint analysis is acceptable when ranges are short.

**Tempo of a series**: the intervals between events, used to estimate when the next is
likely. With few events the uncertainty is large; say so.

**Seasonality**: compare with the same period in prior years, or use a rolling 12-month
sum. Many offense types rise in summer; some peak around holidays or paydays.

Implementation notes: bucket in agency-local time; store the occurrence range as two
timestamps and a precision indicator; and never default an unknown time to midnight,
because the 00:00 spike it creates ruins every hour-of-day chart.

## Spatial analysis and hot spots

| Method | What it does | Notes |
|---|---|---|
| Point map | One symbol per incident | Fine for small numbers. Stacked points at one address hide volume unless symbols are graduated or clustered |
| Graduated or repeat-address map | Symbol size by count at each location | The simplest useful hot-place map |
| Choropleth | Counts or rates by area (beat, tract) | Sensitive to the areas chosen (the modifiable areal unit problem). Large areas dominate visually. Use rates with a sensible denominator |
| Street-segment counts | Counts per block face or segment | Matches how crime concentrates and how patrol works |
| Kernel density estimation | Smooth surface of incident intensity | Results depend on bandwidth and cell size. Shows concentration, not statistical significance. Spreads crime across places where none occurred, such as parks and rivers |
| Grid or hexagon binning | Counts per uniform cell | Cheap to compute in a database and easy to explain. A good default for a built-in heat map |
| Getis-Ord Gi* and local Moran's I | Tests whether clusters of high values are statistically unusual | The standard way to call something a hot spot with a confidence level |
| Nearest neighbour hierarchical clustering and similar | Groups points into clusters by distance rules | Produces ellipses or hulls for patrol areas |
| Standard deviational ellipse | Summarizes the spread and orientation of a set of points | Used for series |
| Space-time methods | Clusters in space and time together; near-repeat tests | For emerging hot spots and repeat-victimization risk |
| Journey-to-crime and geographic profiling | Estimates an offender's likely anchor area from the locations of a series | Specialist work with strong assumptions |
| Risk terrain modelling | Relates crime to features of the environment (bars, vacant buildings, transit stops) | Place-based, with no person-level data |

Rules for any map:

- Report the geocoding rate, and treat intersections, mile markers and "unknown"
  consistently.
- Default locations (the police station, the hospital, city hall, the centre point of
  a zip code) create false hot spots. Detect and exclude or flag them.
- Use the location where the offense occurred, not where it was reported.
- A hot-spot map of police-initiated activity shows where police were.
- For any public map, apply the masking rules in
  `fairness-privacy-and-publication.md`.

## Threshold and anomaly detection

A way to tell commanders what deserves attention without drowning them in percentage
changes.

1. For each area and offense type, take the counts for the same period (for example
   the same four weeks) in several prior years, or the previous N periods.
2. Compute the mean and standard deviation.
3. Flag the current period when it exceeds the mean by more than a chosen number of
   standard deviations (two is common), and also apply a minimum count so that 0 to 2
   does not trigger.

Refinements: use medians and percentiles for skewed data; use control-chart rules
(several consecutive periods above the mean) to catch slow rises; adjust for a known
trend. Always show the series behind the flag.

## Strategic and problem analysis

The problem-oriented approach treats recurring incidents as one problem to be
understood and reduced. The SARA sequence:

| Stage | Work | Data |
|---|---|---|
| Scanning | Identify recurring problems and choose one | Repeat locations, repeat victims, call and incident counts, community complaints |
| Analysis | Work out why it happens here, now, to these targets | Incident details, times, offender and victim characteristics, environment, what has been tried |
| Response | Choose and carry out responses aimed at the causes | A record of what was done, when, where and by whom |
| Assessment | Measure whether the problem changed | Before and after counts with a comparison area, displacement checks |

The **problem analysis triangle** organizes analysis around offender, target or victim,
and place, each with someone who can control it (a handler, a guardian, a place
manager). It is a reminder to collect data on all three sides.

Repeat victimization and the concentration of crime at a small share of places are the
most reliable findings in the field, which is why repeat-address and repeat-victim
lists are the highest-value strategic outputs an RMS can produce.

What the RMS needs: a "problem" or "project" record that groups incidents, calls,
places and people; holds the analysis, the responses and their dates; and reports
before and after figures. Without it, problem-solving work is invisible in the data.

## CompStat-style management reporting

A recurring pack, usually weekly or every 28 days, for each command area:

- Counts for the selected offense categories for the current week, the 28-day period
  and the year to date, each against the same period last year, with counts and
  percentage change.
- Arrests and other activity measures in the same layout.
- Maps of the period's incidents and current patterns.
- A short list of notable incidents and open patterns, with what is being done.
- Follow-up items from the previous meeting.

Design notes: the offense list and area hierarchy are configuration; the pack must be
reproducible as of its print date; drill-down from any cell to the incident list is
what makes commanders trust it; and incident counts for the current period are
provisional and should say so.

A known side effect of managing by these numbers is pressure to downgrade or not record
offenses. The data-quality measures in `measures-and-definitions.md`, especially
reclassification after approval and audit samples of narrative against code, are the
counterweight.

## Intelligence and link analysis

- The raw material is entity resolution: the same person, vehicle, phone, address or
  organization recognized across records. Master index quality sets the ceiling.
- Associations come from co-involvement in an incident, shared addresses, vehicles and
  phone numbers, arrests together, and field interviews. Each association should keep
  its source record and date.
- Outputs: link charts, timelines, co-offending networks, lists of people or groups
  linked to a pattern.
- Network measures (who connects otherwise separate groups) can prioritize attention.
  They are leads.
- Appearing in a report with someone is weak evidence of association. Victims and
  witnesses appear in the same records as offenders. Filter by role, and never present
  co-occurrence as membership.
- Intelligence products fall under the handling rules in
  `modern-policing-practices/references/records-law-and-release.md`.

## Evaluation: did it work?

- A before and after comparison alone cannot separate the effect of a response from
  trend, season and regression to the mean. Places are usually chosen for attention
  when they are at a peak, and peaks tend to fall back on their own.
- Add a comparison area or period that did not get the response, and compare the
  changes.
- Check for displacement (crime moving nearby, to other times or to other offense
  types) and for diffusion of benefits (improvement spilling over).
- Record the dose: what was actually delivered, where and when. Without it there is
  nothing to evaluate.
- Decide the measures and the period before starting.

For the RMS this means being able to tag areas and date ranges as treatment or
comparison, and to pull the same measure for both.

## Forecasting and prediction

Agencies use forecasting for workload and staffing (how many calls next month), and
some have used place-based prediction (where is crime more likely this week) or
person-based risk scores.

- Simple methods do most of the work for workload: seasonal averages, rolling means,
  same-period-last-year adjusted for trend. They are transparent, which matters more
  than a small gain in accuracy.
- Place-based prediction mostly rediscovers stable hot spots. A list of the top places
  from the past year performs close to sophisticated models and can be explained to
  anyone.
- Any model trained on enforcement-driven records learns where police have been. Using
  it to direct patrol feeds the records it learns from. Train place-based models on
  offenses reported by the public (burglary, robbery, vehicle theft), not on drug or
  disorder arrests.
- Person-based risk scoring has been abandoned by several large agencies after audits
  found weak accuracy, weak governance and disparate impact. Treat a request for it as
  a policy decision that needs the agency's leadership and legal adviser, not as a
  feature.
- If any predictive output is built: document inputs, test accuracy against a naive
  baseline, test for disparate impact, keep a human decision in the loop and record
  it, and review regularly.

See `fairness-privacy-and-publication.md`.

## Text and narrative analysis

Narratives hold the detail that coded fields miss.

- Full-text search with stemming and phrase search is the baseline. Respect record
  restrictions and audit analyst searches.
- Keyword flags (for example a list of terms suggesting a firearm, a domestic
  relationship or a hate motive) can surface reports whose codes look inconsistent
  with the text. Use them for quality review.
- Entity extraction of names, plates and phone numbers from text can propose links to
  master records for a person to confirm.
- Language-model summarization and classification of narratives carries the
  obligations described under "AI in report writing and records" in
  `modern-policing-practices/references/policing-models-and-technology.md`: criminal
  justice data handling rules, human confirmation, and no automated decisions.
