# Repeating a session-usage measurement

Used by `Documents/context-audit-2026-12-09.md`. No secrets or transcripts go into the repo.

1. For each session id, call the `get_session` tool of the claude-code-remote server, one id at a time. Read
   only `external_metadata.usage` (`cache_read_tokens`, `cache_write_tokens`, `input_tokens`, `output_tokens`,
   `cost_usd`) and `external_metadata.context_usage.used_tokens`, plus `created_at`, `updated_at`, the model
   and `effort_level`. Do not read whole transcripts; if more is needed use `list_events` with
   `kinds: ["result"]` and a small `limit`.
2. Reviewer subagents run inside the builder's session, so their cost is already in these figures.
3. Per PR, with `gh api` (REST only): `repos/OWNER/REPO/pulls/N` for `additions`, `deletions`, `commits`;
   `repos/OWNER/REPO/pulls/N/files` to leave generated files (migration designer files, snapshots) out of the
   size; `repos/OWNER/REPO/issues/N/comments` for the "Independent review log" comment (rounds, severities).
4. Compute: changed lines = additions + deletions; cost per 100 changed lines; turns about cache read / final
   context (a proxy).
5. To split build from review, read `usage` at the end of the build, at the start of review and at the end,
   and note the three readings in the handoff.
6. A session still running gives partial numbers: mark it so.
