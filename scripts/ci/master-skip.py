#!/usr/bin/env python3
"""Decide whether a push to master may skip its tests because the same tree already passed.

Usage (in a workflow step, after a checkout with fetch-depth: 2):

    python3 scripts/ci/master-skip.py            # prints the reason; writes skip=true|false to $GITHUB_OUTPUT

A merge whose tree equals the pull request head's tree (`HEAD^{tree}` = `HEAD^2^{tree}`) contains
what that head's PR run tested (the PR run tests GitHub's merge ref; with the trees equal, the two
agree unless master's history was rewritten in between). Its tests are skipped only when every one
of these holds (development efficiency plan, A5):

1. HEAD is a two-parent merge and its tree equals HEAD^2's tree.
2. On HEAD^2, the latest attempt of every check that the files changed since HEAD^1 make
   needed concluded `success`. `skipped` does not count for a needed check: a draft run leaves
   Skipped results on the same commit until the ready run registers, so a Skipped needed check may
   never have run. A check the change does not need may have any result: the files it covers are
   the same as on HEAD^1, which (3) requires to be green. This is narrower than master's own rule
   (every deployable push runs both stacks, issue #120) on purpose: that rule exists so a red stack
   is never built on silently, and (3) gives the same guarantee for a merge that leaves the stack's
   files untouched. The only cross-stack input is web/openapi/, which makes Build & Test needed.
3. HEAD^1 is green for every gated check: on HEAD^1 nothing is still running and no check run of
   any name failed (that includes the nightly run's, which registers on master's head), and each
   gated check either concluded `success` there or concluded `skipped`, in which case the same
   holds for it on HEAD^1's first parent, and so on back, up to MAX_WALK commits. A Skipped check
   on master never proves anything by itself: a docs-only push skips Build & Test even when the
   commit before it was red. A gated check that has not registered yet counts as not green, so a
   merge that lands while the previous one is still being tested runs in full.

Anything else (a direct push, a squash merge, a stale head, a check still running, a walk that does
not end in a success, an API error) prints the reason and answers skip=false, so the full suite runs
as before. The nightly run tests master in full whenever it moved, so a skipped run is never the last
word on a commit.

Needs `GH_TOKEN` with `checks: read` and the `gh` CLI (both present on GitHub-hosted runners).
Tests: python3 -m unittest scripts/ci/test_master_skip.py
"""

from __future__ import annotations

import json
import os
import re
import subprocess
import sys
from typing import Callable

# The gated checks and what makes each one needed, by the same path rules the PR runs in
# .github/workflows/deploy.yml and .github/workflows/a11y.yml use (test_master_skip.py checks that
# these patterns match the workflows').
DOCS_RE = re.compile(
    r"^(\.claude/|\.agents/|\.github/copilot-instructions\.md$|"
    r"Documents/(specs/|frontend-prototypes/|TexasCitation/|[^/]+\.(csv|pdf)$))|\.md$"
)
OTHER_WORKFLOWS_RE = re.compile(
    r"^\.github/workflows/(a11y|demo-check|demo-reset|deploy-script|nightly)\.yml$"
)
SMOKE_SKIP_RE = re.compile(
    r"^(web/|\.claude/|\.agents/|\.github/copilot-instructions\.md$|"
    r"Documents/(specs/|frontend-prototypes/|TexasCitation/|[^/]+\.(csv|pdf)$))|\.md$"
)
# With the host's files that the front end's tests read (web/src/layout/hostFrame.test.tsx, theme/classicTheme.test.ts).
FRONT_END_RE = re.compile(
    r"^(web/|Dockerfile$|\.github/workflows/deploy\.yml$"
    r"|Modules\.Records\.UI/(Shared/menu\.json|wwwroot/(css/tokens\.css|js/theme\.js))$)"
)
GATED = ("Build & Test", "Front end", "Accessibility crawl", "PostgreSQL smoke")
MAX_WALK = 30

Checks = dict  # name -> (status, conclusion) of the latest run of that name


def git(*args: str) -> str:
    return subprocess.check_output(["git", *args], text=True).strip()


def needed_checks(changed: list[str]) -> set[str]:
    """The checks a PR run would have had to pass for these changed files."""
    non_docs = [f for f in changed if not DOCS_RE.search(f)]
    if not non_docs:
        return set()
    needed: set[str] = set()
    if any(f.startswith("web/openapi/") for f in non_docs) or any(
        not f.startswith("web/") and not OTHER_WORKFLOWS_RE.search(f) for f in non_docs
    ):
        needed.add("Build & Test")
    if any(FRONT_END_RE.match(f) for f in non_docs):
        needed.add("Front end")
    needed.add("Accessibility crawl")
    if any(not SMOKE_SKIP_RE.search(f) for f in changed):
        needed.add("PostgreSQL smoke")
    return needed


