# AI features plan

Approved by the owner on 25 December 2026 ([`rulings/3.5.md`](rulings/3.5.md)). Nothing here is built. Roadmap items 3.5 (form
filling from words) and 3.6 (review assistant), and decision D4 (AI provider and data handling). The redaction helper also
adds to 3.4. Each pull request below needs its specification or packet written before it is built.

## The three helpers

Built in this order:

1. **Narrative check.** "The narrative mentions a knife, but no weapon is entered." It compares the narrative with the form and
   the offense's elements, for the officer before submitting and for the reviewer. The agency's required fields, the FBI and
   Texas DPS reporting rules and the reviewer's "Before you decide" checks need no AI and stay the authority.
2. **Redaction helper.** Release copies already withhold what the record holds. The helper proposes what the clerk must still
   find alone: nicknames, misspellings, relatives and details that identify a child, each with a reason from the state's list.
   It only adds proposals. It never removes a required withholding, and the clerk still confirms they read the text.
3. **Form filling from words.** The officer types what happened and accepts suggested people, vehicles, property and times one
   by one. Saves use the same commands, validation and duplicate matching as today. Typed text first: some browser dictation
   sends audio to the browser maker, so voice needs its own decision. The ruled 4.13 narrative (plain sentences built from the
   entries, no AI) is unchanged; this goes the other way.

## Rules for all three

- AI suggests and shows its source. A person accepts. It never saves, approves or releases by itself.
- It reads only what the signed-in user can open, through the same permission-checked requests. The first version also skips
  juvenile, sealed and restricted reports. A juvenile report is one the app restricts for that reason (by default, a
  child is a suspect, arrestee or runaway); a child who is only a victim or witness does not make it one, and finding
  their details is part of the redaction helper's job.
- Before text is sent, known names, birth dates, addresses, phones, identification numbers and plates are replaced with
  placeholders, reusing what release copies already find. The text is still criminal justice information.
- A switch per agency, off by default. An audit entry for each use (who, which record, which helper, which model, not the
  text). A monthly spending cap.
- What came from AI is recorded. A disclosure prints where state law requires it, and by default in Texas after form filling
  (an agency setting, its default from the state profile; never looser than the law).
- Dismissed suggestions, from any of the three helpers, are kept with the report unless a prosecutor advises otherwise.

## What the build waits for

All eleven pull requests wait for:

- the Fable sprint to be over;
- post-MVP item 10, offense-aware readiness and reviewer checks (not built; it sits in the post-MVP lane, which the owner
  has paused, so that lane or that item has to be resumed first);
- the record screens (4.13) through PR 10, the one-page theft and vehicle burglary entry, so the helpers land on the new
  incident screen.

## The pull requests

Models follow the `next-steps` skill: the AI data decision (D4) and anything that sends record text are Opus 5.6 at `xhigh`;
screens are Opus 5.6 at `high`.

| # | Pull request | Also waits for | Model, effort |
|---|---|---|---|
| 1 | The agency switch, the provider interface (Anthropic's API for the demo), the audit entry, the record of what came from AI and of what was dismissed, the monthly cap | The list above | Opus, `xhigh` |
| 2 | What may be sent: placeholders before sending; juvenile, sealed and restricted reports left out | 1 | Opus, `xhigh` |
| 3 | A test set of made-up narratives, with a measure of how often each helper is right and wrong | 2; the owner's demo key | Opus, `high` |
| 4 | Narrative check: the elements of each offense, checked against the statutes, switched on through the state profile | 3 | Opus, `xhigh` |
| 5 | Narrative check: the request, its findings and the dismissed ones kept with the report | 4 | Opus, `xhigh` |
| 6 | Narrative check: the officer's and the reviewer's screens | 5 | Opus, `high` |
| 7 | Redaction helper: proposals for a release copy | 3; 6 (order) | Opus, `xhigh` |
| 8 | Redaction helper: the clerk accepts or rejects each proposal | 7 | Opus, `high` |
| 9 | Form filling: words to suggested people, vehicles, property and times | 3; 8 (order) | Opus, `xhigh` |
| 10 | Form filling: the suggestions on the new incident page, accepted one by one | 9 | Opus, `high` |
| 11 | Form filling: what was accepted, and the disclosure on the screen, the prints and the filing packet | 10 | Opus, `xhigh` |

## Demo and real records

**Demo.** All three, on made-up data, calling Anthropic's API with a key the owner creates, capped at $20 a month (about 600
narrative checks on a Sonnet class model). Visitors type their own text, so each screen must ask for made-up information only.
Putting the key on the demo host and deploying wait for the owner to ask.

