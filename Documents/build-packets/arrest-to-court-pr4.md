# Arrest to court PR 4: the custody and arrest type screens

**Spec:** [Arrest to court](../specs/arrest-to-court.md), Progress line "PR 4: the custody and arrest type screens"
**Base:** arrest to court PR 3 (23 December 2026)
**Risk, model, effort:** React screens over rules the server holds, size M → Opus `high`
**Review:** two rounds: Sonnet `high`, then Opus `high`; one checks what an agency outside Texas sees
**Size:** M
**Depends on:** nothing unmerged (PRs 1 to 3 are built)
**Collides with:** any packet that changes `web/src/features/arrests/ArrestScreen.tsx`, `Modules.Records.UI/Demo/DemoDataset.cs` or `scripts/demo-browser/a11y.js`

## Scope
- **A "Custody" section** on the arrest, beside "Booking and tracking numbers" and built as it is (its own Edit and Save, no lock): where the person went, the jail, booked at, magistrate, release, affidavit, foreign national and consulate. Only the questions the answer needs are shown: a person cited and released has no jail. Changing the answer clears what the new one does not ask, and says so before the save, because the server refuses a field the answer does not take.
- **The clocks**: "Magistrate by 14:20 on 23 December (31 hours left)", turning amber (`due`) and red (`past`) as the server's `state` says, in words as well as color, gone once met; the law (`law`) beside it where there is one. While the arrest's time is not known (`fromDayStart`) the hours are "up to". Without a limit, only the hours since the arrest. On the arrests list, the filters "Magistrate due" (`magistrateDue`) and "Held past a limit" (`pastCustodyLimit`), in the export too, the first offered only where `arrestMagistrateLimitSet` is true in the client settings and the second where `arrestLimitsSet` is.
- **The warnings**: `warning` (the arrest's type and the record disagree) and, for a foreign national, `consularNotice` with its link, where the person and the consulate were not both told.
- **The filing form** starts "custody at filing" from `atFiling`.
- **On the arrest create screen**, where the person went, since the officer knows it then and a booking message waits on it.
- **The arrest type** field's help text says what each type is; the settings screen shows the new defaults and lets an agency add those it lacks.
- **The demo**: arrests in each answer, one with a clock running and one past amber, dated from the seeding so that the clock is live after every nightly reset.

## Read first
- `web/src/features/arrests/ArrestTracking.tsx` (by arrest to court PR 2): the section to follow, whole.
- `Modules.Records.Application/Arrests/Custody/ArrestCustodyRequests.cs:18-115` (by arrest to court PR 3): the read, with what each part means, and the save. The refusals are `arrest.custody.<field>`, by the field names `answers[].fields` and `alwaysAsked` use.
- [What PR 3 built](../specs/arrest-to-court.md#pr-3-the-custody-section-and-the-arrest-types-on-the-server), and decisions D11 to D20.
- [Frontend conventions](../../.claude/skills/frontend-conventions/SKILL.md#testing-a-screen), and its date and time field and InfoTip rules.
- `Modules.Records.UI/Demo/DemoDataset.cs:1193-1290` (the demo's arrests and their numbers, which derive from the record number because the history seeder runs apart).

## Files
**Create**
- `web/src/features/arrests/ArrestCustody.tsx` (new), `web/src/features/arrests/custodyClocks.ts` (new), Vitest files beside them.
**Change**
- `web/src/features/arrests/`: `ArrestScreen.tsx`, `ArrestCreateScreen.tsx`, `createArrest.ts`, `api.ts`, `ArrestListScreen.tsx`, `listSearch.ts`; `scripts/demo-browser/a11y.js`; `Modules.Records.UI/Demo/DemoDataset.cs`.

## From PR 3, as built
- The clocks are worked out at the read. The screen counts down from `dueAt.atUtc` and `startedAt.atUtc` with its own clock and turns amber at `warnAt.atUtc`; it reads the record again when a clock passes one.
- Times go up as `{ at, choice }` on the clock of `timeZoneId`, which is sent back as `entryTimeZoneId`. A time that happens twice or never is a 400 on its field (`BookedAt`), answered with `choice`, as `arrestedAt` is.
- Every save sends the whole record, and one with no answer clears it. Send a time back as it was read and it stays the same instant.
- A person moved to another jail is a change of the jail, not a release: say so in the help text of "Released at".
- `BookingFacility` has no defaults, so an agency with none has an empty list: the field says where to add one. An agency from before PR 3 has no release methods until it loads the defaults on its picklists page.
- `arrestLimitsSet` and `arrestMagistrateLimitSet` are new in the client settings, beside `arrestNumberAsked`, which the list's other filter is offered by.
- A magistrate's time alone does not stop the release clock (D19); "Probable cause found" does. Ask for the two side by side, offer the magistrate's time as the finding's, and where the first is there without the second say that the release limit still runs. For a person wanted on a warrant the finding is older than the arrest, and the only time that may be: the help text says so, and a clock with `endedAt` before `startedAt` is `met`.

## Owner rulings
- None. The builder's decisions D11 to D20 wait for the owner's word.

## Tests
- Vitest with a fixed clock: each limit before, at and past its edge; the questions each answer shows; another state shows elapsed hours and no statute or filter.
- Playwright at phone and desktop width: record custody on a closed arrest. The axe crawl over the section, open for editing, and over a red clock.

## Migration
None.