def pick_latest(runs: list[dict]) -> Checks:
    """name -> (status, conclusion) of the newest run of each name (highest id: re-runs and newer suites)."""
    best: dict[str, dict] = {}
    for r in runs:
        name = r.get("name", "")
        if name not in best or int(r.get("id", 0)) > int(best[name].get("id", 0)):
            best[name] = r
    return {n: (r.get("status", ""), r.get("conclusion") or "") for n, r in best.items()}


def gh_checks(repo: str, sha: str) -> Checks:
    out = subprocess.check_output(
        ["gh", "api", "--paginate", f"repos/{repo}/commits/{sha}/check-runs?per_page=100",
         "--jq", ".check_runs[] | {id, name, status, conclusion}"],
        text=True,
    )
    return pick_latest([json.loads(line) for line in out.splitlines() if line.strip()])


def gh_first_parent(repo: str, sha: str) -> str | None:
    """A commit's first parent, from GitHub: CI's checkouts are shallow (fetch-depth: 2), so git
    cannot see past HEAD's parents."""
    out = subprocess.check_output(
        ["gh", "api", f"repos/{repo}/commits/{sha}", "--jq", ".parents[0].sha // \"\""], text=True
    ).strip()
    return out or None


def parent_green(
    sha: str,
    checks: Callable[[str], Checks],
    parent: Callable[[str], str | None],
) -> tuple[bool, str]:
    """Whether every gated check is green on master commit `sha`, walking back through Skipped results."""
    pending = set(GATED)
    current: str | None = sha
    for _ in range(MAX_WALK):
        if current is None:
            return False, f"no first parent to check {', '.join(sorted(pending))} against"
        on = checks(current)
        running = sorted(n for n, (status, _) in on.items() if status != "completed")
        if running:
            return False, f"master commit {current[:8]} is still being checked ({', '.join(running)})"
        failed = sorted(n for n, (_, conclusion) in on.items() if conclusion not in ("success", "skipped", "neutral"))
        if failed:
            return False, f"master commit {current[:8]} has failed or cancelled checks ({', '.join(failed)})"
        for name in sorted(pending):
            status, conclusion = on.get(name, ("missing", ""))
            if conclusion == "success":
                pending.discard(name)
            elif conclusion != "skipped":
                return False, f"'{name}' on master commit {current[:8]} is {status}/{conclusion or '-'}"
        if not pending:
            return True, "green"
        current = parent(current)
    return False, f"no success for {', '.join(sorted(pending))} within {MAX_WALK} commits"


def decide(
    repo: str,
    run_git: Callable[..., str] = git,
    checks: Callable[[str], Checks] | None = None,
    parent: Callable[[str], str | None] | None = None,
) -> tuple[bool, str]:
    checks = checks or (lambda sha: gh_checks(repo, sha))
    parent = parent or (lambda sha: gh_first_parent(repo, sha))
    parents = run_git("rev-list", "--parents", "-n", "1", "HEAD").split()[1:]
    if len(parents) != 2:
        return False, "HEAD is not a two-parent merge"
    first, head = parents
    if run_git("rev-parse", "HEAD^{tree}") != run_git("rev-parse", f"{head}^{{tree}}"):
        return False, "the merge's tree differs from the PR head's (master moved after its run)"

    changed = [f for f in run_git("diff", "--no-renames", "--name-only", first, "HEAD").splitlines() if f]
    needed = needed_checks(changed)

    on_head = checks(head)
    for name in sorted(needed):
        status, conclusion = on_head.get(name, ("missing", ""))
        if status != "completed" or conclusion != "success":
            return False, f"'{name}' on the PR head {head[:8]} is {status}/{conclusion or '-'}, not success"

    green, why = parent_green(first, checks, parent)
    if not green:
        return False, why

    return True, (
        f"tree equals PR head {head[:8]}; needed checks passed there ({', '.join(sorted(needed)) or 'none'}); "
        f"master's previous commit {first[:8]} is green"
    )


def main(decider: Callable[[str], tuple[bool, str]] = decide) -> int:
    repo = os.environ.get("GITHUB_REPOSITORY", "")
    try:
        skip, reason = decider(repo)
    except (subprocess.CalledProcessError, OSError, ValueError) as exc:
        skip, reason = False, f"could not decide ({exc}); running the full suite"
    print(f"master-skip: {'skip' if skip else 'run'}: {reason}")
    out = os.environ.get("GITHUB_OUTPUT")
    if out:
        with open(out, "a", encoding="utf-8") as fh:
            fh.write(f"skip={'true' if skip else 'false'}\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
