# Arrest to court PR 4: the custody and arrest type screens

**Spec:** [Arrest to court](../specs/arrest-to-court.md), Progress line "PR 4: the custody and arrest type screens"
**Base:** arrest to court PR 2 (#873, 22 December 2026); check the paths again once PR 3 merges
**Risk, model, effort:** React screens over rules the server holds, size M → Opus `high`
**Review:** two rounds: Sonnet `high`, then Opus `high`; one checks what an agency outside Texas sees
**Size:** M
**Depends on:** arrest to court PR 3 (PR 2 is built)
**Collides with:** any packet that changes `web/src/features/arrests/ArrestScreen.tsx`, `Modules.Records.UI/Demo/DemoDataset.cs` or `scripts/demo-browser/a11y.js`

## Scope
- **A "Custody" section** on the arrest, beside "Booking and tracking numbers" and built as it is (its own Edit and Save, no lock): where the person went, the jail, booked at, magistrate, release, affidavit, foreign national and consulate. Only the questions the answer needs are shown: a person cited and released has no jail.
- **The clocks**: "Magistrate by 14:20 on 23 December (31 hours left)", turning amber and red by the agency's settings, in words as well as color, gone once met. On the arrests list, the filters "Held past a limit" and "Magistrate due", which PR 3 put in the list's query, endpoint and export.
- **On the arrest create screen**, where the person went, since the officer knows it then and a booking message waits on it.
- **The arrest type** field's help text says what each type is; the settings screen shows the new defaults and lets an agency add those it lacks.
- **The demo**: arrests in each answer, one with a clock running and one past amber, dated from the seeding so that the clock is live after every nightly reset.

## Read first
- `web/src/features/arrests/ArrestTracking.tsx` (by arrest to court PR 2): the section to follow, whole.
- `Modules.Records.Application/Arrests/Custody/ArrestCustodyRequests.cs` (by arrest to court PR 3): the requests and their refusals.
- [Frontend conventions](../../.claude/skills/frontend-conventions/SKILL.md#testing-a-screen), and its date and time field and InfoTip rules.
- `Modules.Records.UI/Demo/DemoDataset.cs:1193-1290` (the demo's arrests and their numbers, which derive from the record number because the history seeder runs apart).

## Files
**Create**
- `web/src/features/arrests/ArrestCustody.tsx` (new), `web/src/features/arrests/custodyClocks.ts` (new), Vitest files beside them.
**Change**
- `web/src/features/arrests/`: `ArrestScreen.tsx`, `ArrestCreateScreen.tsx`, `createArrest.ts`, `api.ts`, `ArrestListScreen.tsx`, `listSearch.ts`; `scripts/demo-browser/a11y.js`; `Modules.Records.UI/Demo/DemoDataset.cs`.

## Owner rulings
- None beyond PR 3's.

## Tests
- Vitest with a fixed clock: each limit before, at and past its edge; the questions each answer shows; another state shows elapsed hours and no statute.
- Playwright at phone and desktop width: record custody on a closed arrest. The axe crawl over the section, open for editing, and over a red clock.

## Migration
None.
