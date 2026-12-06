"""Tests for the "Is the PR a draft now?" step of deploy.yml and a11y.yml:
python3 -m unittest scripts/ci/test_draft_state.py (run by Build & unit tests).

The step reads the PR's draft state from the API instead of the event payload, because the run that survives
the concurrency cancel can be a `synchronize` run whose payload still says draft after the PR was marked
ready. The test pulls the step's script out of each workflow and runs it with a fake `gh`.
"""

from __future__ import annotations

import os
import pathlib
import re
import subprocess
import tempfile
import textwrap
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
WORKFLOWS = ["deploy.yml", "a11y.yml"]


def step_script(workflow: str) -> str:
    text = (ROOT / ".github/workflows" / workflow).read_text()
    m = re.search(r"^      - name: Is the PR a draft now\?\n(?P<body>(?:        .*\n|\n)+)", text, re.M)
    assert m, f"{workflow}: step 'Is the PR a draft now?' not found"
    run = re.search(r"^        run: \|\n(?P<script>(?:          .*\n|\n)+)", m["body"], re.M)
    assert run, f"{workflow}: the step has no run block"
    return textwrap.dedent(run["script"])


ARGS: list[str] = []


def run_step(script: str, payload_draft: str, gh_body: str):
    """Runs the script with a fake `gh` and returns (draft output, combined log)."""
    with tempfile.TemporaryDirectory() as tmp:
        tmp_path = pathlib.Path(tmp)
        gh = tmp_path / "gh"
        gh.write_text('#!/bin/bash\necho "$@" >> "$(dirname "$0")/args"\n' + gh_body)
        gh.chmod(0o755)
        out = tmp_path / "output"
        out.write_text("")
        env = {
            "PATH": f"{tmp}:{os.environ['PATH']}",
            "GITHUB_OUTPUT": str(out),
            "REPO": "owner/repo",
            "PR_NUMBER": "531",
            "PAYLOAD_DRAFT": payload_draft,
            "RETRY_DELAY": "0",
            "GH_TOKEN": "x",
        }
        done = subprocess.run(["bash", "-e", "-c", script], env=env, capture_output=True, text=True, check=False)
        assert done.returncode == 0, done.stdout + done.stderr
        values = dict(line.split("=", 1) for line in out.read_text().splitlines())
        args = tmp_path / "args"
        ARGS.append(args.read_text()) if args.exists() else None
        return values["draft"], done.stdout + done.stderr


class DraftStateTests(unittest.TestCase):
    def each_workflow(self):
        for workflow in WORKFLOWS:
            with self.subTest(workflow=workflow):
                yield step_script(workflow)

    def test_stale_draft_payload_on_a_ready_pr_runs_everything(self):
        # The #531 failure: the surviving synchronize run said draft, the PR was ready.
        for script in self.each_workflow():
            draft, log = run_step(script, "true", "echo false\n")
            self.assertEqual("false", draft)
            self.assertIn("going by the PR", log)

    def test_it_reads_this_pr_draft_field(self):
        for script in self.each_workflow():
            ARGS.clear()
            run_step(script, "true", "echo false\n")
            self.assertEqual(["api repos/owner/repo/pulls/531 --jq .draft\n"], ARGS)

    def test_draft_pr_stays_a_draft(self):
        for script in self.each_workflow():
            draft, _ = run_step(script, "true", "echo true\n")
            self.assertEqual("true", draft)

    def test_ready_payload_is_taken_as_it_is_without_reading_the_pr(self):
        # Even if the API lags or the PR went back to draft in the meantime: the run goes on as ready.
        for script in self.each_workflow():
            ARGS.clear()
            draft, _ = run_step(script, "false", "echo true\n")
            self.assertEqual("false", draft)
            self.assertEqual([], ARGS)

    def test_ready_pr_with_ready_payload(self):
        for script in self.each_workflow():
            draft, log = run_step(script, "false", "echo false\n")
            self.assertEqual("false", draft)
            self.assertNotIn("going by the PR", log)

    def test_unreadable_pr_is_treated_as_ready(self):
        for script in self.each_workflow():
            draft, log = run_step(script, "true", "exit 1\n")
            self.assertEqual("false", draft)
            self.assertIn("treating it as ready", log)

    def test_garbage_answer_is_treated_as_unreadable(self):
        for script in self.each_workflow():
            draft, _ = run_step(script, "true", "echo null\n")
            self.assertEqual("false", draft)

    def test_a_failed_read_is_retried(self):
        flaky = 'f="$(dirname "$0")/n"; n=$(cat "$f" 2>/dev/null || echo 0); echo $((n+1)) > "$f"; [ "$n" -ge 2 ] && echo true || exit 1\n'
        for script in self.each_workflow():
            draft, _ = run_step(script, "true", flaky)
            self.assertEqual("true", draft)


class WorkflowWiringTests(unittest.TestCase):
    def test_changes_jobs_use_the_live_state_not_the_payload(self):
        for workflow in WORKFLOWS:
            with self.subTest(workflow=workflow):
                text = (ROOT / ".github/workflows" / workflow).read_text()
                self.assertEqual(1, text.count("IS_DRAFT: ${{ steps.draft.outputs.draft }}"))
                self.assertNotIn("!github.event.pull_request.draft", text)
                self.assertIn("steps.draft.outputs.draft != 'true'", text)
                self.assertIn("pull-requests: read", text)
                # The step is PR-only, named `draft`, and runs before the checkout that depends on it.
                step = text.index("      - name: Is the PR a draft now?")
                self.assertLess(step, text.index("      - uses: actions/checkout@v7"))
                self.assertIn("        id: draft\n        if: github.event_name == 'pull_request'\n", text[step:])

    def test_nightly_callers_grant_what_the_called_changes_jobs_ask_for(self):
        # A called workflow's jobs cannot exceed the permissions of the calling job, or the run is refused at startup.
        nightly = (ROOT / ".github/workflows/nightly.yml").read_text()
        for workflow in WORKFLOWS:
            with self.subTest(workflow=workflow):
                m = re.search(r"^    uses: \./\.github/workflows/%s\n(?:    (?!permissions:).*\n|      .*\n)*?    permissions:\n(?P<p>(?:      .*\n)+)" % re.escape(workflow), nightly, re.M)
                self.assertIsNotNone(m, f"nightly.yml has no calling job for {workflow}")
                self.assertIn("pull-requests: read", m["p"])


if __name__ == "__main__":
    unittest.main()
