---
name: next-steps
description: The model and effort to name whenever you suggest a next step in Authority.Records - a roadmap item, a follow-up fix, a PR to start, a session to run, or a reviewer to launch. Risk outranks size; read it before suggesting any next step or choosing a model for delegated work.
---

# Suggesting next steps

Whenever you suggest a next step (a roadmap item, a follow-up fix, a PR to start), name the model and effort to run it with, plus a few words on why. Pick by the cost of a mistake, not the size of the change. Use the first rule that matches, so risk always outranks size and tier:

- **Fable 5.2, `high`:** planning a new step, and building its first slice (the step's first PR), in one of the hardest cross-cutting designs (1.3, 1.6D, 3.2, 3.3). The step's later PRs follow the rules below; for these four that means Opus 5.5 at `xhigh`.
- **Opus 5.5, `xhigh`:** work that touches access control or authentication, audit or another CJIS Security Policy control, evidence chain of custody, a statutory duty or a legal document, a state or FBI submission, CJIS hosting, or existing data, whatever its size or tier. For example: permissions (1.3, 1.3R), audit (1.4), sessions and sign-in (1.5, 4.5), the HTTP API (1.25), PostgreSQL (1.6D), production and CJIS readiness (1.6I, 1.6), NIBRS (1.2, 1.15, 1G.3), records release (1.19), sealing and expunction (1.20, 3.3), evidence custody (1.11), legacy import (3.2), state interfaces (1G.1, 1G.4), the hosting and AI data decisions (D3, D4), tier 0 issues on security, NIBRS codes, time handling or citations, and any migration that touches existing columns.
- **Opus 5.5, `high`:** other tier 1 and tier 1G features, and anything of size M, L or XL in `Documents/rms-feature-roadmap.md` (0.1 included).
- **Sonnet 5.5, `medium`:** small work with none of the risks above: other tier 0 issues, size S items such as tier 2 easy wins and tier 5 polish, doc updates, UI polish.

Anything no rule covers, such as the field client decision (D1), defaults to Opus 5.5 at `high`. Read-only search and summarizing subagents you delegate to are outside these rules: run them on Haiku 5.5 or Sonnet 5.5 at `low`, whatever the topic. `max` is for a single stubborn bug that `xhigh` didn't crack, not for planned work.

Test-only fixes and test-gap follow-ups (tests added for code that already exists, no product code changed) take Sonnet 5.5 `medium` even when the code under test is on the `xhigh` list, unless the test needs a design decision about access or audit. Under the `lean` modifier the conductor runs at most two Opus sessions (see `Documents/conductor-runs.md`).

Effort here is the reasoning effort to run the suggested work with. It is not a `/code-review` level, and nothing in this section asks for `/code-review` at `max`.
