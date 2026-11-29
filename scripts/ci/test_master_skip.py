"""Tests for master-skip.py: python3 -m unittest scripts/ci/test_master_skip.py (run by Build & unit tests)."""

from __future__ import annotations

import importlib.util
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
_spec = importlib.util.spec_from_file_location("master_skip", ROOT / "scripts/ci/master-skip.py")
ms = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(ms)

OK = ("completed", "success")
SKIP = ("completed", "skipped")
FAIL = ("completed", "failure")


def all_gated(state):
    return {name: state for name in ms.GATED}


class Repo:
    """A fake master history: HEAD is a merge of `first` and `head`."""

    def __init__(self, checks, parents, changed, same_tree=True):
        self._checks, self._parents, self._changed, self._same_tree = checks, parents, changed, same_tree

    def git(self, *args):
        if args[:2] == ("rev-list", "--parents"):
            return "merge first head"
        if args[0] == "rev-parse":
            return "T" if self._same_tree or args[1] == "HEAD^{tree}" else "U"
        if args[0] == "diff":
            return "\n".join(self._changed)
        raise AssertionError(args)

    def decide(self):
        return ms.decide("o/r", run_git=self.git, checks=lambda s: self._checks.get(s, {}), parent=lambda s: self._parents.get(s))


class NeededChecks(unittest.TestCase):
    def test_paths(self):
        cases = {
            ("README.md",): set(),
            ("Documents/specs/x.md",): set(),
            ("web/src/a.ts",): {"Accessibility crawl", "Front end"},
            ("web/openapi/v1.json",): {"Accessibility crawl", "Build & Test", "Front end"},
            ("Modules.Records.UI/x.cs",): {"Accessibility crawl", "Build & Test", "PostgreSQL smoke"},
            (".github/workflows/a11y.yml",): {"Accessibility crawl", "PostgreSQL smoke"},
            (".github/workflows/deploy.yml",): {"Accessibility crawl", "Build & Test", "Front end", "PostgreSQL smoke"},
        }
        for files, expected in cases.items():
            self.assertEqual(ms.needed_checks(list(files)), expected, files)

    def test_patterns_match_the_workflows(self):
        deploy = (ROOT / ".github/workflows/deploy.yml").read_text()
        a11y = (ROOT / ".github/workflows/a11y.yml").read_text()
        docs = re.search(r"DOCS_RE='([^']+)'", deploy).group(1)
        self.assertEqual(docs, ms.DOCS_RE.pattern)
        self.assertEqual(re.search(r"DOCS_RE='([^']+)'", a11y).group(1), ms.DOCS_RE.pattern)
        self.assertEqual(re.search(r"OTHER_WORKFLOWS_RE='([^']+)'", deploy).group(1), ms.OTHER_WORKFLOWS_RE.pattern)
        self.assertEqual(re.search(r"SKIP_RE='([^']+)'", a11y).group(1), ms.SMOKE_SKIP_RE.pattern)
        self.assertIn("grep -qE '" + ms.FRONT_END_RE.pattern + "'", deploy)


class Decide(unittest.TestCase):
    def test_skips_when_head_passed_and_parent_green(self):
        r = Repo({"head": all_gated(OK), "first": all_gated(OK)}, {}, ["Modules.Records.UI/x.cs"])
        self.assertTrue(r.decide()[0])

    def test_runs_when_tree_differs(self):
        r = Repo({"head": all_gated(OK), "first": all_gated(OK)}, {}, ["x.cs"], same_tree=False)
        self.assertFalse(r.decide()[0])

    def test_skipped_needed_check_on_head_is_not_a_pass(self):
        head = all_gated(OK) | {"Build & Test": SKIP}
        r = Repo({"head": head, "first": all_gated(OK)}, {}, ["Modules.Records.UI/x.cs"])
        self.assertFalse(r.decide()[0])

    def test_red_master_behind_a_docs_only_push_is_not_green(self):
        # m0 red on Build & Test; m1 docs-only (Build & Test, Front end skipped); m2 web-only on top.
        checks = {
            "head": all_gated(OK) | {"Build & Test": SKIP, "PostgreSQL smoke": SKIP},
            "first": {"Build & Test": SKIP, "Front end": SKIP, "Accessibility crawl": OK, "PostgreSQL smoke": OK},
            "m0": all_gated(OK) | {"Build & Test": FAIL},
        }
        r = Repo(checks, {"first": "m0"}, ["web/src/a.ts"])
        skip, why = r.decide()
        self.assertFalse(skip, why)

    def test_skipped_parent_walks_back_to_a_success(self):
        checks = {
            "head": all_gated(OK),
            "first": all_gated(SKIP),
            "m0": all_gated(OK),
        }
        r = Repo(checks, {"first": "m0"}, ["Modules.Records.UI/x.cs", "web/src/a.ts"])
        self.assertTrue(r.decide()[0])

    def test_a_failed_nightly_check_on_the_parent_blocks(self):
        first = all_gated(OK) | {"Check master / Accessibility crawl": FAIL}
        r = Repo({"head": all_gated(OK), "first": first}, {}, ["x.cs"])
        self.assertFalse(r.decide()[0])

    def test_parent_still_running_blocks(self):
        first = {"Changes": ("in_progress", "")}
        r = Repo({"head": all_gated(OK), "first": first}, {}, ["x.cs"])
        self.assertFalse(r.decide()[0])

    def test_unregistered_gate_on_parent_blocks(self):
        first = {"Changes": OK, "Build & Test": OK}
        r = Repo({"head": all_gated(OK), "first": first}, {}, ["x.cs"])
        self.assertFalse(r.decide()[0])

    def test_walk_is_bounded(self):
        parents = {f"c{i}": f"c{i + 1}" for i in range(100)} | {"first": "c0"}
        checks = {"head": all_gated(OK), "first": all_gated(SKIP)} | {f"c{i}": all_gated(SKIP) for i in range(101)}
        r = Repo(checks, parents, ["x.cs"])
        self.assertFalse(r.decide()[0])


class PickLatest(unittest.TestCase):
    def test_highest_id_wins_whatever_the_order(self):
        runs = [{"id": 5, "name": "Accessibility crawl", "status": "completed", "conclusion": "skipped"},
                {"id": 9, "name": "Accessibility crawl", "status": "completed", "conclusion": "success"}]
        self.assertEqual(ms.pick_latest(runs)["Accessibility crawl"], OK)
        self.assertEqual(ms.pick_latest(list(reversed(runs)))["Accessibility crawl"], OK)


if __name__ == "__main__":
    unittest.main()
