# CJIS evidence: the control matrix

`controls.yml` has one entry for each control row of the CJIS Security Policy digest
(`.claude/skills/ncic-cjis/references/cjis-security-policy.md`, v6.1): who answers for it, its status today and the
evidence. It is for the people who build the system. The readable package for an auditor is generated from it by 1.6
PR 12 (`Documents/specs/1.6-production-readiness.md`, D34 to D36).

**What the statuses describe.** The application as an agency would run it, with the demo off, and the hosting as it
is today: one Lightsail host holding fictional data. Nothing here says the system is compliant. The agency and the
CSA decide that.

```bash
python3 scripts/check-cjis-evidence.py    # CI runs it too
```

**A pull request that builds, moves or renames something named here updates the entry.** Ticking a pull request in its
specification fails the check until every row it was to close has been looked at.

## Fields

| Field | What it holds |
|---|---|
| `id` | The first cell of the digest's row, word for word |
| `cloud` | What the policy's cloud matrix says for a service bought as software: `provider`, `both`, `agency` or `cso`. Its "provider" is the vendor together with its hosting. A group with mixed values has `both` |
| `hands` | Who answers here ("Whose work each control is" in the specification): `application`, `hosting`, `provider` (AWS), `vendor`, `agency`, `csa` |
| `status` | `met`, `partly`, `not-met`, `duty` (no software closes it) or `not-applicable` |
| `stops_at` | What is missing; for `not-applicable`, when it would apply |
| `closed_by` | What closes the rest: a pull request (`1.5 PR 4`), a roadmap item (`1G.1`), a row of the classic retirement plan (`classic C2`), a line of the owner's checklist (`O12`), or `unplanned` when nothing does yet |
| `evidence` | Pointers, by kind, below |
| `verify` | What the digest says must still be confirmed in the policy PDF |

| Pointer | Form |
|---|---|
| `test` | `Class.Method`, or `web/….test.tsx#title`. A skipped test does not count |
| `code` | A path, with `#text` that the file must hold. A document is a `doc`, not code |
| `infra` | A Terraform or template resource, `infra/…#resource`, outside a comment. None makes a row met before `infra/` exists |
| `doc` | `path.md#Heading` |
| `record` | `YYYY-MM-DD, what it is and where it is kept` |
| `owner` | A line of the owner's checklist, `O1` to `O16` |

## What a status may claim

- `met` needs evidence: a test or code for the application, a declared resource or a dated record for the hosting. A
  document alone is not enough.
- `met` is only for a control that the application and the hosting close by themselves. When the vendor, the agency,
  the provider or the CSA answers for a part, the row is at most `partly` and `stops_at` names their part.
- A limitation worth writing down makes a row `partly`.
- `duty` names the checklist line that covers it. Tests or code beside it are what the software gives the person.

`cloud: both` does not by itself give a row the hand `agency`. The policy splits such a control between the agency and
its provider. The row names the agency only where it must do something beyond using the software, and names it alone
where the decision is the agency's (AC-3(14), AC-21, AC-22).

Two readings apply throughout. "Approved" random numbers, hashes and encryption are read as approved algorithms;
whether the module that runs them is FIPS validated is answered once, at SC-13 b. The session identifier that
IA-5 o (1) m asks for in a URL or posted content is, for the HTTP API, in a request header.

## What can be done without signing in

AC-14 asks for this list. The agency's security plan has to carry it.

| Action | Why it needs no sign-in |
|---|---|
| Read `/health`, `/health/live` and `/health/ready` | Monitoring and the deploy check. They give a state and the released commit, no records and no error detail |
| Open the sign-in pages and post a password, a code or a recovery code (`/account/login`, `/account/login-mfa`, and `sign-in`, `sign-in/mfa`, `options` and `antiforgery` under `/api/v1/auth`) | Signing in |
| Sign out | A session that has already ended can still be left |
| See the access denied, error and not found pages | They say what went wrong, without record content |
| Load styles, scripts, icons and the empty shell of the React pages (`/app/`) | The browser needs them before sign-in. Every request for data needs a session |
| Be redirected from the old change-password address | It leads to a page that needs a session |
| Open the connection of the older pages (`/_blazor`) | It carries nothing until a page is opened, and every page checks the session |
| Be told that a key is not valid (`/api/v1/systems`) | An outside system signs in with its connection's key on every call. Without a valid one it gets the same answer whatever was wrong, and learns no route |
| Read `/.well-known/security.txt` | Anyone must be able to report a vulnerability. It gives the contact the installation publishes and a date, and is not there until one is set |
| With the demo on only: enter the demo | Fictional data. Off for an agency |

1.5 PR 4 adds the logon notice to this list.

## To confirm in the policy PDF

These notes of the digest touch no single row:

- The companion defines priority P1 only, and gives no date on which the zero-cycle controls become sanctionable.
- Its list of what changed in v6.1 may be incomplete in the extracted text.
- The cloud matrix is a table of colours in the source, so any `cloud` value may be wrong.
