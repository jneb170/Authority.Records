"""Tests for scripts/check-area-maps.py: python3 -m unittest scripts/ci/test_check_area_maps.py."""

from __future__ import annotations

import contextlib
import importlib.util
import io
import pathlib
import subprocess
import sys
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
_spec = importlib.util.spec_from_file_location("check_area_maps", ROOT / "scripts/check-area-maps.py")
cam = importlib.util.module_from_spec(_spec)
sys.modules[_spec.name] = cam
_spec.loader.exec_module(cam)

SERVICE = "\n".join(["// header", "public class Service", "{", "    public void Alpha() { }", "", "    public void Beta() { }", "}"])
API = 'var g = api.MapGroup("/audit");\ng.MapGet("/status", X);\ng.MapPost("/alerts/{id:guid}/acknowledgements", Y);\n'


class CheckAreaMapsTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        root = pathlib.Path(self.tmp.name)
        for rel, text in {
            "Proj.App/Service.cs": SERVICE,
            "Modules.Records.UI/Api/AuditApi.cs": API,
            "Documents/specs/one.md": "# one\n",
        }.items():
            (root / rel).parent.mkdir(parents=True, exist_ok=True)
            (root / rel).write_text(text, encoding="utf-8")
        self.tree = cam.Tree(root)

    def check(self, text: str) -> list[str]:
        return cam.check_text("doc.md", text, self.tree)

    def test_a_correct_map_passes(self):
        text = "\n".join([
            "| File | Lines | Members | What |",
            "|---|---|---|---|",
            "| `Service.cs` | 2-7 | `Service`, `Alpha` (4), `Beta` (6) | x |",
            "See `Proj.App/Service.cs:4-6` and `Documents/specs/one.md`.",
            "`GET /api/v1/audit/status` and `/api/v1/audit/alerts/{x}/acknowledgements`.",
        ])
        self.assertEqual(self.check(text), [])

    def test_a_missing_file_is_reported(self):
        self.assertIn("file not found: Proj.App/Gone.cs", self.check("See `Proj.App/Gone.cs`.")[0])

    def test_a_range_past_the_end_is_reported(self):
        errors = self.check("See `Proj.App/Service.cs:5-40`.")
        self.assertEqual(len(errors), 1)
        self.assertIn("range 5-40 is outside", errors[0])

    def test_a_prose_lines_range_is_checked_against_the_named_file(self):
        self.assertEqual(self.check("In `Service.cs` the gate is at lines 2-4."), [])
        self.assertIn("outside", self.check("In `Service.cs` the gate is at lines 2-99.")[0])

    def test_a_member_outside_the_row_range_is_reported(self):
        text = "| `Service.cs` | 1-4 | `Beta` | x |"
        self.assertIn("`Beta` does not appear in lines 1-4", self.check(text)[0])

    def test_a_member_far_from_its_cited_line_is_reported(self):
        errors = self.check("| `Service.cs` | 1-7 | `Beta` (1) | x |")
        self.assertEqual(len(errors), 1)
        self.assertIn("`Beta` is not at or near line 1", errors[0])

    def test_a_missing_route_is_reported(self):
        errors = self.check("`GET /api/v1/audit/nothing`")
        self.assertIn("route not found", errors[0])

    def test_digest_rows_use_the_section_file_and_its_length(self):
        ok = "\n".join(["## `Proj.App/Service.cs` (7 lines)", "", "| Lines | Member | What |", "|---|---|---|",
                        "| **4-6** | **`Alpha`**, `Beta` | x |"])
        self.assertEqual(self.check(ok), [])
        bad = ok.replace("(7 lines)", "(1,415 lines)")
        self.assertIn("is 7 lines, not 1,415", self.check(bad)[0])
        self.assertIn("`Beta` does not appear in lines 1-4", self.check(ok.replace("**4-6**", "1-4"))[0])
        self.assertIn("outside", self.check(ok.replace("**4-6**", "5-50"))[0])

    def test_a_bare_continuation_range_and_prose_members_are_checked(self):
        self.assertEqual(self.check("In `Service.cs:2-7` (`Alpha`) and `:4-6` (`Beta`)."), [])
        self.assertEqual(self.check("In `Service.cs:2-3`, then `:4-6` (`Beta`)."), [])
        self.assertIn("outside", self.check("In `Service.cs:2-3`, then `:4-60`.")[0])
        self.assertIn("`Beta` does not appear", self.check("In `Service.cs:2-4` (`Beta`).")[0])
        self.assertIn("`Beta` does not appear", self.check("In `Service.cs:2-4`, then `:2-3` (`Beta`).")[0])

    def test_prose_parentheses_with_call_style_members_and_other_wording(self):
        self.assertIn("`Gone` does not appear", self.check("In `Service.cs:2-7` (`Alpha()`, `Gone()`).")[0])
        self.assertIn("`Gone` does not appear", self.check("In `Service.cs:2-7` (`Alpha`, `Gone`: the rest).")[0])
        self.assertEqual(self.check("In `Service.cs:2-7` (called from `Program`)."), [])

    def test_a_route_is_built_from_one_files_literals(self):
        (pathlib.Path(self.tmp.name) / "Modules.Records.UI/Api/UnitApi.cs").write_text('g.MapGet("/units", X);\n')
        tree = cam.Tree(pathlib.Path(self.tmp.name))
        self.assertEqual(cam.check_text("d.md", "`/api/v1/units`", tree), [])
        self.assertIn("route not found", cam.check_text("d.md", "`/api/v1/audit/units`", tree)[0])

    def test_call_style_members_are_checked(self):
        self.assertIn("`Gone` does not appear", self.check("| `Service.cs` | 1-7 | `Gone()` | x |")[0])
        self.assertEqual(self.check("| `Service.cs` | 1-7 | `Alpha()` | x |"), [])

    def test_unrelated_code_spans_are_ignored(self):
        self.assertEqual(self.check("Use `permission@scope` and `dotnet test` or `x.y` here."), [])


