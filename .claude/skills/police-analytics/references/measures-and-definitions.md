# Measures and their definitions

Each measure with its formula, the choices hidden inside it and the usual mistakes.
Offense codes refer to NIBRS (see the `nibrs-ucr-reporting` skill).

## Contents

- [Crime counts](#crime-counts)
- [Crime categories](#crime-categories)
- [Crime rates](#crime-rates)
- [Change over time](#change-over-time)
- [Clearance](#clearance)
- [Arrests](#arrests)
- [Calls for service and response time](#calls-for-service-and-response-time)
- [Citations and traffic](#citations-and-traffic)
- [Stops, searches and force](#stops-searches-and-force)
- [Investigations and workload](#investigations-and-workload)
- [Repeats and concentration](#repeats-and-concentration)
- [Property and drugs](#property-and-drugs)
- [Harm-weighted measures](#harm-weighted-measures)
- [Data quality measures](#data-quality-measures)
- [Reconciling with what was reported to the state](#reconciling-with-what-was-reported-to-the-state)

## Crime counts

| Count | Definition | Use |
|---|---|---|
| Incidents | Distinct incident reports containing at least one qualifying offense | Workload; "how many events" |
| Offenses | Offense records, under NIBRS rules up to ten distinct offense types per incident | Offense-type breakdowns. One incident with a burglary and an assault appears in both rows, so the rows sum to more than the number of incidents |
| Victims | Victim-to-offense connections | Crimes against persons. Three people assaulted in one incident is three aggravated assaults |
| NIBRS-convention offense count | Persons crimes by victim; property crimes by offense, with motor vehicle theft by vehicles stolen; society crimes by offense | The count that matches FBI publications |
| Hierarchy count | Each incident counted once under its most serious Part I offense | Only for comparison with historical Summary figures. See `nibrs-ucr-reporting/references/srs-and-other-collections.md` |

Rules:

- State the unit in the title: "Burglary incidents", "Aggravated assault victims".
- Totals across offense types should be incident counts or should say that incidents
  with several offenses are counted more than once.
- Attempts are included in crime counts by convention and can be split out with the
  attempted or completed element.
- Unfounded reports are excluded. A report unfounded after publication lowers the
  earlier figure, which is why figures need an as-of date.
- Justifiable homicide (09C) is never part of murder or violent crime counts.
- Offenses reported to the agency but occurring elsewhere, and referrals to other
  agencies, are not the agency's crime.

## Crime categories

| Category | NIBRS codes | Notes |
|---|---|---|
| Murder and nonnegligent manslaughter | 09A | Negligent manslaughter (09B) is reported separately |
| Rape | 11A, 11B, 11C | The post-2013 definition. Criminal Sexual Contact (11D, formerly Fondling) is a separate line |
| Robbery | 120 | |
| Aggravated assault | 13A | |
| **Violent crime** (conventional) | 09A, 11A to 11C, 120, 13A | The FBI's long-standing violent crime total |
| Burglary | 220 | |
| Larceny-theft | 23A to 23H | Shoplifting 23C, theft from building 23D, theft from motor vehicle 23F, parts 23G are useful sub-lines |
| Motor vehicle theft | 240 | |
| Arson | 200 | Often shown apart from the property total |
| **Property crime** (conventional) | 220, 23A to 23H, 240, with or without 200 | Say whether arson is in |
| Simple assault and intimidation | 13B, 13C | Large volume; never fold into "violent crime" without saying so |
| Crimes against persons, property, society | By the offense's crime-against attribute | The NIBRS grouping. Note that robbery is a crime against property here, though it is in the violent crime total |
| Family or domestic violence | Any person offense where the victim-to-offender relationship is a family, household or intimate-partner value, or the state family violence flag is set | A cross-cutting flag, not an offense code. Define which relationships count |
| Gun crime | Offenses with a firearm weapon code | Depends on weapon data quality |
| Hate crime | Offenses with a bias motivation other than none or unknown | Small numbers; see publication rules |

Local categories ("quality of life", "Part 1", "Group A persons") are fine if each has
a written code list kept with the report definition.

## Crime rates

```
rate per 100,000 = offenses in period / resident population x 100,000
```

- Use the same population source and year convention as the comparison figures.
  Census Bureau annual estimates are the usual source.
- Annualize partial periods only with a clear label, and never from a short period.
- Resident population is a poor denominator for places with many visitors, workers or
  students, and for small populations a handful of offenses swings the rate.
- Better-matched denominators where available: burglaries per 1,000 households or
  premises, vehicle thefts per 1,000 registered vehicles, shoplifting per store,
  assaults per licensed premises.
- Rates for sub-areas need sub-area populations. Do not compute per-capita rates for a
  downtown beat with few residents and present it as dangerous.
- Ranking cities by crime rate is discouraged by the FBI itself, because differences in
  reporting, demographics, urban form and classification dominate.

## Change over time

| Comparison | Definition | Notes |
|---|---|---|
| Year to date against prior year to date | 1 January to the as-of date, both years | Use the same cut-off day. Leap years shift by a day |
| Period against same period last year | For example the last 28 days against the same 28 days a year earlier | Controls for season. CompStat reports commonly show week, 28-day and year-to-date columns |
| Period against previous period | This month against last month | Affected by season and month length. Prefer fixed 28-day periods |
| Against a multi-year average | Current count compared with the mean of the same period in the previous three to five years | Dampens one unusual year |
| Rolling 12 months | Sum of the last 12 months, plotted monthly | Removes seasonality and shows the underlying trend |

```
percent change = (current - prior) / prior x 100
```

- Undefined when the prior count is zero. Show "n/a", not infinity or 100%.
- Show the two counts with the percentage, always.
- With small counts, change is mostly noise. Counts of crime behave roughly like
  Poisson counts: a typical random swing is on the order of the square root of the
  count. A beat that goes from 4 burglaries to 7 has told you nothing yet.
- A threshold test is more honest than a percentage: flag when the current count
  exceeds the historical mean for the same period by more than about two standard
  deviations.
- Recent periods are incomplete, because reports are still being written, approved
  and reclassified. Mark the last few weeks as provisional or compare like with like
  by using data as it stood at the same lag.
- Changes in recording practice, classification rules, online reporting or boundaries
  look like changes in crime. Annotate them on the chart.

## Clearance

NIBRS clears incidents, not offenses, by arrest or by exceptional means (see
`nibrs-ucr-reporting/references/classification-rules.md`).

```
clearance rate = offenses cleared during the period / offenses reported during the period x 100
```

- This is the FBI convention and it mixes cohorts: a 2019 murder cleared in 2026 counts
  in the 2026 numerator. The rate can exceed 100% for small categories.
- A cohort rate answers a different question: of offenses reported in the period, what
  share has been cleared so far. It rises as time passes, so state the as-of date and
  compare cohorts at the same age (for example cleared within 90 days).
- Show clearance by arrest and exceptional clearance separately. A high share of
  exceptional clearances deserves scrutiny, since misuse of that category is a known
  integrity problem.
- Exceptional clearance requires all of: the offender identified, enough evidence to
  arrest and charge, the offender's location known, and a reason outside police
  control preventing arrest. The reasons are coded values (death of offender,
  prosecution declined, in custody of another jurisdiction, victim refused to
  cooperate, juvenile not taken into custody).
- One arrest can clear many incidents, and several arrests may clear one. Do not
  divide arrests by offenses and call it a clearance rate.
- An administrative closure ("inactive", "suspended", "leads exhausted") is a case
  status, not a clearance.
- Clearances involving only offenders under 18 are traditionally shown as a sub-count.

## Arrests

| Measure | Definition | Notes |
|---|---|---|
| Arrests | Arrest events: one person taken into custody, cited or summoned on one occasion | A person arrested three times in a year is three arrests |
| Arrestees (distinct persons) | Distinct master name records among arrests | Depends on name-index quality |
| Arrest charges | Charges across arrests | Much larger than arrests. Do not label as arrests |
| Arrests by offense | Each arrest counted once under its most serious arrest offense (NIBRS reports one arrest offense per arrestee) | Summing all charges overstates |
| Arrest type | On-view, taken into custody on a warrant or prior report, summoned or cited | Custodial and non-custodial arrests are different workloads |
| Juvenile arrests | Arrestee age under the relevant threshold at the arrest date | Say which threshold: under 18 for federal reporting, the state's own age for local use |
| Arrest rate | Arrests per 100,000 residents, or per 1,000 offenses | Arrestees are not all residents |

Arrest counts measure police activity as much as crime. For drug, weapon, disorderly
conduct and DUI offenses the count is driven by enforcement effort.

## Calls for service and response time

These come from CAD. If the RMS only holds incidents, it cannot produce them alone.

| Interval | From | To |
|---|---|---|
| Call processing (queue) time | Call received or entered | First unit dispatched |
| Travel time | Dispatched | First unit arrived |
| Response time | Call received | First unit arrived. Say which start point is used |
| On-scene or service time | Arrived | Cleared |
| Total committed time | Dispatched to cleared, summed over all units on the call | Workload in officer-hours |

- Report by priority level. A blended average across emergencies and cold reports
  means nothing.
- Use the median and the 90th percentile.
- Exclude or separate officer-initiated activity (traffic stops, checks), where
  response time is zero by construction.
- Missing arrival times are common, because officers forget to press the button. Report
  the share of calls with a usable arrival time, and do not treat missing as zero.
- Citizen-generated calls against officer-initiated activity is a standard split for
  workload and for describing proactive policing.
- Calls are not crimes. Many calls produce no report and the dispatched call type is
  often not what was found.

## Citations and traffic

- Count citations (documents) and violations (charges) separately. One citation can
  carry several violations.
- Warnings are their own series.
- By violation type, location, time, officer and outcome.
- Crash measures (total, injury, fatal, alcohol-related, by location and contributing
  factor) come from crash reports. Rates per vehicle-miles travelled or per
  intersection entering volume need traffic counts from the transportation agency.
- Enforcement-to-crash comparisons (are citations written where and when crashes
  happen?) are the standard traffic-safety analysis.

## Stops, searches and force

Definitions here; how to interpret disparities is in
`fairness-privacy-and-publication.md`.

| Measure | Formula |
|---|---|
| Stop share by group | Stops of group / all stops |
| Search rate | Stops with a search / stops, by group. Split discretionary searches (consent, probable cause) from non-discretionary ones (incident to arrest, inventory) |
| Hit rate (contraband yield) | Searches finding contraband / searches, by group and search basis |
| Outcome rates | Warnings, citations and arrests as shares of stops, by group and reason |
| Use-of-force rate | Force incidents per 1,000 arrests, or per 10,000 calls or contacts. State which. Per-resident rates are weak |
| Force by level | Counts by highest level of force used in the incident |
| Injury rates | Share of force incidents with subject injury, and with officer injury |
| Complaint rate | Complaints per 100 officers, or per 10,000 contacts; sustained share |

Count force incidents, subjects and applications separately. One incident with two
officers and one subject is one incident, one subject, and possibly several
applications.

## Investigations and workload

| Measure | Definition |
|---|---|
| Cases assigned | Incidents assigned to an investigator in the period |
| Open caseload | Cases assigned and not closed, per investigator, at a point in time |
| Case age | Days since assignment for open cases; median and count over a threshold |
| Time to first follow-up | Report date to first investigative activity |
| Time to clearance | Report date to clearance date, for cleared cases; median |
| Screening outcomes | Share of reports assigned, suspended at intake, by solvability factors present |
| Filing outcomes | Cases referred to the prosecutor; accepted, declined, returned for more work |
| Report timeliness | Occurrence or dispatch time to report submission; submission to approval; share returned for correction |
| Report-writing time | If captured, time spent per report type |

Caseload comparisons between units need weighting by case type. Twelve homicides and
twelve bicycle thefts are not equal work.

## Repeats and concentration

| Measure | Definition | Notes |
|---|---|---|
| Repeat location | Addresses or places with two or more incidents of a type in a window | Normalize addresses first. Large premises (hospitals, malls, the police station itself, intersections used as default locations) dominate and need handling |
| Repeat victim | Persons or households victimized two or more times in a window | Risk of repeat burglary is highest soon after the first |
| Repeat or prolific offender | Persons with N or more arrests or named-suspect involvements in a window | Depends on identity resolution. Arrest is not conviction. See the cautions on person-level lists |
| Concentration | Share of incidents accounted for by the top x percent of places, victims or offenders | A small share of places produces a large share of crime in every city studied |
| Near-repeat | Elevated risk at locations close to a recent event for a short time afterwards, best documented for burglary and shootings | Tested with space-time clustering methods |

## Property and drugs

- Value stolen and value recovered, by property type. Recovery rate is value recovered
  over value stolen, but recoveries may relate to earlier thefts.
- Stolen vehicles recovered, as a share of vehicles stolen, with median days to
  recovery.
- Drug seizures by type and quantity. Convert units carefully and do not add different
  drugs together. Street-value estimates are unreliable and best avoided.
- Firearms recovered, by type and circumstances.

## Harm-weighted measures

Counting treats a murder and a shoplifting as one each. Harm indices weight each
offense by seriousness, commonly using sentencing guidelines or statutory penalties
(the Cambridge Crime Harm Index is the best-known approach; several national
statistics offices publish severity-weighted indices).

- The weight table is a policy choice. Publish it.
- A harm total is dominated by rare serious offenses, so it is volatile for small areas
  and short periods.
- Useful for ranking places, people or problems where volume alone misleads, and for
  showing that falling counts can hide rising harm.
- Exclude offenses that are mainly detected by police (drugs, weapons possession) or
  show them separately, since their counts reflect activity.

## Data quality measures

Publish these to the people who rely on the data, and watch them as leading
indicators.

| Measure | Definition |
|---|---|
| Geocoding rate | Share of incidents with usable coordinates. A commonly cited minimum for reliable mapping is about 85% |
| Unknown and missing rates | Share of records with unknown or blank values, per reporting field (victim race, relationship, weapon, location type) |
| NIBRS error rate | Rejected reports over reports submitted. The FBI's certification standard is a sustained rate of 4 percent or less |
| Approval lag | Days from report to approval; reports still in draft after N days |
| Reclassification rate | Share of reports whose offense code changed after approval |
| Duplicate rate | Potential duplicate master records per 1,000 records |
| Default-value clustering | Share of records with time exactly 00:00 or 12:00, the first of the month, or the station's address as location |
| Narrative and code agreement | From audit samples: share of reports where the coded offense matches the narrative |

## Reconciling with what was reported to the state

Internal dashboards and the NIBRS submission will differ. Know why:

- **Timing.** The submission is as of its generation date. The dashboard is live.
- **Date basis.** NIBRS files incidents by incident date, or by report date when the
  incident date is unknown.
- **Scope.** Group B offenses appear in NIBRS only as arrests. Incidents rejected and
  not yet corrected are not in the state's count.
- **Unit.** Published FBI tables use the NIBRS counting convention.
- **Local categories.** Agency-defined groupings do not exist in NIBRS.
- **Unfounded and deleted.** Handled by update or deletion at the state.

Provide a reconciliation report that starts from the dashboard figure and walks to the
submitted figure with each difference counted.
