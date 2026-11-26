# Theme prototypes

Three visual directions for the React front end, each drawn on the same two screens: the
incident list and an incident entry form. This is step 2 of the migration sequence in
`Documents/frontend-stack-decision.md`; see `Documents/specs/frontend-shell.md`.

The three directions share every component and layout. Only the token block in
`web/src/theme/tokens.css` differs, so changing direction later means editing tokens, not
screens. `web/src/theme/tokens.test.ts` checks WCAG 2.1 AA contrast for every direction in
both themes.

## Running and re-taking the screenshots

```bash
cd web && npm ci
npm run dev          # then open http://localhost:5173/app/prototypes.html?direction=night&screen=list&theme=dark
npm run shots:prototypes   # rewrites the 24 PNG files in this folder
```

Query parameters:

- `direction`: `night`, `casefile` or `field`
- `screen`: `list` or `form`
- `theme`: `light` or `dark`
- `density`: `comfortable` or `compact` (optional)

The data is invented (`web/src/prototypes/fixtures.ts`).

On phone width the list becomes cards. The incident number and status are shown without
labels, because the number heads each card and the status is a badge that carries its own
text. Sorting on phones is for the shell's table, which adds a sort control there.

## The directions

| | Night shift (`night`) | Case file (`casefile`) | Field unit (`field`) |
|---|---|---|---|
| Idea | A dispatch console. Dark first, cool slate with a signal-amber accent | A well-kept records office. Light first, warm paper and deep ink blue | A tablet in a patrol car. Maximum contrast and big targets |
| Type | IBM Plex Sans, with IBM Plex Mono for record numbers and labels | Source Serif 4 headings over Inter | Atkinson Hyperlegible Next throughout |
| Density | Tight rows (40 px), small uppercase mono labels | Comfortable rows, sentence-case labels, ruled tables | 56 px rows, 48 px controls, 2 px borders, striped rows |
| Status | Uppercase mono tags | Soft pills | Solid colour blocks with white or black text |
| Suits | Officers at night, clerks entering volume | Records unit, supervisors reviewing, the portfolio audience | In-car and tablet use, low vision, gloves |

Screenshots are named `<direction>-<screen>-<viewport>-<theme>.png`:

- viewports: desktop 1440×900, phone 390×844;
- themes: light and dark;
- each is a full-page capture at 1×.

## Recommendation: Night shift

- **It serves the first persona.** The patrol officer comes first in
  `Documents/personas.md`. Night shift is dark-first for the patrol car at night, dense
  enough for long lists, and its monospace record numbers are easy to scan and to read
  back over the radio.
- **Its light theme reads like an office tool.** It is cool and plain, so the records unit
  and supervisors can use it all day.
- **Field unit's strengths carry over.** Its large targets come back through the
  `comfortable` density in `tokens.css` (`data-density="comfortable"`: 48 px controls and
  touch targets), rather than as a separate theme. Case file's
  serif headings are the most distinctive look, but they lean toward a document reader,
  not an entry tool.

The shell continues with Night shift. The owner may pick another direction at a sprint
checkpoint. That is a change of the `data-direction` attribute and nothing else.
