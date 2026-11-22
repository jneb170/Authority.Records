# Fairness, privacy and publication

Police data describes people at bad moments and describes police decisions as much as
it describes crime. This file covers how to analyze disparity without fooling
yourself, how to avoid disclosing individuals through statistics and maps, what to
publish, and the cautions around prediction and officer-level metrics.

## Contents

- [What police data measures](#what-police-data-measures)
- [Analyzing stop data for disparity](#analyzing-stop-data-for-disparity)
- [Analyzing use of force](#analyzing-use-of-force)
- [Small numbers](#small-numbers)
- [Disclosure control for statistics](#disclosure-control-for-statistics)
- [Location masking for maps and open data](#location-masking-for-maps-and-open-data)
- [What to publish](#what-to-publish)
- [Prediction, risk scores and feedback loops](#prediction-risk-scores-and-feedback-loops)
- [Person-level and officer-level lists](#person-level-and-officer-level-lists)
- [Presenting results honestly](#presenting-results-honestly)

## What police data measures

| Data | Mostly reflects | Caution |
|---|---|---|
| Offenses reported by victims (burglary, robbery, vehicle theft, serious assault) | Crime that people chose to report and police recorded | Reporting rates differ by offense, neighbourhood and trust in police. Victim surveys consistently find that a large share of crime is never reported |
| Offenses discovered by police (drugs, weapons possession, DUI, disorderly conduct, prostitution) | Where, when and at whom enforcement was directed | Not a measure of how much of the behaviour exists |
| Arrests | Police decisions, shaped by offense, evidence, policy and discretion | Arrest is not guilt. Demographic breakdowns describe who was arrested |
| Calls for service | Public demand and, for officer-initiated calls, police activity | Not crimes |
| Stops and searches | Officer decisions | The purpose of collecting them is to examine those decisions |
| Offender descriptions | Victim and witness perception | Unknown for most property crime |

Two consequences. First, a map or model built on enforcement-driven records points
back at past enforcement. Second, comparing groups requires asking what the comparison
group should be, which is the hard part of every disparity analysis.

## Analyzing stop data for disparity

The legal reports (see `modern-policing-practices/references/texas-duties.md`) need
tabulations. Interpretation needs more care.

**The benchmark problem.** Comparing the share of stops involving a group with that
group's share of the resident population is the most common analysis and the weakest.
The people at risk of being stopped are those driving on particular roads at
particular times, including non-residents, and driving exposure and patrol deployment
both differ by area. A gap against census population may or may not indicate bias, and
no gap does not rule it out.

Better approaches, each with its own assumptions:

| Method | Idea | Needs | Limits |
|---|---|---|---|
| Veil of darkness | Officers can see a driver's race less well after dark. Compare the racial mix of stops made in daylight with stops made in darkness at the same clock time, using the seasonal shift in sunset | Exact stop time and location, enough stops in the evening window around the daylight-saving changes | Assumes the driving population at a given clock time does not change with the season; street lighting weakens the contrast |
| Outcome (hit-rate) test | If searches of one group find contraband less often, that group is being searched on weaker grounds | Search and contraband fields, by search basis | Only informative for discretionary searches. Averages can mislead when groups differ in other ways |
| Post-stop outcomes | Given a stop for the same reason in similar circumstances, do warning, citation, search and arrest rates differ by group? | Stop reason, location, time, outcome | Requires adjustment for circumstances; cannot observe everything the officer saw |
| Internal benchmarking | Compare each officer with peers working the same area, shift and assignment | Officer, assignment and stop data | Identifies outliers for review, not proof of bias. Sensitive personnel data |
| Observational or crash-based benchmarks | Estimate who is on the road from observation, or from not-at-fault drivers in crashes | Outside data collection | Cost; coverage |

Practical rules:

- Analyze discretionary and non-discretionary actions separately. A search incident to
  arrest or an inventory search involves little discretion; a consent search involves a
  great deal. Stops for equipment violations are more discretionary than stops on a
  call or a warrant.
- Use the race or ethnicity recorded for the stop under the statute's own categories,
  and the "known before the stop" field where the law collects it.
- Report counts with rates, and intervals or at least sample sizes with comparisons.
- Break down by area and time before drawing an agency-wide conclusion. Agency totals
  mix places with very different populations and patrol levels.
- Data completeness comes first. Compare the number of stop records with citations,
  warnings and CAD traffic-stop events. Missing stop records make every rate wrong.
- State the method and its limits in the report. Texas requires a comparative
  analysis; describe it as what it is.

What the software should do: produce the statutory tabulation exactly, provide the
cross-tabulations and exports an analyst needs for the methods above, and avoid
printing a single "disparity score" that implies more than the data supports.

## Analyzing use of force

- Choose the denominator deliberately: per arrest, per contact or call, per resident.
  They answer different questions and give different pictures. Per-arrest rates
  condition on a prior police decision.
- Separate levels of force. Combining a firearm discharge with a control hold in one
  count hides everything.
- Account for resistance and for the reason for contact when comparing groups, units
  or periods, while remembering that resistance is recorded by the officer who used
  force.
- Counts depend on what policy requires to be reported. A change in the reporting
  threshold (for example adding firearm pointing) looks like a jump in force.
- Low annual numbers of serious events mean wide uncertainty. Use several years.
- Repeated involvement of the same officers is an early-intervention question, handled
  with peer comparison and human review.

## Small numbers

- Percentage change on a small base misleads. Show counts. Consider not showing a
  percentage at all when the base is under about 10 or 20.
- Rates for small populations swing wildly. Pool years or areas, or show a range.
- A simple uncertainty guide for a count N is plus or minus about two times the square
  root of N. A change inside that range is consistent with chance.
- Rankings of beats, officers or small towns on small counts mostly rank noise.
- Rare serious events (homicide in a small city) should be described, not trended.

## Disclosure control for statistics

Aggregates can identify people. A table showing one juvenile sexual assault victim in
a named small neighbourhood tells neighbours who it was.

- **Minimum cell size** for public tables that combine sensitive categories with small
  geographies or small demographic groups. Thresholds of 5 or 10 are typical. Suppress
  or merge categories below it.
- **Complementary suppression**: if one cell is suppressed, a total can reveal it by
  subtraction. Suppress a second cell or publish ranges.
- **Sensitive categories** that deserve coarser geography or citywide-only figures:
  sexual offenses, offenses against children, domestic violence, hate crime victims,
  suicide and mental health contacts, juvenile offenders.
- **Demographic crosses**: age by sex by race for small areas is identifying. Offer
  one or two dimensions at a time.
- **Free text is never published** without review.
- **Internal dashboards** are not exempt. Analysts and commanders have access to the
  records anyway, but screenshots travel. Mark internal products as such.
- **Differences between releases** can disclose. If this month's table differs from
  last month's by one, the new case is exposed.

## Location masking for maps and open data

| Technique | Use |
|---|---|
| Hundred-block generalization ("1200 block of Main St") | The standard for public incident lists and maps. Coordinates are moved to the block's midpoint or a point on the segment |
| Snap to intersection or street segment centre | Similar; avoids implying a specific house |
| Grid or hexagon aggregation | Public heat maps. No individual points at all |
| Area-only (beat, neighbourhood, tract) | For sensitive offense types |
| Random displacement within a radius | Weak on its own for sparse areas, and can land a point on an uninvolved house. Prefer snapping to public right-of-way |
| Exclusion | Offense types or records that must not be mapped publicly at any precision |
| Time coarsening | Date without time, or week only, for sensitive types |

Rules:

- Decide precision by offense type. Vehicle theft at block level is fine. Sexual
  assault and domestic violence are usually area-level or omitted, since the location
  is often the victim's home.
- Rural and low-density areas need coarser treatment. A block with one house is an
  address.
- Juvenile-involved incidents, incidents with a victim pseudonym, and restricted or
  sealed records follow the release rules in `modern-policing-practices`.
- Never send precise coordinates to the browser and hide them with styling. Mask on
  the server.
- Keep the masked location stable for a given incident, or repeated downloads can be
  averaged to recover the true point.
- Open-data rows should carry a non-meaningful identifier, not the case number, where
  the case number would let someone look up a protected record.

## What to publish

A reasonable public set for a municipal agency, updated on a schedule:

| Dataset | Content | Notes |
|---|---|---|
| Crime incidents | Offense type and category, date (and time band), block-level location or area, case status | Excludes sensitive types or generalizes them further |
| Arrests | Charge category, date, area, age band, sex, race and ethnicity | No names in bulk data, even where individual arrest records are public, to avoid creating a permanent searchable archive of arrests that did not lead to conviction |
| Calls for service | Type, priority, time, area, disposition | No caller information |
| Traffic stops | The statutory stop-data fields | No identifiers for the driver. Officer identifiers per law and policy |
| Use of force | Date, area, force type, subject and officer demographics, injury, reason for contact | Small numbers; watch re-identification |
| Complaints | Allegation type, finding, month | |
| Summary measures | The monthly and annual figures with definitions | |
| Policies and the data dictionary | | Without definitions, the data will be misread |

Publication practice:

- Publish definitions, known limitations and the as-of date with every dataset.
- Say that figures are preliminary and can change as cases are investigated,
  reclassified, unfounded or expunged.
- Apply expunction and sealing to already-published record-level data on the next
  refresh. Full-file replacement, not append-only, makes that possible.
- Keep the public figures reconcilable with what is reported to the state.
- Provide machine-readable formats and a stable schema.

## Prediction, risk scores and feedback loops

- **Feedback.** Patrols directed by a model produce more recorded incidents where they
  go, particularly for offenses discovered by police. The model then sees more crime
  there. Without correction this confirms itself.
- **Label bias.** The training target is recorded crime or arrests, not crime. Groups
  and places with more past enforcement appear riskier.
- **Base rates.** Predicting rare events for individuals yields mostly false
  positives, even with a model that sounds accurate.
- **Opacity.** A score nobody can explain cannot be challenged by the person affected
  or defended by the agency.

Minimum conditions before any predictive or scoring feature goes into an RMS: a
written purpose and policy approved by the agency; inputs limited to what is relevant
and lawful (no protected characteristics, and care with proxies such as address);
validation against a simple baseline; an analysis of impact by group and area;
transparency about method; a recorded human decision for any action; a review
schedule; and a way to switch it off. For place-based outputs, prefer offenses reported
by the public as the training target, prefer short lists of chronic locations, and
pair deployment with a record of what was done there so that it can be evaluated.

For many agencies the right answer is a well-made list of repeat locations and a
threshold alert, with no model at all.

## Person-level and officer-level lists

**Prolific offender, focused deterrence and "top offender" lists**

- Entry criteria must be written, factual and based on conduct (convictions, arrests
  for specified offenses, named-suspect involvements), with the weight of each stated.
- Victimization, being a witness, field interviews alone, association alone and
  mental health contacts must not add to a score.
- Each entry has a reviewer, a review date and an exit rule. People leave the list.
- The list is intelligence-type information: restricted access, logged use, not
  shared as fact with other agencies.
- A person's presence on a list is never probable cause and should not appear on
  patrol screens as a bare label without context.

**Officer-level measures**

- Compare like with like: same assignment, area and shift.
- Use them to start a supervisory conversation or review, and record the outcome.
- Productivity counts (stops, citations, arrests per officer) create pressure for
  low-value enforcement and, in several states, citation quotas are unlawful. Do not
  build leaderboards.
- These are personnel records. Restrict access, and check state law and labour
  agreements before exposing them beyond the chain of command.

## Presenting results honestly

- Lead with what the number is and is not: unit, period, source, as-of date.
- Give counts with every rate and percentage.
- Use the same scale when comparing areas or periods side by side, and start count
  axes at zero.
- Avoid dual-axis charts for crime and enforcement trends. They suggest causation.
- Annotate known breaks: a new reporting system, a policy change, a boundary change, a
  definition change.
- Separate description from explanation. "Burglary fell 12% (412 to 363)" is a
  finding. Why it fell is a hypothesis unless an evaluation supports it.
- When the data cannot answer the question, say that and say what would.
