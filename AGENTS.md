# AGENTS.md

The canonical project instructions live in [`CLAUDE.md`](CLAUDE.md) at the repository root (mirroring `.github/copilot-instructions.md` so all coding assistants share a single source of truth). Edit `CLAUDE.md` directly to update repo-wide guidance.

@[CLAUDE.md](CLAUDE.md)

## Antigravity notes

- **Skills discovery:** `.agents/skills.json` registers `.claude/skills/` so Antigravity loads all repository skills directly without duplicating them.
- **Tools and review workflow:** Where `CLAUDE.md` or `ship` references Claude Code-specific tools (`Agent` with `worktree`, `/code-review`, or GitHub MCP tool names), use Antigravity's equivalents: `invoke_subagent` (`research` subagent for independent code review) and the connected GitHub plugin (`gh` CLI / `gh api`).
- **Minimize CI builds:** Run the independent review rounds locally against `origin/master...HEAD` before pushing so fixes are batched into a single push and a single CI run. Open the PR once local verification and review rounds are clean (or, for more than one round, early as the `ship` skill's "CI during the review rounds" says), then post the review log (every round's findings with severity, file and line, and the fixing commit SHA or the reason it was declined) as one PR comment, and any declined findings as PR review threads for the owner, as section 4 of the `ship` skill says. At most three review rounds per PR. `Accessibility crawl` (`a11y.yml`) is skipped on Draft PRs and runs automatically once a PR is marked ready for review.