**Real records** wait for all of: production readiness (1.6) and the AWS platform (1.6I); a model in AWS GovCloud with a
confirmed security authorization; no retention of the text, confirmed in writing; acceptance by Texas DPS and an agreement with
the agency; and the prosecutor's view on disclosure.

## Running cost (estimate)

Assumed, not measured: a small agency of 15 officers with 200 reports and 20 records requests a month, and a mid-sized one of
150 with 2,000 and 200. Prices per million tokens in and out, from
[Anthropic's list](https://platform.claude.com/docs/en/about-claude/pricing) on 25 December 2026: Sonnet 5.6 $2 and $10,
Haiku 5.5 $0.10 and $0.50, plus 20% for GovCloud. **The 20% is not confirmed.**

| Helper | Runs | Tokens in / out per run | Per run (Sonnet) | Small, monthly | Mid, monthly |
|---|---|---|---|---|---|
| Narrative check | 3 per report | 6,000 / 2,000 | $0.038 | $23 | $230 |
| Form filling | 1.2 per report | 7,000 / 2,500 | $0.047 | $11 | $112 |
| Redaction | 1 per request | 10,000 / 3,000 | $0.060 | $1 | $12 |
| **Total, Sonnet** | | | | **$35** | **$355** |
| **Total, Haiku** | | | | **$2** | **$18** |

## Service and law, as read on 25 December 2026

Check again before building. None of this is legal advice.

- **GovCloud:** [Sonnet 5.6](https://aws.amazon.com/about-aws/whats-new/2026/12/claude-sonnet-opus-5-6-govcloud/) and
  [Haiku 5.5](https://docs.aws.amazon.com/bedrock/latest/userguide/model-card-anthropic-claude-haiku-5-5.html) are listed
  there. AWS states FedRAMP High (now called Class D) for
  [Sonnet 5, Sonnet 5.5 and Opus 5.5](https://aws.amazon.com/blogs/machine-learning/supercharge-regulated-workloads-with-claude-code-and-amazon-bedrock/).
  **Not confirmed** for Sonnet 5.6 or Haiku 5.5.
- **Retention:** AWS says
  [Opus 5.6 and the Fable models keep text up to 30 days](https://docs.aws.amazon.com/bedrock/latest/userguide/abuse-detection.html),
  and flagged text may be read by AWS staff, unless zero retention is approved. Sonnet 5.6 and Haiku 5.5 are not on that list;
  their behavior in GovCloud is **not confirmed**.
- **CJIS:** no AI rule seen in the part read of
  [Security Policy 6.1](https://cdn.prod.website-files.com/6824d6c790c3276af937b03a/6ab2b3ba318c2cccf05dd9a3_CJIS_Security_Policy_20260625.pdf)
  (a third-party copy, not read whole). The state's CJIS Systems Agency assesses compliance; nobody certifies a system
  ([AWS's note](https://aws.amazon.com/blogs/publicsector/building-a-rag-architecture-on-amazon-bedrock-to-support-cjis-compliance/)).
- **California:** [SB 524](https://legiscan.com/CA/text/SB524/id/3272865) (Penal Code 13663) requires an AI disclosure on
  reports written fully or partly with AI, the officer's signature, the first draft kept, a record of who used AI, and limits
  on vendors.
- **Utah:** [SB 180](https://le.utah.gov/Session/2025/bills/enrolled/SB0180.pdf) requires a disclaimer and the author's
  certification on a police record made wholly or partly with generative AI, and an agency policy.
- **Texas:** no law on AI in police reports found.
  [HB 149](https://capitol.texas.gov/tlodocs/89R/billtext/pdf/HB00149F.pdf) covers government telling residents about AI and
  bans social scoring and some biometric identification.
  [SB 1964](https://capitol.texas.gov/tlodocs/89R/billtext/pdf/SB01964F.pdf) makes local governments adopt a state AI code of
  ethics, with more duties where AI drives important decisions. The reading here is that these helpers do not; an agency's
  attorney should confirm it.
