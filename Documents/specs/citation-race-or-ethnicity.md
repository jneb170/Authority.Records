# Race or ethnicity and the complaint line on the citation

Post-MVP queue item 4, the citation half (`/channel_private/post-mvp-queue.md` in project memory): the Patrol
review's second finding, "the citation race list has no Hispanic or Latino and no ethnicity on the citation face".
It came out of the attack on the stop data part of 1.17
([`Documents/build-packets/1.17-attack-notes.md`](../build-packets/1.17-attack-notes.md), finding 7 and question 2),
which found that this is the citation's own duty, not the stop's, and needs nothing from 1.17. One PR: Opus 5.5
`xhigh` (a printed legal document and a migration, `.claude/skills/next-steps/SKILL.md`), size S to M, through `/ship`
with up to three review rounds, one of them on a model other than Opus. The stop data itself is 1.17's
([its amendments of 20 December 2026](1.17-field-interviews.md#amendments-of-20-december-2026)).

## Progress

- [x] **PR 1: ethnicity on the citation's defendant, the combined category on the Texas form, the complaint line.**
      Opus 5.5 `xhigh`. Built: #PRNUMBER (see "As built" below; the packet is gone).

## What the law says (read 20 December 2026)

Statuses as the skills give them. Read through a fetch tool that returns close paraphrase and short quotations, not
the full text.

| # | Source | What it says here | Status |
|---|---|---|---|
| S1 | Transportation Code 543.202(a) | "Race or ethnicity" means one of five categories: Alaska native or American Indian; Asian or Pacific Islander; black; white; Hispanic or Latino. The same list as Code Crim. Proc. art. 2B.0051 | Checked (current to 1 January 2026) |
| S2 | Transportation Code 543.202(b)(1), (b)(6) | The record of a case charging a traffic offense includes the charged person's "physical description, including race or ethnicity", and "whether a search of the vehicle was conducted and whether consent for the search was obtained" | Checked. Who keeps the record (the court, under 543.201) is Recalled: the page read does not say |
| S3 | Code Crim. Proc. art. 2B.0053(b)(4) | The agency's racial profiling policy must provide public education about its compliment and complaint process, "including providing the telephone number, mailing address, and e-mail address to make a compliment or complaint with respect to each ticket, citation, or warning issued by a peace officer" | Checked (`tcss.legis.texas.gov`, `CR.2B`) |

That agencies meet S3 by printing the three on the citation is practice, not the statute's words; the agency's legal
advisor decides. This is engineering, not legal advice.

## What is built today (master `0935447`)

- The citation's defendant is an as-of copy of the name (`CitationNameSnapshot`): it holds `SexId` and `RaceId`
  (`Modules.Records.Domain/Entities/CitationNameSnapshot.cs:20-21`) and no ethnicity, though the name record has one
  (`Name.EthnicityId`, the NCIC list: Hispanic or Latino, not Hispanic or Latino, unknown).
- The race list is NCIC's six (`PicklistDefaults.MasterIndices.cs:85-93`): Asian, Black, American Indian or Alaskan
  Native, Native Hawaiian or Other Pacific Islander, White, Unknown. Its own comment says why there is no Hispanic
  race: "that is ethnicity".
- The Texas form prints the race label in its RACE box (`CitationTexasPdfDocument.cs:276`,
  `CitationTexasPrintModelBuilder.CompactRaceDisplay`), cut to twelve characters, with "Hispanic" printed whole for
  an agency that added such an item to its race list.
- The React citation screen asks Sex and Race (`web/src/features/citations/DefendantSection.tsx:364-374`).
- The citation also holds NIBRS arrestee answers for a citation in place of arrest, a race and an ethnicity among them
  (`Citation.NibrsRace`, `NibrsEthnicity`, `Modules.Records.Domain/Entities/Citation.cs:402-412`). They are what is
  reported to the state, in NIBRS codes, and are not printed on the form.
- Nothing in the code holds a compliment or complaint contact, and the Texas form prints none.

## Decisions

Made by the attack on 20 December 2026; the owner's answer to its question 2 is in
[`Documents/rulings/1.17.md`](../rulings/1.17.md).

1. **Ethnicity on the citation's defendant.** `CitationNameSnapshot` gains a nullable `EthnicityId`
   (`PicklistTypes.Ethnicity`), copied from the name with the other descriptors and editable on the citation like
   them. The NCIC race and ethnicity lists do not change. The arrest's copy of its person (`ArrestNameSnapshot`) gains
   the same column, because the two share one contract (`NameSnapshotRequest`, `NameSnapshotInput`,
   `NameSnapshotDto`) and a field one of them accepted and dropped would be a trap. Two nullable columns in one
   migration: the previous image runs.
2. **The combined category on the Texas form.** Where the agency's state has a combined list for its citations (a
   new `StateProfile` member; Texas, citing Transportation Code 543.202(a); none elsewhere), the form's RACE box
   prints the category worked out from the two codes: Hispanic or Latino when the ethnicity is `H`, whatever the
   race; otherwise Asian or Pacific Islander for race `A` or `P`, Alaska native or American Indian for `I`, Black
   for `B`, White for `W`; blank for unknown or unanswered. The box holds about twelve characters today, so where
   the words do not fit the form prints a short form of them, which the PR lists under "As built" (the builder
   checks the form's master, `Documents/TexasCitation/`). An agency's own added race item still prints as its label.
   Outside Texas nothing changes and no Texas statute is cited.
3. **A description of the person, not the stop's answer.** This is the defendant as the record describes them. The
   stop's race or ethnicity (1.17 D12) is what the driver stated or the officer determined; neither fills the other,
   and they may differ. The citation's NIBRS arrestee race and ethnicity are a third thing, the answer reported to
   the state: this PR neither reads nor fills them, and changes nothing about how they are entered.
4. **Not needed to issue, unless the agency says so.** `CitationIssueRequirements` gains the agency-chosen element
   `DefendantRaceOrEthnicity` (a race or an ethnicity that gives a category), not in `RecommendedOptional`: citations
   issue as they do today until an agency adds it to `CitationIssueRequiredFields`.
5. **The complaint line.** Three settings in the Citations area, each empty by default: the compliment and complaint
   telephone number, mailing address and e-mail address (keys in `ConfigurationKeys`, declared in `SettingsCatalog`
   with their shapes checked there; offered only where the state has the duty, through `AppliesIn` as
   `CitationFineAlternativesNotice` is, which today is Texas; `LegalBasisFor` cites art. 2B.0053(b)(4)). When any is set, the Texas form prints one line with those that are set, worded "Compliments or
   complaints:". The demo agency gets made-up values that cannot be dialled or mailed.
6. **The API and the screens.** The shared snapshot contracts gain `EthnicityId`; the citation's `DefendantSection`
   and the arrest screen's person block gain Ethnicity beside Race; `web/openapi/v1.json` and
   `web/src/api/schema.gen.ts` are regenerated (only the first is committed).

## Tests

- Domain: the snapshot copies and keeps the ethnicity; the category for each pair of codes, an unknown and an
  agency-added race item included.
- Application: `SettingsCatalogTests` rows for the three settings (shape, the Texas citation of the statute and none
  elsewhere); the issue requirement refuses only when the agency chose it.
- Integration: a citation and an arrest saved with an ethnicity read it back; a name's ethnicity reaches a new
  citation's defendant and a new arrest's person; the previous rows (null) still print.
- UI host: the Texas form's model prints "Hispanic or Latino" (as fitted) for race White with ethnicity Hispanic, the
  complaint line only when set, and neither Texas wording nor the statute for a non-Texas agency; the API contract
  test for the new field.
- Front end: Vitest for the field; the existing citation Playwright flow still passes.

## Not in this PR

- Stop data, and "From a motor vehicle stop" on the citation (1.17 PR 5).
- Whether the vehicle was searched and consent obtained (S2's second half) on the court's copy: the linked stop holds
  it (1.17 A14).
- A printed written warning, which would carry the same complaint line (1.17 A14).
- Any change to what an arrest prints or reports: its NIBRS arrestee ethnicity is a separate answer and stays one.

## As built

PR 1 (#PRNUMBER), on `master` `77db7c4`.

- **The ethnicity.** `EthnicityId` (nullable) on `CitationNameSnapshot` and `ArrestNameSnapshot`, beside `RaceId`, in
  every copy from the name and every save, and on `NameSnapshotInput`, `NameSnapshotDto` and `NameSnapshotRequest`
  (left out, it is cleared, as every other snapshot field is). Each save holds it to the agency's `Ethnicity` picklist
  as the race is held to `Race`. Migration `CitationAndArrestSnapshotEthnicity` adds the two columns; earlier rows read
  null. On a Texas agency's print the RACE box follows decision 2 for every citation, an issued one reprinted included:
  a race `A`, `P` or `I` that printed as its label cut to twelve characters now prints its category's short form, and
  race `U` now prints blank. The demo's seeded citations keep their defendants' ethnicity on a re-save.
- **The category.** `CitationRaceOrEthnicity` (`Modules.Records.Domain/Common`) works it out from the two codes, as
  decision 2 says; codes compare exactly (the picklist stores NCIC's capitals). `StateProfile` gains
  `CitationRaceOrEthnicityAuthority` (Texas: Transportation Code sec. 543.202(a)) and `HasCitationRaceOrEthnicityList`;
  `GetCitationPrintNoticesQuery`'s `RaceOrEthnicityCategory` carries it to the print, which reads the codes through the
  new `GetPicklistItemCodesByIdsQuery` (`picklist.read`).
- **The RACE box.** The words do not fit, so the box prints a short form: `Am Ind/AK`, `Asian/PI`, `Black`, `White`,
  `Hispanic`. To fit the longest, the defendant row's relative widths moved from AGE 1.0, RACE 1.2, HT 0.9, WT 0.9 to
  AGE 0.85, RACE 1.6, HT 0.7, WT 0.85 (checked on a rendered 4-inch strip with a three-digit age and weight). Unknown
  (race `U` with no Hispanic ethnicity) or unanswered prints blank; an agency-added race item (a code that is not
  NCIC's) prints its label, as before. Outside Texas the box prints the race's label as it always did.
- **The issue element.** `DefendantRaceOrEthnicity` ("Defendant's race or ethnicity") in `CitationIssueRequirements.Optional`
  after the date of birth, not recommended. In a state with the combined list (Texas) it is met as decision 4 says, by a
  race and ethnicity that give one of the five categories (race `A`, `P`, `I`, `B` or `W`, or the ethnicity `H`): an
  agency's own race item without `H` does not meet it, since the form would print a word that is none of the five.
  Decision 4 does not say what it means elsewhere; there (`CitationIssuePolicy.RaceOrEthnicityFromStateList` false) any
  stated race or ethnicity meets it: a race other than `U`, the agency's own items included, or the ethnicity `H` or
  `N`. A business defendant never needs it. The citation screen takes the person to the Race field.
- **The complaint line.** `CitationComplaintPhone` (at most 30 characters: three to fifteen digits with spaces, dashes,
  dots or brackets, an optional leading +, an extension as "ext. 12" or "x12"), `CitationComplaintMailingAddress`
  (one line, at most 150) and `CitationComplaintEmail` (one address, at most 100), each `IdentifiesAgency` (never
  exported, an import leaves it), `UnsetMeans` "Not printed", applying where
  `StateProfile.CitationComplaintContactAuthority` is set (Texas: art. 2B.0053(b)(4)); the shapes are in
  `CitationComplaintContact`. Each resolves to nothing outside such a state, whatever is stored, so a value kept from
  before a move out of Texas never prints. The line prints last in the NOTICE TO DEFENDANT box (beside the form on
  Letter, under it on the 4-inch strip), not on the form's face: "**Compliments or complaints:** Telephone
  972-555-0100; mail ...; e-mail ...", with only those set and no closing period (it would read as part of the e-mail
  address); with none set and no other notice, the box is not
  printed. All three at their longest still fit the Letter page beside the longest offense. The demo agency's values
  are 972-555-0100, a ZIP code of 00000 and an address at `police.example`.
- **The print's settings.** `GetCitationPrintNoticesHandler` now reads every setting it prints through `AgencySettings`
  (the fine alternatives notice resolves as before).
- **The screens.** Ethnicity beside Race in the citation's defendant section and the arrest's person block, and in
  the citation's read view.
