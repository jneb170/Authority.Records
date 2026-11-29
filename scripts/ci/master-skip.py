#!/usr/bin/env python3
"""Decide whether a push to master may skip its tests because the same tree already passed.

Usage (in a workflow step, after a checkout with fetch-depth: 2):

    python3 scripts/ci/master-skip.py            # prints the reason; writes skip=true|false to $GITHUB_OUTPUT

A merge whose tree equals the pull request head's tree (`HEAD^{tree}` = `HEAD^2^{tree}`) builds
exactly what that head's PR run tested. Its tests are skipped only when every one of these holds
(development efficiency plan, A5):

1. HEAD is a two-parent merge and its tree equals HEAD^2's tree.
2. On HEAD^2, the latest attempt of every check the master classification of HEAD^1..HEAD needs
   concluded `success`. `skipped` does not count for a needed check: a draft run leaves Skipped
   results on the same commit until the ready run registers, so a Skipped needed check may never
   have run. A check the change does not need (path gating) may have any result.
3. HEAD^1 is green: every one of the gated checks on it completed as `success` or `skipped`
   (skipped there means its own run was a docs-only run or a skip by this rule, which is green by
   the same reasoning). This keeps issue #120's guard: a red master is never built on silently.

Anything else (a direct push, a squash merge, a stale head, a check still running, an API error)
prints the reason and answers skip=false, so the full suite runs as before. The nightly run tests
master in full whenever it moved, so a skipped run is never the last word on a commit.

Needs `GH_TOKEN` with `checks: read` and the `gh` CLI (both present on GitHub-hosted runners).
"""

from __future__ import annotations

import json
import os
import re
import subprocess
import sys

# The gated checks and what makes each one needed, mirroring the PR classification in
# .github/workflows/deploy.yml and .github/workflows/a11y.yml.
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
GATED = ("Build & Test", "Front end", "Accessibility crawl", "PostgreSQL smoke")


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
    if any(re.match(r"^(web/|Dockerfile$|\.github/workflows/deploy\.yml$)", f) for f in non_docs):
        needed.add("Front end")
    needed.add("Accessibility crawl")
    if any(not SMOKE_SKIP_RE.search(f) for f in changed):
        needed.add("PostgreSQL smoke")
    return needed


def latest_checks(repo: str, sha: str) -> dict[str, tuple[str, str]]:
    """name -> (status, conclusion) of the latest attempt of each check run on a commit."""
    out = subprocess.check_output(
        [
            "gh", "api", "--paginate",
            f"repos/{repo}/commits/{sha}/check-runs?filter=latest&per_page=100",
            "--jq", ".check_runs[] | [.name, .status, (.conclusion // \"\")] | @tsv",
        ],
        text=True,
    )
    result: dict[str, tuple[str, str]] = {}
    for line in out.splitlines():
        name, status, conclusion = (line.split("\t") + ["", "", ""])[:3]
        result.setdefault(name, (status, conclusion))
    return result


def decide(repo: str) -> tuple[bool, str]:
    parents = git("rev-list", "--parents", "-n", "1", "HEAD").split()[1:]
    if len(parents) != 2:
        return False, "HEAD is not a two-parent merge"
    first, head = parents
    if git("rev-parse", "HEAD^{tree}") != git("rev-parse", f"{head}^{{tree}}"):
        return False, "the merge's tree differs from the PR head's (master moved after its run)"

    changed = [f for f in git("diff", "--no-renames", "--name-only", first, "HEAD").splitlines() if f]
    needed = needed_checks(changed)

    on_head = latest_checks(repo, head)
    for name in sorted(needed):
        status, conclusion = on_head.get(name, ("missing", ""))
        if status != "completed" or conclusion != "success":
            return False, f"'{name}' on the PR head {head[:8]} is {status}/{conclusion or '-'}, not success"

    on_parent = latest_checks(repo, first)
    for name in GATED:
        if name not in on_parent:
            continue
        status, conclusion = on_parent[name]
        if status != "completed" or conclusion not in ("success", "skipped"):
            return False, f"'{name}' on master's previous commit {first[:8]} is {status}/{conclusion or '-'}"

    return True, (
        f"tree equals PR head {head[:8]}; needed checks passed there ({', '.join(sorted(needed)) or 'none'}); "
        f"previous master commit {first[:8]} is green"
    )


def main() -> int:
    repo = os.environ.get("GITHUB_REPOSITORY", "")
    try:
        skip, reason = decide(repo)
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