class NestedCheckoutTests(unittest.TestCase):
    def test_a_stale_copy_in_a_nested_worktree_is_not_indexed(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            files = {
                "Proj.App/Service.cs": SERVICE,
                ".claude/worktrees/agent-1/Proj.App/Service.cs": "// stale\n" + SERVICE,
                "elsewhere/clone/Proj.App/Other.cs": "x\n",
                "elsewhere/clone/.git": "gitdir: /somewhere\n",
                "elsewhere/plain/Plain.cs": "x\n",
            }
            for rel, text in files.items():
                (root / rel).parent.mkdir(parents=True, exist_ok=True)
                (root / rel).write_text(text, encoding="utf-8")
            tree = cam.Tree(root)
            self.assertEqual(tree.resolve("Service.cs"), ["Proj.App/Service.cs"])
            self.assertEqual(tree.resolve("Other.cs"), [])
            self.assertEqual(tree.resolve("Plain.cs"), ["elsewhere/plain/Plain.cs"])
            self.assertFalse(any(d.startswith(".claude/worktrees") for d in tree.dirs))


class RouteTests(unittest.TestCase):
    def test_route_matching_joins_groups_and_templates(self):
        literals = (frozenset({"/audit", "/status", "/alerts/{}/acknowledgements"}),)
        self.assertTrue(cam.route_exists("/audit/status", literals))
        self.assertTrue(cam.route_exists("/audit/alerts/{id}/acknowledgements", literals))
        self.assertFalse(cam.route_exists("/audit/missing", literals))
        self.assertFalse(cam.route_exists("/audit/audit/status", literals))
        self.assertFalse(cam.route_exists("/status/status", literals))

    def test_paths_that_differ_only_in_case_are_reported(self):
        self.assertEqual(cam.case_collisions(["a/Readme.md", "a/README.md"]),
                         ["paths differ only in case: a/README.md and a/Readme.md"])
        self.assertEqual(cam.case_collisions(["web/Foo/a.cs", "web/foo/b.cs"]),
                         ["paths differ only in case: web/Foo and web/foo"])
        self.assertEqual(cam.case_collisions(["a/Foo", "a/foo/x.sh"]), ["paths differ only in case: a/Foo and a/foo"])
        self.assertEqual(cam.case_collisions(["a/foo.ts", "a/Foo/index.ts"]),
                         ["module names differ only in case: a/Foo and a/foo"])

    def test_script_modules_whose_names_differ_only_in_case_are_reported(self):
        self.assertEqual(cam.case_collisions(["src/Palette.tsx", "src/palette.ts"]),
                         ["module names differ only in case: src/Palette and src/palette"])

    def test_names_that_differ_by_more_than_case_pass(self):
        paths = ["src/Palette.tsx", "src/Palette.module.css", "src/paletteItems.ts", "src/x.ts", "src/x.tsx", "A.cs", "a.md"]
        self.assertEqual(cam.case_collisions(paths), [])

    def test_a_run_checks_the_tracked_paths(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = tmp.name
        subprocess.run(["git", "-C", root, "init", "-q"], check=True)
        # In the index alone, so the test also runs on a disk that ignores case.
        blob = subprocess.run(["git", "-C", root, "hash-object", "-w", "--stdin"], input=b"", capture_output=True,
                              check=True).stdout.decode().strip()
        for name in ("Readme.md", "README.md"):
            subprocess.run(["git", "-C", root, "update-index", "--add", "--cacheinfo", f"100644,{blob},{name}"],
                           check=True)
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(cam.main(["--root", root]), 1)
        self.assertIn("paths differ only in case: README.md and Readme.md", out.getvalue())


if __name__ == "__main__":
    unittest.main()
