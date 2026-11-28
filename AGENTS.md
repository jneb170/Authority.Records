# AGENTS.md

The canonical project instructions live in [`CLAUDE.md`](CLAUDE.md) at the repository root (mirroring `.github/copilot-instructions.md` so all coding assistants share a single source of truth). Edit `CLAUDE.md` directly to update repo-wide guidance.

@[CLAUDE.md](CLAUDE.md)

## Antigravity notes

- **Skills discovery:** `.agents/skills.json` registers `.claude/skills/` so Antigravity loads all repository skills directly without duplicating them.
- **Tools and review workflow:** Where `CLAUDE.md` or `ship` references Claude Code-specific tools (`Agent` with `worktree`, `/code-review`, or GitHub MCP tool names), use Antigravity's equivalents: `invoke_subagent` (`research` subagent for independent code review) and the connected GitHub plugin (`gh` CLI / `gh api`).
