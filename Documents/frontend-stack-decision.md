# Front-end stack decision (D0)

**Decided 2026-11-24.** If the Blazor part of Authority.Records is rewritten, it moves to:

> **React + TypeScript single-page app (Vite, TanStack Query, React Hook Form + Zod) over
> an ASP.NET Core API.**

C# and .NET stay for everything below the UI. This is option B of "Decision D0" in
`Documents/rms-feature-dependencies.md`, with the front-end framework and libraries now
named.

The owner has also asked for a **new visual theme and new workflows** wherever they make
the app run or look better. The rewrite is not a like-for-like port; see
[Visual theme and workflow](#visual-theme-and-workflow).

## Contents

- [What is being replaced](#what-is-being-replaced)
- [The chosen stack](#the-chosen-stack)
- [Why TypeScript and React for the UI](#why-typescript-and-react-for-the-ui)
- [Why C# stays underneath](#why-c-stays-underneath)
- [Options considered](#options-considered)
- [Visual theme and workflow](#visual-theme-and-workflow)
- [Costs to plan for](#costs-to-plan-for)
- [Migration sequence](#migration-sequence)
- [Open questions](#open-questions)

## What is being replaced

Measured on 2026-11-24:

| | |
|---|---|
| Project | `Modules.Records.UI`, Blazor Interactive Server (one SignalR circuit per user) |
| Size | 98 `.razor` files, about 28,000 lines: 45 pages, 44 components, the rest layout and shared |
| UI services | About 25 in `Modules.Records.UI/Services`, each a thin wrapper over MediatR |
| Styling | Bootstrap 5.3 and Bootstrap Icons from a CDN, plus one 2,950-line `app.css`. No dark mode |
| Hand-written JavaScript | Six files in `wwwroot/js`: maps, hotkeys, key capture, printing, activity tracking, agency selection |
| HTTP endpoints | Health and mugshots only. The core records workflow has none, by design |

What does **not** change: `Modules.Records.Domain`, `Modules.Records.Application`,
`Shared.Infrastructure`, the QuestPDF documents, and their tests. The UI services already
map almost one-to-one onto API endpoints, which is what makes this rewrite affordable.

## The chosen stack

| Layer | Choice | Role |
|---|---|---|
| Language | TypeScript (strict) | All browser code |
| UI library | React | Components and rendering |
| Build | Vite | Development server and production bundle |
| Server data | TanStack Query | Fetching, caching, retries, optimistic updates, and the base for an offline queue |
| Forms | React Hook Form | Large entry forms without re-rendering on every keystroke |
| Client validation | Zod | Field checks and typed form values. The server stays the authority |
| API | ASP.NET Core over the existing MediatR requests | Roadmap item 1.25 |
| Contract | OpenAPI, with TypeScript types generated from it | A renamed C# record breaks the front-end build, not production |
| Server | C# / .NET 10, unchanged | Domain, application, infrastructure, printing |

Still to be chosen, and best chosen together with the new theme: the component and styling
approach (see [Open questions](#open-questions)), the router, and the test tools. Playwright
is already used for the demo checks and should stay.

## Why TypeScript and React for the UI

- **Offline and patrol-car connections.** Blazor Server needs a live connection for every
  click; when in-car LTE drops, the page stops. A single-page app keeps working, and
  service workers plus IndexedDB make offline entry (item 3.10) possible. This is the one
  roadmap requirement Blazor Server cannot meet.
- **Device access without an interop layer.** Camera, barcode scanning, geolocation and
  printing are native browser APIs. Today each needs a hand-written JavaScript bridge.
- **The deepest ecosystem for data entry.** Virtualised grids, keyboard-first accessible
  components, form libraries and mapping are far more mature than their Blazor
  counterparts. Records work is long forms and long lists, so this matters daily.
- **A stateless server.** No per-user circuit held in memory, no sticky sessions (item
  6.5), and no "reconnecting" overlay after a deploy.
- **One API for everything.** The API built for the UI is the same one CAD, e-citation, a
  field client and outside systems need (1.25, 1G.2, 3.10, 6.1).
- **Type safety across the boundary.** Generated types keep the C# requests and the
  TypeScript forms in step.
- **People and tools.** TypeScript and React have the largest hiring pool and the
  strongest tooling, including AI-assisted development.

## Why C# stays underneath

The value of the codebase is in the aggregates, lifecycle and locking rules, the NIBRS
rules, name matching, tenant and soft-delete filters, the outbox and read models, and the
tests that cover them. None of the Blazor problems are in those layers. .NET 10 is a
long-term-support release, strongly typed, and common in government hosting. Rewriting it
in another language would add risk and give users nothing.

## Options considered

| Stack | Language | Offline field use | Rewrite cost | Outcome |
|---|---|---|---|---|
| React + TypeScript SPA over an ASP.NET Core API | TypeScript + C# | Yes | High | **Chosen** |
| Angular over the same API | TypeScript + C# | Yes | High | Sound, but more framework to learn and a smaller component choice |
| Blazor WebAssembly or Auto mode | C# | Partial | Low to medium | Keeps the small ecosystem and large downloads |
| Razor Pages or MVC with HTMX | C# + HTML | No | Medium | Simple and durable, but rules out offline |
| Next.js or full-stack TypeScript | TypeScript | Yes | Very high | Pulls toward rewriting the domain too |

## Visual theme and workflow

The current look and several current workflows were probably shaped by what Blazor Server
and Bootstrap made easy, not by what suits records work. The rewrite should question them
instead of copying them. Each screen moved to React is a chance to redesign it; a port that
looks and behaves the same would waste most of the benefit.

**Theme.** Things the new stack makes practical:

- A design-token system (colour, spacing, type, radius) in place of Bootstrap defaults
  plus overrides, with light and dark modes. Dark mode matters in a patrol car at night.
- Density settings: compact for clerks at a desk, larger touch targets for tablets (1.23).
- Accessible, keyboard-first components that meet WCAG 2.1 AA from the start (issue #132).
- Self-hosted fonts, icons and styles. No CDN dependency, which also simplifies the
  security headers.

**Workflow.** Candidates to review. These are hypotheses about where Blazor limited the
design, to be confirmed screen by screen:

| Today | Likely cause | What becomes possible |
|---|---|---|
| Every keystroke and click goes to the server | Interactive Server model | Instant typing, tabbing and validation; saves happen in the background |
| Explicit save, with work lost if the circuit drops | Circuit state lives on the server | Autosaved drafts kept in the browser, with an unsaved-changes indicator |
| Lists without paging (issue #130) | Rendering cost over SignalR | Virtualised tables with column sorting, filters and saved views |
| Navigating away to look something up | Page-per-task routing | Side panels, split views and tabs, so a name or vehicle opens beside the report |
| Menu-driven navigation | Limited global keyboard handling | A command palette and global search across names, incidents and cases |
| Entry as one long form | Component and state limits | Stepped entry with a completeness and NIBRS-error summary, and jump-to-error |
| Hotkeys through custom JavaScript | Interop required | Shortcuts as a first-class feature, shown in the UI and still per-agency configurable |
| Desktop-first layout | Bootstrap grid as written | Layouts designed for tablet and phone from the start |

**Guard rails for any redesign.**

- The domain rules do not move: lifecycle, lock ownership, validation and permissions stay
  on the server, and a new workflow may not bypass them.
- Agency-specific choices stay configurable with defaults (see "Configurable, with
  defaults" in `Documents/rms-feature-roadmap.md`).
- Printed output that must match a State form (the Texas citation) is not restyled.
- Keyboard-first entry is kept; see the `rms-data-entry` skill and `Documents/personas.md`.

**Suggested first step.** Before the shell is built, redesign two or three representative
screens as clickable prototypes (incident entry, name search and profile, the home
dashboard), settle the tokens and component set from them, and test them with someone who
does records entry.

## Costs to plan for

- **Validation in two places.** FluentValidation stays authoritative. Zod checks are for
  speed and convenience; where practical, generate them from the API contract.
- **Authentication changes shape.** Keep ASP.NET Core Identity with secure, same-site
  cookies (the API and the app served from one origin). No tokens in browser storage. The
  tenant comes from the credential, so `BlazorTenantProvider` is no longer needed.
- **Real-time features need building.** Lock status and live updates came free with the
  circuit. Use polling or a small SignalR hub for those alone.
- **Two toolchains.** CI, the `Dockerfile` and the deploy check gain a Node build step.
  Check `.github/workflows/deploy.yml` before changing them.
- **Two UIs for a while.** Blazor and React run side by side until the last page moves.
- **Offline is separate work.** This stack makes it possible; the sync queue and conflict
  rules are still item 3.10.

## Migration sequence

`master` must stay demo-ready throughout (suspended during the sprint in
`Documents/sprint-2026-11.md`, and back in force when it ends).

1. **Build the API (1.25)** over the MediatR requests while Blazor keeps running. Publish
   the OpenAPI document and generate the TypeScript types.
2. **Design the theme and prototype the key workflows** (above).
3. **Build the front-end shell:** sign-in, layout, navigation, the shared form and table
   components. This is the "front-end shell" item (effort L) named under Decision D0.
   The same PR adds `.claude/skills/frontend-conventions/SKILL.md`, so later screens
   follow what the shell establishes: folder layout; the component and styling approach;
   forms with React Hook Form and Zod while the server stays the authority; server data
   and record locks with TanStack Query; routing; the accessibility rules carried over
   from the Blazor pages; and how a screen is tested with Playwright. Each statement
   names the file that shows the pattern. It also updates the `run-demo` skill for
   whatever changes in starting and driving the app.
4. **Move one read-heavy module first**, such as name search, behind the same Caddy host.
5. **Build new entry screens in React only** (1.9, 1.11, 1.13, 1.16, 1.17, 1.18, 1.20), so
   nothing is built twice.
6. **Move existing pages module by module**, redesigning as they move, and delete each
   Blazor page when its replacement ships.
7. **Remove Blazor** once the last page is gone; `Modules.Records.UI` becomes the API and
   static-file host.

## Open questions

- **D1, the field client.** Still open. This stack keeps both answers available: an
  online-only app, or the same app as a progressive web app with a sync queue.
- **Component and styling approach.** For example headless accessible primitives (React
  Aria or Radix) with a token-based stylesheet, or a full component library. Decide with
  the theme prototypes.
- **Router and test tools.** For example TanStack Router or React Router; Vitest and
  Testing Library for components, Playwright for end-to-end.
- **Where the new app lives.** A `web/` folder in this repository is the simplest choice.
- ~~Whether to rewrite at all, and when.~~ **Decided 2026-11-26: the rewrite goes ahead
  now.** It starts in the sprint described in `Documents/sprint-2026-11.md`, following the
  migration sequence above. From that date new modules get React screens only.
