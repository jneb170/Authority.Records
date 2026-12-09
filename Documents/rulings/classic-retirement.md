# Owner rulings: retiring the classic Blazor pages

The classic retirement plan is `Documents/classic-retirement-plan.md`; its first specification is
`Documents/specs/classic-B0-active-agency.md`. Format and placement: `Documents/rulings/README.md`. Rulings about the
order of the work (B0 before any record page is removed, the freeze on classic pages) are in `process.md`.

## Owner decisions (9 December, about 22:17 UTC)

Answered by: the owner
Source: #652 (classic B0a1)

- **Q1, roles per agency.** An account's roles stay per account, not per agency, until 1.3R PR 5a; a membership is
  granted only where the account's roles should hold. No code change in B0a.
- **Q2, rate limit.** No rate limit on `PUT /api/v1/auth/active-agency` for now.
- **Q3, the last review round.** #652 merged without a further review round on `b55bae4`: its round-3 fixes stay
  unreviewed.
